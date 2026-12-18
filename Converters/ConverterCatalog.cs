using QuickFileWheel.Core;

namespace QuickFileWheel.Converters;

/// <summary>
/// Central catalog creating all production file converters and curated demo sector IDs.
/// </summary>
public static class ConverterCatalog
{
    public static IReadOnlyList<string> DefaultDemoConverterIds { get; } =
    [
        // Convert (5 distinct sectors)
        "convert.img_to_webp",
        "convert.img_to_png",
        "convert.img_to_jpg",
        "convert.pdf_to_md",
        "convert.images_to_pdf",

        // Tools
        "tools.merge_pdf",
        "tools.order_pdf",
        "tools.zip",

        // Actions
        "actions.copy_md",
        "actions.flyout"
    ];

    public static ActionResolver CreateResolver(OutputPathService outputPathService, EngineLocator engineLocator)
    {
        var docxToPdfConverter = new DocxToPdfConverter(engineLocator, outputPathService);

        IFileConverter[] converters =
        [
            // Convert: documents & text
            new DocxToMarkdownConverter(engineLocator, outputPathService),
            docxToPdfConverter,
            new PdfToMarkdownConverter(outputPathService),
            new PdfToDocxConverter(engineLocator, outputPathService),
            new TextExtractConverter(outputPathService),
            new TextMarkdownConverter(outputPathService, TextMarkdownTargetFormat.Markdown),
            new TextMarkdownConverter(outputPathService, TextMarkdownTargetFormat.PlainText),

            // Convert: images & PDF assembly
            new ImageFormatConverter(outputPathService, ImageTargetFormat.Png),
            new ImageFormatConverter(outputPathService, ImageTargetFormat.Jpg),
            new ImageFormatConverter(outputPathService, ImageTargetFormat.Webp),
            new ImageFormatConverter(outputPathService, ImageTargetFormat.Bmp),
            new ImageFormatConverter(outputPathService, ImageTargetFormat.Ico),
            new ImagesToPdfConverter(outputPathService),

            // Convert: structured data
            new DataFormatConverter(outputPathService, DataTargetFormat.Csv),
            new DataFormatConverter(outputPathService, DataTargetFormat.Json),
            new DataFormatConverter(outputPathService, DataTargetFormat.Xlsx),
            new DataFormatConverter(outputPathService, DataTargetFormat.Yaml),

            // Tools
            new PdfMergeConverter(outputPathService, docxToPdfConverter),
            new OrderPdfConverter(),
            new ZipArchiveConverter(outputPathService),

            // Actions
            new CopyMarkdownConverter(engineLocator),
            new OpenFlyoutConverter()
        ];

        return new ActionResolver(converters, DefaultDemoConverterIds);
    }
}
