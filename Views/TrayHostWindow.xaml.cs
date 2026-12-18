using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace QuickFileWheel.Views;

/// <summary>
/// Invisible tool-window hosting the WPF-UI NotifyIcon so the tray icon has a valid PresentationSource
/// while keeping the app completely hidden from the taskbar and Alt+Tab.
/// </summary>
public partial class TrayHostWindow : Window, IDisposable
{
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;

    private bool _disposed;

    public TrayHostWindow()
    {
        InitializeComponent();
        TrayNotifyIcon.Icon = CreateWheelTrayIcon();

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
    }

    public event EventHandler? ToggleFlyoutRequested;
    public event EventHandler? OpenRadialMenuRequested;
    public event EventHandler? OpenFlyoutRequested;
    public event EventHandler? OpenSettingsRequested;
    public event EventHandler? ExitRequested;

    private void OnTrayNotifyIconLeftClick(Wpf.Ui.Tray.Controls.NotifyIcon sender, RoutedEventArgs e) =>
        ToggleFlyoutRequested?.Invoke(this, EventArgs.Empty);

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (PresentationSource.FromVisual(this) is HwndSource source)
        {
            int exStyle = GetWindowLong(source.Handle, GwlExStyle);
            SetWindowLong(source.Handle, GwlExStyle, exStyle | WsExToolWindow | WsExNoActivate);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!TrayNotifyIcon.IsRegistered)
        {
            TrayNotifyIcon.Register();
        }
    }

    private void OnOpenRadialMenuClick(object sender, RoutedEventArgs e) =>
        OpenRadialMenuRequested?.Invoke(this, EventArgs.Empty);

    private void OnOpenFlyoutClick(object sender, RoutedEventArgs e) =>
        OpenFlyoutRequested?.Invoke(this, EventArgs.Empty);

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e) =>
        OpenSettingsRequested?.Invoke(this, EventArgs.Empty);

    private void OnExitClick(object sender, RoutedEventArgs e) =>
        ExitRequested?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (TrayNotifyIcon.IsRegistered)
        {
            TrayNotifyIcon.Unregister();
        }

        TrayNotifyIcon.Dispose();
        Close();
    }

    private static BitmapSource CreateWheelTrayIcon()
    {
        const int size = 32;
        var visual = new DrawingVisual();

        using (DrawingContext dc = visual.RenderOpen())
        {
            Point center = new(size / 2.0, size / 2.0);

            var bgBrush = new SolidColorBrush(Color.FromRgb(0x2B, 0x2B, 0x2E));
            var ringPen = new Pen(new SolidColorBrush(Color.FromRgb(0xE6, 0xE6, 0xE6)), 4.5);
            var activePen = new Pen(new SolidColorBrush(Color.FromRgb(0xA6, 0xA5, 0xA1)), 4.5);
            var centerBrush = new SolidColorBrush(Color.FromRgb(0xF0, 0xF0, 0xF0));

            dc.DrawEllipse(bgBrush, null, center, 15.0, 15.0);
            dc.DrawEllipse(null, ringPen, center, 10.5, 10.5);

            // Highlight top arc visually echoing the radial wheel aesthetic.
            var topArc = new StreamGeometry();
            using (var ctx = topArc.Open())
            {
                ctx.BeginFigure(new Point(8.5, 8.5), false, false);
                ctx.ArcTo(new Point(23.5, 8.5), new Size(10.5, 10.5), 0, false, SweepDirection.Clockwise, true, false);
            }
            topArc.Freeze();
            dc.DrawGeometry(null, activePen, topArc);

            dc.DrawEllipse(centerBrush, null, center, 3.4, 3.4);
        }

        var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}
