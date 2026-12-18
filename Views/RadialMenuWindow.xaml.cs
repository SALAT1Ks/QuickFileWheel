using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using QuickFileWheel.Core;
using QuickFileWheel.Models;
using QuickFileWheel.ViewModels;

namespace QuickFileWheel.Views;

/// <summary>
/// Frameless transparent radial overlay centered directly under the mouse cursor.
/// </summary>
public partial class RadialMenuWindow : Window
{
    private const double WheelMarginLeft = 16.0;
    private const double WheelMarginTop = 16.0;
    private const uint MonitorDefaultToNearest = 2;
    private const uint MdtEffectiveDpi = 0;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    private readonly RadialMenuViewModel _viewModel;
    private NativePoint _targetCursorPx;
    private bool _ignoreInitialAltUntilRelease;
    private bool _isClosing;
    private bool _isClosed;

    public RadialMenuWindow(RadialMenuViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = _viewModel;

        InitializeComponent();

        WheelControl.SectorClicked += OnWheelSectorClicked;
        WheelControl.CenterClicked += OnWheelCenterClicked;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Deactivated += OnDeactivated;
        Closing += (_, _) => _isClosing = true;
        Closed += (_, _) =>
        {
            _isClosing = true;
            _isClosed = true;
        };
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewKeyUp += OnPreviewKeyUp;
    }

    public event EventHandler<IFileConverter>? ActionSelected;

    public void OpenAtCursor(
        IReadOnlyList<FileItem> files,
        bool forceDemoMode = false,
        ActionCategory initialCategory = ActionCategory.Convert)
    {
        _isClosing = false;
        _viewModel.Initialize(files, forceDemoMode, initialCategory);

        // If Alt is still physically held from the global hotkey (Alt+Q), ignore it until released.
        _ignoreInitialAltUntilRelease = Keyboard.IsKeyDown(Key.LeftAlt) || Keyboard.IsKeyDown(Key.RightAlt);

        GetCursorPos(out _targetCursorPx);
        (double scaleX, double scaleY) = GetDpiScaleForPoint(_targetCursorPx);

        double wheelCenterOffsetX = WheelMarginLeft + (WheelControl.OuterBackdropRadius + 2.0);
        double wheelCenterOffsetY = WheelMarginTop + (WheelControl.OuterBackdropRadius + 2.0);

        Left = (_targetCursorPx.X / scaleX) - wheelCenterOffsetX;
        Top = (_targetCursorPx.Y / scaleY) - wheelCenterOffsetY;

        Show();
        Activate();
        Focus();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        AlignCenterToCursorPhysicalPixels();

        if (PresentationSource.FromVisual(this) is HwndSource hwndSource)
        {
            SetForegroundWindow(hwndSource.Handle);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AlignCenterToCursorPhysicalPixels();
        WheelControl.UpdateHoverFromMouse();
    }

    private void AlignCenterToCursorPhysicalPixels()
    {
        if (PresentationSource.FromVisual(this) is not HwndSource hwndSource)
        {
            return;
        }

        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        Point wheelCenter = IsLoaded && WheelControl.ActualWidth > 0 && WheelControl.ActualHeight > 0
            ? WheelControl.TranslatePoint(new Point(WheelControl.ActualWidth * 0.5, WheelControl.ActualHeight * 0.5), this)
            : new Point(
                WheelMarginLeft + (WheelControl.OuterBackdropRadius + 2.0),
                WheelMarginTop + (WheelControl.OuterBackdropRadius + 2.0));

        int targetPxX = _targetCursorPx.X - (int)Math.Round(wheelCenter.X * dpi.DpiScaleX);
        int targetPxY = _targetCursorPx.Y - (int)Math.Round(wheelCenter.Y * dpi.DpiScaleY);

        if (TryGetMonitorWorkArea(_targetCursorPx, out NativeRect workArea))
        {
            double dipWidth = ActualWidth > 0
                ? ActualWidth
                : (DesiredSize.Width > 0 ? DesiredSize.Width : 380.0);
            double dipHeight = ActualHeight > 0
                ? ActualHeight
                : (DesiredSize.Height > 0 ? DesiredSize.Height : 444.0);

            int widthPx = (int)Math.Ceiling(dipWidth * dpi.DpiScaleX);
            int heightPx = (int)Math.Ceiling(dipHeight * dpi.DpiScaleY);
            const int screenEdgeMarginPx = 8;

            (targetPxX, targetPxY) = ClampWindowPositionToBounds(
                targetPxX,
                targetPxY,
                widthPx,
                heightPx,
                workArea.Left,
                workArea.Top,
                workArea.Right,
                workArea.Bottom,
                screenEdgeMarginPx);
        }

        SetWindowPos(
            hwndSource.Handle,
            IntPtr.Zero,
            targetPxX,
            targetPxY,
            0,
            0,
            SwpNoSize | SwpNoZOrder | SwpNoActivate);
    }

    public static (int X, int Y) ClampWindowPositionToBounds(
        int targetX,
        int targetY,
        int widthPx,
        int heightPx,
        int boundsLeft,
        int boundsTop,
        int boundsRight,
        int boundsBottom,
        int marginPx = 8)
    {
        int minX = boundsLeft + marginPx;
        int maxX = boundsRight - widthPx - marginPx;
        int clampedX = maxX >= minX
            ? Math.Clamp(targetX, minX, maxX)
            : boundsLeft + Math.Max(0, ((boundsRight - boundsLeft) - widthPx) / 2);

        int minY = boundsTop + marginPx;
        int maxY = boundsBottom - heightPx - marginPx;
        int clampedY = maxY >= minY
            ? Math.Clamp(targetY, minY, maxY)
            : boundsTop + Math.Max(0, ((boundsBottom - boundsTop) - heightPx) / 2);

        return (clampedX, clampedY);
    }

    private static bool TryGetMonitorWorkArea(NativePoint point, out NativeRect workArea)
    {
        IntPtr monitor = MonitorFromPoint(point, MonitorDefaultToNearest);
        if (monitor != IntPtr.Zero)
        {
            var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                workArea = info.rcWork;
                return true;
            }
        }

        workArea = default;
        return false;
    }

    private void OnWheelSectorClicked(object? sender, IFileConverter converter)
    {
        CloseSafely();
        ActionSelected?.Invoke(this, converter);
    }

    private void OnWheelCenterClicked(object? sender, EventArgs e)
    {
        CloseSafely();
    }

    private void OnModeButtonClicked(object sender, RoutedEventArgs e)
    {
        WheelControl.UpdateHoverFromMouse();
    }

    public void SwitchCategory(ActionCategory category)
    {
        if (_isClosing || _isClosed)
        {
            return;
        }

        _viewModel.SelectCategoryCommand.Execute(category);
        WheelControl.UpdateHoverFromMouse();
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        CloseSafely();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseSafely();
            return;
        }

        if (e.Key is Key.LeftShift or Key.RightShift)
        {
            if (!e.IsRepeat)
            {
                _viewModel.SelectCategoryCommand.Execute(ActionCategory.Convert);
                WheelControl.UpdateHoverFromMouse();
            }

            e.Handled = true;
            return;
        }

        if (e.Key is Key.LeftCtrl or Key.RightCtrl)
        {
            if (!e.IsRepeat)
            {
                _viewModel.SelectCategoryCommand.Execute(ActionCategory.Tools);
                WheelControl.UpdateHoverFromMouse();
            }

            e.Handled = true;
            return;
        }

        if ((e.Key == Key.System && e.SystemKey is Key.LeftAlt or Key.RightAlt) ||
            e.Key is Key.LeftAlt or Key.RightAlt)
        {
            if (!_ignoreInitialAltUntilRelease && !e.IsRepeat)
            {
                _viewModel.SelectCategoryCommand.Execute(ActionCategory.Actions);
                WheelControl.UpdateHoverFromMouse();
            }

            e.Handled = true;
        }
    }

    private void OnPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if ((e.Key == Key.System && e.SystemKey is Key.LeftAlt or Key.RightAlt) ||
            e.Key is Key.LeftAlt or Key.RightAlt)
        {
            _ignoreInitialAltUntilRelease = false;
            e.Handled = true;
        }
    }

    public void CloseSafely()
    {
        if (_isClosing || _isClosed)
        {
            return;
        }

        _isClosing = true;
        try
        {
            Close();
        }
        catch (InvalidOperationException)
        {
            // Window is already closing or closed.
        }
    }

    private static (double ScaleX, double ScaleY) GetDpiScaleForPoint(NativePoint point)
    {
        IntPtr monitor = MonitorFromPoint(point, MonitorDefaultToNearest);
        if (monitor != IntPtr.Zero && GetDpiForMonitor(monitor, MdtEffectiveDpi, out uint dpiX, out uint dpiY) == 0)
        {
            return (dpiX / 96.0, dpiY / 96.0);
        }

        return (1.0, 1.0);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int cbSize;
        public NativeRect rcMonitor;
        public NativeRect rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(NativePoint pt, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, uint dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
}
