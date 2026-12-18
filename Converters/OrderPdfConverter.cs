using QuickFileWheel.Core;
using QuickFileWheel.Models;

namespace QuickFileWheel.Converters;

/// <summary>
/// Opens the Flyout window preloaded with 2+ selected PDFs for manual ordering and merging.
/// </summary>
public sealed class OrderPdfConverter : IFileConverter
{
    public string Id => "tools.order_pdf";
    public string ShortLabel => "ORDER";
    public string Description => "Порядок и склейка";
    public ActionCategory Category => ActionCategory.Tools;
    public bool RequiresInteractiveUi => true;

    public bool CanHandle(IReadOnlyList<FileItem> files) =>
        files.Count >= 2 &&
        files.All(f => !f.IsDirectory && f.Extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase));

    public Task<ConversionResult> ExecuteAsync(
        IReadOnlyList<FileItem> files,
        ConversionOptions options,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        return Task.FromResult(ConversionResult.Ok("Открыто во флайауте для сортировки PDF.", requiresFlyout: true));
    }
}
