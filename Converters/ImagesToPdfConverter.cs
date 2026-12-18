using System.IO;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using QuickFileWheel.Core;
using QuickFileWheel.Models;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Processing;

namespace QuickFileWheel.Converters;

/// <summary>
/// Assembles one or more selected images into a single PDF document with one image-sized page per image.
/// </summary>
public sealed class ImagesToPdfConverter : IFileConverter
{
    private readonly OutputPathService _outputPathService;

    public ImagesToPdfConverter(OutputPathService outputPathService)
    {
        _outputPathService = outputPathService;
    }

    public string Id => "convert.images_to_pdf";
    public string ShortLabel => "PDF";
    public string Description => "Картинки в PDF";
    public ActionCategory Category => ActionCategory.Convert;
    public bool RequiresInteractiveUi => false;

    public bool CanHandle(IReadOnlyList<FileItem> files) =>
        files.Count > 0 && files.All(f => !f.IsDirectory && ImageFormatConverter.SupportedInputExtensions.Contains(f.Extension));

    public Task<ConversionResult> ExecuteAsync(
        IReadOnlyList<FileItem> files,
        ConversionOptions options,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        if (!CanHandle(files))
        {
            return Task.FromResult(ConversionResult.Fail("Выберите одно или несколько изображений."));
        }

        return Task.Run(async () =>
        {
            string outPath = _outputPathService.GetMergedFilePath(files, ".pdf", options.OutputDirectory, options.CustomOutputName);

            using var document = new PdfDocument();

            for (int i = 0; i < files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                await AddImagePageAsync(document, files[i], ct).ConfigureAwait(false);
                progress?.Report((double)(i + 1) / files.Count);
            }

            document.Save(outPath);

            return ConversionResult.Ok(
                $"Создан PDF ({files.Count} стр.): {Path.GetFileName(outPath)}",
                [outPath]);
        }, ct);
    }

    internal static async Task AddImagePageAsync(PdfDocument document, FileItem file, CancellationToken ct)
    {
        using Image image = await Image.LoadAsync(file.FullPath, ct).ConfigureAwait(false);
        image.Mutate(ctx => ctx.AutoOrient());

        using var encodedStream = new MemoryStream();
        bool useJpeg = file.Extension is ".jpg" or ".jpeg";
        if (useJpeg)
        {
            await image.SaveAsJpegAsync(encodedStream, new JpegEncoder { Quality = 92 }, ct).ConfigureAwait(false);
        }
        else
        {
            await image.SaveAsPngAsync(encodedStream, new PngEncoder(), ct).ConfigureAwait(false);
        }

        encodedStream.Position = 0;
        using XImage xImage = XImage.FromStream(encodedStream);

        PdfPage page = document.AddPage();
        page.Width = XUnit.FromPoint(xImage.PointWidth);
        page.Height = XUnit.FromPoint(xImage.PointHeight);

        using XGraphics gfx = XGraphics.FromPdfPage(page);
        gfx.DrawImage(xImage, 0, 0, page.Width.Point, page.Height.Point);
    }
}
