using System.Globalization;
using System.IO;
using System.Text;
using QuickFileWheel.Core;
using QuickFileWheel.Models;

namespace QuickFileWheel.Converters;

/// <summary>
/// Merges two or more video files into a single MP4, trying fast concat copy for uniform MP4s
/// with automatic filter_complex normalization fallback (resolution/SAR/audio alignment).
/// </summary>
public sealed class VideoMergeConverter : IFileConverter
{
    private readonly EngineLocator _engineLocator;
    private readonly OutputPathService _outputPathService;

    public VideoMergeConverter(EngineLocator engineLocator, OutputPathService outputPathService)
    {
        _engineLocator = engineLocator;
        _outputPathService = outputPathService;
    }

    public string Id => "tools.merge_video";
    public string ShortLabel => "MERGE";
    public string Description => "Склеить видео в MP4";
    public ActionCategory Category => ActionCategory.Tools;
    public bool RequiresInteractiveUi => false;

    public bool CanHandle(IReadOnlyList<FileItem> files) =>
        files.Count >= 2 && files.All(f => !f.IsDirectory && FfmpegHelpers.IsVideoFile(f.Extension));

    public async Task<ConversionResult> ExecuteAsync(
        IReadOnlyList<FileItem> files,
        ConversionOptions options,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        if (!CanHandle(files))
        {
            return ConversionResult.Fail("Выберите минимум 2 видеофайла для склейки.");
        }

        string tempListPath = Path.Combine(Path.GetTempPath(), $"QuickFileWheel_Concat_{Guid.NewGuid():N}.txt");
        try
        {
            string ffmpegPath = FfmpegHelpers.RequireFfmpeg(_engineLocator);
            string outPath = _outputPathService.GetMergedFilePath(files, ".mp4", options.OutputDirectory, options.CustomOutputName);

            var probes = new List<MediaProbeResult>(files.Count);
            foreach (FileItem file in files)
            {
                ct.ThrowIfCancellationRequested();
                probes.Add(await FfmpegHelpers.ProbeMediaAsync(ffmpegPath, file.FullPath, ct).ConfigureAwait(false));
            }

            double totalSeconds = probes.Sum(p => p.Duration?.TotalSeconds ?? 0.0);
            TimeSpan? totalDuration = totalSeconds > 0 ? TimeSpan.FromSeconds(totalSeconds) : null;

            bool allMp4 = files.All(f => f.Extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase));
            bool uniformStreams = allMp4 && HaveCompatibleStreamsForFastCopy(probes);

            if (uniformStreams)
            {
                var concatText = new StringBuilder();
                foreach (FileItem file in files)
                {
                    string normalizedPath = file.FullPath.Replace('\\', '/');
                    string escaped = normalizedPath.Replace("'", @"'\''", StringComparison.Ordinal);
                    concatText.AppendLine($"file '{escaped}'");
                }

                await File.WriteAllTextAsync(tempListPath, concatText.ToString(), ConverterHelpers.Utf8NoBom, ct)
                    .ConfigureAwait(false);

                try
                {
                    await FfmpegHelpers.RunFfmpegAsync(
                        ffmpegPath,
                        ["-hide_banner", "-y", "-f", "concat", "-safe", "0", "-i", tempListPath, "-c", "copy", "-movflags", "+faststart", outPath],
                        outPath,
                        totalDuration,
                        progress,
                        0.0,
                        1.0,
                        ct).ConfigureAwait(false);

                    return ConversionResult.Ok(
                        $"Склеено видео ({files.Count}) в {Path.GetFileName(outPath)}",
                        [outPath]);
                }
                catch (InvalidOperationException)
                {
                    // Fall through to normalized re-encode merge if stream copy failed.
                    ConverterHelpers.DeletePartialOutputs([outPath]);
                }
            }

            await MergeWithReencodeAsync(ffmpegPath, files, probes, totalDuration, outPath, progress, ct)
                .ConfigureAwait(false);

            return ConversionResult.Ok(
                $"Склеено видео ({files.Count}) в {Path.GetFileName(outPath)}",
                [outPath]);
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
            return ConversionResult.Fail($"Ошибка склейки видео: {ex.Message}", ex);
        }
        finally
        {
            ConverterHelpers.DeletePartialOutputs([tempListPath]);
        }
    }

    private static bool HaveCompatibleStreamsForFastCopy(IReadOnlyList<MediaProbeResult> probes)
    {
        if (probes.Count == 0)
        {
            return false;
        }

        int refW = probes[0].Width;
        int refH = probes[0].Height;
        bool refAudio = probes[0].HasAudio;
        string refCodec = probes[0].VideoCodec;

        if (string.IsNullOrEmpty(refCodec))
        {
            return false;
        }

        return probes.All(p =>
            p.Width == refW &&
            p.Height == refH &&
            p.HasAudio == refAudio &&
            string.Equals(p.VideoCodec, refCodec, StringComparison.OrdinalIgnoreCase));
    }

    private static async Task MergeWithReencodeAsync(
        string ffmpegPath,
        IReadOnlyList<FileItem> files,
        IReadOnlyList<MediaProbeResult> probes,
        TimeSpan? totalDuration,
        string outPath,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        int targetW = probes[0].Width > 0 ? MakeEvenAtLeastTwo(probes[0].Width) : 1920;
        int targetH = probes[0].Height > 0 ? MakeEvenAtLeastTwo(probes[0].Height) : 1080;
        double targetFps = probes[0].Fps > 0 ? Math.Clamp(probes[0].Fps, 1.0, 120.0) : 30.0;
        string fpsLiteral = targetFps.ToString("0.###", CultureInfo.InvariantCulture);
        bool anyHasAudio = probes.Any(p => p.HasAudio);

        string h264Encoder = await FfmpegHelpers.DetectBestH264EncoderAsync(ffmpegPath, ct).ConfigureAwait(false);

        await FfmpegHelpers.RunFfmpegWithCpuFallbackAsync(
            ffmpegPath,
            h264Encoder,
            enc => BuildReencodeMergeArgs(files, probes, targetW, targetH, fpsLiteral, anyHasAudio, enc, outPath),
            outPath,
            totalDuration,
            progress,
            0.0,
            1.0,
            ct).ConfigureAwait(false);
    }

    private static IReadOnlyList<string> BuildReencodeMergeArgs(
        IReadOnlyList<FileItem> files,
        IReadOnlyList<MediaProbeResult> probes,
        int targetW,
        int targetH,
        string fpsLiteral,
        bool anyHasAudio,
        string h264Encoder,
        string outPath)
    {
        string pixelFormat = h264Encoder == "h264_qsv" ? "nv12" : "yuv420p";

        var args = new List<string> { "-hide_banner", "-y" };
        foreach (FileItem file in files)
        {
            args.AddRange(["-i", file.FullPath]);
        }

        var filter = new StringBuilder();
        for (int i = 0; i < files.Count; i++)
        {
            filter.Append(
                $"[{i}:v]setpts=PTS-STARTPTS,scale={targetW}:{targetH}:force_original_aspect_ratio=decrease," +
                $"pad={targetW}:{targetH}:(ow-iw)/2:(oh-ih)/2,setsar=1,fps={fpsLiteral},format={pixelFormat}[v{i}];");

            if (anyHasAudio)
            {
                if (probes[i].HasAudio)
                {
                    filter.Append($"[{i}:a]asetpts=PTS-STARTPTS,aformat=sample_rates=48000:channel_layouts=stereo[a{i}];");
                }
                else
                {
                    double durSec = probes[i].Duration is { TotalSeconds: > 0.05 } d ? d.TotalSeconds : 1.0;
                    filter.Append(
                        $"anullsrc=channel_layout=stereo:sample_rate=48000,atrim=duration={durSec.ToString("F3", CultureInfo.InvariantCulture)},asetpts=PTS-STARTPTS[a{i}];");
                }
            }
        }

        for (int i = 0; i < files.Count; i++)
        {
            filter.Append($"[v{i}]");
            if (anyHasAudio)
            {
                filter.Append($"[a{i}]");
            }
        }

        if (anyHasAudio)
        {
            filter.Append($"concat=n={files.Count}:v=1:a=1[outv][outa]");
            args.AddRange(["-filter_complex", filter.ToString(), "-map", "[outv]", "-map", "[outa]"]);
            args.AddRange(FfmpegHelpers.BuildH264QualityArgs(h264Encoder, quality: 23));
            args.AddRange(["-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", outPath]);
        }
        else
        {
            filter.Append($"concat=n={files.Count}:v=1:a=0[outv]");
            args.AddRange(["-filter_complex", filter.ToString(), "-map", "[outv]"]);
            args.AddRange(FfmpegHelpers.BuildH264QualityArgs(h264Encoder, quality: 23));
            args.AddRange(["-movflags", "+faststart", outPath]);
        }

        return args;
    }

    private static int MakeEvenAtLeastTwo(int value)
    {
        int even = value & ~1;
        return Math.Max(2, even);
    }
}
