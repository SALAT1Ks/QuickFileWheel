using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace QuickFileWheel.Services;

/// <summary>
/// Registers and re-registers a system-wide global hotkey on a dedicated message-only HWND.
/// </summary>
public sealed class GlobalHotkeyService : IDisposable
{
    public const uint ModAlt = 0x0001;
    public const uint ModControl = 0x0002;
    public const uint ModShift = 0x0004;
    public const uint ModWin = 0x0008;
    public const uint DefaultModifiers = ModAlt;
    public const uint DefaultVirtualKey = 0x51; // Q

    private const int WmHotkey = 0x0312;
    private const uint ModNoRepeat = 0x4000;
    private static readonly IntPtr HwndMessage = new(-3);

    private readonly int _hotkeyId = 0x5146; // 'QF'
    private HwndSource? _hwndSource;
    private bool _disposed;

    public event EventHandler? HotkeyPressed;

    public bool IsRegistered { get; private set; }
    public uint CurrentModifiers { get; private set; } = DefaultModifiers;
    public uint CurrentVirtualKey { get; private set; } = DefaultVirtualKey;
    public string CurrentDisplayString => FormatHotkey(CurrentModifiers, CurrentVirtualKey);
    public string? LastError { get; private set; }

    public bool RegisterDefaultHotkey() => RegisterHotkey(DefaultModifiers, DefaultVirtualKey);

    public bool RegisterHotkey(uint modifiers, uint virtualKey)
    {
        ThrowIfDisposed();

        if (_hwndSource is null)
        {
            var parameters = new HwndSourceParameters("QuickFileWheelHotkeySink")
            {
                Width = 0,
                Height = 0,
                PositionX = 0,
                PositionY = 0,
                WindowStyle = 0,
                ParentWindow = HwndMessage
            };

            _hwndSource = new HwndSource(parameters);
            _hwndSource.AddHook(WndProc);
        }

        bool hadPrevious = IsRegistered;
        uint prevModifiers = CurrentModifiers;
        uint prevVk = CurrentVirtualKey;

        if (IsRegistered)
        {
            UnregisterHotKey(_hwndSource.Handle, _hotkeyId);
            IsRegistered = false;
        }

        uint cleanModifiers = modifiers & (ModAlt | ModControl | ModShift | ModWin);
        bool registered = RegisterHotKey(_hwndSource.Handle, _hotkeyId, cleanModifiers | ModNoRepeat, virtualKey);
        if (!registered)
        {
            int errorCode = Marshal.GetLastWin32Error();
            string label = FormatHotkey(cleanModifiers, virtualKey);
            LastError = $"Не удалось зарегистрировать {label} (код Win32: {errorCode}).";

            // Restore the previous working hotkey if re-registration fails.
            if (hadPrevious && (prevModifiers != cleanModifiers || prevVk != virtualKey))
            {
                if (RegisterHotKey(_hwndSource.Handle, _hotkeyId, prevModifiers | ModNoRepeat, prevVk))
                {
                    CurrentModifiers = prevModifiers;
                    CurrentVirtualKey = prevVk;
                    IsRegistered = true;
                }
            }

            return false;
        }

        CurrentModifiers = cleanModifiers;
        CurrentVirtualKey = virtualKey;
        LastError = null;
        IsRegistered = true;
        return true;
    }

    public static string FormatHotkey(uint modifiers, uint virtualKey)
    {
        var parts = new List<string>(4);
        if ((modifiers & ModControl) != 0) parts.Add("Ctrl");
        if ((modifiers & ModAlt) != 0) parts.Add("Alt");
        if ((modifiers & ModShift) != 0) parts.Add("Shift");
        if ((modifiers & ModWin) != 0) parts.Add("Win");

        Key key = KeyInterop.KeyFromVirtualKey((int)virtualKey);
        string keyName = key switch
        {
            >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
            Key.OemQuestion => "/",
            Key.OemPeriod => ".",
            Key.OemComma => ",",
            Key.OemMinus => "-",
            Key.OemPlus => "+",
            Key.OemTilde => "`",
            _ => key.ToString()
        };

        parts.Add(keyName);
        return string.Join(" + ", parts);
    }

    public static bool TryConvertWpfKey(Key rawKey, Key systemKey, ModifierKeys wpfModifiers, out uint win32Modifiers, out uint virtualKey)
    {
        win32Modifiers = 0;
        virtualKey = 0;

        Key key = rawKey == Key.System ? systemKey : rawKey;
        if (key is Key.None or Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin
            or Key.Escape or Key.Tab or Key.Return or Key.CapsLock)
        {
            return false;
        }

        if ((wpfModifiers & ModifierKeys.Control) != 0) win32Modifiers |= ModControl;
        if ((wpfModifiers & ModifierKeys.Alt) != 0) win32Modifiers |= ModAlt;
        if ((wpfModifiers & ModifierKeys.Shift) != 0) win32Modifiers |= ModShift;
        if ((wpfModifiers & ModifierKeys.Windows) != 0) win32Modifiers |= ModWin;

        if (win32Modifiers == 0)
        {
            return false;
        }

        int vk = KeyInterop.VirtualKeyFromKey(key);
        if (vk <= 0)
        {
            return false;
        }

        virtualKey = (uint)vk;
        return true;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == _hotkeyId)
        {
            handled = true;
            HotkeyPressed?.Invoke(this, EventArgs.Empty);
        }

        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_hwndSource is not null)
        {
            if (IsRegistered)
            {
                UnregisterHotKey(_hwndSource.Handle, _hotkeyId);
                IsRegistered = false;
            }

            _hwndSource.RemoveHook(WndProc);
            _hwndSource.Dispose();
            _hwndSource = null;
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
