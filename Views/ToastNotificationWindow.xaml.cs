using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace QuickFileWheel.Views;

/// <summary>
/// Non-activating bottom-right Windows 11 style toast notification displaying progress,
/// completion status, error messages, and an "Open in folder" action button.
/// </summary>
public partial class ToastNotificationWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const double ScreenMargin = 14.0;

    private static readonly Brush RunningBadgeBg = CreateFrozenBrush(Color.FromArgb(0x33, 0x60, 0xCD, 0xFF));
    private static readonly Brush RunningBadgeFg = CreateFrozenBrush(Color.FromRgb(0x60, 0xCD, 0xFF));
    private static readonly Brush SuccessBadgeBg = CreateFrozenBrush(Color.FromArgb(0x33, 0x4C, 0xC3, 0x8A));
    private static readonly Brush SuccessBadgeFg = CreateFrozenBrush(Color.FromRgb(0x4C, 0xC3, 0x8A));
    private static readonly Brush ErrorBadgeBg = CreateFrozenBrush(Color.FromArgb(0x33, 0xF1, 0x6A, 0x6A));
    private static readonly Brush ErrorBadgeFg = CreateFrozenBrush(Color.FromRgb(0xF1, 0x6A, 0x6A));
    private static readonly Brush CancelledBadgeBg = CreateFrozenBrush(Color.FromArgb(0x33, 0xE5, 0xA9, 0x3B));
    private static readonly Brush CancelledBadgeFg = CreateFrozenBrush(Color.FromRgb(0xE5, 0xA9, 0x3B));

    private readonly DispatcherTimer _autoCloseTimer;
    private string? _outputFilePath;
    private bool _canAutoClose;
    private bool _isClosing;
    private bool _isClosed;

    public ToastNotificationWindow()
    {
        InitializeComponent();

        _autoCloseTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(4)
        };
        _autoCloseTimer.Tick += OnAutoCloseTick;

        Opacity = 0;
        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) =>
        {
            PositionBottomRight();
            AnimateOpacity(1.0, TimeSpan.FromMilliseconds(160));
        };
        Closing += (_, _) =>
        {
            _isClosing = true;
            _autoCloseTimer.Stop();
        };
        Closed += (_, _) =>
        {
            _isClosing = true;
            _isClosed = true;
            _autoCloseTimer.Stop();
        };
        SizeChanged += (_, _) => PositionBottomRight();
        MouseEnter += OnMouseEnterToast;
        MouseLeave += OnMouseLeaveToast;
    }

    public event EventHandler? CancelRequested;
    public bool IsClosed => _isClosed;

    public void ShowRunning(string title, string message, bool isIndeterminate = true, bool allowCancel = false)
    {
        EnsureOnUiThread(() =>
        {
            _canAutoClose = false;
            _outputFilePath = null;
            _autoCloseTimer.Stop();
            CancelFadeOut();

            StatusBadge.Background = RunningBadgeBg;
            StatusIconText.Foreground = RunningBadgeFg;
            StatusIconText.Text = "↻";

            TitleText.Text = title;
            MessageText.Text = message;

            OperationProgressBar.IsIndeterminate = isIndeterminate;
            OperationProgressBar.Value = 0;
            OperationProgressBar.Visibility = Visibility.Visible;

            OpenFolderButton.Visibility = Visibility.Collapsed;
            CancelOperationButton.Content = "Отмена";
            CancelOperationButton.IsEnabled = true;
            CancelOperationButton.Visibility = allowCancel ? Visibility.Visible : Visibility.Collapsed;
            ActionPanel.Visibility = allowCancel ? Visibility.Visible : Visibility.Collapsed;

            EnsureShown();
        });
    }

    public void ReportProgress(double progress0To1)
    {
        if (_isClosing)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosing || OperationProgressBar.Visibility != Visibility.Visible)
            {
                return;
            }

            OperationProgressBar.IsIndeterminate = false;
            OperationProgressBar.Value = Math.Clamp(progress0To1, 0.0, 1.0) * 100.0;
        });
    }

    public void ShowSuccess(string title, string message, string? outputFilePath = null)
    {
        EnsureOnUiThread(() =>
        {
            _outputFilePath = outputFilePath;
            _canAutoClose = true;
            CancelFadeOut();

            StatusBadge.Background = SuccessBadgeBg;
            StatusIconText.Foreground = SuccessBadgeFg;
            StatusIconText.Text = "✓";

            TitleText.Text = title;
            MessageText.Text = message;

            OperationProgressBar.Visibility = Visibility.Collapsed;

            bool canOpenFolder = !string.IsNullOrWhiteSpace(outputFilePath) &&
                                 (File.Exists(outputFilePath) || Directory.Exists(outputFilePath));
            CancelOperationButton.Visibility = Visibility.Collapsed;
            OpenFolderButton.Visibility = canOpenFolder ? Visibility.Visible : Visibility.Collapsed;
            ActionPanel.Visibility = canOpenFolder ? Visibility.Visible : Visibility.Collapsed;

            EnsureShown();
            RestartAutoCloseTimerIfNotHovered();
        });
    }

    public void ShowError(string title, string message)
    {
        EnsureOnUiThread(() =>
        {
            _outputFilePath = null;
            _canAutoClose = true;
            CancelFadeOut();

            StatusBadge.Background = ErrorBadgeBg;
            StatusIconText.Foreground = ErrorBadgeFg;
            StatusIconText.Text = "!";

            TitleText.Text = title;
            MessageText.Text = message;

            OperationProgressBar.Visibility = Visibility.Collapsed;
            OpenFolderButton.Visibility = Visibility.Collapsed;
            CancelOperationButton.Visibility = Visibility.Collapsed;
            ActionPanel.Visibility = Visibility.Collapsed;

            EnsureShown();
            RestartAutoCloseTimerIfNotHovered();
        });
    }

    public void ShowCancelled(string title = "Операция отменена", string message = "Выполнение прервано пользователем.")
    {
        EnsureOnUiThread(() =>
        {
            _outputFilePath = null;
            _canAutoClose = true;
            CancelFadeOut();

            StatusBadge.Background = CancelledBadgeBg;
            StatusIconText.Foreground = CancelledBadgeFg;
            StatusIconText.Text = "■";

            TitleText.Text = title;
            MessageText.Text = message;

            OperationProgressBar.Visibility = Visibility.Collapsed;
            OpenFolderButton.Visibility = Visibility.Collapsed;
            CancelOperationButton.Visibility = Visibility.Collapsed;
            ActionPanel.Visibility = Visibility.Collapsed;

            EnsureShown();
            RestartAutoCloseTimerIfNotHovered();
        });
    }

    public void DismissImmediately()
    {
        _autoCloseTimer.Stop();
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

    private void EnsureShown()
    {
        if (!IsVisible && !_isClosing && !_isClosed)
        {
            Show();
        }

        PositionBottomRight();
    }

    private void PositionBottomRight()
    {
        if (!IsLoaded)
        {
            return;
        }

        Rect workArea = SystemParameters.WorkArea;
        double width = ActualWidth > 0 ? ActualWidth : Width;
        double height = ActualHeight > 0 ? ActualHeight : 100.0;

        Left = workArea.Right - width - ScreenMargin;
        Top = workArea.Bottom - height - ScreenMargin;
    }

    private void RestartAutoCloseTimerIfNotHovered()
    {
        _autoCloseTimer.Stop();
        if (_canAutoClose && !IsMouseOver)
        {
            _autoCloseTimer.Start();
        }
    }

    private void OnMouseEnterToast(object sender, MouseEventArgs e)
    {
        _autoCloseTimer.Stop();
        CancelFadeOut();
    }

    private void OnMouseLeaveToast(object sender, MouseEventArgs e)
    {
        RestartAutoCloseTimerIfNotHovered();
    }

    private void OnAutoCloseTick(object? sender, EventArgs e)
    {
        _autoCloseTimer.Stop();
        if (IsMouseOver)
        {
            return;
        }

        FadeOutAndClose();
    }

    private void FadeOutAndClose()
    {
        if (_isClosing || _isClosed)
        {
            return;
        }

        var anim = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        anim.Completed += (_, _) =>
        {
            if (!_isClosing && !_isClosed && _canAutoClose)
            {
                DismissImmediately();
            }
        };
        BeginAnimation(OpacityProperty, anim);
    }

    private void CancelFadeOut()
    {
        BeginAnimation(OpacityProperty, null);
        Opacity = 1.0;
    }

    private void AnimateOpacity(double target, TimeSpan duration)
    {
        var anim = new DoubleAnimation(target, duration)
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        BeginAnimation(OpacityProperty, anim);
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        DismissImmediately();
    }

    private void OnCancelOperationClicked(object sender, RoutedEventArgs e)
    {
        CancelOperationButton.IsEnabled = false;
        CancelOperationButton.Content = "Отмена…";
        CancelRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnOpenFolderClicked(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_outputFilePath))
        {
            return;
        }

        try
        {
            string fullPath = Path.GetFullPath(_outputFilePath);
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{fullPath}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ShowError("Не удалось открыть папку", ex.Message);
            return;
        }

        DismissImmediately();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (PresentationSource.FromVisual(this) is HwndSource source)
        {
            int exStyle = GetWindowLong(source.Handle, GwlExStyle);
            SetWindowLong(source.Handle, GwlExStyle, exStyle | WsExToolWindow | WsExNoActivate);
        }
    }

    private void EnsureOnUiThread(Action action)
    {
        if (Dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.Invoke(action);
        }
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}
