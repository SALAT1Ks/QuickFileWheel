using System.IO;
using System.Text;
using QuickFileWheel.Models;

namespace QuickFileWheel.Core;

/// <summary>
/// Generates collision-free output file paths adjacent to source files (or in a configured output folder)
/// with smart human-readable naming for merged documents and archives.
/// </summary>
public sealed class OutputPathService
{
    private const int MaxTotalFileNameLength = 90;
    private const int MaxTwoFilePartLength = 40;
    private const int MaxThreeFileCombinedLength = 75;

    public string GetUniqueOutputPath(
        string sourcePath,
        string targetExtension,
        string? outputDirectory = null,
        ISet<string>? reservedPaths = null)
    {
        string normalizedExt = NormalizeExtension(targetExtension);

        string directory = string.IsNullOrWhiteSpace(outputDirectory)
            ? Path.GetDirectoryName(sourcePath) ?? Environment.CurrentDirectory
            : outputDirectory;

        Directory.CreateDirectory(directory);
        string baseName = SanitizeFileNameSegment(Path.GetFileNameWithoutExtension(sourcePath));
        return EnsureUniquePath(Path.Combine(directory, $"{baseName}{normalizedExt}"), reservedPaths);
    }

    public string GetUniqueOutputPath(
        IReadOnlyList<FileItem> files,
        string defaultFileNameWithExtension,
        string? outputDirectory = null,
        ISet<string>? reservedPaths = null)
    {
        string directory = ResolveOutputDirectory(files, outputDirectory);
        return EnsureUniquePath(Path.Combine(directory, defaultFileNameWithExtension), reservedPaths);
    }

    public string GetMergedFilePath(IReadOnlyList<FileItem> files, string extension) =>
        GetMergedFilePath(files, extension, outputDirectory: null, customOutputName: null, reservedPaths: null);

    public string GetMergedFilePath(
        IReadOnlyList<FileItem> files,
        string extension,
        string? outputDirectory,
        string? customOutputName = null,
        ISet<string>? reservedPaths = null)
    {
        string normalizedExt = NormalizeExtension(extension);
        string directory = ResolveOutputDirectory(files, outputDirectory);

        string baseName = string.IsNullOrWhiteSpace(customOutputName)
            ? BuildMergedBaseName(files, normalizedExt)
            : SanitizeCustomBaseName(customOutputName, normalizedExt);

        return EnsureUniquePath(Path.Combine(directory, $"{baseName}{normalizedExt}"), reservedPaths);
    }

    public string BuildMergedBaseName(IReadOnlyList<FileItem> files, string extension = ".pdf")
    {
        ArgumentNullException.ThrowIfNull(files);
        if (files.Count == 0)
        {
            return "merged";
        }

        string normalizedExt = NormalizeExtension(extension);
        int maxBaseLength = Math.Max(16, MaxTotalFileNameLength - normalizedExt.Length);

        var names = files
            .Select(f => f.IsDirectory ? f.Name : Path.GetFileNameWithoutExtension(f.Name))
            .Select(SanitizeFileNameSegment)
            .ToList();

        if (names.Count == 1)
        {
            return TruncateWithEllipsis(names[0], maxBaseLength);
        }

        if (names.Count == 2)
        {
            int perItemBudget = Math.Min(MaxTwoFilePartLength, Math.Max(10, (maxBaseLength - 3) / 2));
            string n1 = TruncateWithEllipsis(names[0], perItemBudget);
            string n2 = TruncateWithEllipsis(names[1], perItemBudget);
            return $"{n1} + {n2}";
        }

        if (names.Count == 3)
        {
            string combinedThree = $"{names[0]} + {names[1]} + {names[2]}";
            if (combinedThree.Length <= Math.Min(MaxThreeFileCombinedLength, maxBaseLength))
            {
                return combinedThree;
            }
        }

        string suffix = $" (+{names.Count - 2})";
        int availableForTwo = Math.Max(16, maxBaseLength - suffix.Length - 3);
        int partBudget = Math.Min(MaxTwoFilePartLength, Math.Max(8, availableForTwo / 2));
        string first = TruncateWithEllipsis(names[0], partBudget);
        string second = TruncateWithEllipsis(names[1], partBudget);

        string merged = $"{first} + {second}{suffix}";
        return merged.Length <= maxBaseLength ? merged : merged[..maxBaseLength].TrimEnd();
    }

    public string EnsureUniquePath(string desiredPath, ISet<string>? reservedPaths = null)
    {
        bool IsTaken(string path) =>
            File.Exists(path) ||
            Directory.Exists(path) ||
            (reservedPaths is not null && reservedPaths.Contains(path));

        if (!IsTaken(desiredPath))
        {
            reservedPaths?.Add(desiredPath);
            return desiredPath;
        }

        string directory = Path.GetDirectoryName(desiredPath) ?? Environment.CurrentDirectory;
        string baseName = Path.GetFileNameWithoutExtension(desiredPath);
        string extension = Path.GetExtension(desiredPath);

        int index = 1;
        while (true)
        {
            string candidate = Path.Combine(directory, $"{baseName} ({index}){extension}");
            if (!IsTaken(candidate))
            {
                reservedPaths?.Add(candidate);
                return candidate;
            }

            index++;
        }
    }

    private static string ResolveOutputDirectory(IReadOnlyList<FileItem> files, string? outputDirectory)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (files.Count == 0)
        {
            throw new ArgumentException("At least one file item is required to determine output directory.", nameof(files));
        }

        string directory = string.IsNullOrWhiteSpace(outputDirectory)
            ? files[0].DirectoryPath
            : outputDirectory;

        if (string.IsNullOrWhiteSpace(directory))
        {
            directory = Environment.CurrentDirectory;
        }

        Directory.CreateDirectory(directory);
        return directory;
    }

    private static string NormalizeExtension(string extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
        {
            return string.Empty;
        }

        return extension.StartsWith('.') ? extension : $".{extension}";
    }

    private static string SanitizeCustomBaseName(string customOutputName, string normalizedExt)
    {
        string trimmed = customOutputName.Trim();
        if (!string.IsNullOrEmpty(normalizedExt) &&
            trimmed.EndsWith(normalizedExt, StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^normalizedExt.Length];
        }

        string sanitized = SanitizeFileNameSegment(trimmed);
        int maxBaseLength = Math.Max(16, MaxTotalFileNameLength - normalizedExt.Length);
        return sanitized.Length > maxBaseLength ? sanitized[..maxBaseLength].TrimEnd() : sanitized;
    }

    private static string SanitizeFileNameSegment(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "merged";
        }

        char[] invalidChars = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(raw.Length);
        bool prevSpace = false;

        foreach (char ch in raw.Trim())
        {
            char safe = Array.IndexOf(invalidChars, ch) >= 0 || char.IsControl(ch) ? '_' : ch;
            if (char.IsWhiteSpace(safe))
            {
                if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(safe);
                prevSpace = false;
            }
        }

        string cleaned = sb.ToString().Trim().TrimEnd('.');
        return string.IsNullOrWhiteSpace(cleaned) ? "merged" : cleaned;
    }

    private static string TruncateWithEllipsis(string value, int maxLength)
    {
        if (value.Length <= maxLength)
        {
            return value;
        }

        if (maxLength <= 1)
        {
            return value[..1];
        }

        return value[..(maxLength - 1)].TrimEnd() + "…";
    }
}
