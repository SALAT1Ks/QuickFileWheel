using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuickFileWheel.Core;
using QuickFileWheel.Services;

namespace QuickFileWheel.ViewModels;

/// <summary>
/// ViewModel driving the integrated Settings panel inside the Flyout window.
/// </summary>
public partial class SettingsViewModel : ObservableObject
{
    private readonly SettingsService _settingsService;
    private readonly EngineLocator _engineLocator;
    private readonly ContextMenuRegistrar _contextMenuRegistrar;
    private readonly StartupRegistrar _startupRegistrar;
    private readonly GlobalHotkeyService _hotkeyService;
    private readonly DoubleTapHotkeyService? _doubleTapHotkeyService;

    private bool _suppressPersistence;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveAlongsideSource))]
    private bool _useCustomOutputDirectory;

    [ObservableProperty]
    private string _customOutputDirectory = string.Empty;

    [ObservableProperty]
    private bool _isPandocAvailable;

    [ObservableProperty]
    private string _pandocStatusText = "Проверка…";

    [ObservableProperty]
    private bool _isPdfToDocxEngineAvailable;

    [ObservableProperty]
    private string _pdfToDocxStatusText = "Проверка…";

    [ObservableProperty]
    private bool _isFfmpegAvailable;

    [ObservableProperty]
    private string _ffmpegStatusText = "Проверка…";

    [ObservableProperty]
    private string _toolsDirectoryPath;

    [ObservableProperty]
    private bool _isContextMenuEnabled;

    [ObservableProperty]
    private bool _isStartupEnabled;

    [ObservableProperty]
    private string _hotkeyDisplay = "Alt + Q";

    [ObservableProperty]
    private bool _isCapturingHotkey;

    [ObservableProperty]
    private bool _isDoubleTapHotkeyEnabled = true;

    [ObservableProperty]
    private string? _statusError;

    [ObservableProperty]
    private string? _statusInfo;

    public SettingsViewModel(
        SettingsService settingsService,
        EngineLocator engineLocator,
        ContextMenuRegistrar contextMenuRegistrar,
        StartupRegistrar startupRegistrar,
        GlobalHotkeyService hotkeyService,
        DoubleTapHotkeyService? doubleTapHotkeyService = null)
    {
        _settingsService = settingsService;
        _engineLocator = engineLocator;
        _contextMenuRegistrar = contextMenuRegistrar;
        _startupRegistrar = startupRegistrar;
        _hotkeyService = hotkeyService;
        _doubleTapHotkeyService = doubleTapHotkeyService;

        _toolsDirectoryPath = _engineLocator.ToolsDirectory;

        LoadFromSystemState();
    }

    public bool SaveAlongsideSource
    {
        get => !UseCustomOutputDirectory;
        set
        {
            if (value)
            {
                UseCustomOutputDirectory = false;
            }
        }
    }

    public Action<bool>? ModalDialogStateChanged { get; set; }

    public void LoadFromSystemState()
    {
        _suppressPersistence = true;
        try
        {
            UseCustomOutputDirectory = _settingsService.Current.UseCustomOutputDirectory;
            CustomOutputDirectory = _settingsService.Current.CustomOutputDirectory;
            HotkeyDisplay = GlobalHotkeyService.FormatHotkey(
                _settingsService.Current.HotkeyModifiers,
                _settingsService.Current.HotkeyVirtualKey);
            IsDoubleTapHotkeyEnabled = _settingsService.Current.DoubleTapHotkeyEnabled;

            IsContextMenuEnabled = _contextMenuRegistrar.IsRegistered();
            IsStartupEnabled = _startupRegistrar.IsEnabled();
            RefreshEngineStatus();
        }
        finally
        {
            _suppressPersistence = false;
        }
    }

    partial void OnUseCustomOutputDirectoryChanged(bool value)
    {
        if (_suppressPersistence) return;
        _settingsService.Current.UseCustomOutputDirectory = value;
        _settingsService.Save();
        StatusError = null;
    }

    partial void OnCustomOutputDirectoryChanged(string value)
    {
        if (_suppressPersistence) return;
        _settingsService.Current.CustomOutputDirectory = value;
        _settingsService.Save();
    }

    partial void OnIsContextMenuEnabledChanged(bool value)
    {
        if (_suppressPersistence) return;
        try
        {
            _contextMenuRegistrar.SetRegistered(value);
            StatusError = null;
            StatusInfo = value ? "Пункт добавлен в меню ПКМ." : "Пункт удалён из меню ПКМ.";
        }
        catch (Exception ex)
        {
            StatusError = $"Ошибка реестра меню ПКМ: {ex.Message}";
            _suppressPersistence = true;
            IsContextMenuEnabled = _contextMenuRegistrar.IsRegistered();
            _suppressPersistence = false;
        }
    }

    partial void OnIsStartupEnabledChanged(bool value)
    {
        if (_suppressPersistence) return;
        try
        {
            _startupRegistrar.SetEnabled(value);
            StatusError = null;
            StatusInfo = value ? "Автозапуск с Windows включён." : "Автозапуск с Windows отключён.";
        }
        catch (Exception ex)
        {
            StatusError = $"Ошибка автозапуска: {ex.Message}";
            _suppressPersistence = true;
            IsStartupEnabled = _startupRegistrar.IsEnabled();
            _suppressPersistence = false;
        }
    }

    partial void OnIsDoubleTapHotkeyEnabledChanged(bool value)
    {
        if (_suppressPersistence) return;
        try
        {
            _doubleTapHotkeyService?.SetEnabled(value);
            _settingsService.Current.DoubleTapHotkeyEnabled = value;
            _settingsService.Save();
            StatusError = null;
            StatusInfo = value
                ? "Вызов меню двойным Shift / Ctrl / Alt включён."
                : "Вызов меню двойным Shift / Ctrl / Alt отключён.";
        }
        catch (Exception ex)
        {
            StatusError = $"Ошибка переключения хука: {ex.Message}";
            _suppressPersistence = true;
            IsDoubleTapHotkeyEnabled = _doubleTapHotkeyService?.IsEnabled ?? false;
            _settingsService.Current.DoubleTapHotkeyEnabled = IsDoubleTapHotkeyEnabled;
            _settingsService.Save();
            _suppressPersistence = false;
        }
    }

    [RelayCommand]
    public void RefreshEngineStatus()
    {
        string? pandocPath = _engineLocator.FindExecutable("pandoc.exe");
        IsPandocAvailable = pandocPath is not null;
        PandocStatusText = pandocPath is not null
            ? $"pandoc.exe найден: {pandocPath}"
            : "pandoc.exe не найден (положите в ./tools/ или установите)";

        bool hasWordCom = Type.GetTypeFromProgID("Word.Application") is not null;
        string? sofficePath = _engineLocator.FindLibreOffice();

        if (hasWordCom)
        {
            IsPdfToDocxEngineAvailable = true;
            PdfToDocxStatusText = "PDF → DOCX: Microsoft Word COM";
        }
        else if (sofficePath is not null)
        {
            IsPdfToDocxEngineAvailable = true;
            PdfToDocxStatusText = $"PDF → DOCX: LibreOffice ({sofficePath})";
        }
        else if (pandocPath is not null)
        {
            IsPdfToDocxEngineAvailable = true;
            PdfToDocxStatusText = "PDF → DOCX: PdfPig + pandoc.exe";
        }
        else
        {
            IsPdfToDocxEngineAvailable = false;
            PdfToDocxStatusText = "PDF → DOCX: нужен Word, LibreOffice или pandoc.exe";
        }

        string? ffmpegPath = _engineLocator.FindExecutable("ffmpeg.exe");
        IsFfmpegAvailable = ffmpegPath is not null;
        FfmpegStatusText = ffmpegPath is not null
            ? $"ffmpeg.exe найден: {ffmpegPath}"
            : "ffmpeg.exe не найден (положите в ./tools/ или выполните: winget install Gyan.FFmpeg)";
    }

    [RelayCommand]
    private void OpenToolsFolder()
    {
        try
        {
            Directory.CreateDirectory(ToolsDirectoryPath);
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{ToolsDirectoryPath}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            StatusError = $"Не удалось открыть папку tools: {ex.Message}";
        }
    }

    [RelayCommand]
    private void BrowseOutputDirectory()
    {
        ModalDialogStateChanged?.Invoke(true);
        try
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "Выберите папку сохранения по умолчанию",
                Multiselect = false
            };

            if (!string.IsNullOrWhiteSpace(CustomOutputDirectory) && Directory.Exists(CustomOutputDirectory))
            {
                dialog.InitialDirectory = CustomOutputDirectory;
            }

            if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
            {
                CustomOutputDirectory = dialog.FolderName;
                UseCustomOutputDirectory = true;
                StatusError = null;
            }
        }
        finally
        {
            ModalDialogStateChanged?.Invoke(false);
        }
    }

    [RelayCommand]
    private void ToggleHotkeyCapture()
    {
        StatusError = null;
        StatusInfo = null;
        IsCapturingHotkey = !IsCapturingHotkey;
    }

    [RelayCommand]
    private void ResetDefaultHotkey()
    {
        IsCapturingHotkey = false;
        ApplyCapturedHotkey(GlobalHotkeyService.DefaultModifiers, GlobalHotkeyService.DefaultVirtualKey);
    }

    public bool ApplyCapturedHotkey(uint modifiers, uint virtualKey)
    {
        IsCapturingHotkey = false;

        if (!_hotkeyService.RegisterHotkey(modifiers, virtualKey))
        {
            StatusError = _hotkeyService.LastError ?? "Не удалось зарегистрировать выбранный хоткей.";
            StatusInfo = null;
            return false;
        }

        _settingsService.Current.HotkeyModifiers = modifiers;
        _settingsService.Current.HotkeyVirtualKey = virtualKey;
        _settingsService.Save();

        HotkeyDisplay = GlobalHotkeyService.FormatHotkey(modifiers, virtualKey);
        StatusError = null;
        StatusInfo = $"Хоткей обновлён: {HotkeyDisplay}";
        return true;
    }

    public void CancelHotkeyCapture()
    {
        IsCapturingHotkey = false;
    }
}
