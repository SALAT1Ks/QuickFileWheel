using System.IO;
using QuickFileWheel.Core;
using QuickFileWheel.Models;

namespace QuickFileWheel.Converters;

public enum MediaTargetFormat
{
    Mp4,
    Webm,
    Gif,
    VideoToMp3,
    AudioMp3,
    AudioWav,
    AudioOgg,
    AudioM4a
}

/// <summary>
/// Converts video and audio files across MP4, WEBM, GIF, MP3, WAV, OGG, and M4A via ffmpeg.exe.
/// </summary>
public sealed class MediaFormatConverter : IFileConverter
{
    private readonly EngineLocator _engineLocator;
    private readonly OutputPathService _outputPathService;
    private readonly MediaTargetFormat _targetFormat;
    private readonly string _targetExtension;
    private readonly bool _handlesVideo;

    public MediaFormatConverter(
        EngineLocator engineLocator,
        OutputPathService outputPathService,
        MediaTargetFormat targetFormat)
    {
        _engineLocator = engineLocator;
        _outputPathService = outputPathService;
        _targetFormat = targetFormat;

        (_targetExtension, _handlesVideo, Id, ShortLabel, Description) = targetFormat switch
        {
            MediaTargetFormat.Mp4 => (".mp4", true, "convert.video_to_mp4", "MP4", "Видео в MP4"),
            MediaTargetFormat.Webm => (".webm", true, "convert.video_to_webm", "WEBM", "Видео в WEBM"),
            MediaTargetFormat.Gif => (".gif", true, "convert.video_to_gif", "GIF", "Видео в GIF"),
            MediaTargetFormat.VideoToMp3 => (".mp3", true, "convert.video_to_mp3", "MP3", "Извлечь звук MP3"),
            MediaTargetFormat.AudioMp3 => (".mp3", false, "convert.audio_to_mp3", "MP3", "Аудио в MP3"),
            MediaTargetFormat.AudioWav => (".wav", false, "convert.audio_to_wav", "WAV", "Аудио в WAV"),
            MediaTargetFormat.AudioOgg => (".ogg", false, "convert.audio_to_ogg", "OGG", "Аудио в OGG"),
            MediaTargetFormat.AudioM4a => (".m4a", false, "convert.audio_to_m4a", "M4A", "Аудио в M4A"),
            _ => throw new ArgumentOutOfRangeException(nameof(targetFormat))
        };
    }

    public string Id { get; }
    public string ShortLabel { get; }
    public string Description { get; }
    public ActionCategory Category => ActionCategory.Convert;
    public bool RequiresInteractiveUi => false;

    public bool CanHandle(IReadOnlyList<FileItem> files)
    {
        if (files.Count == 0)
        {
            return false;
        }

        if (_handlesVideo)
        {
            if (!files.All(f => !f.IsDirectory && FfmpegHelpers.IsVideoFile(f.Extension)))
            {
                return false;
            }

            if (_targetFormat is MediaTargetFormat.Mp4 or MediaTargetFormat.Webm)
            {
                return files.Any(f => !f.Extension.Equals(_targetExtension, StringComparison.OrdinalIgnoreCase));
            }

            return true;
        }

        if (!files.All(f => !f.IsDirectory && FfmpegHelpers.IsAudioFile(f.Extension)))
        {
            return false;
        }

        return files.Any(f => !f.Extension.Equals(_targetExtension, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<ConversionResult> ExecuteAsync(
        IReadOnlyList<FileItem> files,
        ConversionOptions options,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        if (!CanHandle(files))
        {
            return ConversionResult.Fail("Выбран неподдерживаемый набор медиафайлов.");
        }

        try
        {
            string ffmpegPath = FfmpegHelpers.RequireFfmpeg(_engineLocator);
            string h264Encoder = _targetFormat == MediaTargetFormat.Mp4
                ? await FfmpegHelpers.DetectBestH264EncoderAsync(ffmpegPath, ct).ConfigureAwait(false)
                : FfmpegHelpers.CpuH264Encoder;

            var outputs = new List<string>(files.Count);
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                FileItem file = files[i];

                MediaProbeResult probe = await FfmpegHelpers.ProbeMediaAsync(ffmpegPath, file.FullPath, ct)
                    .ConfigureAwait(false);

                if (_targetFormat == MediaTargetFormat.VideoToMp3 && !probe.HasAudio)
                {
                    return ConversionResult.Fail($"В файле \"{file.Name}\" отсутствует аудиодорожка.");
                }

                string outPath = _outputPathService.GetUniqueOutputPath(
                    file.FullPath,
                    _targetExtension,
                    options.OutputDirectory,
                    reserved);

                (double sliceStart, double sliceEnd) = FfmpegHelpers.GetItemProgressSlice(i, files.Count);

                if (_targetFormat == MediaTargetFormat.Mp4)
                {
                    await FfmpegHelpers.RunFfmpegWithCpuFallbackAsync(
                        ffmpegPath,
                        h264Encoder,
                        enc => BuildMp4Args(file.FullPath, outPath, probe.HasAudio, enc),
                        outPath,
                        probe.Duration,
                        progress,
                        sliceStart,
                        sliceEnd,
                        ct).ConfigureAwait(false);
                }
                else
                {
                    IReadOnlyList<string> args = BuildNonMp4Arguments(file.FullPath, outPath, probe);
                    await FfmpegHelpers.RunFfmpegAsync(
                        ffmpegPath,
                        args,
                        outPath,
                        probe.Duration,
                        progress,
                        sliceStart,
                        sliceEnd,
                        ct).ConfigureAwait(false);
                }

                outputs.Add(outPath);
            }

            string summary = outputs.Count == 1
                ? $"Создан файл {Path.GetFileName(outputs[0])}"
                : $"Сконвертировано файлов: {outputs.Count}";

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
            return ConversionResult.Fail($"Ошибка медиаконвертации: {ex.Message}", ex);
        }
    }

    private IReadOnlyList<string> BuildNonMp4Arguments(string inputPath, string outputPath, MediaProbeResult probe)
    {
        return _targetFormat switch
        {
            MediaTargetFormat.Webm => BuildWebmArgs(inputPath, outputPath, probe.HasAudio),
            MediaTargetFormat.Gif =>
            [
                "-hide_banner", "-y", "-i", inputPath,
                "-filter_complex", "fps=15,scale='min(720,iw)':-2:flags=lanczos,split[s0][s1];[s0]palettegen[p];[s1][p]paletteuse",
                "-loop", "0",
                outputPath
            ],
            MediaTargetFormat.VideoToMp3 =>
            [
                "-hide_banner", "-y", "-i", inputPath,
                "-vn", "-c:a", "libmp3lame", "-q:a", "2",
                outputPath
            ],
            MediaTargetFormat.AudioMp3 =>
            [
                "-hide_banner", "-y", "-i", inputPath,
                "-vn", "-c:a", "libmp3lame", "-q:a", "2",
                outputPath
            ],
            MediaTargetFormat.AudioWav =>
            [
                "-hide_banner", "-y", "-i", inputPath,
                "-vn", "-c:a", "pcm_s16le",
                outputPath
            ],
            MediaTargetFormat.AudioOgg =>
            [
                "-hide_banner", "-y", "-i", inputPath,
                "-vn", "-c:a", "libvorbis", "-q:a", "4",
                outputPath
            ],
            MediaTargetFormat.AudioM4a =>
            [
                "-hide_banner", "-y", "-i", inputPath,
                "-vn", "-c:a", "aac", "-b:a", "192k",
                outputPath
            ],
            _ => throw new ArgumentOutOfRangeException()
        };
    }

    private static IReadOnlyList<string> BuildMp4Args(string inputPath, string outputPath, bool hasAudio, string h264Encoder)
    {
        var args = new List<string>
        {
            "-hide_banner", "-y", "-i", inputPath,
            "-vf", "scale=trunc(iw/2)*2:trunc(ih/2)*2"
        };

        args.AddRange(FfmpegHelpers.BuildH264QualityArgs(h264Encoder, quality: 23));

        if (hasAudio)
        {
            args.AddRange(["-c:a", "aac", "-b:a", "192k"]);
        }
        else
        {
            args.Add("-an");
        }

        args.AddRange(["-movflags", "+faststart", outputPath]);
        return args;
    }

    private static IReadOnlyList<string> BuildWebmArgs(string inputPath, string outputPath, bool hasAudio)
    {
        var args = new List<string>
        {
            "-hide_banner", "-y", "-i", inputPath,
            "-vf", "scale=trunc(iw/2)*2:trunc(ih/2)*2",
            "-c:v", "libvpx-vp9", "-crf", "32", "-b:v", "0", "-deadline", "good", "-cpu-used", "4"
        };

        if (hasAudio)
        {
            args.AddRange(["-c:a", "libopus", "-b:a", "128k"]);
        }
        else
        {
            args.Add("-an");
        }

        args.Add(outputPath);
        return args;
    }
}
