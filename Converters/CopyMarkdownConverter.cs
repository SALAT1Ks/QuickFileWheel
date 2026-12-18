using System.Runtime.InteropServices;
using System.Windows;
using QuickFileWheel.Core;
using QuickFileWheel.Models;

namespace QuickFileWheel.Converters;

/// <summary>
/// Converts a single .docx or .pdf document to Markdown and writes it directly to the Windows clipboard.
/// </summary>
public sealed class CopyMarkdownConverter : IFileConverter
{
    private readonly EngineLocator _engineLocator;

    public CopyMarkdownConverter(EngineLocator engineLocator)
    {
        _engineLocator = engineLocator;
    }

    public string Id => "actions.copy_md";
    public string ShortLabel => "COPY MD";
    public string Description => "Копировать Markdown";
    public ActionCategory Category => ActionCategory.Actions;
    public bool RequiresInteractiveUi => false;

    public bool CanHandle(IReadOnlyList<FileItem> files) =>
        files.Count == 1 &&
        !files[0].IsDirectory &&
        files[0].Extension is ".docx" or ".pdf";

    public async Task<ConversionResult> ExecuteAsync(
        IReadOnlyList<FileItem> files,
        ConversionOptions options,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        if (!CanHandle(files))
        {
            return ConversionResult.Fail("Выберите один файл .docx или .pdf.");
        }

        FileItem file = files[0];

        try
        {
            string markdown = await Task.Run(async () =>
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(0.3);

                string result = file.Extension.Equals(".docx", StringComparison.OrdinalIgnoreCase)
                    ? await ConverterHelpers.RunPandocDocxToMarkdownAsync(file.FullPath, _engineLocator, ct).ConfigureAwait(false)
                    : ConverterHelpers.ExtractPdfToMarkdown(file.FullPath, ct);

                progress?.Report(0.85);
                return result;
            }, ct).ConfigureAwait(false);

            await SetClipboardTextOnStaThreadAsync(markdown, ct).ConfigureAwait(false);
            progress?.Report(1.0);

            return ConversionResult.Ok(
                $"Markdown из {file.Name} скопирован в буфер обмена.",
                copiedToClipboard: true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is System.IO.FileNotFoundException or InvalidOperationException)
        {
            return ConversionResult.Fail(ex.Message, ex);
        }
    }

    private static async Task SetClipboardTextOnStaThreadAsync(string text, CancellationToken ct)
    {
        Exception? lastError = null;

        for (int attempt = 0; attempt < 5; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (Application.Current is { Dispatcher: { } dispatcher })
                {
                    if (dispatcher.CheckAccess())
                    {
                        Clipboard.SetDataObject(text, copy: true);
                    }
                    else
                    {
                        await dispatcher.InvokeAsync(() => Clipboard.SetDataObject(text, copy: true));
                    }
                }
                else
                {
                    Clipboard.SetText(text);
                }

                return;
            }
            catch (COMException ex)
            {
                lastError = ex;
                await Task.Delay(50, ct).ConfigureAwait(false);
            }
        }

        throw new InvalidOperationException("Не удалось записать текст в буфер обмена Windows.", lastError);
    }
}
