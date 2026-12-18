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

            Directory.CreateDirectory(passTempDir);
            string passLogPrefix = Path.Combine(passTempDir, "ffmpeg2pass");

            string outPath = FfmpegHelpers.GetSuffixedOutputPath(
                _outputPathService,
                file.FullPath,
                " (discord)",
                ".mp4",
                options.OutputDirectory);

            var pass1Args = new List<string>
            {
                "-hide_banner", "-y", "-i", file.FullPath,
                "-vf", scaleFilter,
                "-c:v", "libx264", "-b:v", $"{videoKbps}k", "-preset", "medium", "-pix_fmt", "yuv420p",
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
                "-hide_banner", "-y", "-i", file.FullPath,
                "-vf", scaleFilter,
                "-c:v", "libx264", "-b:v", $"{videoKbps}k", "-preset", "medium", "-pix_fmt", "yuv420p",
                "-pass", "2", "-passlogfile", passLogPrefix
            };

            if (probe.HasAudio)
            {
                pass2Args.AddRange(["-c:a", "aac", "-b:a", $"{audioKbps}k"]);
            }
            else
            {
                pass2Args.Add("-an");
            }

            pass2Args.AddRange(["-movflags", "+faststart", outPath]);

            await FfmpegHelpers.RunFfmpegAsync(
                ffmpegPath,
                pass2Args,
                outPath,
                probe.Duration,
                progress,
                0.45,
                1.0,
                ct).ConfigureAwait(false);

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
