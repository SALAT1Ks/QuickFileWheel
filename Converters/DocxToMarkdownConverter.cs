using System.IO;
using QuickFileWheel.Core;
using QuickFileWheel.Models;

namespace QuickFileWheel.Converters;

/// <summary>
/// Converts .docx documents to GitHub-Flavored Markdown using pandoc.exe via CliWrap.
/// </summary>
public sealed class DocxToMarkdownConverter : IFileConverter
{
    private readonly EngineLocator _engineLocator;
    private readonly OutputPathService _outputPathService;

    public DocxToMarkdownConverter(EngineLocator engineLocator, OutputPathService outputPathService)
    {
        _engineLocator = engineLocator;
        _outputPathService = outputPathService;
    }

    public string Id => "convert.docx_to_md";
    public string ShortLabel => "MD";
    public string Description => "DOCX в Markdown";
    public ActionCategory Category => ActionCategory.Convert;
    public bool RequiresInteractiveUi => false;

    public bool CanHandle(IReadOnlyList<FileItem> files) =>
        files.Count > 0 && files.All(f => !f.IsDirectory && f.Extension.Equals(".docx", StringComparison.OrdinalIgnoreCase));

    public async Task<ConversionResult> ExecuteAsync(
        IReadOnlyList<FileItem> files,
        ConversionOptions options,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        if (!CanHandle(files))
        {
            return ConversionResult.Fail("Выберите один или несколько файлов .docx.");
        }

        try
        {
            return await Task.Run(async () =>
            {
                var outputs = new List<string>(files.Count);
                var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < files.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    FileItem file = files[i];

                    string markdown = await ConverterHelpers
                        .RunPandocDocxToMarkdownAsync(file.FullPath, _engineLocator, ct)
                        .ConfigureAwait(false);

                    string outPath = _outputPathService.GetUniqueOutputPath(file.FullPath, ".md", options.OutputDirectory, reserved);
                    await File.WriteAllTextAsync(outPath, markdown, ConverterHelpers.Utf8NoBom, ct).ConfigureAwait(false);
                    outputs.Add(outPath);

                    progress?.Report((double)(i + 1) / files.Count);
                }

                string summary = outputs.Count == 1
                    ? $"Создан файл {Path.GetFileName(outputs[0])}"
                    : $"Сохранено файлов Markdown: {outputs.Count}";

                return ConversionResult.Ok(summary, outputs);
            }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is FileNotFoundException or InvalidOperationException)
        {
            return ConversionResult.Fail(ex.Message, ex);
        }
    }
}
