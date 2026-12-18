using System.IO;
using ImageMagick;
using QuickFileWheel.Core;
using QuickFileWheel.Models;

namespace QuickFileWheel.Converters;

public enum ImageTargetFormat
{
    Png,
    Jpg,
    Webp,
    Bmp,
    Ico
}

/// <summary>
/// Converts raster images (PNG, JPG, WEBP, BMP, GIF, HEIC, HEIF, AVIF) to a target format using Magick.NET
/// with automatic FFmpeg fallback for HEIC/HEIF/AVIF if needed.
/// ICO output packs PNG bytes inside a standard 22-byte ICONDIR + ICONDIRENTRY header.
/// </summary>
public sealed class ImageFormatConverter : IFileConverter
{
    public static readonly HashSet<string> SupportedInputExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif", ".heic", ".heif", ".avif"
    };

    private readonly OutputPathService _outputPathService;
    private readonly ImageTargetFormat _targetFormat;
    private readonly EngineLocator _engineLocator;
    private readonly string _targetExtension;

    public ImageFormatConverter(
        OutputPathService outputPathService,
        ImageTargetFormat targetFormat,
        EngineLocator engineLocator)
    {
        _outputPathService = outputPathService;
        _targetFormat = targetFormat;
        _engineLocator = engineLocator;
        _targetExtension = targetFormat switch
        {
            ImageTargetFormat.Png => ".png",
            ImageTargetFormat.Jpg => ".jpg",
            ImageTargetFormat.Webp => ".webp",
            ImageTargetFormat.Bmp => ".bmp",
            ImageTargetFormat.Ico => ".ico",
            _ => throw new ArgumentOutOfRangeException(nameof(targetFormat))
        };

        Id = $"convert.img_to_{targetFormat.ToString().ToLowerInvariant()}";
        ShortLabel = targetFormat.ToString().ToUpperInvariant();
        Description = targetFormat == ImageTargetFormat.Ico
            ? "Создать иконку ICO"
            : $"Конвертировать в {ShortLabel}";
    }

    public string Id { get; }
    public string ShortLabel { get; }
    public string Description { get; }
    public ActionCategory Category => ActionCategory.Convert;
    public bool RequiresInteractiveUi => false;

    public bool CanHandle(IReadOnlyList<FileItem> files)
    {
        if (files.Count == 0 || !files.All(f => !f.IsDirectory && SupportedInputExtensions.Contains(f.Extension)))
        {
            return false;
        }

        // Do not offer converting into the exact same format when all selected files share that format.
        return files.Any(f => !IsSameFormat(f.Extension));
    }

    public Task<ConversionResult> ExecuteAsync(
        IReadOnlyList<FileItem> files,
        ConversionOptions options,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        if (files.Count == 0 || !files.All(f => !f.IsDirectory && SupportedInputExtensions.Contains(f.Extension)))
        {
            return Task.FromResult(ConversionResult.Fail("Выберите поддерживаемые изображения (PNG, JPG, WEBP, BMP, GIF, HEIC, HEIF, AVIF)."));
        }

        return Task.Run(async () =>
        {
            try
            {
                var outputs = new List<string>(files.Count);
                var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < files.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    FileItem file = files[i];

                    string outPath = _outputPathService.GetUniqueOutputPath(file.FullPath, _targetExtension, options.OutputDirectory, reserved);

                    try
                    {
                        using MagickImage image = await LoadMagickImageAsync(file.FullPath, file.Extension, _engineLocator, ct)
                            .ConfigureAwait(false);

                        switch (_targetFormat)
                        {
                            case ImageTargetFormat.Png:
                                await image.WriteAsync(outPath, MagickFormat.Png, ct).ConfigureAwait(false);
                                break;

                            case ImageTargetFormat.Jpg:
                                image.BackgroundColor = MagickColors.White;
                                image.Alpha(AlphaAction.Remove);
                                image.Quality = (uint)Math.Clamp(options.ImageQuality, 1, 100);
                                await image.WriteAsync(outPath, MagickFormat.Jpeg, ct).ConfigureAwait(false);
                                break;

                            case ImageTargetFormat.Webp:
                                image.Quality = (uint)Math.Clamp(options.ImageQuality, 1, 100);
                                await image.WriteAsync(outPath, MagickFormat.WebP, ct).ConfigureAwait(false);
                                break;

                            case ImageTargetFormat.Bmp:
                                image.BackgroundColor = MagickColors.White;
                                image.Alpha(AlphaAction.Remove);
                                await image.WriteAsync(outPath, MagickFormat.Bmp, ct).ConfigureAwait(false);
                                break;

                            case ImageTargetFormat.Ico:
                                await SaveAsPngWrappedIcoAsync(image, outPath, ct).ConfigureAwait(false);
                                break;
                        }

                        outputs.Add(outPath);
                        progress?.Report((double)(i + 1) / files.Count);
                    }
                    catch
                    {
                        ConverterHelpers.DeletePartialOutputs([outPath]);
                        throw;
                    }
                }

                string summary = outputs.Count == 1
                    ? $"Сохранено: {Path.GetFileName(outputs[0])}"
                    : $"Конвертировано изображений: {outputs.Count}";

                return ConversionResult.Ok(summary, outputs);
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
                return ConversionResult.Fail($"Ошибка конвертации изображения: {ex.Message}", ex);
            }
        }, ct);
    }

    private bool IsSameFormat(string ext) => _targetFormat switch
    {
        ImageTargetFormat.Png => ext.Equals(".png", StringComparison.OrdinalIgnoreCase),
        ImageTargetFormat.Jpg => ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase),
        ImageTargetFormat.Webp => ext.Equals(".webp", StringComparison.OrdinalIgnoreCase),
        ImageTargetFormat.Bmp => ext.Equals(".bmp", StringComparison.OrdinalIgnoreCase),
        ImageTargetFormat.Ico => ext.Equals(".ico", StringComparison.OrdinalIgnoreCase),
        _ => false
    };

    internal static async Task<MagickImage> LoadMagickImageAsync(
        string filePath,
        string extension,
        EngineLocator engineLocator,
        CancellationToken ct)
    {
        var image = new MagickImage();
        try
        {
            await image.ReadAsync(filePath, ct).ConfigureAwait(false);
            image.AutoOrient();
            return image;
        }
        catch (MagickException) when (FfmpegHelpers.NeedsFfmpegImageDecode(extension) &&
                                      engineLocator.FindExecutable("ffmpeg.exe") is not null)
        {
            image.Dispose();
            string tempDecodedPng = Path.Combine(Path.GetTempPath(), $"QuickFileWheel_Img_{Guid.NewGuid():N}.png");
            try
            {
                await FfmpegHelpers.DecodeImageViaFfmpegToPngAsync(engineLocator, filePath, tempDecodedPng, ct)
                    .ConfigureAwait(false);

                var fallbackImage = new MagickImage();
                try
                {
                    await fallbackImage.ReadAsync(tempDecodedPng, ct).ConfigureAwait(false);
                    fallbackImage.AutoOrient();
                    return fallbackImage;
                }
                catch
                {
                    fallbackImage.Dispose();
                    throw;
                }
            }
            finally
            {
                ConverterHelpers.DeletePartialOutputs([tempDecodedPng]);
            }
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    private static async Task SaveAsPngWrappedIcoAsync(MagickImage image, string outPath, CancellationToken ct)
    {
        // Standard Windows ICO dimensions top out at 256x256 (encoded as 0 in the 1-byte header field).
        if (image.Width > 256 || image.Height > 256)
        {
            image.Resize(256, 256);
        }

        using var pngStream = new MemoryStream();
        await image.WriteAsync(pngStream, MagickFormat.Png32, ct).ConfigureAwait(false);
        byte[] pngBytes = pngStream.ToArray();

        byte widthByte = image.Width >= 256 ? (byte)0 : (byte)image.Width;
        byte heightByte = image.Height >= 256 ? (byte)0 : (byte)image.Height;

        await using var fileStream = new FileStream(outPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new BinaryWriter(fileStream);

        // ICONDIR (6 bytes)
        writer.Write((ushort)0); // Reserved
        writer.Write((ushort)1); // Image type: 1 = Icon
        writer.Write((ushort)1); // Number of images

        // ICONDIRENTRY (16 bytes) -> total header = 22 bytes
        writer.Write(widthByte);
        writer.Write(heightByte);
        writer.Write((byte)0);                 // Color count (0 for >=8bpp)
        writer.Write((byte)0);                 // Reserved
        writer.Write((ushort)1);               // Color planes
        writer.Write((ushort)32);              // Bits per pixel
        writer.Write((uint)pngBytes.Length);   // Payload size
        writer.Write((uint)22);                // Offset to PNG payload

        writer.Write(pngBytes);
        await fileStream.FlushAsync(ct).ConfigureAwait(false);
    }
}
