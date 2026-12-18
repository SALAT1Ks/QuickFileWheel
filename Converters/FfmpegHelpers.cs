using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using CliWrap;
using QuickFileWheel.Core;

namespace QuickFileWheel.Converters;

internal sealed record MediaProbeResult(
    TimeSpan? Duration,
    bool HasAudio,
    bool HasVideo,
    int Width,
    int Height,
    string VideoCodec,
    double Fps);

/// <summary>
/// Shared FFmpeg CLI orchestration: engine resolution, stderr stream inspection,
/// progress parsing, temporary/partial file cleanup on error or cancellation,
/// and HEIC/HEIF/AVIF still-image decoding.
/// </summary>
internal static class FfmpegHelpers
{
    public const string CpuH264Encoder = "libx264";
    private static readonly string[] HardwareH264Priority = ["h264_nvenc", "h264_amf", "h264_qsv"];
    private static readonly ConcurrentDictionary<string, string> CachedH264Encoders = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim EncoderDetectGate = new(1, 1);

    public static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".mov", ".webm", ".avi", ".wmv"
    };

    public static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".wav", ".flac", ".ogg", ".m4a", ".aac"
    };

    public static readonly HashSet<string> HeicAvifExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".heic", ".heif", ".avif"
    };

    private static readonly Regex DurationRegex = new(
        @"Duration:\s*(?<h>\d{2,}):(?<m>\d{2}):(?<s>\d{2}(?:\.\d+)?)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex TimeProgressRegex = new(
        @"time=(?<h>\d{2,}):(?<m>\d{2}):(?<s>\d{2}(?:\.\d+)?)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex AudioStreamRegex = new(
        @"Stream\s+#\d+:\d+[^:\r\n]*:\s*Audio:",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex VideoStreamResolutionRegex = new(
        @"Stream\s+#\d+:\d+[^:\r\n]*:\s*Video:[^\r\n]*?,\s*(?<w>\d{2,5})x(?<h>\d{2,5})(?=[\s,\[]|$)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex VideoStreamCodecRegex = new(
        @"Stream\s+#\d+:\d+[^:\r\n]*:\s*Video:\s*(?<codec>[a-zA-Z0-9_.-]+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex VideoStreamFpsRegex = new(
        @"Stream\s+#\d+:\d+[^:\r\n]*:\s*Video:[^\r\n]*?,\s*(?<fps>\d+(?:\.\d+)?)\s*fps(?=\s|,|$)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex VideoStreamRegex = new(
        @"Stream\s+#\d+:\d+[^:\r\n]*:\s*Video:",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static bool IsVideoFile(string extension) => VideoExtensions.Contains(extension);
    public static bool IsAudioFile(string extension) => AudioExtensions.Contains(extension);
    public static bool NeedsFfmpegImageDecode(string extension) => HeicAvifExtensions.Contains(extension);

    public static string RequireFfmpeg(EngineLocator engineLocator)
    {
        return engineLocator.FindExecutable("ffmpeg.exe")
            ?? throw new FileNotFoundException(
                $"Не найден ffmpeg.exe. Положите ffmpeg.exe в папку \"{engineLocator.ToolsDirectory}\" или установите его командой: winget install Gyan.FFmpeg");
    }

    public static string GetSuffixedOutputPath(
        OutputPathService outputPathService,
        string sourcePath,
        string suffix,
        string targetExtension,
        string? outputDirectory,
        ISet<string>? reservedPaths = null)
    {
        string directory = string.IsNullOrWhiteSpace(outputDirectory)
            ? Path.GetDirectoryName(sourcePath) ?? Environment.CurrentDirectory
            : outputDirectory;

        Directory.CreateDirectory(directory);
        string baseName = Path.GetFileNameWithoutExtension(sourcePath);
        string ext = targetExtension.StartsWith('.') ? targetExtension : "." + targetExtension;
        return outputPathService.EnsureUniquePath(
            Path.Combine(directory, $"{baseName}{suffix}{ext}"),
            reservedPaths);
    }

    public static async Task<MediaProbeResult> ProbeMediaAsync(
        string ffmpegPath,
        string inputPath,
        CancellationToken ct)
    {
        var stderr = new StringBuilder();
        await Cli.Wrap(ffmpegPath)
            .WithArguments(["-nostdin", "-hide_banner", "-i", inputPath])
            .WithStandardErrorPipe(PipeTarget.ToStringBuilder(stderr, Encoding.UTF8))
            .WithValidation(CommandResultValidation.None)
            .ExecuteAsync(ct)
            .ConfigureAwait(false);

        string info = stderr.ToString();
        TimeSpan? duration = TryParseTimestamp(DurationRegex, info);
        bool hasAudio = AudioStreamRegex.IsMatch(info);
        bool hasVideo = VideoStreamRegex.IsMatch(info);

        int width = 0;
        int height = 0;
        Match resMatch = VideoStreamResolutionRegex.Match(info);
        if (resMatch.Success &&
            int.TryParse(resMatch.Groups["w"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int w) &&
            int.TryParse(resMatch.Groups["h"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int h))
        {
            width = w;
            height = h;
        }

        string videoCodec = string.Empty;
        Match codecMatch = VideoStreamCodecRegex.Match(info);
        if (codecMatch.Success)
        {
            videoCodec = codecMatch.Groups["codec"].Value.ToLowerInvariant();
        }

        double fps = 0.0;
        Match fpsMatch = VideoStreamFpsRegex.Match(info);
        if (fpsMatch.Success &&
            double.TryParse(fpsMatch.Groups["fps"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedFps))
        {
            fps = parsedFps;
        }

        return new MediaProbeResult(duration, hasAudio, hasVideo, width, height, videoCodec, fps);
    }

    public static async Task RunFfmpegAsync(
        string ffmpegPath,
        IReadOnlyList<string> arguments,
        string? outputFileToCleanOnFailure,
        TimeSpan? knownDuration,
        IProgress<double>? progress,
        double progressStart,
        double progressEnd,
        CancellationToken ct)
    {
        TimeSpan? detectedDuration = knownDuration;
        var errorTail = new Queue<string>(24);

        PipeTarget stderrPipe = PipeTarget.ToDelegate(line =>
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                return;
            }

            if (detectedDuration is null || detectedDuration <= TimeSpan.Zero)
            {
                TimeSpan? parsedDuration = TryParseTimestamp(DurationRegex, line);
                if (parsedDuration is { TotalSeconds: > 0 })
                {
                    detectedDuration = parsedDuration;
                }
            }

            if (progress is not null && detectedDuration is { TotalSeconds: > 0 } dur)
            {
                TimeSpan? current = TryParseTimestamp(TimeProgressRegex, line);
                if (current is not null)
                {
                    double ratio = Math.Clamp(current.Value.TotalSeconds / dur.TotalSeconds, 0.0, 1.0);
                    progress.Report(progressStart + (ratio * (progressEnd - progressStart)));
                }
            }

            if (!line.StartsWith("frame=", StringComparison.Ordinal) &&
                !line.StartsWith("size=", StringComparison.Ordinal))
            {
                if (errorTail.Count >= 20)
                {
                    errorTail.Dequeue();
                }

                errorTail.Enqueue(line.Trim());
            }
        }, Encoding.UTF8);

        IReadOnlyList<string> finalArgs = arguments.Contains("-nostdin", StringComparer.Ordinal)
            ? arguments
            : ["-nostdin", .. arguments];

        try
        {
            CommandResult result = await Cli.Wrap(ffmpegPath)
                .WithArguments(finalArgs)
                .WithStandardErrorPipe(stderrPipe)
                .WithValidation(CommandResultValidation.None)
                .ExecuteAsync(ct)
                .ConfigureAwait(false);

            if (result.ExitCode != 0)
            {
                string detail = errorTail.Count > 0
                    ? string.Join(Environment.NewLine, errorTail.TakeLast(5))
                    : $"код выхода {result.ExitCode}";
                throw new InvalidOperationException($"ffmpeg завершился с ошибкой: {detail}");
            }

            progress?.Report(progressEnd);
        }
        catch
        {
            if (!string.IsNullOrWhiteSpace(outputFileToCleanOnFailure))
            {
                ConverterHelpers.DeletePartialOutputs([outputFileToCleanOnFailure]);
            }

            throw;
        }
    }

    public static async Task DecodeImageViaFfmpegToPngAsync(
        EngineLocator engineLocator,
        string inputImagePath,
        string tempPngPath,
        CancellationToken ct)
    {
        string ffmpegPath = RequireFfmpeg(engineLocator);
        await RunFfmpegAsync(
            ffmpegPath,
            ["-hide_banner", "-y", "-i", inputImagePath, "-frames:v", "1", tempPngPath],
            outputFileToCleanOnFailure: tempPngPath,
            knownDuration: null,
            progress: null,
            progressStart: 0.0,
            progressEnd: 1.0,
            ct).ConfigureAwait(false);
    }

    public static bool IsHardwareEncoder(string encoder) =>
        encoder is "h264_nvenc" or "h264_amf" or "h264_qsv";

    public static async Task<string> DetectBestH264EncoderAsync(string ffmpegPath, CancellationToken ct)
    {
        if (CachedH264Encoders.TryGetValue(ffmpegPath, out string? cached))
        {
            return cached;
        }

        await EncoderDetectGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (CachedH264Encoders.TryGetValue(ffmpegPath, out cached))
            {
                return cached;
            }

            var stdout = new StringBuilder();
            await Cli.Wrap(ffmpegPath)
                .WithArguments(["-nostdin", "-hide_banner", "-encoders"])
                .WithStandardOutputPipe(PipeTarget.ToStringBuilder(stdout, Encoding.UTF8))
                .WithValidation(CommandResultValidation.None)
                .ExecuteAsync(ct)
                .ConfigureAwait(false);

            string availableEncoders = stdout.ToString();
            string selected = CpuH264Encoder;

            foreach (string candidate in HardwareH264Priority)
            {
                ct.ThrowIfCancellationRequested();

                if (!Regex.IsMatch(availableEncoders, $@"\b{Regex.Escape(candidate)}\b", RegexOptions.CultureInvariant))
                {
                    continue;
                }

                if (await ProbeEncoderWorksAsync(ffmpegPath, candidate, ct).ConfigureAwait(false))
                {
                    selected = candidate;
                    break;
                }
            }

            CachedH264Encoders[ffmpegPath] = selected;
            return selected;
        }
        finally
        {
            EncoderDetectGate.Release();
        }
    }

    private static async Task<bool> ProbeEncoderWorksAsync(string ffmpegPath, string encoderName, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

        try
        {
            CommandResult result = await Cli.Wrap(ffmpegPath)
                .WithArguments(
                [
                    "-nostdin", "-hide_banner",
                    "-f", "lavfi", "-i", "color=c=black:s=64x64:d=0.1",
                    "-frames:v", "1",
                    "-c:v", encoderName,
                    "-f", "null", "NUL"
                ])
                .WithValidation(CommandResultValidation.None)
                .ExecuteAsync(timeoutCts.Token)
                .ConfigureAwait(false);

            return result.ExitCode == 0;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            // Probe timed out — treat this hardware encoder as unavailable.
            return false;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            return false;
        }
    }

    public static IReadOnlyList<string> BuildH264QualityArgs(string encoder, int quality)
    {
        string q = quality.ToString(CultureInfo.InvariantCulture);
        return encoder switch
        {
            "h264_nvenc" => ["-c:v", "h264_nvenc", "-preset", "p4", "-rc", "vbr", "-cq", q, "-b:v", "0", "-pix_fmt", "yuv420p"],
            "h264_amf" => ["-c:v", "h264_amf", "-quality", "balanced", "-rc", "cqp", "-qp_i", q, "-qp_p", q],
            "h264_qsv" => ["-c:v", "h264_qsv", "-preset", "fast", "-global_quality", q],
            _ => ["-c:v", CpuH264Encoder, "-crf", q, "-preset", "veryfast", "-pix_fmt", "yuv420p"]
        };
    }

    public static IReadOnlyList<string> BuildH264BitrateArgs(string encoder, int videoKbps)
    {
        int maxRateKbps = (int)Math.Ceiling(videoKbps * 1.25);
        int bufSizeKbps = videoKbps * 2;

        return encoder switch
        {
            "h264_nvenc" => ["-c:v", "h264_nvenc", "-preset", "p4", "-rc", "vbr", "-b:v", $"{videoKbps}k", "-maxrate", $"{maxRateKbps}k", "-bufsize", $"{bufSizeKbps}k", "-pix_fmt", "yuv420p"],
            "h264_amf" => ["-c:v", "h264_amf", "-quality", "balanced", "-rc", "vbr_peak", "-b:v", $"{videoKbps}k", "-maxrate", $"{maxRateKbps}k", "-bufsize", $"{bufSizeKbps}k"],
            "h264_qsv" => ["-c:v", "h264_qsv", "-preset", "fast", "-b:v", $"{videoKbps}k", "-maxrate", $"{maxRateKbps}k", "-bufsize", $"{bufSizeKbps}k"],
            _ => ["-c:v", CpuH264Encoder, "-b:v", $"{videoKbps}k", "-maxrate", $"{maxRateKbps}k", "-bufsize", $"{bufSizeKbps}k", "-preset", "veryfast", "-pix_fmt", "yuv420p"]
        };
    }

    public static async Task RunFfmpegWithCpuFallbackAsync(
        string ffmpegPath,
        string preferredEncoder,
        Func<string, IReadOnlyList<string>> buildArguments,
        string? outputFileToCleanOnFailure,
        TimeSpan? knownDuration,
        IProgress<double>? progress,
        double progressStart,
        double progressEnd,
        CancellationToken ct)
    {
        try
        {
            await RunFfmpegAsync(
                ffmpegPath,
                buildArguments(preferredEncoder),
                outputFileToCleanOnFailure,
                knownDuration,
                progress,
                progressStart,
                progressEnd,
                ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException) when (IsHardwareEncoder(preferredEncoder))
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(progressStart);

            await RunFfmpegAsync(
                ffmpegPath,
                buildArguments(CpuH264Encoder),
                outputFileToCleanOnFailure,
                knownDuration,
                progress,
                progressStart,
                progressEnd,
                ct).ConfigureAwait(false);
        }
    }

    public static (double Start, double End) GetItemProgressSlice(int index, int totalCount)
    {
        double start = (double)index / totalCount;
        double end = (double)(index + 1) / totalCount;
        return (start, end);
    }

    private static TimeSpan? TryParseTimestamp(Regex regex, string text)
    {
        Match match = regex.Match(text);
        if (!match.Success)
        {
            return null;
        }

        if (!int.TryParse(match.Groups["h"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int hours) ||
            !int.TryParse(match.Groups["m"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int minutes) ||
            !double.TryParse(match.Groups["s"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds))
        {
            return null;
        }

        return TimeSpan.FromSeconds((hours * 3600.0) + (minutes * 60.0) + seconds);
    }
}
