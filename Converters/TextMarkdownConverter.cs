using System.IO;
using System.Text;
using Markdig;
using QuickFileWheel.Core;
using QuickFileWheel.Models;

namespace QuickFileWheel.Converters;

public enum TextMarkdownTargetFormat
{
    Markdown,
    PlainText
}

/// <summary>
/// Converts plain text (.txt, UTF-8 or Windows-1251) to Markdown (.md) and strips Markdown (.md/.markdown)
/// back to readable plain text using Markdig.
/// </summary>
public sealed class TextMarkdownConverter : IFileConverter
{
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly MarkdownPipeline PlainTextPipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().Build();

    private readonly OutputPathService _outputPathService;
    private readonly TextMarkdownTargetFormat _targetFormat;
    private readonly string _targetExtension;

    static TextMarkdownConverter()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public TextMarkdownConverter(OutputPathService outputPathService, TextMarkdownTargetFormat targetFormat)
    {
        _outputPathService = outputPathService;
        _targetFormat = targetFormat;

        if (targetFormat == TextMarkdownTargetFormat.Markdown)
        {
            Id = "convert.txt_to_md";
            ShortLabel = "MD";
            Description = "TXT в Markdown";
            _targetExtension = ".md";
        }
        else
        {
            Id = "convert.md_to_txt";
            ShortLabel = "TXT";
            Description = "Markdown в TXT";
            _targetExtension = ".txt";
        }
    }

    public string Id { get; }
    public string ShortLabel { get; }
    public string Description { get; }
    public ActionCategory Category => ActionCategory.Convert;
    public bool RequiresInteractiveUi => false;

    public bool CanHandle(IReadOnlyList<FileItem> files)
    {
        if (files.Count == 0)
        {
            return false;
        }

        return _targetFormat == TextMarkdownTargetFormat.Markdown
            ? files.All(f => !f.IsDirectory && f.Extension.Equals(".txt", StringComparison.OrdinalIgnoreCase))
            : files.All(f => !f.IsDirectory && (f.Extension.Equals(".md", StringComparison.OrdinalIgnoreCase) || f.Extension.Equals(".markdown", StringComparison.OrdinalIgnoreCase)));
    }

    public Task<ConversionResult> ExecuteAsync(
        IReadOnlyList<FileItem> files,
        ConversionOptions options,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        if (!CanHandle(files))
        {
            string expected = _targetFormat == TextMarkdownTargetFormat.Markdown ? ".txt" : ".md / .markdown";
            return Task.FromResult(ConversionResult.Fail($"Выберите один или несколько файлов {expected}."));
        }

        return Task.Run(async () =>
        {
            var outputs = new List<string>(files.Count);
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                FileItem file = files[i];

                string sourceText = await ReadTextWithUtf8OrWin1251Async(file.FullPath, ct).ConfigureAwait(false);
                string converted = _targetFormat == TextMarkdownTargetFormat.Markdown
                    ? ConvertTxtToMarkdown(sourceText)
                    : ConvertMarkdownToPlainText(sourceText);

                string outPath = _outputPathService.GetUniqueOutputPath(file.FullPath, _targetExtension, options.OutputDirectory, reserved);
                await File.WriteAllTextAsync(outPath, converted, ConverterHelpers.Utf8NoBom, ct).ConfigureAwait(false);
                outputs.Add(outPath);

                progress?.Report((double)(i + 1) / files.Count);
            }

            string summary = outputs.Count == 1
                ? $"Создан файл {Path.GetFileName(outputs[0])}"
                : $"Сохранено файлов: {outputs.Count}";

            return ConversionResult.Ok(summary, outputs);
        }, ct);
    }

    internal static async Task<string> ReadTextWithUtf8OrWin1251Async(string path, CancellationToken ct)
    {
        byte[] bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        if (bytes.Length == 0)
        {
            return string.Empty;
        }

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return StrictUtf8.GetString(bytes, 3, bytes.Length - 3);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding(1251).GetString(bytes);
        }
    }

    internal static string ConvertTxtToMarkdown(string rawText)
    {
        if (string.IsNullOrEmpty(rawText))
        {
            return string.Empty;
        }

        string normalized = rawText.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        var sb = new StringBuilder(normalized.Length);

        bool inCodeFence = false;
        int consecutiveBlankLines = 0;

        foreach (string rawLine in lines)
        {
            string trimmedStart = rawLine.TrimStart();
            if (trimmedStart.StartsWith("```", StringComparison.Ordinal) ||
                trimmedStart.StartsWith("~~~", StringComparison.Ordinal))
            {
                inCodeFence = !inCodeFence;
                consecutiveBlankLines = 0;
                sb.Append(rawLine.TrimEnd()).Append('\n');
                continue;
            }

            if (inCodeFence)
            {
                sb.Append(rawLine).Append('\n');
                continue;
            }

            if (string.IsNullOrWhiteSpace(rawLine))
            {
                consecutiveBlankLines++;
                if (consecutiveBlankLines <= 1)
                {
                    sb.Append('\n');
                }
                continue;
            }

            consecutiveBlankLines = 0;
            string line = NormalizeBulletPrefix(rawLine.TrimEnd());
            sb.Append(line).Append('\n');
        }

        return sb.ToString().TrimEnd('\n');
    }

    internal static string ConvertMarkdownToPlainText(string markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return string.Empty;
        }

        string plain = Markdown.ToPlainText(markdown, PlainTextPipeline);
        plain = plain.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

        // Collapse excessive blank lines while preserving readable paragraph separation.
        var sb = new StringBuilder(plain.Length);
        int consecutiveBlankLines = 0;

        foreach (string line in plain.Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                consecutiveBlankLines++;
                if (consecutiveBlankLines <= 1)
                {
                    sb.Append('\n');
                }
                continue;
            }

            consecutiveBlankLines = 0;
            sb.Append(line.TrimEnd()).Append('\n');
        }

        return sb.ToString().Trim();
    }

    private static string NormalizeBulletPrefix(string line)
    {
        int indentLen = 0;
        while (indentLen < line.Length && (line[indentLen] == ' ' || line[indentLen] == '\t'))
        {
            indentLen++;
        }

        if (indentLen >= line.Length)
        {
            return line;
        }

        char first = line[indentLen];
        if (first is '•' or '◦' or '▪' or '●' &&
            indentLen + 1 < line.Length &&
            char.IsWhiteSpace(line[indentLen + 1]))
        {
            string indent = line[..indentLen];
            string rest = line[(indentLen + 1)..].TrimStart();
            return $"{indent}- {rest}";
        }

        return line;
    }
}
