using System.IO;
using System.Windows;
using System.Windows.Threading;
using QuickFileWheel.Converters;
using QuickFileWheel.Core;
using QuickFileWheel.Models;
using QuickFileWheel.Services;
using QuickFileWheel.ViewModels;
using QuickFileWheel.Views;

namespace QuickFileWheel;

/// <summary>
/// Application entry point: initializes tray hosting, persisted settings, global hotkey,
/// single-instance IPC batching, Explorer selection, radial menu, and BatteryHub flyout.
/// </summary>
public partial class App : Application
{
    private SingleInstanceService? _singleInstanceService;
    private SettingsService? _settingsService;
    private GlobalHotkeyService? _hotkeyService;
    private DoubleTapHotkeyService? _doubleTapHotkeyService;
    private ExplorerSelectionService? _selectionService;
    private Lazy<ActionResolver>? _actionResolver;
    private OutputPathService? _outputPathService;
    private EngineLocator? _engineLocator;
    private ContextMenuRegistrar? _contextMenuRegistrar;
    private StartupRegistrar? _startupRegistrar;
    private MemoryTrimmer? _memoryTrimmer;

    private TrayHostWindow? _trayHostWindow;
    private RadialMenuWindow? _activeRadialMenu;
    private FlyoutWindow? _flyoutWindow;
    private DispatcherTimer? _flyoutUnloadTimer;
    private ToastNotificationWindow? _activeToast;
    private CancellationTokenSource? _activeRadialOperationCts;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        _singleInstanceService = new SingleInstanceService();
        if (!_singleInstanceService.TryAcquirePrimaryInstance())
        {
            _singleInstanceService.NotifyPrimaryInstance(e.Args);
            _singleInstanceService.Dispose();
            _singleInstanceService = null;
            Shutdown();
            return;
        }

        _settingsService = new SettingsService();
        _outputPathService = new OutputPathService();
        _engineLocator = new EngineLocator();
        _contextMenuRegistrar = new ContextMenuRegistrar();
        _startupRegistrar = new StartupRegistrar();
        _selectionService = new ExplorerSelectionService();
        _memoryTrimmer = new MemoryTrimmer();
        _actionResolver = new Lazy<ActionResolver>(
            () => ConverterCatalog.CreateResolver(_outputPathService, _engineLocator),
            LazyThreadSafetyMode.ExecutionAndPublication);

        _hotkeyService = new GlobalHotkeyService();
        _hotkeyService.HotkeyPressed += OnGlobalHotkeyPressed;
        if (!_hotkeyService.RegisterHotkey(
                _settingsService.Current.HotkeyModifiers,
                _settingsService.Current.HotkeyVirtualKey))
        {
            ToastNotificationWindow toast = AcquireToast();
            toast.ShowError(
                $"Хоткей {_hotkeyService.CurrentDisplayString} не зарегистрирован",
                _hotkeyService.LastError ?? "Сочетание клавиш уже используется другим приложением.");
        }

        _doubleTapHotkeyService = new DoubleTapHotkeyService(
            Dispatcher,
            _selectionService,
            () => _activeRadialMenu is not null);
        _doubleTapHotkeyService.DoubleTapTriggered += OnDoubleTapHotkeyTriggered;

        if (_settingsService.Current.DoubleTapHotkeyEnabled)
        {
            try
            {
                _doubleTapHotkeyService.SetEnabled(true);
            }
            catch (Exception ex)
            {
                ToastNotificationWindow toast = AcquireToast();
                toast.ShowError("Двойной тап модификаторов недоступен", ex.Message);
            }
        }

        _trayHostWindow = new TrayHostWindow();
        _trayHostWindow.ToggleFlyoutRequested += (_, _) => ToggleFlyoutFromTray();
        _trayHostWindow.OpenRadialMenuRequested += (_, _) => OpenRadialMenu(forceDemoMode: true);
        _trayHostWindow.OpenFlyoutRequested += (_, _) => OpenFlyout(openSettings: false);
        _trayHostWindow.OpenSettingsRequested += (_, _) => OpenFlyout(openSettings: true);
        _trayHostWindow.ExitRequested += (_, _) => ShutdownApplication();
        _trayHostWindow.Show();

        _singleInstanceService.FilesBatchReceived += OnIpcFilesBatchReceived;
        _singleInstanceService.PingReceived += OnIpcPingReceived;
        _singleInstanceService.EnqueueStartupArgs(e.Args);

        _memoryTrimmer.ScheduleTrim(3000);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        CleanupResources();
        base.OnExit(e);
    }

    private void OnIpcFilesBatchReceived(object? sender, IReadOnlyList<string> paths)
    {
        Dispatcher.BeginInvoke(() =>
        {
            List<FileItem> items = paths
                .Where(p => File.Exists(p) || Directory.Exists(p))
                .Select(FileItem.FromPath)
                .ToList();

            if (items.Count > 0)
            {
                OpenRadialMenuWithFiles(items, forceDemoMode: false);
            }
        });
    }

    private void OnIpcPingReceived(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            string hotkey = _hotkeyService?.CurrentDisplayString ?? "Alt + Q";
            ToastNotificationWindow toast = AcquireToast();
            toast.ShowSuccess(
                "QuickFileWheel уже запущен в трее",
                $"Нажмите {hotkey} поверх Проводника или кликните по значку в трее.");
        });
    }

    private void OnDoubleTapHotkeyTriggered(object? sender, DoubleTapTriggeredEventArgs e)
    {
        if (_activeRadialMenu is not null)
        {
            _activeRadialMenu.SwitchCategory(e.Category);
            return;
        }

        if (e.Files.Count == 0)
        {
            return;
        }

        OpenRadialMenuWithFiles(e.Files, forceDemoMode: false, initialCategory: e.Category);
    }

    private void OnGlobalHotkeyPressed(object? sender, EventArgs e)
    {
        if (_activeRadialMenu is not null)
        {
            _activeRadialMenu.CloseSafely();
            _activeRadialMenu = null;
            return;
        }

        OpenRadialMenu(forceDemoMode: false);
    }

    private void OpenRadialMenu(bool forceDemoMode, ActionCategory initialCategory = ActionCategory.Convert)
    {
        if (_selectionService is null)
        {
            return;
        }

        IReadOnlyList<FileItem> files = forceDemoMode
            ? Array.Empty<FileItem>()
            : _selectionService.GetActiveExplorerSelection();

        OpenRadialMenuWithFiles(files, forceDemoMode, initialCategory);
    }

    private void OpenRadialMenuWithFiles(
        IReadOnlyList<FileItem> files,
        bool forceDemoMode,
        ActionCategory initialCategory = ActionCategory.Convert)
    {
        if (_actionResolver is null)
        {
            return;
        }

        if (_activeRadialMenu is not null)
        {
            _activeRadialMenu.CloseSafely();
            _activeRadialMenu = null;
        }

        var viewModel = new RadialMenuViewModel(_actionResolver.Value);
        var window = new RadialMenuWindow(viewModel);

        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_activeRadialMenu, window))
            {
                _activeRadialMenu = null;
            }

            _memoryTrimmer?.ScheduleTrim();
        };

        window.ActionSelected += async (_, converter) =>
        {
            await HandleRadialActionAsync(converter, files, isDemoMode: forceDemoMode || files.Count == 0);
        };

        _activeRadialMenu = window;
        window.OpenAtCursor(files, forceDemoMode, initialCategory);
    }

    private async Task HandleRadialActionAsync(
        IFileConverter converter,
        IReadOnlyList<FileItem> files,
        bool isDemoMode)
    {
        if (converter.RequiresInteractiveUi)
        {
            OpenFlyout(openSettings: false, preloadFiles: isDemoMode ? Array.Empty<FileItem>() : files);
            return;
        }

        ToastNotificationWindow toast = AcquireToast();

        if (isDemoMode || files.Count == 0)
        {
            toast.ShowSuccess(
                $"Демо-режим: {converter.ShortLabel}",
                $"Выбрано «{converter.Description}». Выделите файлы в Проводнике и нажмите {_hotkeyService?.CurrentDisplayString ?? "Alt + Q"}.");
            return;
        }

        string runningSummary = files.Count == 1
            ? $"Обработка {files[0].Name}…"
            : $"Обработка файлов: {files.Count}…";

        _activeRadialOperationCts?.Cancel();
        using var cts = new CancellationTokenSource();
        _activeRadialOperationCts = cts;

        toast.ShowRunning($"Выполняется: {converter.ShortLabel}", runningSummary, isIndeterminate: files.Count <= 1, allowCancel: true);
        var progress = new Progress<double>(value => toast.ReportProgress(value));

        EventHandler cancelHandler = (_, _) => cts.Cancel();
        toast.CancelRequested += cancelHandler;

        try
        {
            ConversionOptions options = _settingsService?.BuildConversionOptions() ?? ConversionOptions.Default;
            ConversionResult result = await converter.ExecuteAsync(files, options, progress, cts.Token);

            if (cts.IsCancellationRequested || result.IsCancelled)
            {
                if (toast.IsClosed)
                {
                    toast = AcquireToast();
                }
                toast.ShowCancelled("Операция отменена", $"{converter.ShortLabel}: выполнение прервано пользователем.");
                return;
            }

            if (toast.IsClosed)
            {
                toast = AcquireToast();
            }

            if (result.Success)
            {
                string? primaryOutput = result.OutputPaths.FirstOrDefault();
                toast.ShowSuccess($"Готово: {converter.ShortLabel}", result.Message, primaryOutput);
            }
            else
            {
                toast.ShowError($"Ошибка: {converter.ShortLabel}", result.Message);
            }
        }
        catch (OperationCanceledException)
        {
            if (toast.IsClosed)
            {
                toast = AcquireToast();
            }
            toast.ShowCancelled("Операция отменена", $"{converter.ShortLabel}: выполнение прервано пользователем.");
        }
        catch (Exception ex)
        {
            if (toast.IsClosed)
            {
                toast = AcquireToast();
            }
            toast.ShowError($"Ошибка: {converter.ShortLabel}", ex.Message);
        }
        finally
        {
            toast.CancelRequested -= cancelHandler;
            if (ReferenceEquals(_activeRadialOperationCts, cts))
            {
                _activeRadialOperationCts = null;
            }

            _memoryTrimmer?.ScheduleTrim();
        }
    }

    private void ToggleFlyoutFromTray()
    {
        FlyoutWindow flyout = EnsureFlyoutWindow();
        if (flyout.IsVisible)
        {
            flyout.HideSafely();
            return;
        }

        // Prevent immediate reopen if clicking the tray icon just triggered Deactivated on an unpinned flyout.
        if ((DateTime.UtcNow - flyout.LastDeactivatedUtc).TotalMilliseconds < 280)
        {
            return;
        }

        flyout.ShowAtTray(openSettings: false);
    }

    private void OpenFlyout(bool openSettings, IEnumerable<FileItem>? preloadFiles = null)
    {
        FlyoutWindow flyout = EnsureFlyoutWindow();
        flyout.ShowAtTray(openSettings, preloadFiles);
    }

    private FlyoutWindow EnsureFlyoutWindow()
    {
        if (_flyoutWindow is not null)
        {
            CancelIdleFlyoutUnload();
            return _flyoutWindow;
        }

        var settingsVm = new SettingsViewModel(
            _settingsService!,
            _engineLocator!,
            _contextMenuRegistrar!,
            _startupRegistrar!,
            _hotkeyService!,
            _doubleTapHotkeyService);

        var flyoutVm = new FlyoutViewModel(
            _actionResolver!.Value,
            _outputPathService!,
            _settingsService!,
            settingsVm);

        void OnFlyoutActionCompleted(object? sender, (IFileConverter Converter, ConversionResult Result) args)
        {
            ToastNotificationWindow toast = AcquireToast();
            if (args.Result.IsCancelled)
            {
                toast.ShowCancelled(
                    "Операция отменена",
                    $"{args.Converter.ShortLabel}: выполнение прервано пользователем.");
            }
            else if (args.Result.Success)
            {
                toast.ShowSuccess(
                    $"Готово: {args.Converter.ShortLabel}",
                    args.Result.Message,
                    args.Result.OutputPaths.FirstOrDefault());
            }
            else
            {
                toast.ShowError($"Ошибка: {args.Converter.ShortLabel}", args.Result.Message);
            }

            _memoryTrimmer?.ScheduleTrim();
        }

        flyoutVm.ActionCompleted += OnFlyoutActionCompleted;

        var flyout = new FlyoutWindow(flyoutVm);
        flyout.IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                CancelIdleFlyoutUnload();
            }
            else
            {
                _memoryTrimmer?.ScheduleTrim();
                ScheduleIdleFlyoutUnload(flyout);
            }
        };

        flyout.Closed += (_, _) => flyoutVm.ActionCompleted -= OnFlyoutActionCompleted;

        _flyoutWindow = flyout;
        return _flyoutWindow;
    }

    private void ScheduleIdleFlyoutUnload(FlyoutWindow target)
    {
        CancelIdleFlyoutUnload();

        var timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(20)
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (ReferenceEquals(_flyoutUnloadTimer, timer))
            {
                _flyoutUnloadTimer = null;
            }

            if (ReferenceEquals(_flyoutWindow, target) &&
                !target.IsVisible &&
                !target.ViewModel.IsPinned &&
                !target.ViewModel.IsBusy &&
                !target.ViewModel.HasFiles)
            {
                _flyoutWindow.CloseForShutdown();
                _flyoutWindow = null;
                _memoryTrimmer?.ScheduleTrim(500);
            }
        };

        _flyoutUnloadTimer = timer;
        timer.Start();
    }

    private void CancelIdleFlyoutUnload()
    {
        if (_flyoutUnloadTimer is not null)
        {
            _flyoutUnloadTimer.Stop();
            _flyoutUnloadTimer = null;
        }
    }

    private ToastNotificationWindow AcquireToast()
    {
        if (_activeToast is not null)
        {
            _activeToast.DismissImmediately();
            _activeToast = null;
        }

        var toast = new ToastNotificationWindow();
        toast.Closed += (_, _) =>
        {
            if (ReferenceEquals(_activeToast, toast))
            {
                _activeToast = null;
            }
        };

        _activeToast = toast;
        return toast;
    }

    private void ShutdownApplication()
    {
        CleanupResources();
        Shutdown();
    }

    private void CleanupResources()
    {
        _activeRadialOperationCts?.Cancel();
        if (_flyoutWindow?.ViewModel.CancelOperationCommand.CanExecute(null) == true)
        {
            _flyoutWindow.ViewModel.CancelOperationCommand.Execute(null);
        }

        _activeRadialMenu?.CloseSafely();
        _activeRadialMenu = null;

        CancelIdleFlyoutUnload();
        _flyoutWindow?.CloseForShutdown();
        _flyoutWindow = null;

        _memoryTrimmer?.Dispose();
        _memoryTrimmer = null;

        _activeToast?.DismissImmediately();
        _activeToast = null;

        if (_hotkeyService is not null)
        {
            _hotkeyService.HotkeyPressed -= OnGlobalHotkeyPressed;
            _hotkeyService.Dispose();
            _hotkeyService = null;
        }

        if (_doubleTapHotkeyService is not null)
        {
            _doubleTapHotkeyService.DoubleTapTriggered -= OnDoubleTapHotkeyTriggered;
            _doubleTapHotkeyService.Dispose();
            _doubleTapHotkeyService = null;
        }

        if (_trayHostWindow is not null)
        {
            _trayHostWindow.Dispose();
            _trayHostWindow = null;
        }

        _singleInstanceService?.Dispose();
        _singleInstanceService = null;
    }

    private void OnDispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        ToastNotificationWindow toast = AcquireToast();
        toast.ShowError("Непредвиденная ошибка", e.Exception.Message);
    }
}
