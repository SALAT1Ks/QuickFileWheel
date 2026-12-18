using System.IO;
using System.IO.Compression;
using System.Text;
using QuickFileWheel.Core;
using QuickFileWheel.Models;

namespace QuickFileWheel.Converters;

/// <summary>
/// Compresses any selected files and folders into a UTF-8 ZIP archive adjacent to the first item.
/// </summary>
public sealed class ZipArchiveConverter : IFileConverter
{
    private readonly OutputPathService _outputPathService;

    public ZipArchiveConverter(OutputPathService outputPathService)
    {
        _outputPathService = outputPathService;
    }

    public string Id => "tools.zip";
    public string ShortLabel => "ZIP";
    public string Description => "Упаковать в ZIP";
    public ActionCategory Category => ActionCategory.Tools;
    public bool RequiresInteractiveUi => false;

    public bool CanHandle(IReadOnlyList<FileItem> files) => files.Count > 0;

    public Task<ConversionResult> ExecuteAsync(
        IReadOnlyList<FileItem> files,
        ConversionOptions options,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        if (files.Count == 0)
        {
            return Task.FromResult(ConversionResult.Fail("Выберите файлы или папки для архивации."));
        }

        return Task.Run(() =>
        {
            string outPath = _outputPathService.GetMergedFilePath(files, ".zip", options.OutputDirectory, options.CustomOutputName);

            using var archiveStream = new FileStream(outPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var archive = new ZipArchive(archiveStream, ZipArchiveMode.Create, leaveOpen: false, entryNameEncoding: Encoding.UTF8);

            for (int i = 0; i < files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                FileItem item = files[i];

                if (item.IsDirectory)
                {
                    AddDirectoryToArchive(archive, item.FullPath, item.Name, ct);
                }
                else
                {
                    archive.CreateEntryFromFile(item.FullPath, item.Name, CompressionLevel.Optimal);
                }

                progress?.Report((double)(i + 1) / files.Count);
            }

            return ConversionResult.Ok(
                $"Архив создан: {Path.GetFileName(outPath)}",
                [outPath]);
        }, ct);
    }

    private static void AddDirectoryToArchive(ZipArchive archive, string directoryPath, string rootFolderName, CancellationToken ct)
    {
        string[] allFiles = Directory.GetFiles(directoryPath, "*", SearchOption.AllDirectories);
        string[] allDirs = Directory.GetDirectories(directoryPath, "*", SearchOption.AllDirectories);

        if (allFiles.Length == 0 && allDirs.Length == 0)
        {
            archive.CreateEntry($"{rootFolderName}/");
            return;
        }

        foreach (string subDir in allDirs)
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.EnumerateFileSystemEntries(subDir).Any())
            {
                string relDir = Path.GetRelativePath(directoryPath, subDir).Replace('\\', '/');
                archive.CreateEntry($"{rootFolderName}/{relDir}/");
            }
        }

        foreach (string filePath in allFiles)
        {
            ct.ThrowIfCancellationRequested();
            string relPath = Path.GetRelativePath(directoryPath, filePath).Replace('\\', '/');
            archive.CreateEntryFromFile(filePath, $"{rootFolderName}/{relPath}", CompressionLevel.Optimal);
        }
    }
}
