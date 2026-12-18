using System.IO;

namespace QuickFileWheel.Models;

/// <summary>
/// Represents a file or folder captured from Windows Explorer or drag-and-drop.
/// </summary>
public sealed record FileItem(
    string FullPath,
    string Name,
    string Extension,
    string DirectoryPath,
    long SizeBytes,
    bool IsDirectory)
{
    public string BadgeLabel => IsDirectory
        ? "DIR"
        : (string.IsNullOrEmpty(Extension) ? "FILE" : Extension.TrimStart('.').ToUpperInvariant());

    public string SubtitleText => IsDirectory
        ? $"Папка • {DirectoryPath}"
        : $"{FormatSize(SizeBytes)} • {DirectoryPath}";

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} Б",
        < 1024 * 1024 => $"{bytes / 1024.0:F1} КБ",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024.0):F1} МБ",
        _ => $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} ГБ"
    };

    public static FileItem FromPath(string path)
    {
        var fullPath = Path.GetFullPath(path);
        bool isDirectory = Directory.Exists(fullPath);

        if (isDirectory)
        {
            var dirInfo = new DirectoryInfo(fullPath);
            return new FileItem(
                FullPath: dirInfo.FullName,
                Name: dirInfo.Name,
                Extension: string.Empty,
                DirectoryPath: dirInfo.Parent?.FullName ?? dirInfo.FullName,
                SizeBytes: 0,
                IsDirectory: true);
        }

        var fileInfo = new FileInfo(fullPath);
        return new FileItem(
            FullPath: fileInfo.FullName,
            Name: fileInfo.Name,
            Extension: fileInfo.Extension.ToLowerInvariant(),
            DirectoryPath: fileInfo.DirectoryName ?? string.Empty,
            SizeBytes: fileInfo.Exists ? fileInfo.Length : 0,
            IsDirectory: false);
    }
}
