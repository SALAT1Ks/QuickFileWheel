using System.IO;

namespace QuickFileWheel.Core;

/// <summary>
/// Locates external CLI engines (e.g. pandoc.exe, ffmpeg.exe) in ./tools/ next to the executable or in PATH.
/// </summary>
public sealed class EngineLocator
{
    private readonly string[] _toolDirectories;

    public EngineLocator(string? toolsDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(toolsDirectory))
        {
            _toolDirectories = [toolsDirectory];
            return;
        }

        var dirs = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "tools")
        };

        string cwdTools = Path.Combine(Environment.CurrentDirectory, "tools");
        if (!dirs.Contains(cwdTools, StringComparer.OrdinalIgnoreCase))
        {
            dirs.Add(cwdTools);
        }

        _toolDirectories = [.. dirs];
    }

    public string ToolsDirectory => _toolDirectories[0];

    public string? FindExecutable(string executableName)
    {
        if (string.IsNullOrWhiteSpace(executableName))
        {
            return null;
        }

        string fileName = executableName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? executableName
            : $"{executableName}.exe";

        foreach (string toolsDir in _toolDirectories)
        {
            string localCandidate = Path.Combine(toolsDir, fileName);
            if (File.Exists(localCandidate))
            {
                return localCandidate;
            }
        }

        foreach (string dir in EnumerateSearchDirectories())
        {
            try
            {
                string candidate = Path.Combine(dir, fileName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (ArgumentException)
            {
                // Ignore malformed PATH segments.
            }
        }

        return null;
    }

    private static IEnumerable<string> EnumerateSearchDirectories()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string?[] pathSources =
        [
            Environment.GetEnvironmentVariable("PATH"),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine)
        ];

        foreach (string? pathEnv in pathSources)
        {
            if (string.IsNullOrWhiteSpace(pathEnv))
            {
                continue;
            }

            foreach (string rawDir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string expanded = Environment.ExpandEnvironmentVariables(rawDir.Trim('"'));
                string normalized = Path.TrimEndingDirectorySeparator(expanded);
                if (!string.IsNullOrWhiteSpace(normalized) && seen.Add(normalized))
                {
                    yield return normalized;
                }
            }
        }

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        string[] fallbackDirectories =
        [
            string.IsNullOrWhiteSpace(localAppData) ? string.Empty : Path.Combine(localAppData, "Microsoft", "WinGet", "Links"),
            string.IsNullOrWhiteSpace(localAppData) ? string.Empty : Path.Combine(localAppData, "Pandoc"),
            string.IsNullOrWhiteSpace(programFiles) ? string.Empty : Path.Combine(programFiles, "Pandoc")
        ];

        foreach (string dir in fallbackDirectories)
        {
            string normalized = Path.TrimEndingDirectorySeparator(dir);
            if (!string.IsNullOrWhiteSpace(normalized) && seen.Add(normalized))
            {
                yield return normalized;
            }
        }
    }

    public string? FindLibreOffice()
    {
        string? fromPathOrTools = FindExecutable("soffice.exe");
        if (fromPathOrTools is not null)
        {
            return fromPathOrTools;
        }

        string[] standardPaths =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LibreOffice", "program", "soffice.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "LibreOffice", "program", "soffice.exe")
        ];

        return standardPaths.FirstOrDefault(File.Exists);
    }
}
