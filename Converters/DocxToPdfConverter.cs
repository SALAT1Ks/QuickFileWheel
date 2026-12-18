using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;
using CliWrap;
using PdfSharp;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using QuickFileWheel.Core;
using QuickFileWheel.Models;

namespace QuickFileWheel.Converters;

/// <summary>
/// Converts .docx files to PDF using:
/// 1) Microsoft Word COM automation (late-binding, if installed),
/// 2) LibreOffice (soffice.exe, if available in ./tools/, Program Files, or PATH),
/// 3) Native managed fallback rendering DOCX text/headings into A4 PDF via PDFsharp.
/// </summary>
public sealed class DocxToPdfConverter : IFileConverter
{
    private readonly EngineLocator _engineLocator;
    private readonly OutputPathService _outputPathService;

    public DocxToPdfConverter(EngineLocator engineLocator, OutputPathService outputPathService)
    {
        _engineLocator = engineLocator;
        _outputPathService = outputPathService;
    }

    public string Id => "convert.docx_to_pdf";
    public string ShortLabel => "PDF";
    public string Description => "DOCX в PDF";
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
            IReadOnlyList<string> outputs = await ConvertToDirectoryAsync(
                files,
                options.OutputDirectory,
                useSourceDirectoryWhenNull: true,
                progress,
                ct).ConfigureAwait(false);

            string summary = outputs.Count == 1
                ? $"Создан файл {Path.GetFileName(outputs[0])}"
                : $"Сохранено PDF-файлов: {outputs.Count}";

            return ConversionResult.Ok(summary, outputs);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ConversionResult.Fail($"Ошибка конвертации DOCX в PDF: {ex.Message}", ex);
        }
    }

    internal async Task<IReadOnlyList<string>> ConvertToDirectoryAsync(
        IReadOnlyList<FileItem> files,
        string? outputDirectory,
        bool useSourceDirectoryWhenNull,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        var outputs = new List<string>(files.Count);
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string? resolvedOutDir = useSourceDirectoryWhenNull ? outputDirectory : outputDirectory ?? Path.GetTempPath();
        Type? wordType = Type.GetTypeFromProgID("Word.Application");
        string? sofficePath = _engineLocator.FindLibreOffice();

        if (wordType is not null)
        {
            try
            {
                await ConverterHelpers.RunWordBatchAsync(
                    wordType,
                    files,
                    file => _outputPathService.GetUniqueOutputPath(file.FullPath, ".pdf", resolvedOutDir, reserved),
                    static (doc, outPath) => doc.ExportAsFixedFormat(outPath, 17), // 17 = wdExportFormatPDF
                    outputs,
                    progress,
                    ct).ConfigureAwait(false);
                return outputs;
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or NotSupportedException)
            {
                ConverterHelpers.DeletePartialOutputs(outputs);
                outputs.Clear();
                reserved.Clear();
                await ConvertWithoutWordAsync(sofficePath, files, resolvedOutDir, outputs, reserved, progress, ct)
                    .ConfigureAwait(false);
                return outputs;
            }
        }

        await ConvertWithoutWordAsync(sofficePath, files, resolvedOutDir, outputs, reserved, progress, ct)
            .ConfigureAwait(false);
        return outputs;
    }

    private async Task ConvertWithoutWordAsync(
        string? sofficePath,
        IReadOnlyList<FileItem> files,
        string? outputDirectory,
        List<string> outputs,
        HashSet<string> reserved,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        if (sofficePath is not null)
        {
            await ConvertWithLibreOfficeAsync(sofficePath, files, outputDirectory, outputs, reserved, progress, ct)
                .ConfigureAwait(false);
            return;
        }

        await Task.Run(() =>
        {
            ConvertWithNativePdfSharp(files, outputDirectory, outputs, reserved, progress, ct);
        }, ct).ConfigureAwait(false);
    }

    private async Task ConvertWithLibreOfficeAsync(
        string sofficePath,
        IReadOnlyList<FileItem> files,
        string? outputDirectory,
        List<string> outputs,
        HashSet<string> reserved,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        for (int i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            FileItem file = files[i];
            string outPath = _outputPathService.GetUniqueOutputPath(file.FullPath, ".pdf", outputDirectory, reserved);

            string tempOutDir = Path.Combine(Path.GetTempPath(), "QuickFileWheel_LO_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempOutDir);

            try
            {
                var stderr = new StringBuilder();
                CommandResult result = await Cli.Wrap(sofficePath)
                    .WithArguments(["--headless", "--convert-to", "pdf", "--outdir", tempOutDir, file.FullPath])
                    .WithStandardErrorPipe(PipeTarget.ToStringBuilder(stderr, Encoding.UTF8))
                    .WithValidation(CommandResultValidation.None)
                    .ExecuteAsync(ct)
                    .ConfigureAwait(false);

                string generatedPdf = Path.Combine(tempOutDir, Path.GetFileNameWithoutExtension(file.Name) + ".pdf");
                if (result.ExitCode != 0 || !File.Exists(generatedPdf))
                {
                    throw new InvalidOperationException($"LibreOffice завершился с ошибкой ({result.ExitCode}): {stderr}");
                }

                File.Move(generatedPdf, outPath);
                outputs.Add(outPath);
                progress?.Report((double)(i + 1) / files.Count);
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempOutDir))
                    {
                        Directory.Delete(tempOutDir, recursive: true);
                    }
                }
                catch (IOException)
                {
                    // Ignore temp cleanup failures.
                }
            }
        }
    }

    private void ConvertWithNativePdfSharp(
        IReadOnlyList<FileItem> files,
        string? outputDirectory,
        List<string> outputs,
        HashSet<string> reserved,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        EnsureFontResolverConfigured();

        for (int i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            FileItem file = files[i];
            string outPath = _outputPathService.GetUniqueOutputPath(file.FullPath, ".pdf", outputDirectory, reserved);

            List<DocxParagraph> paragraphs = ReadDocxParagraphs(file.FullPath, ct);
            RenderParagraphsToPdf(paragraphs, outPath, ct);

            outputs.Add(outPath);
            progress?.Report((double)(i + 1) / files.Count);
        }
    }

    private static readonly object FontResolverLock = new();

    private static void EnsureFontResolverConfigured()
    {
        lock (FontResolverLock)
        {
            if (GlobalFontSettings.FontResolver is null)
            {
                GlobalFontSettings.FontResolver = new WindowsSystemFontResolver();
            }
        }
    }

    private static List<DocxParagraph> ReadDocxParagraphs(string docxPath, CancellationToken ct)
    {
        using ZipArchive archive = ZipFile.OpenRead(docxPath);
        ZipArchiveEntry? docEntry = archive.GetEntry("word/document.xml")
            ?? throw new InvalidDataException("Файл DOCX не содержит word/document.xml.");

        using Stream stream = docEntry.Open();
        XDocument xdoc = XDocument.Load(stream);
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

        var result = new List<DocxParagraph>();
        foreach (XElement p in xdoc.Descendants(w + "p"))
        {
            ct.ThrowIfCancellationRequested();

            string? styleVal = p.Element(w + "pPr")?.Element(w + "pStyle")?.Attribute(w + "val")?.Value;
            int headingLevel = styleVal switch
            {
                "Heading1" or "Title" or "1" => 1,
                "Heading2" or "Subtitle" or "2" => 2,
                "Heading3" or "3" => 3,
                _ => 0
            };

            bool isBullet = p.Element(w + "pPr")?.Element(w + "numPr") is not null;
            var sb = new StringBuilder();

            foreach (XNode node in p.DescendantNodes())
            {
                if (node is not XElement elem)
                {
                    continue;
                }

                if (elem.Name == w + "t" || elem.Name == w + "delText")
                {
                    sb.Append(elem.Value);
                }
                else if (elem.Name == w + "tab")
                {
                    sb.Append("    ");
                }
                else if (elem.Name == w + "br" || elem.Name == w + "cr")
                {
                    sb.Append('\n');
                }
            }

            string text = sb.ToString();
            if (isBullet && !string.IsNullOrWhiteSpace(text))
            {
                text = "• " + text.TrimStart();
            }

            result.Add(new DocxParagraph(text, headingLevel));
        }

        return result;
    }

    private static void RenderParagraphsToPdf(List<DocxParagraph> paragraphs, string outPath, CancellationToken ct)
    {
        using var document = new PdfDocument();

        const double marginLeft = 50.0;
        const double marginRight = 50.0;
        const double marginTop = 50.0;
        const double marginBottom = 50.0;

        var unicodeOptions = new XPdfFontOptions(PdfFontEncoding.Unicode);
        var h1Font = new XFont("Segoe UI", 18, XFontStyleEx.Bold, unicodeOptions);
        var h2Font = new XFont("Segoe UI", 14, XFontStyleEx.Bold, unicodeOptions);
        var h3Font = new XFont("Segoe UI", 12, XFontStyleEx.Bold, unicodeOptions);
        var bodyFont = new XFont("Segoe UI", 11, XFontStyleEx.Regular, unicodeOptions);

        PdfPage page = document.AddPage();
        page.Size = PageSize.A4;
        XGraphics gfx = XGraphics.FromPdfPage(page);
        double maxWidth = page.Width.Point - marginLeft - marginRight;
        double y = marginTop;

        try
        {
            foreach (DocxParagraph para in paragraphs)
            {
                ct.ThrowIfCancellationRequested();

                XFont font = para.HeadingLevel switch
                {
                    1 => h1Font,
                    2 => h2Font,
                    3 => h3Font,
                    _ => bodyFont
                };

                double lineHeight = font.Size * 1.42;

                if (string.IsNullOrWhiteSpace(para.Text))
                {
                    y += lineHeight * 0.55;
                    if (y > page.Height.Point - marginBottom)
                    {
                        gfx.Dispose();
                        page = document.AddPage();
                        page.Size = PageSize.A4;
                        gfx = XGraphics.FromPdfPage(page);
                        y = marginTop;
                    }
                    continue;
                }

                if (para.HeadingLevel > 0 && y > marginTop + 5)
                {
                    y += 6.0;
                }

                foreach (string rawLine in para.Text.Split('\n'))
                {
                    foreach (string wrapped in WrapLine(gfx, font, rawLine, maxWidth))
                    {
                        if (y + lineHeight > page.Height.Point - marginBottom)
                        {
                            gfx.Dispose();
                            page = document.AddPage();
                            page.Size = PageSize.A4;
                            gfx = XGraphics.FromPdfPage(page);
                            y = marginTop;
                        }

                        gfx.DrawString(wrapped, font, XBrushes.Black, new XPoint(marginLeft, y + font.Size));
                        y += lineHeight;
                    }
                }

                y += para.HeadingLevel > 0 ? 6.0 : 4.0;
            }
        }
        finally
        {
            gfx.Dispose();
        }

        document.Save(outPath);
    }

    private static IEnumerable<string> WrapLine(XGraphics gfx, XFont font, string text, double maxWidth)
    {
        if (string.IsNullOrEmpty(text))
        {
            yield return string.Empty;
            yield break;
        }

        string[] words = text.Split(' ');
        var current = new StringBuilder();

        foreach (string word in words)
        {
            string candidate = current.Length == 0 ? word : $"{current} {word}";
            if (gfx.MeasureString(candidate, font).Width <= maxWidth)
            {
                current.Clear();
                current.Append(candidate);
            }
            else
            {
                if (current.Length > 0)
                {
                    yield return current.ToString();
                    current.Clear();
                }

                // If a single long token exceeds maxWidth, break by character safely.
                if (gfx.MeasureString(word, font).Width > maxWidth)
                {
                    var chunk = new StringBuilder();
                    foreach (char ch in word)
                    {
                        string next = chunk.ToString() + ch;
                        if (chunk.Length > 0 && gfx.MeasureString(next, font).Width > maxWidth)
                        {
                            yield return chunk.ToString();
                            chunk.Clear();
                        }
                        chunk.Append(ch);
                    }
                    if (chunk.Length > 0)
                    {
                        current.Append(chunk);
                    }
                }
                else
                {
                    current.Append(word);
                }
            }
        }

        if (current.Length > 0)
        {
            yield return current.ToString();
        }
    }

    private readonly record struct DocxParagraph(string Text, int HeadingLevel);

    private sealed class WindowsSystemFontResolver : IFontResolver
    {
        private static readonly string FontsDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);

        public FontResolverInfo? ResolveTypeface(string familyName, bool isBold, bool isItalic)
        {
            string face = (isBold, isItalic) switch
            {
                (true, true) => "SegoeUI-BoldItalic",
                (true, false) => "SegoeUI-Bold",
                (false, true) => "SegoeUI-Italic",
                _ => "SegoeUI-Regular"
            };
            return new FontResolverInfo(face);
        }

        public byte[]? GetFont(string faceName)
        {
            string[] candidates = faceName switch
            {
                "SegoeUI-BoldItalic" => ["segoeuiz.ttf", "arialbi.ttf", "segoeui.ttf"],
                "SegoeUI-Bold" => ["segoeuib.ttf", "arialbd.ttf", "segoeui.ttf"],
                "SegoeUI-Italic" => ["segoeuii.ttf", "ariali.ttf", "segoeui.ttf"],
                _ => ["segoeui.ttf", "arial.ttf"]
            };

            foreach (string fileName in candidates)
            {
                string path = Path.Combine(FontsDir, fileName);
                if (File.Exists(path))
                {
                    return File.ReadAllBytes(path);
                }
            }

            return null;
        }
    }
}
