using System.IO;
using QuickFileWheel.Core;
using QuickFileWheel.Models;

namespace QuickFileWheel.Converters;

/// <summary>
/// Compresses a single video file under 10 MB (9.2 MB budget) using adaptive scaling and 2-pass libx264 encoding.
/// </summary>
public sealed class VideoDiscordCompressConverter : IFileConverter
{
    private const double TargetSizeMegabytes = 9.2;

    private readonly EngineLocator _engineLocator;
    private readonly OutputPathService _outputPathService;

    public VideoDiscordCompressConverter(EngineLocator engineLocator, OutputPathService outputPathService)
    {
        _engineLocator = engineLocator;
        _outputPathService = outputPathService;
    }

    public string Id => "tools.video_discord_10mb";
    public string ShortLabel => "<10 MB";
    public string Description => "Сжать под Discord (<10 МБ)";
    public ActionCategory Category => ActionCategory.Tools;
    public bool RequiresInteractiveUi => false;

    public bool CanHandle(IReadOnlyList<FileItem> files) =>
        files.Count == 1 && !files[0].IsDirectory && FfmpegHelpers.IsVideoFile(files[0].Extension);

    public async Task<ConversionResult> ExecuteAsync(
        IReadOnlyList<FileItem> files,
        ConversionOptions options,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        if (!CanHandle(files))
        {
            return ConversionResult.Fail("Выберите один видеофайл для сжатия под Discord (<10 МБ).");
        }

        string passTempDir = Path.Combine(Path.GetTempPath(), "QuickFileWheel_PassLog_" + Guid.NewGuid().ToString("N"));
        try
        {
            FileItem file = files[0];
            long sourceSizeBytes = File.Exists(file.FullPath) ? new FileInfo(file.FullPath).Length : file.SizeBytes;
            const long alreadyFitsThresholdBytes = 10_276_045; // 9.8 MiB
            if (file.Extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase) &&
                sourceSizeBytes > 0 &&
                sourceSizeBytes < alreadyFitsThresholdBytes)
            {
                return ConversionResult.Ok("Файл уже меньше 10 МБ — сжатие не требуется.", [file.FullPath]);
            }

            string ffmpegPath = FfmpegHelpers.RequireFfmpeg(_engineLocator);

            MediaProbeResult probe = await FfmpegHelpers.ProbeMediaAsync(ffmpegPath, file.FullPath, ct)
                .ConfigureAwait(false);

            if (probe.Duration is null || probe.Duration.Value.TotalSeconds <= 0.1)
            {
                return ConversionResult.Fail("Не удалось определить длительность видео для расчёта битрейта.");
            }

            double durationSec = probe.Duration.Value.TotalSeconds;
            (int videoKbps, int audioKbps, string scaleFilter) = CalculateBitratesAndScale(durationSec, probe.HasAudio);

            string outPath = FfmpegHelpers.GetSuffixedOutputPath(
                _outputPathService,
                file.FullPath,
                " (discord)",
                ".mp4",
                options.OutputDirectory);

            string h264Encoder = await FfmpegHelpers.DetectBestH264EncoderAsync(ffmpegPath, ct).ConfigureAwait(false);

            if (FfmpegHelpers.IsHardwareEncoder(h264Encoder))
            {
                try
                {
                    await RunDiscordGpuSinglePassAsync(
                        ffmpegPath,
                        h264Encoder,
                        file.FullPath,
                        outPath,
                        scaleFilter,
                        videoKbps,
                        audioKbps,
                        probe,
                        progress,
                        ct).ConfigureAwait(false);
                }
                catch (InvalidOperationException)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report(0.0);
                    await RunDiscordCpuTwoPassAsync(
                        ffmpegPath,
                        file.FullPath,
                        outPath,
                        passTempDir,
                        scaleFilter,
                        videoKbps,
                        audioKbps,
                        probe,
                        progress,
                        ct).ConfigureAwait(false);
                }
            }
            else
            {
                await RunDiscordCpuTwoPassAsync(
                    ffmpegPath,
                    file.FullPath,
                    outPath,
                    passTempDir,
                    scaleFilter,
                    videoKbps,
                    audioKbps,
                    probe,
                    progress,
                    ct).ConfigureAwait(false);
            }

            double sizeMb = new FileInfo(outPath).Length / (1024.0 * 1024.0);
            return ConversionResult.Ok($"Готово для Discord ({sizeMb:F2} МБ): {Path.GetFileName(outPath)}", [outPath]);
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
            return ConversionResult.Fail($"Ошибка сжатия под Discord: {ex.Message}", ex);
        }
        finally
        {
            try
            {
                if (Directory.Exists(passTempDir))
                {
                    Directory.Delete(passTempDir, recursive: true);
                }
            }
            catch (IOException)
            {
                // Ignore temp passlog cleanup failure.
            }
        }
    }

    private static async Task RunDiscordGpuSinglePassAsync(
        string ffmpegPath,
        string gpuEncoder,
        string inputPath,
        string outPath,
        string scaleFilter,
        int videoKbps,
        int audioKbps,
        MediaProbeResult probe,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        var args = new List<string>
        {
            "-hide_banner", "-y", "-i", inputPath,
            "-vf", scaleFilter
        };

        args.AddRange(FfmpegHelpers.BuildH264BitrateArgs(gpuEncoder, videoKbps));
        AppendDiscordAudioAndContainer(args, probe.HasAudio, audioKbps, outPath);

        await FfmpegHelpers.RunFfmpegAsync(
            ffmpegPath,
            args,
            outPath,
            probe.Duration,
            progress,
            0.0,
            1.0,
            ct).ConfigureAwait(false);
    }

    private static async Task RunDiscordCpuTwoPassAsync(
        string ffmpegPath,
        string inputPath,
        string outPath,
        string passTempDir,
        string scaleFilter,
        int videoKbps,
        int audioKbps,
        MediaProbeResult probe,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        Directory.CreateDirectory(passTempDir);
        string passLogPrefix = Path.Combine(passTempDir, "ffmpeg2pass");

        var pass1Args = new List<string>
        {
            "-hide_banner", "-y", "-i", inputPath,
            "-vf", scaleFilter,
            "-c:v", FfmpegHelpers.CpuH264Encoder, "-b:v", $"{videoKbps}k", "-preset", "veryfast", "-pix_fmt", "yuv420p",
            "-pass", "1", "-passlogfile", passLogPrefix,
            "-an", "-f", "null", "NUL"
        };

        await FfmpegHelpers.RunFfmpegAsync(
            ffmpegPath,
            pass1Args,
            outputFileToCleanOnFailure: null,
            probe.Duration,
            progress,
            0.0,
            0.45,
            ct).ConfigureAwait(false);

        var pass2Args = new List<string>
        {
            "-hide_banner", "-y", "-i", inputPath,
            "-vf", scaleFilter,
            "-c:v", FfmpegHelpers.CpuH264Encoder, "-b:v", $"{videoKbps}k", "-preset", "veryfast", "-pix_fmt", "yuv420p",
            "-pass", "2", "-passlogfile", passLogPrefix
        };

        AppendDiscordAudioAndContainer(pass2Args, probe.HasAudio, audioKbps, outPath);

        await FfmpegHelpers.RunFfmpegAsync(
            ffmpegPath,
            pass2Args,
            outPath,
            probe.Duration,
            progress,
            0.45,
            1.0,
            ct).ConfigureAwait(false);
    }

    private static void AppendDiscordAudioAndContainer(List<string> args, bool hasAudio, int audioKbps, string outPath)
    {
        if (hasAudio)
        {
            args.AddRange(["-c:a", "aac", "-b:a", $"{audioKbps}k"]);
        }
        else
        {
            args.Add("-an");
        }

        args.AddRange(["-movflags", "+faststart", outPath]);
    }

    internal static (int VideoKbps, int AudioKbps, string ScaleFilter) CalculateBitratesAndScale(
        double durationSeconds,
        bool hasAudio)
    {
        double totalKbps = (TargetSizeMegabytes * 8192.0) / Math.Max(0.5, durationSeconds);
        int audioKbps = hasAudio ? (durationSeconds > 180.0 ? 64 : 96) : 0;
        int videoKbps = Math.Clamp((int)Math.Floor(totalKbps - audioKbps), 120, 8000);

        string scaleFilter = videoKbps switch
        {
            < 350 => "scale=-2:'trunc(min(480,ih)/2)*2'",
            < 800 => "scale=-2:'trunc(min(720,ih)/2)*2'",
            _ => "scale=trunc(iw/2)*2:trunc(ih/2)*2"
        };

        return (videoKbps, audioKbps, scaleFilter);
    }
}
