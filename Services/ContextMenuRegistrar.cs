using Microsoft.Win32;

namespace QuickFileWheel.Services;

/// <summary>
/// Registers/unregisters the Windows Explorer right-click context menu entry under HKCU (no admin required).
/// </summary>
public sealed class ContextMenuRegistrar
{
    public const string FileShellKeyPath = @"Software\Classes\*\shell\QuickFileWheel";
    public const string DirectoryShellKeyPath = @"Software\Classes\Directory\shell\QuickFileWheel";

    public bool IsRegistered()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey($@"{FileShellKeyPath}\command", writable: false);
        return key is not null;
    }

    public void SetRegistered(bool enabled)
    {
        if (enabled)
        {
            Register();
        }
        else
        {
            Unregister();
        }
    }

    public void Register()
    {
        string exePath = Environment.ProcessPath
            ?? throw new InvalidOperationException("Не удалось определить путь к исполняемому файлу.");

        RegisterShellEntry(FileShellKeyPath, exePath);
        RegisterShellEntry(DirectoryShellKeyPath, exePath);
    }

    public void Unregister()
    {
        Registry.CurrentUser.DeleteSubKeyTree(FileShellKeyPath, throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree(DirectoryShellKeyPath, throwOnMissingSubKey: false);
    }

    private static void RegisterShellEntry(string subKeyPath, string exePath)
    {
        using RegistryKey rootKey = Registry.CurrentUser.CreateSubKey(subKeyPath, writable: true)
            ?? throw new InvalidOperationException($"Не удалось создать раздел реестра HKCU\\{subKeyPath}");

        rootKey.SetValue(null, "Открыть в QuickFileWheel");
        rootKey.SetValue("Icon", $"\"{exePath}\",0");

        using RegistryKey cmdKey = rootKey.CreateSubKey("command", writable: true)
            ?? throw new InvalidOperationException($"Не удалось создать подраздел command в HKCU\\{subKeyPath}");

        cmdKey.SetValue(null, $"\"{exePath}\" \"%1\"");
    }
}
