using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WpfApp1.Models;
using WpfApp1.Services;
using WpfApp1.Views;

namespace WpfApp1.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly DataStore _dataStore;
    private readonly Action<string> _reportSaveFailure;
    private readonly DispatcherTimer _saveTimer;
    private readonly Dictionary<string, ObservableCollection<LaunchItemViewModel>> _itemsByCategory = [];
    private AppData _data;
    private bool _saveFailureReported;

    public MainViewModel()
        : this(new DataStore(), syncStartupState: true)
    {
    }

    public MainViewModel(
        DataStore dataStore,
        bool syncStartupState = true,
        Action<string>? reportSaveFailure = null)
    {
        _dataStore = dataStore ?? throw new ArgumentNullException(nameof(dataStore));
        _reportSaveFailure = reportSaveFailure ?? (message => DialogHelper.ShowWarning(message, "保存失败"));
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _saveTimer.Tick += (_, _) => Save();

        _data = _dataStore.Load();
        LoadCategories();
        LoadItems();
        if (syncStartupState)
        {
            SyncStartupState();
        }
    }

    public AppSettings Settings => _data.Settings;

    [ObservableProperty]
    private ObservableCollection<CategoryViewModel> _categories = [];

    [ObservableProperty]
    private CategoryViewModel? _selectedCategory;

    [ObservableProperty]
    private ObservableCollection<LaunchItemViewModel> _filteredItems = [];

    [ObservableProperty]
    private LaunchItemViewModel? _selectedItem;

    [ObservableProperty]
    private bool _isExpanded = true;

    public bool ShowEdgeCollapsedIndicator =>
        !IsExpanded && Settings.EnableEdgeSnap && Settings.SnapEdge != SnapEdge.None;

    public System.Windows.HorizontalAlignment CollapsedStripAlignment =>
        Settings.SnapEdge == SnapEdge.Left
            ? System.Windows.HorizontalAlignment.Left
            : System.Windows.HorizontalAlignment.Right;

    public bool IsShortcutCategory => SelectedCategory?.Type == CategoryType.Shortcut;

    public bool IsNoteCategory => SelectedCategory?.Type == CategoryType.Note;

    public string NoteText
    {
        get => SelectedCategory?.Model.NoteText ?? string.Empty;
        set
        {
            if (SelectedCategory == null || SelectedCategory.Model.NoteText == value)
            {
                return;
            }

            SelectedCategory.Model.NoteText = value;
            ScheduleSave();
            OnPropertyChanged();
        }
    }

    partial void OnSelectedCategoryChanged(CategoryViewModel? value)
    {
        FlushPendingSave();
        RefreshFilteredItems();
        OnPropertyChanged(nameof(IsShortcutCategory));
        OnPropertyChanged(nameof(IsNoteCategory));
        OnPropertyChanged(nameof(NoteText));
        AddItemsCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsExpandedChanged(bool value)
    {
        Settings.IsExpanded = value;
        Save();
        OnPropertyChanged(nameof(ShowEdgeCollapsedIndicator));
        ExpansionChanged?.Invoke(value);
    }

    public void NotifySnapStateChanged()
    {
        OnPropertyChanged(nameof(ShowEdgeCollapsedIndicator));
        OnPropertyChanged(nameof(CollapsedStripAlignment));
    }

    public event Action<bool>? ExpansionChanged;

    private void LoadCategories()
    {
        Categories = new ObservableCollection<CategoryViewModel>(
            _data.Categories.OrderBy(c => c.SortOrder).Select(c => new CategoryViewModel(c)));

        SelectedCategory = Categories.FirstOrDefault();
    }

    private void LoadItems()
    {
        RefreshFilteredItems();
    }

    private void RefreshFilteredItems()
    {
        var categoryId = SelectedCategory?.Id;
        if (categoryId == null)
        {
            FilteredItems = [];
            return;
        }

        if (!_itemsByCategory.TryGetValue(categoryId, out var items))
        {
            items = new ObservableCollection<LaunchItemViewModel>(
                _data.Items
                    .Where(i => i.CategoryId == categoryId)
                    .OrderBy(i => i.SortOrder)
                    .Select(i => new LaunchItemViewModel(i)));
            _itemsByCategory[categoryId] = items;
        }

        FilteredItems = items;
    }

    [RelayCommand]
    private void OpenItem(LaunchItemViewModel? item)
    {
        if (item == null)
        {
            return;
        }

        LaunchService.Open(item.Model);
    }

    [RelayCommand(CanExecute = nameof(CanAddItems))]
    private void AddItems()
    {
        var dialog = new AddItemsDialog();
        if (DialogHelper.ShowDialog(dialog) == true)
        {
            foreach (var path in dialog.SelectedPaths)
            {
                AddItemFromPath(path);
            }
        }
    }

    private bool CanAddItems() => IsShortcutCategory;

    public void EditLaunchItem(LaunchItemViewModel item) => EditItem(item);

    public void DeleteLaunchItem(LaunchItemViewModel item) => DeleteItem(item);

    public void RenameCategoryItem(CategoryViewModel category) => RenameCategory(category);

    public void DeleteCategoryItem(CategoryViewModel category) => DeleteCategory(category);

    public void MoveCategoryItem(CategoryViewModel category, int delta)
    {
        var index = Categories.IndexOf(category);
        var newIndex = index + delta;

        if (index < 0 || newIndex < 0 || newIndex >= Categories.Count)
        {
            return;
        }

        Categories.Move(index, newIndex);

        for (var i = 0; i < Categories.Count; i++)
        {
            Categories[i].Model.SortOrder = i;
        }

        Save();
    }

    public void AddItemFromPath(string path, int insertIndex = -1)
    {
        if (SelectedCategory?.Type != CategoryType.Shortcut)
        {
            return;
        }

        if (_data.Items.Any(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        var item = LaunchService.CreateFromPath(path, SelectedCategory.Id);
        _data.Items.Add(item);

        if (insertIndex < 0 || insertIndex > FilteredItems.Count)
        {
            insertIndex = FilteredItems.Count;
        }

        FilteredItems.Insert(insertIndex, new LaunchItemViewModel(item));
        ApplySortOrders(FilteredItems);
        Save();
    }

    public void MoveItem(string itemId, int insertIndex)
    {
        if (SelectedCategory?.Type != CategoryType.Shortcut)
        {
            return;
        }

        var list = FilteredItems;
        var oldIndex = -1;
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i].Id == itemId)
            {
                oldIndex = i;
                break;
            }
        }

        if (oldIndex < 0)
        {
            return;
        }

        if (insertIndex < 0)
        {
            insertIndex = 0;
        }

        if (insertIndex > list.Count)
        {
            insertIndex = list.Count;
        }

        if (oldIndex < insertIndex)
        {
            insertIndex--;
        }

        if (oldIndex == insertIndex)
        {
            return;
        }

        var item = list[oldIndex];
        list.RemoveAt(oldIndex);
        list.Insert(insertIndex, item);
        ApplySortOrders(list);
        Save();
    }

    private void ApplySortOrders(IList<LaunchItemViewModel> items)
    {
        for (var i = 0; i < items.Count; i++)
        {
            items[i].Model.SortOrder = i;
        }
    }

    [RelayCommand]
    private void DeleteItem(LaunchItemViewModel? item)
    {
        if (item == null)
        {
            return;
        }

        var result = DialogHelper.ShowQuestion($"确定删除 \"{item.Name}\" 吗？");

        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        _data.Items.RemoveAll(i => i.Id == item.Id);
        FilteredItems.Remove(item);
        ApplySortOrders(FilteredItems);
        Save();
    }

    [RelayCommand]
    private void EditItem(LaunchItemViewModel? item)
    {
        if (item == null)
        {
            return;
        }

        var dialog = new ItemEditDialog(item);
        if (DialogHelper.ShowDialog(dialog) == true)
        {
            Save();
        }
    }

    [RelayCommand]
    private void AddCategory()
    {
        var dialog = new AddCategoryDialog();
        if (DialogHelper.ShowDialog(dialog) == true)
        {
            var category = new Category
            {
                Name = dialog.CategoryName.Trim(),
                Type = dialog.CategoryType,
                SortOrder = _data.Categories.Count
            };
            _data.Categories.Add(category);
            Categories.Add(new CategoryViewModel(category));
            SelectedCategory = Categories.Last();
            Save();
        }
    }

    [RelayCommand]
    private void RenameCategory(CategoryViewModel? category)
    {
        if (category == null)
        {
            return;
        }

        var dialog = new InputDialog("重命名分类", "分类名称:", category.Name);
        if (DialogHelper.ShowDialog(dialog) == true && !string.IsNullOrWhiteSpace(dialog.InputText))
        {
            category.Name = dialog.InputText.Trim();
            Save();
        }
    }

    [RelayCommand]
    private void DeleteCategory(CategoryViewModel? category)
    {
        if (category == null || Categories.Count <= 1)
        {
            DialogHelper.ShowInfo("至少保留一个分类。");
            return;
        }

        var result = DialogHelper.ShowQuestion(
            $"确定删除分类 \"{category.Name}\" 及其所有内容吗？");

        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        _data.Items.RemoveAll(i => i.CategoryId == category.Id);
        _data.Categories.RemoveAll(c => c.Id == category.Id);
        Categories.Remove(category);
        _itemsByCategory.Remove(category.Id);
        SelectedCategory = Categories.FirstOrDefault();
        RefreshFilteredItems();
        Save();
    }

    [RelayCommand]
    private void OpenSettings()
    {
        var dialog = new SettingsWindow(_data.Settings, SaveSettings);
        DialogHelper.ShowDialog(dialog);
    }

    [RelayCommand]
    private void HideToTray()
    {
        Save();
        HideToTrayRequested?.Invoke();
    }

    public event Action? HideToTrayRequested;

    public bool Save()
    {
        _saveTimer.Stop();
        var result = _dataStore.Save(_data);
        if (result.Success)
        {
            _saveFailureReported = false;
            return true;
        }

        if (!_saveFailureReported)
        {
            _saveFailureReported = true;
            _reportSaveFailure(
                $"保存配置失败：{result.ErrorMessage}\n请检查磁盘空间或数据目录权限。");
        }

        return false;
    }

    private void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public void FlushPendingSave()
    {
        if (_saveTimer.IsEnabled)
        {
            Save();
        }
    }

    private void SaveSettings(AppSettings settings)
    {
        _data.Settings = settings;
        Save();
        SettingsChanged?.Invoke();
    }

    public event Action? SettingsChanged;

    private void SyncStartupState()
    {
        Settings.StartWithWindows = StartupHelper.IsStartupEnabled();
    }

    public void SetExpanded(bool expanded)
    {
        if (IsExpanded != expanded)
        {
            IsExpanded = expanded;
        }
        else
        {
            Settings.IsExpanded = expanded;
        }
    }
}
