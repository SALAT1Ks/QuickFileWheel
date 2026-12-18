using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using CliWrap;
using Microsoft.Win32;
using QuickFileWheel.Core;
using QuickFileWheel.Models;

namespace QuickFileWheel.Converters;

/// <summary>
/// Converts PDF documents to DOCX using a 3-tier pipeline:
/// 1) Microsoft Word COM automation (Word.Application on a dedicated STA thread),
/// 2) LibreOffice headless writer_pdf_import via CliWrap,
/// 3) Structured Markdown extraction via PdfPig + Pandoc (-f gfm -t docx).
/// </summary>
public sealed class PdfToDocxConverter : IFileConverter
{
    private readonly EngineLocator _engineLocator;
    private readonly OutputPathService _outputPathService;

    public PdfToDocxConverter(EngineLocator engineLocator, OutputPathService outputPathService)
    {
        _engineLocator = engineLocator;
        _outputPathService = outputPathService;
    }

    public string Id => "convert.pdf_to_docx";
    public string ShortLabel => "DOCX";
    public string Description => "PDF в DOCX";
    public ActionCategory Category => ActionCategory.Convert;
    public bool RequiresInteractiveUi => false;

    public bool CanHandle(IReadOnlyList<FileItem> files) =>
        files.Count > 0 && files.All(f => !f.IsDirectory && f.Extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase));

    public async Task<ConversionResult> ExecuteAsync(
        IReadOnlyList<FileItem> files,
        ConversionOptions options,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        if (!CanHandle(files))
        {
            return ConversionResult.Fail("Выберите один или несколько файлов .pdf.");
        }

        try
        {
            var outputs = new List<string>(files.Count);
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Type? wordType = Type.GetTypeFromProgID("Word.Application");
            if (wordType is not null)
            {
                string tempRoot = Path.Combine(Path.GetTempPath(), "QuickFileWheel_WordPdf_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempRoot);

                try
                {
                    var stagedFiles = new List<FileItem>(files.Count);
                    var outputTargets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                    for (int i = 0; i < files.Count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        string stagedPath = Path.Combine(tempRoot, $"input_{i}.pdf");
                        File.Copy(files[i].FullPath, stagedPath, overwrite: true);
                        string targetOutPath = _outputPathService.GetUniqueOutputPath(
                            files[i].FullPath,
                            ".docx",
                            options.OutputDirectory,
                            reserved);

                        stagedFiles.Add(files[i] with { FullPath = stagedPath });
                        outputTargets[stagedPath] = targetOutPath;
                    }

                    // Word's PDFReflow.exe ignores DisplayAlerts=0 / ConfirmConversions=false and blocks
                    // indefinitely on a first-run confirmation dialog unless DisableConvertPdfWarning=1.
                    // Staging to a unique temp path also avoids source locks and stale Resiliency DisabledItems prompts.
                    using var _ = SuppressPdfReflowWarningScope.Enter();

                    await ConverterHelpers.RunWordBatchAsync(
                        wordType,
                        stagedFiles,
                        staged => outputTargets[staged.FullPath],
                        static (doc, outPath) => doc.SaveAs2(outPath, 16), // 16 = wdFormatDocumentDefault (.docx)
                        outputs,
                        progress,
                        ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is COMException or InvalidOperationException or NotSupportedException)
                {
                    ConverterHelpers.DeletePartialOutputs(outputs);
                    outputs.Clear();
                    reserved.Clear();
                    await ConvertWithFallbacksAsync(files, options.OutputDirectory, outputs, reserved, progress, ct)
                        .ConfigureAwait(false);
                }
                finally
                {
                    try
                    {
                        if (Directory.Exists(tempRoot))
                        {
                            Directory.Delete(tempRoot, recursive: true);
                        }
                    }
                    catch (IOException)
                    {
                        // Ignore temp cleanup failures.
                    }
                }
            }
            else
            {
                await ConvertWithFallbacksAsync(files, options.OutputDirectory, outputs, reserved, progress, ct)
                    .ConfigureAwait(false);
            }

            string summary = outputs.Count == 1
                ? $"Создан файл {Path.GetFileName(outputs[0])}"
                : $"Создано DOCX-файлов: {outputs.Count}";

            return ConversionResult.Ok(summary, outputs);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is FileNotFoundException or InvalidOperationException)
        {
            return ConversionResult.Fail(ex.Message, ex);
        }
        catch (Exception ex)
        {
            return ConversionResult.Fail($"Ошибка конвертации PDF в DOCX: {ex.Message}", ex);
        }
    }

    private async Task ConvertWithFallbacksAsync(
        IReadOnlyList<FileItem> files,
        string? outputDirectory,
        List<string> outputs,
        HashSet<string> reserved,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        string? sofficePath = _engineLocator.FindLibreOffice();
        if (sofficePath is not null)
        {
            await ConvertWithLibreOfficeAsync(sofficePath, files, outputDirectory, outputs, reserved, progress, ct)
                .ConfigureAwait(false);
            return;
        }

        await ConvertWithPdfPigAndPandocAsync(files, outputDirectory, outputs, reserved, progress, ct)
            .ConfigureAwait(false);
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
            string outPath = _outputPathService.GetUniqueOutputPath(file.FullPath, ".docx", outputDirectory, reserved);

            string tempOutDir = Path.Combine(Path.GetTempPath(), "QuickFileWheel_LO_PDF_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempOutDir);

            try
            {
                var stderr = new StringBuilder();
                CommandResult result = await Cli.Wrap(sofficePath)
                    .WithArguments(["--headless", "--infilter=writer_pdf_import", "--convert-to", "docx", "--outdir", tempOutDir, file.FullPath])
                    .WithStandardErrorPipe(PipeTarget.ToStringBuilder(stderr, Encoding.UTF8))
                    .WithValidation(CommandResultValidation.None)
                    .ExecuteAsync(ct)
                    .ConfigureAwait(false);

                string generatedDocx = Path.Combine(tempOutDir, Path.GetFileNameWithoutExtension(file.Name) + ".docx");
                if (result.ExitCode != 0 || !File.Exists(generatedDocx))
                {
                    throw new InvalidOperationException($"LibreOffice завершился с ошибкой ({result.ExitCode}): {stderr}");
                }

                File.Move(generatedDocx, outPath);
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

    private async Task ConvertWithPdfPigAndPandocAsync(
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

            string markdown = await Task.Run(() => ConverterHelpers.ExtractPdfToMarkdown(file.FullPath, ct), ct)
                .ConfigureAwait(false);

            string outPath = _outputPathService.GetUniqueOutputPath(file.FullPath, ".docx", outputDirectory, reserved);
            await ConverterHelpers.RunPandocMarkdownToDocxAsync(markdown, outPath, _engineLocator, ct)
                .ConfigureAwait(false);

            outputs.Add(outPath);
            progress?.Report((double)(i + 1) / files.Count);
        }
    }

    private sealed class SuppressPdfReflowWarningScope : IDisposable
    {
        private const string ValueName = "DisableConvertPdfWarning";
        private readonly List<(string KeyPath, bool Existed, object? PreviousValue, RegistryValueKind PreviousKind)> _backups = [];

        private SuppressPdfReflowWarningScope()
        {
            foreach (string optionsPath in GetWordOptionsPaths())
            {
                try
                {
                    using RegistryKey? key = Registry.CurrentUser.CreateSubKey(optionsPath, writable: true);
                    if (key is null)
                    {
                        continue;
                    }

                    object? existing = key.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    if (existing is int intVal && intVal == 1)
                    {
                        continue;
                    }

                    bool existed = existing is not null;
                    RegistryValueKind kind = existed ? key.GetValueKind(ValueName) : RegistryValueKind.DWord;
                    _backups.Add((optionsPath, existed, existing, kind));

                    key.SetValue(ValueName, 1, RegistryValueKind.DWord);
                }
                catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
                {
                    // Ignore registry write failures in restricted environments.
                }
            }
        }

        public static SuppressPdfReflowWarningScope Enter() => new();

        public void Dispose()
        {
            foreach ((string keyPath, bool existed, object? prevValue, RegistryValueKind prevKind) in _backups)
            {
                try
                {
                    using RegistryKey? key = Registry.CurrentUser.OpenSubKey(keyPath, writable: true);
                    if (key is null)
                    {
                        continue;
                    }

                    if (existed && prevValue is not null)
                    {
                        key.SetValue(ValueName, prevValue, prevKind);
                    }
                    else
                    {
                        key.DeleteValue(ValueName, throwOnMissingValue: false);
                    }
                }
                catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
                {
                    // Ignore cleanup failures.
                }
            }
        }

        private static IReadOnlyList<string> GetWordOptionsPaths()
        {
            var paths = new List<string>();
            try
            {
                using RegistryKey? officeKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Office", writable: false);
                if (officeKey is not null)
                {
                    foreach (string subName in officeKey.GetSubKeyNames())
                    {
                        if (subName.Length == 0 || !char.IsDigit(subName[0]))
                        {
                            continue;
                        }

                        using RegistryKey? wordKey = officeKey.OpenSubKey($@"{subName}\Word", writable: false);
                        if (wordKey is not null)
                        {
                            paths.Add($@"Software\Microsoft\Office\{subName}\Word\Options");
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
            {
                // Fall back below.
            }

            if (paths.Count == 0)
            {
                paths.Add(@"Software\Microsoft\Office\16.0\Word\Options");
            }

            return paths;
        }
    }
}
