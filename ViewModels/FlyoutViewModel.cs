using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuickFileWheel.Core;
using QuickFileWheel.Models;
using QuickFileWheel.Services;

namespace QuickFileWheel.ViewModels;

public sealed record FlyoutActionItem(
    IFileConverter Converter,
    string ShortLabel,
    string Description,
    string CategoryLabel);

/// <summary>
/// ViewModel driving the BatteryHub-style Tray Flyout: drag-drop file queue,
/// manual item reordering, editable smart output filename, and resolved actions.
/// </summary>
public partial class FlyoutViewModel : ObservableObject
{
    private readonly ActionResolver _actionResolver;
    private readonly OutputPathService _outputPathService;
    private readonly SettingsService _settingsService;

    private bool _resultNameEditedManually;
    private bool _suppressResultNameTrack;
    private CancellationTokenSource? _activeOperationCts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFiles))]
    private int _fileCount;

    [ObservableProperty]
    private bool _isSettingsOpen;

    [ObservableProperty]
    private bool _isPinned;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelOperationCommand))]
    private bool _isCancelling;

    [ObservableProperty]
    private double _progressValue;

    [ObservableProperty]
    private bool _isProgressIndeterminate;

    [ObservableProperty]
    private string _resultFileName = string.Empty;

    [ObservableProperty]
    private bool _showResultNameEditor;

    [ObservableProperty]
    private string _statusText = "Перетащите файлы или добавьте их для склейки и конвертации";

    public FlyoutViewModel(
        ActionResolver actionResolver,
        OutputPathService outputPathService,
        SettingsService settingsService,
        SettingsViewModel settingsViewModel)
    {
        _actionResolver = actionResolver;
        _outputPathService = outputPathService;
        _settingsService = settingsService;
        Settings = settingsViewModel;
    }

    public SettingsViewModel Settings { get; }
    public ObservableCollection<FileItem> Files { get; } = [];
    public ObservableCollection<FlyoutActionItem> AvailableActions { get; } = [];

    public bool HasFiles => FileCount > 0;

    public event EventHandler<(IFileConverter Converter, ConversionResult Result)>? ActionCompleted;
    public Action<bool>? ModalDialogStateChanged { get; set; }

    public void LoadFiles(IEnumerable<FileItem> items, bool replaceExisting = true)
    {
        if (replaceExisting)
        {
            Files.Clear();
            _resultNameEditedManually = false;
        }

        AddFileItemsInternal(items);
    }

    public void AddPaths(IEnumerable<string> paths)
    {
        var items = new List<FileItem>();
        foreach (string rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }

            if (File.Exists(rawPath) || Directory.Exists(rawPath))
            {
                items.Add(FileItem.FromPath(rawPath));
            }
        }

        AddFileItemsInternal(items);
    }

    private void AddFileItemsInternal(IEnumerable<FileItem> items)
    {
        var existingPaths = new HashSet<string>(Files.Select(f => f.FullPath), StringComparer.OrdinalIgnoreCase);
        bool anyAdded = false;

        foreach (FileItem item in items)
        {
            if (existingPaths.Add(item.FullPath))
            {
                Files.Add(item);
                anyAdded = true;
            }
        }

        if (anyAdded || Files.Count == 0)
        {
            RefreshStateAfterQueueChange();
        }
    }

    [RelayCommand]
    private void AddFilesFromDialog()
    {
        ModalDialogStateChanged?.Invoke(true);
        try
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Выберите файлы для QuickFileWheel",
                Multiselect = true
            };

            if (dialog.ShowDialog() == true && dialog.FileNames.Length > 0)
            {
                AddPaths(dialog.FileNames);
            }
        }
        finally
        {
            ModalDialogStateChanged?.Invoke(false);
        }
    }

    [RelayCommand]
    private void ClearFiles()
    {
        Files.Clear();
        _resultNameEditedManually = false;
        RefreshStateAfterQueueChange();
    }

    [RelayCommand]
    private void RemoveFile(FileItem? item)
    {
        if (item is null) return;
        if (Files.Remove(item))
        {
            if (Files.Count == 0)
            {
                _resultNameEditedManually = false;
            }
            RefreshStateAfterQueueChange();
        }
    }

    [RelayCommand]
    private void MoveFileUp(FileItem? item)
    {
        if (item is null) return;
        int index = Files.IndexOf(item);
        if (index > 0)
        {
            MoveFile(index, index - 1);
        }
    }

    [RelayCommand]
    private void MoveFileDown(FileItem? item)
    {
        if (item is null) return;
        int index = Files.IndexOf(item);
        if (index >= 0 && index < Files.Count - 1)
        {
            MoveFile(index, index + 1);
        }
    }

    public void MoveFile(int oldIndex, int newIndex)
    {
        if (oldIndex < 0 || oldIndex >= Files.Count || newIndex < 0 || newIndex >= Files.Count || oldIndex == newIndex)
        {
            return;
        }

        Files.Move(oldIndex, newIndex);
        RefreshStateAfterQueueChange();
    }

    [RelayCommand]
    private void ToggleSettings()
    {
        IsSettingsOpen = !IsSettingsOpen;
        if (IsSettingsOpen)
        {
            Settings.RefreshEngineStatus();
        }
        else
        {
            Settings.CancelHotkeyCapture();
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancelOperation))]
    private void CancelOperation()
    {
        if (IsCancelling || _activeOperationCts is null)
        {
            return;
        }

        IsCancelling = true;
        StatusText = "Отмена операции…";
        _activeOperationCts.Cancel();
    }

    private bool CanCancelOperation() => IsBusy && !IsCancelling;

    partial void OnIsBusyChanged(bool value)
    {
        CancelOperationCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private async Task ExecuteActionAsync(FlyoutActionItem? actionItem)
    {
        if (actionItem is null || IsBusy || Files.Count == 0)
        {
            return;
        }

        IFileConverter converter = actionItem.Converter;
        List<FileItem> snapshot = Files.ToList();

        using var cts = new CancellationTokenSource();
        _activeOperationCts = cts;
        IsCancelling = false;
        IsBusy = true;
        IsProgressIndeterminate = snapshot.Count <= 1;
        ProgressValue = 0;
        StatusText = $"Выполняется: {converter.Description}…";

        var progress = new Progress<double>(p =>
        {
            IsProgressIndeterminate = false;
            ProgressValue = Math.Clamp(p, 0.0, 1.0) * 100.0;
        });

        string? customName = ShowResultNameEditor && !string.IsNullOrWhiteSpace(ResultFileName)
            ? ResultFileName
            : null;
        ConversionOptions options = _settingsService.BuildConversionOptions(customName);

        ConversionResult result;
        try
        {
            result = await converter.ExecuteAsync(snapshot, options, progress, cts.Token);
        }
        catch (OperationCanceledException)
        {
            result = ConversionResult.Cancelled("Операция отменена.");
        }
        catch (Exception ex)
        {
            result = ConversionResult.Fail(ex.Message, ex);
        }
        finally
        {
            _activeOperationCts = null;
            IsCancelling = false;
            IsBusy = false;
            IsProgressIndeterminate = false;
            ProgressValue = 0;
        }

        StatusText = result.IsCancelled
            ? "Операция отменена."
            : (result.Success ? result.Message : $"Ошибка: {result.Message}");
        ActionCompleted?.Invoke(this, (converter, result));
    }

    partial void OnResultFileNameChanged(string value)
    {
        if (!_suppressResultNameTrack)
        {
            _resultNameEditedManually = !string.IsNullOrWhiteSpace(value);
        }
    }

    private void RefreshStateAfterQueueChange()
    {
        FileCount = Files.Count;
        AvailableActions.Clear();

        if (Files.Count == 0)
        {
            ShowResultNameEditor = false;
            _suppressResultNameTrack = true;
            ResultFileName = string.Empty;
            _suppressResultNameTrack = false;
            StatusText = "Перетащите файлы или добавьте их для склейки и конвертации";
            return;
        }

        List<FileItem> snapshot = Files.ToList();
        ActionCategory[] categories = [ActionCategory.Tools, ActionCategory.Convert, ActionCategory.Actions];

        foreach (ActionCategory category in categories)
        {
            string catLabel = category.ToString();
            foreach (IFileConverter converter in _actionResolver.Resolve(snapshot, category, isDemoMode: false))
            {
                if (converter.RequiresInteractiveUi)
                {
                    continue;
                }

                AvailableActions.Add(new FlyoutActionItem(
                    converter,
                    converter.ShortLabel,
                    converter.Description,
                    catLabel));
            }
        }

        bool hasMergeOrArchive = AvailableActions.Any(a =>
            a.Converter.Id is "tools.merge_pdf" or "convert.images_to_pdf" or "tools.zip" or "tools.merge_video");
        ShowResultNameEditor = hasMergeOrArchive;

        if (!_resultNameEditedManually)
        {
            string suggestedExt = AvailableActions.Any(a => a.Converter.Id is "tools.merge_pdf" or "convert.images_to_pdf")
                ? ".pdf"
                : (AvailableActions.Any(a => a.Converter.Id == "tools.merge_video") ? ".mp4" : ".zip");

            _suppressResultNameTrack = true;
            ResultFileName = _outputPathService.BuildMergedBaseName(snapshot, suggestedExt);
            _suppressResultNameTrack = false;
        }

        StatusText = $"Файлов в очереди: {Files.Count}";
    }
}
