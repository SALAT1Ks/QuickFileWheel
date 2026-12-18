using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;
using CliWrap;
using QuickFileWheel.Core;
using QuickFileWheel.Models;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace QuickFileWheel.Converters;

internal static class ConverterHelpers
{
    public static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static void DeletePartialOutputs(IEnumerable<string> outputPaths)
    {
        foreach (string path in outputPaths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    if (!File.Exists(path))
                    {
                        break;
                    }

                    File.Delete(path);
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (attempt < 2)
                    {
                        Thread.Sleep(100);
                    }
                }
            }
        }
    }

    public static async Task<string> RunPandocDocxToMarkdownAsync(
        string docxPath,
        EngineLocator engineLocator,
        CancellationToken ct)
    {
        string? pandocPath = engineLocator.FindExecutable("pandoc.exe");
        if (pandocPath is null)
        {
            throw new FileNotFoundException(
                $"Не найден pandoc.exe. Положите pandoc.exe в папку \"{engineLocator.ToolsDirectory}\" или установите его командой: winget install JohnMacFarlane.Pandoc");
        }

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();

        CommandResult result = await Cli.Wrap(pandocPath)
            .WithArguments(["-f", "docx", "-t", "gfm", "--wrap=none", docxPath])
            .WithStandardOutputPipe(PipeTarget.ToStringBuilder(stdout, Encoding.UTF8))
            .WithStandardErrorPipe(PipeTarget.ToStringBuilder(stderr, Encoding.UTF8))
            .WithValidation(CommandResultValidation.None)
            .ExecuteAsync(ct)
            .ConfigureAwait(false);

        if (result.ExitCode != 0)
        {
            string err = stderr.ToString().Trim();
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(err)
                    ? $"pandoc.exe завершился с кодом {result.ExitCode}."
                    : $"Ошибка pandoc.exe: {err}");
        }

        return stdout.ToString();
    }

    public static async Task RunPandocMarkdownToDocxAsync(
        string markdownContent,
        string outputDocxPath,
        EngineLocator engineLocator,
        CancellationToken ct)
    {
        string? pandocPath = engineLocator.FindExecutable("pandoc.exe");
        if (pandocPath is null)
        {
            throw new FileNotFoundException(
                $"Для конвертации PDF в DOCX без Microsoft Word/LibreOffice требуется pandoc.exe. Положите pandoc.exe в папку \"{engineLocator.ToolsDirectory}\" или установите: winget install JohnMacFarlane.Pandoc");
        }

        var stderr = new StringBuilder();
        CommandResult result = await Cli.Wrap(pandocPath)
            .WithArguments(["-f", "gfm", "-t", "docx", "-o", outputDocxPath])
            .WithStandardInputPipe(PipeSource.FromString(markdownContent, Utf8NoBom))
            .WithStandardErrorPipe(PipeTarget.ToStringBuilder(stderr, Encoding.UTF8))
            .WithValidation(CommandResultValidation.None)
            .ExecuteAsync(ct)
            .ConfigureAwait(false);

        if (result.ExitCode != 0 || !File.Exists(outputDocxPath))
        {
            string err = stderr.ToString().Trim();
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(err)
                    ? $"pandoc.exe завершился с кодом {result.ExitCode}."
                    : $"Ошибка pandoc.exe: {err}");
        }
    }

    public static Task RunWordBatchAsync(
        Type wordType,
        IReadOnlyList<FileItem> files,
        Func<FileItem, string> getOutputPath,
        Action<dynamic, string> saveDocument,
        List<string> outputs,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var staThread = new Thread(() =>
        {
            object? wordObj = null;
            object? documentsObj = null;
            try
            {
                wordObj = Activator.CreateInstance(wordType)
                    ?? throw new InvalidOperationException("Не удалось запустить Word.Application.");

                dynamic wordApp = wordObj;
                wordApp.Visible = false;
                wordApp.DisplayAlerts = 0; // wdAlertsNone

                documentsObj = wordApp.Documents;
                dynamic documents = documentsObj!;

                for (int i = 0; i < files.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    FileItem file = files[i];
                    string outPath = getOutputPath(file);

                    dynamic? doc = null;
                    try
                    {
                        // ConfirmConversions=false, ReadOnly=true, AddToRecentFiles=false
                        doc = documents.Open(file.FullPath, false, true, false);
                        saveDocument(doc, outPath);
                        outputs.Add(outPath);
                    }
                    finally
                    {
                        if (doc is not null)
                        {
                            try
                            {
                                doc.Close(0); // 0 = wdDoNotSaveChanges
                            }
                            catch (COMException)
                            {
                                // Ignore cleanup close errors.
                            }

                            if (Marshal.IsComObject(doc))
                            {
                                Marshal.FinalReleaseComObject(doc);
                            }
                        }
                    }

                    progress?.Report((double)(i + 1) / files.Count);
                }

                tcs.TrySetResult();
            }
            catch (OperationCanceledException ex)
            {
                tcs.TrySetCanceled(ex.CancellationToken);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
            finally
            {
                if (documentsObj is not null && Marshal.IsComObject(documentsObj))
                {
                    Marshal.FinalReleaseComObject(documentsObj);
                }

                if (wordObj is not null)
                {
                    try
                    {
                        dynamic wordApp = wordObj;
                        wordApp.Quit(0); // 0 = wdDoNotSaveChanges
                    }
                    catch (COMException)
                    {
                        // Ignore quit errors.
                    }

                    if (Marshal.IsComObject(wordObj))
                    {
                        Marshal.FinalReleaseComObject(wordObj);
                    }
                }
            }
        });

        staThread.SetApartmentState(ApartmentState.STA);
        staThread.IsBackground = true;
        staThread.Start();

        return tcs.Task;
    }

    public static string ExtractPdfToMarkdown(string pdfPath, CancellationToken ct)
    {
        using PdfDocument document = PdfDocument.Open(pdfPath);
        List<Page> pages = document.GetPages().ToList();
        if (pages.Count == 0)
        {
            return string.Empty;
        }

        // Collect all lines across all pages first so we can estimate median body font size accurately.
        var pageLines = new List<List<PdfLine>>(pages.Count);
        var fontSizes = new List<double>();

        foreach (Page page in pages)
        {
            ct.ThrowIfCancellationRequested();
            List<PdfLine> lines = BuildPdfLines(page);
            pageLines.Add(lines);
            foreach (PdfLine line in lines)
            {
                if (line.Text.Length >= 3)
                {
                    fontSizes.Add(line.FontSize);
                }
            }
        }

        double bodyFontSize = ComputeMedian(fontSizes, fallback: 11.0);
        var sb = new StringBuilder();

        for (int p = 0; p < pageLines.Count; p++)
        {
            ct.ThrowIfCancellationRequested();
            if (p > 0)
            {
                sb.AppendLine();
                sb.AppendLine("---");
                sb.AppendLine();
            }

            List<PdfLine> lines = pageLines[p];
            if (lines.Count == 0)
            {
                sb.AppendLine($"*(Страница {p + 1}: текстовый слой отсутствует)*");
                continue;
            }

            var paragraph = new StringBuilder();
            PdfLine? prevLine = null;

            foreach (PdfLine line in lines)
            {
                bool isH1 = line.FontSize >= bodyFontSize * 1.45 && line.Text.Length <= 120;
                bool isH2 = !isH1 && line.FontSize >= bodyFontSize * 1.20 && line.Text.Length <= 120;

                if (isH1 || isH2)
                {
                    FlushParagraph(sb, paragraph);
                    sb.Append(isH1 ? "# " : "## ");
                    sb.AppendLine(line.Text);
                    sb.AppendLine();
                    prevLine = line;
                    continue;
                }

                if (prevLine is not null)
                {
                    double gap = prevLine.Bottom - line.Top;
                    double lineHeight = Math.Max(prevLine.Height, line.Height);
                    if (gap > Math.Max(lineHeight * 0.85, bodyFontSize * 0.9))
                    {
                        FlushParagraph(sb, paragraph);
                    }
                }

                AppendLineToParagraph(paragraph, line.Text);
                prevLine = line;
            }

            FlushParagraph(sb, paragraph);
        }

        return sb.ToString().TrimEnd();
    }

    public static string ExtractPdfToPlainText(string pdfPath, CancellationToken ct)
    {
        using PdfDocument document = PdfDocument.Open(pdfPath);
        var sb = new StringBuilder();
        bool firstPage = true;

        foreach (Page page in document.GetPages())
        {
            ct.ThrowIfCancellationRequested();
            if (!firstPage)
            {
                sb.AppendLine();
                sb.AppendLine();
            }
            firstPage = false;

            List<PdfLine> lines = BuildPdfLines(page);
            PdfLine? prevLine = null;
            foreach (PdfLine line in lines)
            {
                if (prevLine is not null)
                {
                    double gap = prevLine.Bottom - line.Top;
                    double lineHeight = Math.Max(prevLine.Height, line.Height);
                    if (gap > Math.Max(lineHeight * 0.85, 10.0))
                    {
                        sb.AppendLine();
                    }
                }

                sb.AppendLine(line.Text);
                prevLine = line;
            }
        }

        return sb.ToString().TrimEnd();
    }

    public static string ExtractDocxToPlainText(string docxPath, CancellationToken ct)
    {
        using ZipArchive archive = ZipFile.OpenRead(docxPath);
        ZipArchiveEntry? docEntry = archive.GetEntry("word/document.xml");
        if (docEntry is null)
        {
            throw new InvalidDataException("Файл DOCX не содержит word/document.xml.");
        }

        using Stream stream = docEntry.Open();
        XDocument xdoc = XDocument.Load(stream);
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

        var sb = new StringBuilder();
        foreach (XElement paragraph in xdoc.Descendants(w + "p"))
        {
            ct.ThrowIfCancellationRequested();
            var line = new StringBuilder();
            foreach (XNode node in paragraph.DescendantNodes())
            {
                if (node is not XElement elem)
                {
                    continue;
                }

                if (elem.Name == w + "t" || elem.Name == w + "delText")
                {
                    line.Append(elem.Value);
                }
                else if (elem.Name == w + "tab")
                {
                    line.Append('\t');
                }
                else if (elem.Name == w + "br" || elem.Name == w + "cr")
                {
                    line.AppendLine();
                }
            }

            sb.AppendLine(line.ToString());
        }

        return sb.ToString().TrimEnd();
    }

    private static List<PdfLine> BuildPdfLines(Page page)
    {
        List<Word> words = page.GetWords().ToList();
        if (words.Count == 0)
        {
            return [];
        }

        // Sort top-to-bottom (higher Y first in PDF coordinates), then left-to-right.
        words.Sort(static (a, b) =>
        {
            double ay = a.BoundingBox.Bottom;
            double by = b.BoundingBox.Bottom;
            int cmpY = by.CompareTo(ay);
            return cmpY != 0 ? cmpY : a.BoundingBox.Left.CompareTo(b.BoundingBox.Left);
        });

        var grouped = new List<List<Word>>();
        foreach (Word word in words)
        {
            double wordMidY = (word.BoundingBox.Bottom + word.BoundingBox.Top) * 0.5;
            double wordHeight = Math.Max(word.BoundingBox.Height, 6.0);

            List<Word>? targetLine = null;
            for (int i = grouped.Count - 1; i >= 0; i--)
            {
                List<Word> candidate = grouped[i];
                double lineMidY = candidate.Average(w => (w.BoundingBox.Bottom + w.BoundingBox.Top) * 0.5);
                double tolerance = Math.Max(wordHeight * 0.55, 3.5);
                if (Math.Abs(wordMidY - lineMidY) <= tolerance)
                {
                    targetLine = candidate;
                    break;
                }

                if (lineMidY - wordMidY > wordHeight * 2.5)
                {
                    break;
                }
            }

            if (targetLine is null)
            {
                grouped.Add([word]);
            }
            else
            {
                targetLine.Add(word);
            }
        }

        var result = new List<PdfLine>(grouped.Count);
        foreach (List<Word> lineWords in grouped)
        {
            lineWords.Sort(static (a, b) => a.BoundingBox.Left.CompareTo(b.BoundingBox.Left));
            string text = string.Join(" ", lineWords.Select(w => w.Text).Where(t => !string.IsNullOrEmpty(t))).Trim();
            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            double avgFontSize = lineWords
                .SelectMany(w => w.Letters)
                .Select(l => l.PointSize > 0.5 ? l.PointSize : l.BoundingBox.Height)
                .DefaultIfEmpty(11.0)
                .Average();

            double top = lineWords.Max(w => w.BoundingBox.Top);
            double bottom = lineWords.Min(w => w.BoundingBox.Bottom);
            result.Add(new PdfLine(text, avgFontSize, top, bottom));
        }

        result.Sort(static (a, b) => b.Top.CompareTo(a.Top));
        return result;
    }

    private static void FlushParagraph(StringBuilder sb, StringBuilder paragraph)
    {
        if (paragraph.Length == 0)
        {
            return;
        }

        sb.AppendLine(paragraph.ToString().Trim());
        sb.AppendLine();
        paragraph.Clear();
    }

    private static void AppendLineToParagraph(StringBuilder paragraph, string lineText)
    {
        if (paragraph.Length == 0)
        {
            paragraph.Append(lineText);
            return;
        }

        // De-hyphenate wrapped words when a line ends with '-' and next line starts with a lowercase letter.
        if (paragraph[^1] == '-' && lineText.Length > 0 && char.IsLower(lineText[0]))
        {
            paragraph.Length -= 1;
            paragraph.Append(lineText);
            return;
        }

        paragraph.Append(' ').Append(lineText);
    }

    private static double ComputeMedian(List<double> values, double fallback)
    {
        if (values.Count == 0)
        {
            return fallback;
        }

        values.Sort();
        int mid = values.Count / 2;
        return values.Count % 2 == 1
            ? values[mid]
            : (values[mid - 1] + values[mid]) * 0.5;
    }

    private sealed record PdfLine(string Text, double FontSize, double Top, double Bottom)
    {
        public double Height => Math.Max(Top - Bottom, 1.0);
    }
}
