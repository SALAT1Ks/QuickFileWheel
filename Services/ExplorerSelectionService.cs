using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using QuickFileWheel.Models;

namespace QuickFileWheel.Services;

/// <summary>
/// Captures selected files/folders from the active Windows Explorer window or Desktop
/// using late-bound COM Shell.Application (no Interop assembly dependencies).
/// </summary>
public sealed class ExplorerSelectionService
{
    private const int SwcDesktop = 8;
    private const int SwfoNeedDispatch = 1;
    private static readonly Guid SidSTopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private static readonly Guid IidIOleWindow = new("00000114-0000-0000-C000-000000000046");

    public IReadOnlyList<FileItem> GetActiveExplorerSelection()
    {
        IntPtr foregroundHwnd = GetForegroundWindow();
        if (foregroundHwnd == IntPtr.Zero)
        {
            return Array.Empty<FileItem>();
        }

        string className = GetWindowClassName(foregroundHwnd);
        bool isExplorer = className is "CabinetWClass" or "ExploreWClass";
        bool isDesktop = className is "Progman" or "WorkerW";

        if (!isExplorer && !isDesktop)
        {
            return Array.Empty<FileItem>();
        }

        Type? shellType = Type.GetTypeFromProgID("Shell.Application");
        if (shellType is null)
        {
            return Array.Empty<FileItem>();
        }

        object? shellObj = null;
        try
        {
            shellObj = Activator.CreateInstance(shellType);
            if (shellObj is null)
            {
                return Array.Empty<FileItem>();
            }

            dynamic shell = shellObj;
            dynamic windows = shell.Windows();

            dynamic? targetWindow = isDesktop
                ? FindDesktopWindow(windows)
                : FindActiveExplorerTab(windows, foregroundHwnd);

            if (targetWindow is null)
            {
                return Array.Empty<FileItem>();
            }

            return ExtractSelectedItems(targetWindow);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return Array.Empty<FileItem>();
        }
        finally
        {
            if (shellObj is not null && Marshal.IsComObject(shellObj))
            {
                Marshal.ReleaseComObject(shellObj);
            }
        }
    }

    private static dynamic? FindDesktopWindow(dynamic windows)
    {
        object missing = Type.Missing;
        int hwnd = 0;
        return windows.FindWindowSW(ref missing, ref missing, SwcDesktop, out hwnd, SwfoNeedDispatch);
    }

    private static dynamic? FindActiveExplorerTab(dynamic windows, IntPtr foregroundHwnd)
    {
        long targetHwnd = foregroundHwnd.ToInt64();
        dynamic? fallbackMatch = null;

        int count = (int)windows.Count;
        for (int i = 0; i < count; i++)
        {
            dynamic? win = null;
            try
            {
                win = windows.Item(i);
                if (win is null)
                {
                    continue;
                }

                long winHwnd = Convert.ToInt64(win.HWND);
                if (winHwnd != targetHwnd)
                {
                    continue;
                }

                fallbackMatch ??= win;

                // On Windows 11 tabbed Explorer, multiple tabs share the top-level CabinetWClass HWND.
                // Checking whether the tab's IOleWindow is visible selects the active tab reliably.
                if (IsTabWindowVisible(win))
                {
                    return win;
                }
            }
            catch (COMException)
            {
                // Skip transient or busy shell windows.
            }
        }

        return fallbackMatch;
    }

    private static bool IsTabWindowVisible(object shellWindow)
    {
        if (shellWindow is not IComServiceProvider serviceProvider)
        {
            return true;
        }

        Guid sid = SidSTopLevelBrowser;
        Guid iid = IidIOleWindow;
        int hr = serviceProvider.QueryService(ref sid, ref iid, out IntPtr oleWindowPtr);
        if (hr != 0 || oleWindowPtr == IntPtr.Zero)
        {
            return true;
        }

        try
        {
            if (Marshal.GetObjectForIUnknown(oleWindowPtr) is IOleWindow oleWindow &&
                oleWindow.GetWindow(out IntPtr tabHwnd) == 0 &&
                tabHwnd != IntPtr.Zero)
            {
                return IsWindowVisible(tabHwnd);
            }
        }
        finally
        {
            Marshal.Release(oleWindowPtr);
        }

        return true;
    }

    private static IReadOnlyList<FileItem> ExtractSelectedItems(dynamic shellWindow)
    {
        dynamic? document = shellWindow.Document;
        if (document is null)
        {
            return Array.Empty<FileItem>();
        }

        dynamic? selectedItems = document.SelectedItems();
        if (selectedItems is null)
        {
            return Array.Empty<FileItem>();
        }

        var results = new List<FileItem>();
        int count = (int)selectedItems.Count;
        for (int i = 0; i < count; i++)
        {
            dynamic? item = selectedItems.Item(i);
            string? path = item?.Path as string;
            if (!string.IsNullOrWhiteSpace(path) && (File.Exists(path) || Directory.Exists(path)))
            {
                results.Add(FileItem.FromPath(path));
            }
        }

        return results;
    }

    private static string GetWindowClassName(IntPtr hwnd)
    {
        var buffer = new StringBuilder(256);
        int length = GetClassName(hwnd, buffer, buffer.Capacity);
        return length > 0 ? buffer.ToString() : string.Empty;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
    private interface IComServiceProvider
    {
        [PreserveSig]
        int QueryService(ref Guid guidService, ref Guid riid, out IntPtr ppvObject);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("00000114-0000-0000-C000-000000000046")]
    private interface IOleWindow
    {
        [PreserveSig]
        int GetWindow(out IntPtr phwnd);

        [PreserveSig]
        int ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool fEnterMode);
    }
}
