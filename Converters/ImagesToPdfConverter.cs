using System.IO;
using ImageMagick;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using QuickFileWheel.Core;
using QuickFileWheel.Models;

namespace QuickFileWheel.Converters;

/// <summary>
/// Assembles one or more selected images into a single PDF document with one image-sized page per image.
/// </summary>
public sealed class ImagesToPdfConverter : IFileConverter
{
    private readonly OutputPathService _outputPathService;
    private readonly EngineLocator _engineLocator;

    public ImagesToPdfConverter(OutputPathService outputPathService, EngineLocator engineLocator)
    {
        _outputPathService = outputPathService;
        _engineLocator = engineLocator;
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
            try
            {
                string outPath = _outputPathService.GetMergedFilePath(files, ".pdf", options.OutputDirectory, options.CustomOutputName);

                using var document = new PdfDocument();

                for (int i = 0; i < files.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    await AddImagePageAsync(document, files[i], _engineLocator, ct).ConfigureAwait(false);
                    progress?.Report((double)(i + 1) / files.Count);
                }

                document.Save(outPath);

                return ConversionResult.Ok(
                    $"Создан PDF ({files.Count} стр.): {Path.GetFileName(outPath)}",
                    [outPath]);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is FileNotFoundException or InvalidOperationException or MagickException)
            {
                return ConversionResult.Fail(ex.Message, ex);
            }
            catch (Exception ex)
            {
                return ConversionResult.Fail($"Ошибка сборки PDF: {ex.Message}", ex);
            }
        }, ct);
    }

    internal static async Task AddImagePageAsync(
        PdfDocument document,
        FileItem file,
        EngineLocator engineLocator,
        CancellationToken ct)
    {
        using MagickImage image = await ImageFormatConverter
            .LoadMagickImageAsync(file.FullPath, file.Extension, engineLocator, ct)
            .ConfigureAwait(false);

        using var encodedStream = new MemoryStream();
        bool useJpeg = file.Extension is ".jpg" or ".jpeg";
        if (useJpeg)
        {
            image.BackgroundColor = MagickColors.White;
            image.Alpha(AlphaAction.Remove);
            image.Quality = 92;
            await image.WriteAsync(encodedStream, MagickFormat.Jpeg, ct).ConfigureAwait(false);
        }
        else
        {
            MagickFormat pngFormat = image.HasAlpha ? MagickFormat.Png32 : MagickFormat.Png24;
            await image.WriteAsync(encodedStream, pngFormat, ct).ConfigureAwait(false);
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
