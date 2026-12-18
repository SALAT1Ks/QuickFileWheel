using QuickFileWheel.Core;
using QuickFileWheel.Models;

namespace QuickFileWheel.Converters;

/// <summary>
/// Opens the Flyout window preloaded with 2+ selected video files for manual ordering and MP4 merging.
/// </summary>
public sealed class OrderVideoConverter : IFileConverter
{
    public string Id => "tools.order_video";
    public string ShortLabel => "ORDER";
    public string Description => "Порядок и склейка";
    public ActionCategory Category => ActionCategory.Tools;
    public bool RequiresInteractiveUi => true;

    public bool CanHandle(IReadOnlyList<FileItem> files) =>
        files.Count >= 2 &&
        files.All(f => !f.IsDirectory && FfmpegHelpers.IsVideoFile(f.Extension));

    public Task<ConversionResult> ExecuteAsync(
        IReadOnlyList<FileItem> files,
        ConversionOptions options,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        return Task.FromResult(ConversionResult.Ok("Открыто во флайауте для сортировки видео.", requiresFlyout: true));
    }
}
