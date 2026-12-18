using QuickFileWheel.Models;

namespace QuickFileWheel.Core;

/// <summary>
/// Contract implemented by every file conversion, tool, or quick action in QuickFileWheel.
/// </summary>
public interface IFileConverter
{
    string Id { get; }
    string ShortLabel { get; }
    string Description { get; }
    ActionCategory Category { get; }
    bool RequiresInteractiveUi { get; }

    bool CanHandle(IReadOnlyList<FileItem> files);

    Task<ConversionResult> ExecuteAsync(
        IReadOnlyList<FileItem> files,
        ConversionOptions options,
        IProgress<double>? progress,
        CancellationToken ct);
}
