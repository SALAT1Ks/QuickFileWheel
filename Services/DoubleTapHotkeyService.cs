using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using QuickFileWheel.Models;

namespace QuickFileWheel.Services;

public sealed class DoubleTapTriggeredEventArgs : EventArgs
{
    public DoubleTapTriggeredEventArgs(ActionCategory category, IReadOnlyList<FileItem> files, bool isMenuAlreadyOpen)
    {
        Category = category;
        Files = files;
        IsMenuAlreadyOpen = isMenuAlreadyOpen;
    }

    public ActionCategory Category { get; }
    public IReadOnlyList<FileItem> Files { get; }
    public bool IsMenuAlreadyOpen { get; }
}

/// <summary>
/// Pure, allocation-free state machine detecting clean double-taps of Shift / Ctrl / Alt
/// while rejecting auto-repeat holds and key combinations (Ctrl+C -> Ctrl+V, Alt+Tab, Shift+typing).
/// </summary>
public sealed class ModifierDoubleTapDetector
{
    public const long DoubleTapWindowMs = 350;
    public const long MaxSingleTapHoldMs = 500;

    public const uint VkShift = 0x10;
    public const uint VkControl = 0x11;
    public const uint VkMenu = 0x12;
    public const uint VkLShift = 0xA0;
    public const uint VkRShift = 0xA1;
    public const uint VkLControl = 0xA2;
    public const uint VkRControl = 0xA3;
    public const uint VkLMenu = 0xA4;
    public const uint VkRMenu = 0xA5;

    private int _heldShiftMask;
    private int _heldCtrlMask;
    private int _heldAltMask;

    private ActionCategory? _currentPressCategory;
    private long _currentPressDownMs;
    private bool _currentPressDirty;
    private ActionCategory? _armedSecondTapCategory;

    private ActionCategory? _lastTapCategory;
    private long _lastTapUpMs;

    public void Reset()
    {
        _heldShiftMask = 0;
        _heldCtrlMask = 0;
        _heldAltMask = 0;
        _currentPressCategory = null;
        _currentPressDownMs = 0;
        _currentPressDirty = false;
        _armedSecondTapCategory = null;
        _lastTapCategory = null;
        _lastTapUpMs = 0;
    }

    public ActionCategory? FeedKey(bool isKeyDown, uint vkCode, long timestampMs)
    {
        if (!TryMapModifier(vkCode, out ActionCategory modCategory, out int bitMask))
        {
            if (isKeyDown)
            {
                // Any non-modifier key between or during taps invalidates the double-tap sequence.
                _currentPressDirty = true;
                _armedSecondTapCategory = null;
                _lastTapCategory = null;
            }

            return null;
        }

        if (isKeyDown)
        {
            if (IsBitSet(modCategory, bitMask))
            {
                // Ignore keyboard auto-repeat while the modifier key is held down.
                return null;
            }

            SetBit(modCategory, bitMask, true);

            if (CountActiveCategories() > 1)
            {
                // Combined modifiers (e.g. Ctrl+Shift) are chords, not solo taps.
                _currentPressDirty = true;
                _currentPressCategory = null;
                _armedSecondTapCategory = null;
                _lastTapCategory = null;
                return null;
            }

            _currentPressCategory = modCategory;
            _currentPressDownMs = timestampMs;
            _currentPressDirty = false;

            if (_lastTapCategory == modCategory && (timestampMs - _lastTapUpMs) <= DoubleTapWindowMs)
            {
                _armedSecondTapCategory = modCategory;
            }
            else
            {
                _armedSecondTapCategory = null;
                _lastTapCategory = null;
            }

            return null;
        }

        // KeyUp path
        SetBit(modCategory, bitMask, false);

        if (GetMask(modCategory) != 0)
        {
            // E.g. LShift released while RShift is still held down.
            return null;
        }

        if (CountActiveCategories() > 0)
        {
            _currentPressDirty = true;
            _currentPressCategory = null;
            _armedSecondTapCategory = null;
            _lastTapCategory = null;
            return null;
        }

        bool isCleanTap = _currentPressCategory == modCategory
                          && !_currentPressDirty
                          && (timestampMs - _currentPressDownMs) <= MaxSingleTapHoldMs;

        ActionCategory? armedCategory = _armedSecondTapCategory;

        _currentPressCategory = null;
        _currentPressDirty = false;
        _armedSecondTapCategory = null;

        if (!isCleanTap)
        {
            _lastTapCategory = null;
            return null;
        }

        if (armedCategory == modCategory)
        {
            _lastTapCategory = null;
            _lastTapUpMs = 0;
            return modCategory;
        }

        _lastTapCategory = modCategory;
        _lastTapUpMs = timestampMs;
        return null;
    }

    private static bool TryMapModifier(uint vkCode, out ActionCategory category, out int bitMask)
    {
        switch (vkCode)
        {
            case VkLShift:
                category = ActionCategory.Convert;
                bitMask = 1;
                return true;
            case VkRShift:
                category = ActionCategory.Convert;
                bitMask = 2;
                return true;
            case VkShift:
                category = ActionCategory.Convert;
                bitMask = 4;
                return true;

            case VkLControl:
                category = ActionCategory.Tools;
                bitMask = 1;
                return true;
            case VkRControl:
                category = ActionCategory.Tools;
                bitMask = 2;
                return true;
            case VkControl:
                category = ActionCategory.Tools;
                bitMask = 4;
                return true;

            case VkLMenu:
                category = ActionCategory.Actions;
                bitMask = 1;
                return true;
            case VkRMenu:
                category = ActionCategory.Actions;
                bitMask = 2;
                return true;
            case VkMenu:
                category = ActionCategory.Actions;
                bitMask = 4;
                return true;

            default:
                category = default;
                bitMask = 0;
                return false;
        }
    }

    private int GetMask(ActionCategory category) => category switch
    {
        ActionCategory.Convert => _heldShiftMask,
        ActionCategory.Tools => _heldCtrlMask,
        ActionCategory.Actions => _heldAltMask,
        _ => 0
    };

    private bool IsBitSet(ActionCategory category, int bitMask) => (GetMask(category) & bitMask) != 0;

    private void SetBit(ActionCategory category, int bitMask, bool value)
    {
        switch (category)
        {
            case ActionCategory.Convert:
                _heldShiftMask = value ? (_heldShiftMask | bitMask) : (_heldShiftMask & ~bitMask);
                break;
            case ActionCategory.Tools:
                _heldCtrlMask = value ? (_heldCtrlMask | bitMask) : (_heldCtrlMask & ~bitMask);
                break;
            case ActionCategory.Actions:
                _heldAltMask = value ? (_heldAltMask | bitMask) : (_heldAltMask & ~bitMask);
                break;
        }
    }

    private int CountActiveCategories()
    {
        int count = 0;
        if (_heldShiftMask != 0) count++;
        if (_heldCtrlMask != 0) count++;
        if (_heldAltMask != 0) count++;
        return count;
    }
}

/// <summary>
/// Global WH_KEYBOARD_LL hook listener that opens QuickFileWheel directly into Convert (Shift),
/// Tools (Ctrl), or Actions (Alt) on clean double-taps when Explorer/Desktop files are selected.
/// </summary>
public sealed class DoubleTapHotkeyService : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;

    private readonly Dispatcher _dispatcher;
    private readonly ExplorerSelectionService _selectionService;
    private readonly Func<bool> _isMenuOpen;
    private readonly ModifierDoubleTapDetector _detector = new();

    // Kept in a readonly instance field for the lifetime of the service so GC never collects the native callback.
    private readonly LowLevelKeyboardProc _hookProc;

    private IntPtr _hookHandle;
    private bool _disposed;

    public DoubleTapHotkeyService(
        Dispatcher dispatcher,
        ExplorerSelectionService selectionService,
        Func<bool> isMenuOpen)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _selectionService = selectionService ?? throw new ArgumentNullException(nameof(selectionService));
        _isMenuOpen = isMenuOpen ?? throw new ArgumentNullException(nameof(isMenuOpen));
        _hookProc = HookCallback;
    }

    public event EventHandler<DoubleTapTriggeredEventArgs>? DoubleTapTriggered;

    public bool IsEnabled => _hookHandle != IntPtr.Zero;
    public string? LastError { get; private set; }

    public void SetEnabled(bool enabled)
    {
        ThrowIfDisposed();

        if (enabled)
        {
            Start();
        }
        else
        {
            Stop();
        }
    }

    public void Start()
    {
        ThrowIfDisposed();

        if (_hookHandle != IntPtr.Zero)
        {
            return;
        }

        _detector.Reset();
        IntPtr moduleHandle = GetModuleHandle(null);
        IntPtr handle = SetWindowsHookEx(WhKeyboardLl, _hookProc, moduleHandle, 0);
        if (handle == IntPtr.Zero)
        {
            int errorCode = Marshal.GetLastWin32Error();
            LastError = new Win32Exception(errorCode).Message;
            throw new Win32Exception(errorCode, $"Не удалось установить хук клавиатуры (WH_KEYBOARD_LL): {LastError}");
        }

        _hookHandle = handle;
        LastError = null;
    }

    public void Stop()
    {
        if (_hookHandle != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }

        _detector.Reset();
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && lParam != IntPtr.Zero)
        {
            int msg = wParam.ToInt32();
            if (msg is WmKeyDown or WmSysKeyDown or WmKeyUp or WmSysKeyUp)
            {
                uint vkCode = unchecked((uint)Marshal.ReadInt32(lParam));
                bool isKeyDown = msg is WmKeyDown or WmSysKeyDown;
                long nowMs = Environment.TickCount64;

                ActionCategory? triggered = _detector.FeedKey(isKeyDown, vkCode, nowMs);
                if (triggered is { } category)
                {
                    _dispatcher.BeginInvoke(() => HandleDoubleTapOnUiThread(category));
                }
            }
        }

        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private void HandleDoubleTapOnUiThread(ActionCategory category)
    {
        if (_disposed || !IsEnabled)
        {
            return;
        }

        if (_isMenuOpen())
        {
            DoubleTapTriggered?.Invoke(this, new DoubleTapTriggeredEventArgs(category, Array.Empty<FileItem>(), isMenuAlreadyOpen: true));
            return;
        }

        if (!IsForegroundExplorerOrDesktop())
        {
            return;
        }

        IReadOnlyList<FileItem> files = _selectionService.GetActiveExplorerSelection();
        if (files.Count == 0)
        {
            return;
        }

        DoubleTapTriggered?.Invoke(this, new DoubleTapTriggeredEventArgs(category, files, isMenuAlreadyOpen: false));
    }

    private static bool IsForegroundExplorerOrDesktop()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        var buffer = new StringBuilder(256);
        int length = GetClassName(hwnd, buffer, buffer.Capacity);
        if (length <= 0)
        {
            return false;
        }

        string className = buffer.ToString();
        return className is "CabinetWClass" or "ExploreWClass" or "Progman" or "WorkerW";
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
}
