using System.IO;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using QuickFileWheel.Core;
using QuickFileWheel.Models;

namespace QuickFileWheel.Converters;

/// <summary>
/// Merges two or more PDF, DOCX, and/or image files into a single merged.pdf in selection order.
/// </summary>
public sealed class PdfMergeConverter : IFileConverter
{
    private readonly OutputPathService _outputPathService;
    private readonly DocxToPdfConverter _docxToPdfConverter;
    private readonly EngineLocator _engineLocator;

    public PdfMergeConverter(
        OutputPathService outputPathService,
        DocxToPdfConverter docxToPdfConverter,
        EngineLocator engineLocator)
    {
        _outputPathService = outputPathService;
        _docxToPdfConverter = docxToPdfConverter;
        _engineLocator = engineLocator;
    }

    public string Id => "tools.merge_pdf";
    public string ShortLabel => "MERGE";
    public string Description => "Склеить всё в PDF";
    public ActionCategory Category => ActionCategory.Tools;
    public bool RequiresInteractiveUi => false;

    public bool CanHandle(IReadOnlyList<FileItem> files) =>
        files.Count >= 2 && files.All(f => !f.IsDirectory && IsMergeableExtension(f.Extension));

    public async Task<ConversionResult> ExecuteAsync(
        IReadOnlyList<FileItem> files,
        ConversionOptions options,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        if (!CanHandle(files))
        {
            return ConversionResult.Fail("Для склейки выберите минимум 2 файла (.pdf, .docx или изображения).");
        }

        string tempDir = Path.Combine(Path.GetTempPath(), "QuickFileWheel_Merge_" + Guid.NewGuid().ToString("N"));

        try
        {
            List<FileItem> docxFiles = files
                .Where(f => f.Extension.Equals(".docx", StringComparison.OrdinalIgnoreCase))
                .ToList();

            var docxToTempPdf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (docxFiles.Count > 0)
            {
                Directory.CreateDirectory(tempDir);
                IProgress<double>? docxProgress = progress is null
                    ? null
                    : new Progress<double>(p => progress.Report(p * 0.5));

                IReadOnlyList<string> convertedPdfs = await _docxToPdfConverter
                    .ConvertToDirectoryAsync(docxFiles, tempDir, useSourceDirectoryWhenNull: false, docxProgress, ct)
                    .ConfigureAwait(false);

                for (int i = 0; i < docxFiles.Count; i++)
                {
                    docxToTempPdf[docxFiles[i].FullPath] = convertedPdfs[i];
                }
            }

            string outPath = await Task.Run(async () =>
            {
                string targetPath = _outputPathService.GetMergedFilePath(files, ".pdf", options.OutputDirectory, options.CustomOutputName);
                using var outputDocument = new PdfDocument();
                double baseProgress = docxFiles.Count > 0 ? 0.5 : 0.0;
                double progressSpan = 1.0 - baseProgress;

                for (int i = 0; i < files.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    FileItem file = files[i];

                    if (file.Extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                    {
                        ImportPdfPages(outputDocument, file.FullPath, ct);
                    }
                    else if (file.Extension.Equals(".docx", StringComparison.OrdinalIgnoreCase))
                    {
                        string tempPdf = docxToTempPdf[file.FullPath];
                        ImportPdfPages(outputDocument, tempPdf, ct);
                    }
                    else if (ImageFormatConverter.SupportedInputExtensions.Contains(file.Extension))
                    {
                        await ImagesToPdfConverter.AddImagePageAsync(outputDocument, file, _engineLocator, ct).ConfigureAwait(false);
                    }

                    progress?.Report(baseProgress + (progressSpan * (i + 1) / files.Count));
                }

                outputDocument.Save(targetPath);
                return targetPath;
            }, ct).ConfigureAwait(false);

            return ConversionResult.Ok(
                $"Объединено файлов ({files.Count}) в {Path.GetFileName(outPath)}",
                [outPath]);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ConversionResult.Fail($"Ошибка склейки в PDF: {ex.Message}", ex);
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
            catch (IOException)
            {
                // Ignore temp cleanup failures.
            }
        }
    }

    internal static bool IsMergeableExtension(string ext) =>
        ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".docx", StringComparison.OrdinalIgnoreCase) ||
        ImageFormatConverter.SupportedInputExtensions.Contains(ext);

    private static void ImportPdfPages(PdfDocument outputDocument, string pdfPath, CancellationToken ct)
    {
        using PdfDocument inputDocument = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Import);
        for (int p = 0; p < inputDocument.PageCount; p++)
        {
            ct.ThrowIfCancellationRequested();
            outputDocument.AddPage(inputDocument.Pages[p]);
        }
    }
}
