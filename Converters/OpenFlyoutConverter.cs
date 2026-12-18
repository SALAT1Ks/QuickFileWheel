using QuickFileWheel.Core;
using QuickFileWheel.Models;

namespace QuickFileWheel.Converters;

/// <summary>
/// Opens the Flyout window preloaded with any selected files or folders.
/// </summary>
public sealed class OpenFlyoutConverter : IFileConverter
{
    public string Id => "actions.flyout";
    public string ShortLabel => "FLYOUT";
    public string Description => "Открыть во флайауте";
    public ActionCategory Category => ActionCategory.Actions;
    public bool RequiresInteractiveUi => true;

    public bool CanHandle(IReadOnlyList<FileItem> files) => files.Count > 0;

    public Task<ConversionResult> ExecuteAsync(
        IReadOnlyList<FileItem> files,
        ConversionOptions options,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        return Task.FromResult(ConversionResult.Ok("Файлы переданы во флайаут.", requiresFlyout: true));
    }
}
