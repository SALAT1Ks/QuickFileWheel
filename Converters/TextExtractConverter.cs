using System.IO;
using QuickFileWheel.Core;
using QuickFileWheel.Models;

namespace QuickFileWheel.Converters;

/// <summary>
/// Extracts plain UTF-8 text from .pdf and .docx files.
/// </summary>
public sealed class TextExtractConverter : IFileConverter
{
    private readonly OutputPathService _outputPathService;

    public TextExtractConverter(OutputPathService outputPathService)
    {
        _outputPathService = outputPathService;
    }

    public string Id => "convert.to_txt";
    public string ShortLabel => "TXT";
    public string Description => "Извлечь чистый текст";
    public ActionCategory Category => ActionCategory.Convert;
    public bool RequiresInteractiveUi => false;

    public bool CanHandle(IReadOnlyList<FileItem> files) =>
        files.Count > 0 && files.All(f => !f.IsDirectory && f.Extension is ".pdf" or ".docx");

    public Task<ConversionResult> ExecuteAsync(
        IReadOnlyList<FileItem> files,
        ConversionOptions options,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        if (!CanHandle(files))
        {
            return Task.FromResult(ConversionResult.Fail("Выберите файлы .pdf или .docx."));
        }

        return Task.Run(async () =>
        {
            var outputs = new List<string>(files.Count);
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                FileItem file = files[i];

                string text = file.Extension == ".pdf"
                    ? ConverterHelpers.ExtractPdfToPlainText(file.FullPath, ct)
                    : ConverterHelpers.ExtractDocxToPlainText(file.FullPath, ct);

                string outPath = _outputPathService.GetUniqueOutputPath(file.FullPath, ".txt", options.OutputDirectory, reserved);
                await File.WriteAllTextAsync(outPath, text, ConverterHelpers.Utf8NoBom, ct).ConfigureAwait(false);
                outputs.Add(outPath);

                progress?.Report((double)(i + 1) / files.Count);
            }

            string summary = outputs.Count == 1
                ? $"Текст сохранён в {Path.GetFileName(outputs[0])}"
                : $"Сохранено текстовых файлов: {outputs.Count}";

            return ConversionResult.Ok(summary, outputs);
        }, ct);
    }
}
