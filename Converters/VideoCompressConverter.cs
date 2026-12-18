using System.IO;
using QuickFileWheel.Core;
using QuickFileWheel.Models;

namespace QuickFileWheel.Converters;

/// <summary>
/// Compresses one or more video files to H.264/AAC MP4 (CRF 28) via ffmpeg.exe.
/// </summary>
public sealed class VideoCompressConverter : IFileConverter
{
    private readonly EngineLocator _engineLocator;
    private readonly OutputPathService _outputPathService;

    public VideoCompressConverter(EngineLocator engineLocator, OutputPathService outputPathService)
    {
        _engineLocator = engineLocator;
        _outputPathService = outputPathService;
    }

    public string Id => "tools.video_compress";
    public string ShortLabel => "COMPRESS";
    public string Description => "Сжать видео (H.264)";
    public ActionCategory Category => ActionCategory.Tools;
    public bool RequiresInteractiveUi => false;

    public bool CanHandle(IReadOnlyList<FileItem> files) =>
        files.Count > 0 && files.All(f => !f.IsDirectory && FfmpegHelpers.IsVideoFile(f.Extension));

    public async Task<ConversionResult> ExecuteAsync(
        IReadOnlyList<FileItem> files,
        ConversionOptions options,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        if (!CanHandle(files))
        {
            return ConversionResult.Fail("Выберите один или несколько видеофайлов.");
        }

        try
        {
            string ffmpegPath = FfmpegHelpers.RequireFfmpeg(_engineLocator);
            string h264Encoder = await FfmpegHelpers.DetectBestH264EncoderAsync(ffmpegPath, ct).ConfigureAwait(false);
            var outputs = new List<string>(files.Count);
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                FileItem file = files[i];

                MediaProbeResult probe = await FfmpegHelpers.ProbeMediaAsync(ffmpegPath, file.FullPath, ct)
                    .ConfigureAwait(false);

                string outPath = FfmpegHelpers.GetSuffixedOutputPath(
                    _outputPathService,
                    file.FullPath,
                    " (compressed)",
                    ".mp4",
                    options.OutputDirectory,
                    reserved);

                (double sliceStart, double sliceEnd) = FfmpegHelpers.GetItemProgressSlice(i, files.Count);
                await FfmpegHelpers.RunFfmpegWithCpuFallbackAsync(
                    ffmpegPath,
                    h264Encoder,
                    enc => BuildCompressArgs(file.FullPath, outPath, probe.HasAudio, enc),
                    outPath,
                    probe.Duration,
                    progress,
                    sliceStart,
                    sliceEnd,
                    ct).ConfigureAwait(false);

                outputs.Add(outPath);
            }

            string summary = outputs.Count == 1
                ? $"Сжато: {Path.GetFileName(outputs[0])}"
                : $"Сжато видеофайлов: {outputs.Count}";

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
            return ConversionResult.Fail($"Ошибка сжатия видео: {ex.Message}", ex);
        }
    }

    private static IReadOnlyList<string> BuildCompressArgs(string inputPath, string outputPath, bool hasAudio, string encoder)
    {
        var args = new List<string>
        {
            "-hide_banner", "-y", "-i", inputPath,
            "-vf", "scale=trunc(iw/2)*2:trunc(ih/2)*2"
        };

        args.AddRange(FfmpegHelpers.BuildH264QualityArgs(encoder, quality: 28));

        if (hasAudio)
        {
            args.AddRange(["-c:a", "aac", "-b:a", "128k"]);
        }
        else
        {
            args.Add("-an");
        }

        args.AddRange(["-movflags", "+faststart", outputPath]);
        return args;
    }
}
