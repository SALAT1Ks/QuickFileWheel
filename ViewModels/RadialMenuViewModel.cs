using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QuickFileWheel.Core;
using QuickFileWheel.Models;

namespace QuickFileWheel.ViewModels;

/// <summary>
/// ViewModel driving <see cref="Views.RadialMenuWindow"/>: tracks selected files, active category, and resolved sectors.
/// </summary>
public partial class RadialMenuViewModel : ObservableObject
{
    private readonly ActionResolver _actionResolver;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConvertSelected))]
    [NotifyPropertyChangedFor(nameof(IsToolsSelected))]
    [NotifyPropertyChangedFor(nameof(IsActionsSelected))]
    private ActionCategory _activeCategory = ActionCategory.Convert;

    [ObservableProperty]
    private IReadOnlyList<IFileConverter> _activeConverters = Array.Empty<IFileConverter>();

    [ObservableProperty]
    private IReadOnlyList<FileItem> _files = Array.Empty<FileItem>();

    [ObservableProperty]
    private bool _isDemoMode;

    [ObservableProperty]
    private string _centerFallbackTitle = "Демо-режим";

    [ObservableProperty]
    private string _centerFallbackDescription = "Отмена";

    public RadialMenuViewModel(ActionResolver actionResolver)
    {
        _actionResolver = actionResolver ?? throw new ArgumentNullException(nameof(actionResolver));
    }

    public bool IsConvertSelected => ActiveCategory == ActionCategory.Convert;
    public bool IsToolsSelected => ActiveCategory == ActionCategory.Tools;
    public bool IsActionsSelected => ActiveCategory == ActionCategory.Actions;

    public void Initialize(
        IReadOnlyList<FileItem> files,
        bool forceDemoMode = false,
        ActionCategory initialCategory = ActionCategory.Convert)
    {
        Files = files;
        IsDemoMode = forceDemoMode || files.Count == 0;
        ActiveCategory = initialCategory;

        UpdateCenterFallback();
        RefreshConverters();
    }

    [RelayCommand]
    private void SelectCategory(ActionCategory category)
    {
        if (ActiveCategory == category && ActiveConverters.Count > 0)
        {
            return;
        }

        ActiveCategory = category;
        RefreshConverters();
    }

    private void RefreshConverters()
    {
        ActiveConverters = _actionResolver.Resolve(Files, ActiveCategory, IsDemoMode);
        UpdateCenterFallback();
    }

    private void UpdateCenterFallback()
    {
        if (ActiveConverters.Count == 0)
        {
            CenterFallbackTitle = "Нет действий";
            CenterFallbackDescription = "Смените режим";
            return;
        }

        if (IsDemoMode)
        {
            CenterFallbackTitle = "Демо-режим";
            CenterFallbackDescription = "Отмена";
            return;
        }

        CenterFallbackTitle = FormatFileCount(Files.Count);
        CenterFallbackDescription = "Отмена";
    }

    private static string FormatFileCount(int count)
    {
        int mod100 = count % 100;
        int mod10 = count % 10;

        string noun = (mod100 is >= 11 and <= 14)
            ? "файлов"
            : mod10 switch
            {
                1 => "файл",
                2 or 3 or 4 => "файла",
                _ => "файлов"
            };

        return $"{count} {noun}";
    }
}
