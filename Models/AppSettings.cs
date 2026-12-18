namespace QuickFileWheel.Models;

/// <summary>
/// Persisted user preferences stored in %AppData%\QuickFileWheel\settings.json.
/// </summary>
public sealed class AppSettings
{
    public bool UseCustomOutputDirectory { get; set; }
    public string CustomOutputDirectory { get; set; } = string.Empty;

    // Default: Alt (0x0001) + Q (0x51)
    public uint HotkeyModifiers { get; set; } = 0x0001;
    public uint HotkeyVirtualKey { get; set; } = 0x51;

    public bool DoubleTapHotkeyEnabled { get; set; } = true;
}
