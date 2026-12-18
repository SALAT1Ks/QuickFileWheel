using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using QuickFileWheel.Models;
using QuickFileWheel.Services;
using QuickFileWheel.ViewModels;

namespace QuickFileWheel.Views;

/// <summary>
/// Windows 11 / BatteryHub-style tray flyout supporting drag-and-drop file ingestion,
/// drag-and-drop reordering, auto-hide on focus loss, and integrated settings.
/// </summary>
public partial class FlyoutWindow : Window
{
    private const string ReorderDataFormat = "QuickFileWheel_ReorderFileItem";
    private const double ScreenMargin = 12.0;
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;

    private static readonly Brush DefaultDropBorderBrush = CreateFrozenBrush(Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF));
    private static readonly Brush ActiveDropBorderBrush = CreateFrozenBrush(Color.FromArgb(0x99, 0x60, 0xCD, 0xFF));
    private static readonly Brush DefaultDropBgBrush = CreateFrozenBrush(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF));
    private static readonly Brush ActiveDropBgBrush = CreateFrozenBrush(Color.FromArgb(0x24, 0x60, 0xCD, 0xFF));

    private Point _dragStartPoint;
    private FileItem? _draggedItem;
    private bool _isModalDialogOpen;
    private bool _isHiding;
    private bool _allowRealClose;

    public FlyoutWindow(FlyoutViewModel viewModel)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = ViewModel;

        ViewModel.ModalDialogStateChanged = SetModalDialogOpen;
        ViewModel.Settings.ModalDialogStateChanged = SetModalDialogOpen;

        InitializeComponent();

        SourceInitialized += OnSourceInitialized;
        Deactivated += OnWindowDeactivated;
        Closing += OnWindowClosing;
        PreviewKeyDown += OnWindowPreviewKeyDown;
    }

    public FlyoutViewModel ViewModel { get; }
    public DateTime LastDeactivatedUtc { get; private set; } = DateTime.MinValue;

    public void ShowAtTray(bool openSettings = false, IEnumerable<FileItem>? preloadFiles = null)
    {
        _isHiding = false;

        if (preloadFiles is not null)
        {
            ViewModel.LoadFiles(preloadFiles, replaceExisting: true);
        }

        ViewModel.IsSettingsOpen = openSettings;
        if (openSettings)
        {
            ViewModel.Settings.LoadFromSystemState();
        }

        PositionBottomRight();
        Opacity = 0.0;

        if (!IsVisible)
        {
            Show();
        }

        Activate();
        Focus();

        var fadeIn = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        BeginAnimation(OpacityProperty, fadeIn);
    }

    public void HideSafely()
    {
        if (_isHiding || !IsVisible)
        {
            return;
        }

        _isHiding = true;
        ViewModel.Settings.CancelHotkeyCapture();
        Hide();
    }

    public void CloseForShutdown()
    {
        _allowRealClose = true;
        Close();
    }

    private void SetModalDialogOpen(bool isOpen)
    {
        _isModalDialogOpen = isOpen;
        if (!isOpen && IsVisible)
        {
            Activate();
        }
    }

    private void PositionBottomRight()
    {
        Rect workArea = SystemParameters.WorkArea;
        Left = workArea.Right - Width - ScreenMargin;
        Top = workArea.Bottom - Height - ScreenMargin;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (PresentationSource.FromVisual(this) is HwndSource source)
        {
            int exStyle = GetWindowLong(source.Handle, GwlExStyle);
            SetWindowLong(source.Handle, GwlExStyle, exStyle | WsExToolWindow);
        }
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        LastDeactivatedUtc = DateTime.UtcNow;

        if (!ViewModel.IsPinned && !ViewModel.IsBusy && !_isModalDialogOpen && !_isHiding)
        {
            HideSafely();
        }
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowRealClose)
        {
            e.Cancel = true;
            HideSafely();
        }
    }

    private void OnCloseButtonClicked(object sender, RoutedEventArgs e)
    {
        HideSafely();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel.IsSettingsOpen && ViewModel.Settings.IsCapturingHotkey)
        {
            if (e.Key == Key.Escape)
            {
                ViewModel.Settings.CancelHotkeyCapture();
                e.Handled = true;
                return;
            }

            if (GlobalHotkeyService.TryConvertWpfKey(e.Key, e.SystemKey, Keyboard.Modifiers, out uint mod, out uint vk))
            {
                ViewModel.Settings.ApplyCapturedHotkey(mod, vk);
            }

            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && !ViewModel.IsPinned && !ViewModel.IsBusy)
        {
            HideSafely();
            e.Handled = true;
        }
    }

    private void OnExternalDragEnter(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            DropZoneBorder.BorderBrush = ActiveDropBorderBrush;
            DropZoneBorder.Background = ActiveDropBgBrush;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }

        e.Handled = true;
    }

    private void OnExternalDragLeave(object sender, DragEventArgs e)
    {
        ResetDropZoneHighlight();
    }

    private void OnExternalDrop(object sender, DragEventArgs e)
    {
        ResetDropZoneHighlight();

        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
        {
            ViewModel.AddPaths(paths);
        }

        e.Handled = true;
    }

    private void ResetDropZoneHighlight()
    {
        DropZoneBorder.BorderBrush = DefaultDropBorderBrush;
        DropZoneBorder.Background = DefaultDropBgBrush;
    }

    private void OnFileListPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep && FindVisualAncestor<Button>(dep) is not null)
        {
            _draggedItem = null;
            return;
        }

        _dragStartPoint = e.GetPosition(FileListBox);
        ListBoxItem? listBoxItem = e.OriginalSource is DependencyObject src
            ? FindVisualAncestor<ListBoxItem>(src)
            : null;
        _draggedItem = listBoxItem?.DataContext as FileItem;
    }

    private void OnFileListPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _draggedItem is null)
        {
            return;
        }

        Point currentPos = e.GetPosition(FileListBox);
        if (Math.Abs(currentPos.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(currentPos.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        FileItem itemToDrag = _draggedItem;
        _draggedItem = null;

        var data = new DataObject(ReorderDataFormat, itemToDrag);
        DragDrop.DoDragDrop(FileListBox, data, DragDropEffects.Move);
    }

    private void OnFileListDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(ReorderDataFormat))
        {
            e.Effects = DragDropEffects.Move;
        }
        else if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }

        e.Handled = true;
    }

    private void OnFileListDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(ReorderDataFormat) is FileItem sourceItem)
        {
            int oldIndex = ViewModel.Files.IndexOf(sourceItem);
            if (oldIndex >= 0)
            {
                int targetIndex = GetDropTargetIndex(e.GetPosition(FileListBox));
                if (targetIndex >= 0 && targetIndex != oldIndex)
                {
                    ViewModel.MoveFile(oldIndex, targetIndex);
                }
            }

            e.Handled = true;
            return;
        }

        if (e.Data.GetData(DataFormats.FileDrop) is string[] droppedPaths && droppedPaths.Length > 0)
        {
            ViewModel.AddPaths(droppedPaths);
            e.Handled = true;
        }
    }

    private int GetDropTargetIndex(Point position)
    {
        HitTestResult? hit = VisualTreeHelper.HitTest(FileListBox, position);
        if (hit?.VisualHit is DependencyObject hitObj)
        {
            ListBoxItem? targetRow = FindVisualAncestor<ListBoxItem>(hitObj);
            if (targetRow?.DataContext is FileItem targetItem)
            {
                int idx = ViewModel.Files.IndexOf(targetItem);
                if (idx >= 0)
                {
                    return idx;
                }
            }
        }

        return ViewModel.Files.Count - 1;
    }

    private static T? FindVisualAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match)
            {
                return match;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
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
