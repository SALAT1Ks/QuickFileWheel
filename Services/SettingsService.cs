using System.IO;
using System.Text;
using System.Text.Json;
using QuickFileWheel.Models;

namespace QuickFileWheel.Services;

/// <summary>
/// Loads and persists <see cref="AppSettings"/> in %AppData%\QuickFileWheel\settings.json.
/// </summary>
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _settingsFilePath;

    public SettingsService(string? settingsFilePath = null)
    {
        _settingsFilePath = settingsFilePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "QuickFileWheel",
            "settings.json");

        Current = Load();
    }

    public string SettingsFilePath => _settingsFilePath;
    public AppSettings Current { get; private set; }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_settingsFilePath))
            {
                string json = File.ReadAllText(_settingsFilePath, Encoding.UTF8);
                AppSettings? loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    if (loaded.HotkeyModifiers == 0 || loaded.HotkeyVirtualKey == 0)
                    {
                        loaded.HotkeyModifiers = 0x0001;
                        loaded.HotkeyVirtualKey = 0x51;
                    }
                    return loaded;
                }
            }
        }
        catch (Exception)
        {
            // Fall back to defaults if settings file is corrupted or unreadable.
        }

        return new AppSettings();
    }

    public void Save()
    {
        string? directory = Path.GetDirectoryName(_settingsFilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string json = JsonSerializer.Serialize(Current, JsonOptions);
        File.WriteAllText(_settingsFilePath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    public ConversionOptions BuildConversionOptions(string? customOutputName = null)
    {
        string? outputDir = Current.UseCustomOutputDirectory &&
                            !string.IsNullOrWhiteSpace(Current.CustomOutputDirectory)
            ? Current.CustomOutputDirectory
            : null;

        return new ConversionOptions
        {
            OutputDirectory = outputDir,
            CustomOutputName = customOutputName
        };
    }
}
