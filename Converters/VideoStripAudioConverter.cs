using System.IO;
using QuickFileWheel.Core;
using QuickFileWheel.Models;

namespace QuickFileWheel.Converters;

/// <summary>
/// Instantly strips all audio streams from video files without re-encoding (-c:v copy -an).
/// </summary>
public sealed class VideoStripAudioConverter : IFileConverter
{
    private readonly EngineLocator _engineLocator;
    private readonly OutputPathService _outputPathService;

    public VideoStripAudioConverter(EngineLocator engineLocator, OutputPathService outputPathService)
    {
        _engineLocator = engineLocator;
        _outputPathService = outputPathService;
    }

    public string Id => "tools.video_no_audio";
    public string ShortLabel => "NO AUDIO";
    public string Description => "Убрать звук из видео";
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
            var outputs = new List<string>(files.Count);
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                FileItem file = files[i];

                string outPath = FfmpegHelpers.GetSuffixedOutputPath(
                    _outputPathService,
                    file.FullPath,
                    " (no-audio)",
                    file.Extension,
                    options.OutputDirectory,
                    reserved);

                var args = new List<string>
                {
                    "-hide_banner", "-y", "-i", file.FullPath,
                    "-c:v", "copy", "-an", "-sn", "-dn"
                };

                if (file.Extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
                    file.Extension.Equals(".mov", StringComparison.OrdinalIgnoreCase))
                {
                    args.AddRange(["-movflags", "+faststart"]);
                }

                args.Add(outPath);

                (double sliceStart, double sliceEnd) = FfmpegHelpers.GetItemProgressSlice(i, files.Count);
                await FfmpegHelpers.RunFfmpegAsync(
                    ffmpegPath,
                    args,
                    outPath,
                    knownDuration: null,
                    progress,
                    sliceStart,
                    sliceEnd,
                    ct).ConfigureAwait(false);

                outputs.Add(outPath);
            }

            string summary = outputs.Count == 1
                ? $"Звук удалён: {Path.GetFileName(outputs[0])}"
                : $"Обработано видео: {outputs.Count}";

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
            return ConversionResult.Fail($"Ошибка удаления аудиодорожки: {ex.Message}", ex);
        }
    }
}
