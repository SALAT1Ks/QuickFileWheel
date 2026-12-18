using System.IO;
using QuickFileWheel.Core;
using QuickFileWheel.Models;

namespace QuickFileWheel.Converters;

/// <summary>
/// Extracts text blocks from PDF files into Markdown using UglyToad.PdfPig.
/// </summary>
public sealed class PdfToMarkdownConverter : IFileConverter
{
    private readonly OutputPathService _outputPathService;

    public PdfToMarkdownConverter(OutputPathService outputPathService)
    {
        _outputPathService = outputPathService;
    }

    public string Id => "convert.pdf_to_md";
    public string ShortLabel => "MD";
    public string Description => "PDF в Markdown";
    public ActionCategory Category => ActionCategory.Convert;
    public bool RequiresInteractiveUi => false;

    public bool CanHandle(IReadOnlyList<FileItem> files) =>
        files.Count > 0 && files.All(f => !f.IsDirectory && f.Extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase));

    public Task<ConversionResult> ExecuteAsync(
        IReadOnlyList<FileItem> files,
        ConversionOptions options,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        if (!CanHandle(files))
        {
            return Task.FromResult(ConversionResult.Fail("Выберите один или несколько файлов .pdf."));
        }

        return Task.Run(async () =>
        {
            var outputs = new List<string>(files.Count);
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                FileItem file = files[i];

                string markdown = ConverterHelpers.ExtractPdfToMarkdown(file.FullPath, ct);
                string outPath = _outputPathService.GetUniqueOutputPath(file.FullPath, ".md", options.OutputDirectory, reserved);
                await File.WriteAllTextAsync(outPath, markdown, ConverterHelpers.Utf8NoBom, ct).ConfigureAwait(false);
                outputs.Add(outPath);

                progress?.Report((double)(i + 1) / files.Count);
            }

            string summary = outputs.Count == 1
                ? $"Создан файл {Path.GetFileName(outputs[0])}"
                : $"Сохранено файлов Markdown: {outputs.Count}";

            return ConversionResult.Ok(summary, outputs);
        }, ct);
    }
}
