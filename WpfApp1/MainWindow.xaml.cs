using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WpfApp1.Models;
using WpfApp1.Services;
using WpfApp1.ViewModels;

namespace WpfApp1;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly EdgeSnapManager _snapManager = new();
    private readonly EdgeSummonService _summonService = new();
    private CategoryViewModel? _rightClickCategory;
    private bool _isHiddenToTray;
    private bool _isClosing;
    private bool _displaySettingsSubscribed;
    private bool _displayConfigurationRefreshPending;
    private int _programmaticLayoutDepth;

    private const double ExpandedMinWidth = 310;
    private const double ExpandedMinHeight = 360;
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExAppWindow = 0x00040000;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    public MainWindow()
        : this(new MainViewModel())
    {
    }

    internal MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = _viewModel;
        var windowIcon = TrayIconService.GetWindowIconSource();
        Icon = windowIcon;
        TitleBarIcon.Source = TrayIconService.GetTitleBarIconSource();
        _viewModel.ExpansionChanged += OnExpansionChanged;
        _viewModel.SettingsChanged += OnSettingsChanged;
        _viewModel.HideToTrayRequested += HideToTray;
        DialogHelper.ModalStateChanged += OnModalStateChanged;

        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
        StateChanged += MainWindow_StateChanged;
        DpiChanged += MainWindow_DpiChanged;
        LocationChanged += (_, _) => SaveWindowPosition();
        SizeChanged += MainWindow_SizeChanged;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ExcludeFromAltTab();
    }

    private void ExcludeFromAltTab()
    {
        var hWnd = new WindowInteropHelper(this).Handle;
        if (hWnd == IntPtr.Zero)
        {
            return;
        }

        // WS_EX_APPWINDOW overrides WS_EX_TOOLWINDOW after WPF updates ShowInTaskbar.
        var extendedStyle = GetWindowLong(hWnd, GwlExStyle);
        var excludedStyle = (extendedStyle | WsExToolWindow) & ~WsExAppWindow;
        if (excludedStyle != extendedStyle)
        {
            SetWindowLong(hWnd, GwlExStyle, excludedStyle);
        }
    }

    private void SetShowInTaskbar(bool show)
    {
        ShowInTaskbar = show;
        ExcludeFromAltTab();
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (!_displaySettingsSubscribed)
        {
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            _displaySettingsSubscribed = true;
        }

        if (_viewModel.Settings.EnableEdgeSnap && _viewModel.Settings.SnapEdge != SnapEdge.None)
        {
            _viewModel.SetExpanded(false);
            ApplyCollapsedState();
        }
        else
        {
            _viewModel.SetExpanded(true);
            ApplyExpandedLayout(activate: false);
        }

        StartSummonService();
        UpdateSummonServiceState();
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_isClosing)
        {
            return;
        }

        _isClosing = true;
        DialogHelper.ModalStateChanged -= OnModalStateChanged;
        StateChanged -= MainWindow_StateChanged;
        DpiChanged -= MainWindow_DpiChanged;
        if (_displaySettingsSubscribed)
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _displaySettingsSubscribed = false;
        }

        SaveWindowPosition();
        _viewModel.Save();
        _summonService.Dispose();
    }

    public void HideToTray()
    {
        SaveWindowPosition();
        _viewModel.Save();
        _isHiddenToTray = true;
        _summonService.Suspend();
        Hide();
        SetShowInTaskbar(false);
    }

    public void RestoreFromTray()
    {
        if (_isClosing)
        {
            return;
        }

        _isHiddenToTray = false;
        Show();
        WindowState = WindowState.Normal;

        if (_viewModel.Settings.EnableEdgeSnap
            && _viewModel.Settings.SnapEdge != SnapEdge.None
            && !_viewModel.IsExpanded)
        {
            SetShowInTaskbar(false);
        }
        else
        {
            SetShowInTaskbar(true);
        }

        Activate();
        Focus();
        Topmost = true;
        UpdateSummonServiceState();
    }

    private void OnExpansionChanged(bool expanded)
    {
        if (expanded)
        {
            ApplyExpandedLayout(activate: true);
        }
        else
        {
            ApplyCollapsedState();
        }
    }

    private void OnSettingsChanged()
    {
        _summonService.UpdateSettings(_viewModel.Settings);
        _viewModel.NotifySnapStateChanged();

        RunProgrammaticLayout(() =>
        {
            if (_viewModel.Settings.EnableEdgeSnap && _viewModel.Settings.SnapEdge != SnapEdge.None)
            {
                if (_viewModel.IsExpanded)
                {
                    ApplyExpandedLayout(activate: false);
                }
                else
                {
                    ApplyCollapsedState();
                }
            }
            else
            {
                SetShowInTaskbar(true);
                ResizeMode = ResizeMode.CanResizeWithGrip;
                MinWidth = ExpandedMinWidth;
                MinHeight = ExpandedMinHeight;
                if (!_viewModel.IsExpanded)
                {
                    _viewModel.SetExpanded(true);
                }
                else
                {
                    ApplyExpandedLayout(activate: false);
                }
            }
        });
    }

    private void ApplyExpandedState()
    {
        ApplyExpandedLayout(activate: true);
    }

    private void ApplyExpandedLayout(bool activate)
    {
        RunProgrammaticLayout(() =>
        {
            SetShowInTaskbar(true);
            ResizeMode = ResizeMode.CanResizeWithGrip;
            MinWidth = ExpandedMinWidth;
            MinHeight = ExpandedMinHeight;
            _snapManager.ApplySnap(this, _viewModel.Settings, collapse: false);
            _summonService.IsExpanded = true;
            if (activate)
            {
                Activate();
            }
        });
    }

    private void ApplyCollapsedState()
    {
        RunProgrammaticLayout(() =>
        {
            if (_viewModel.IsExpanded)
            {
                _viewModel.Settings.ExpandedWidth = Math.Max(Width, ExpandedMinWidth);
                _viewModel.Settings.ExpandedHeight = Math.Max(Height, ExpandedMinHeight);
            }

            if (_viewModel.Settings.EnableEdgeSnap && _viewModel.Settings.SnapEdge != SnapEdge.None)
            {
                _viewModel.Settings.WindowTop = Top;

                SetShowInTaskbar(false);
                ResizeMode = ResizeMode.NoResize;
                MinWidth = 0;
                MinHeight = 0;
                _snapManager.ApplySnap(this, _viewModel.Settings, collapse: true);
            }
            else
            {
                _summonService.IsExpanded = true;
                return;
            }

            _summonService.IsExpanded = false;
        });
    }

    private void StartSummonService()
    {
        _summonService.IsExpanded = _viewModel.IsExpanded;
        _summonService.Start(
            this,
            _viewModel.Settings,
            GetPhysicalBounds,
            ExpandFromEdge,
            CollapseToEdge);
    }

    private void OnModalStateChanged(bool isOpen)
    {
        UpdateSummonServiceState();
    }

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        UpdateSummonServiceState();
    }

    private void MainWindow_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_programmaticLayoutDepth > 0
            || !_viewModel.IsExpanded
            || WindowState != WindowState.Normal
            || !IsLoaded
            || !IsVisible)
        {
            return;
        }

        _viewModel.Settings.ExpandedWidth = Width;
        _viewModel.Settings.ExpandedHeight = Height;
    }

    private void MainWindow_DpiChanged(object sender, DpiChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, this)
            || e.OldDpi.Equals(e.NewDpi))
        {
            return;
        }

        QueueDisplayConfigurationRefresh();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        QueueDisplayConfigurationRefresh();
    }

    private void QueueDisplayConfigurationRefresh()
    {
        if (_displayConfigurationRefreshPending || _isClosing)
        {
            return;
        }

        _displayConfigurationRefreshPending = true;
        Dispatcher.BeginInvoke(
            DispatcherPriority.Loaded,
            new Action(() =>
            {
                _displayConfigurationRefreshPending = false;
                HandleDisplayConfigurationChanged();
            }));
    }

    private void HandleDisplayConfigurationChanged()
    {
        if (_isClosing || !IsLoaded || !IsVisible || _isHiddenToTray)
        {
            return;
        }

        RunProgrammaticLayout(() =>
        {
            var settings = _viewModel.Settings;
            if (settings.EnableEdgeSnap && settings.SnapEdge != SnapEdge.None)
            {
                if (_viewModel.IsExpanded)
                {
                    ApplyExpandedLayout(activate: false);
                }
                else
                {
                    ApplyCollapsedState();
                }
            }
            else
            {
                SetShowInTaskbar(true);
                _snapManager.ApplySnap(this, settings, collapse: false);
            }

            SaveWindowPosition();
            _viewModel.Save();
        });
    }

    private void RunProgrammaticLayout(Action action)
    {
        _programmaticLayoutDepth++;
        try
        {
            action();
        }
        finally
        {
            _programmaticLayoutDepth--;
        }
    }

    private void UpdateSummonServiceState()
    {
        if (_isClosing
            || _isHiddenToTray
            || WindowState == WindowState.Minimized
            || DialogHelper.HasOpenModal)
        {
            _summonService.Suspend();
        }
        else
        {
            _summonService.Resume();
        }
    }

    private NativeRect GetPhysicalBounds()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        return new NativeRect
        {
            Left = (int)(Left * dpi.DpiScaleX),
            Top = (int)(Top * dpi.DpiScaleY),
            Right = (int)((Left + ActualWidth) * dpi.DpiScaleX),
            Bottom = (int)((Top + ActualHeight) * dpi.DpiScaleY)
        };
    }

    private void ExpandFromEdge()
    {
        if (!_viewModel.IsExpanded)
        {
            _viewModel.SetExpanded(true);
        }
    }

    private void CollapsedStrip_DragEnter(object sender, System.Windows.DragEventArgs e)
    {
        if (_viewModel.IsShortcutCategory
            && e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
        {
            e.Effects = System.Windows.DragDropEffects.Copy;
            ExpandFromEdge();
        }
        else
        {
            e.Effects = System.Windows.DragDropEffects.None;
        }

        e.Handled = true;
    }

    private void CollapsedStrip_DragOver(object sender, System.Windows.DragEventArgs e)
    {
        if (_viewModel.IsShortcutCategory
            && e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
        {
            e.Effects = System.Windows.DragDropEffects.Copy;
            if (!_viewModel.IsExpanded)
            {
                ExpandFromEdge();
            }
        }
        else
        {
            e.Effects = System.Windows.DragDropEffects.None;
        }

        e.Handled = true;
    }

    private void CollapsedStrip_Drop(object sender, System.Windows.DragEventArgs e)
    {
        ExpandFromEdge();

        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is not string[] files)
        {
            return;
        }

        var insertIndex = _viewModel.FilteredItems.Count;
        foreach (var path in files)
        {
            if (File.Exists(path) || Directory.Exists(path))
            {
                _viewModel.AddItemFromPath(path, insertIndex++);
            }
        }

        e.Handled = true;
    }

    private void CollapseToEdge()
    {
        if (_viewModel.IsExpanded
            && _viewModel.Settings.EnableEdgeSnap
            && _viewModel.Settings.SnapEdge != SnapEdge.None)
        {
            _viewModel.SetExpanded(false);
        }
    }

    private void SaveWindowPosition()
    {
        if (!_viewModel.Settings.EnableEdgeSnap
            || _viewModel.Settings.SnapEdge == SnapEdge.None)
        {
            _viewModel.Settings.WindowLeft = Left;
            _viewModel.Settings.WindowTop = Top;
        }
        else if (_viewModel.Settings.EnableEdgeSnap)
        {
            _viewModel.Settings.WindowTop = Top;
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            return;
        }

        if (!_viewModel.IsExpanded)
        {
            e.Handled = true;
            return;
        }

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            return;
        }

        HandleDragEnd();
    }

    private void RootBorder_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_viewModel.IsExpanded)
        {
            e.Handled = true;
        }
    }

    private void HandleDragEnd()
    {
        var settings = _viewModel.Settings;

        if (!settings.EnableEdgeSnap)
        {
            SaveWindowPosition();
            return;
        }

        var detected = _snapManager.DetectSnapEdge(this);
        settings.SnapEdge = detected;

        if (detected == SnapEdge.None)
        {
            EnterFreeMode();
        }
        else
        {
            EnterSnapMode(detected);
        }

        _summonService.UpdateSettings(settings);
        _viewModel.NotifySnapStateChanged();
        _viewModel.Save();
    }

    private void EnterFreeMode()
    {
        RunProgrammaticLayout(() =>
        {
            var settings = _viewModel.Settings;

            SetShowInTaskbar(true);
            ResizeMode = ResizeMode.CanResizeWithGrip;
            MinWidth = ExpandedMinWidth;
            MinHeight = ExpandedMinHeight;

            if (!_viewModel.IsExpanded)
            {
                _viewModel.SetExpanded(true);
            }

            settings.ExpandedWidth = Math.Max(Width, ExpandedMinWidth);
            settings.ExpandedHeight = Math.Max(Height, ExpandedMinHeight);
            settings.WindowLeft = Left;
            settings.WindowTop = Top;
            _summonService.IsExpanded = true;
        });
    }

    private void EnterSnapMode(SnapEdge edge)
    {
        RunProgrammaticLayout(() =>
        {
            var settings = _viewModel.Settings;
            settings.SnapEdge = edge;
            settings.WindowTop = Top;
            settings.ExpandedWidth = Math.Max(Width, ExpandedMinWidth);
            settings.ExpandedHeight = Math.Max(Height, ExpandedMinHeight);

            if (_viewModel.IsExpanded)
            {
                ApplyExpandedState();
            }
            else
            {
                ApplyCollapsedState();
            }
        });
    }

    private void ContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.ContextMenu menu)
        {
            return;
        }

        var category = _rightClickCategory;
        menu.Tag = category;

        var hasCategory = category != null;
        var categoryVisibility = hasCategory ? Visibility.Visible : Visibility.Collapsed;

        NewCategoryMenuItem.Visibility = hasCategory ? Visibility.Collapsed : Visibility.Visible;
        RenameCategoryMenuItem.Visibility = categoryVisibility;
        MoveUpCategoryMenuItem.Visibility = categoryVisibility;
        MoveDownCategoryMenuItem.Visibility = categoryVisibility;
        DeleteCategoryMenuItem.Visibility = categoryVisibility;

        if (category != null)
        {
            var index = _viewModel.Categories.IndexOf(category);
            MoveUpCategoryMenuItem.IsEnabled = index > 0;
            MoveDownCategoryMenuItem.IsEnabled = index >= 0 && index < _viewModel.Categories.Count - 1;
        }
    }

    private void CategoryListBox_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        _rightClickCategory = null;

        if (FindVisualParent<ListBoxItem>(e.OriginalSource as DependencyObject) is ListBoxItem item)
        {
            item.IsSelected = true;
            item.Focus();
            _rightClickCategory = item.DataContext as CategoryViewModel;
        }
    }

    private static T? FindVisualParent<T>(DependencyObject? child) where T : DependencyObject
    {
        return ItemDragDropHelper.FindVisualParent<T>(child);
    }

    private void RenameCategoryMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (GetContextMenuTarget(sender) is CategoryViewModel category)
        {
            _viewModel.RenameCategoryItem(category);
        }
    }

    private void NewCategoryMenuItem_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.AddCategoryCommand.Execute(null);
    }

    private void MoveUpCategoryMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (GetContextMenuTarget(sender) is CategoryViewModel category)
        {
            _viewModel.MoveCategoryItem(category, -1);
        }
    }

    private void MoveDownCategoryMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (GetContextMenuTarget(sender) is CategoryViewModel category)
        {
            _viewModel.MoveCategoryItem(category, 1);
        }
    }

    private void CategoryListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindVisualParent<ListBoxItem>(e.OriginalSource as DependencyObject) is null)
        {
            return;
        }

        if (CategoryListBox.SelectedItem is CategoryViewModel category)
        {
            _viewModel.RenameCategoryItem(category);
            e.Handled = true;
        }
    }

    private void CategoryListBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (CategoryListBox.SelectedItem is not CategoryViewModel category)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.F2:
                _viewModel.RenameCategoryItem(category);
                e.Handled = true;
                break;
            case Key.Delete:
                _viewModel.DeleteCategoryItem(category);
                e.Handled = true;
                break;
            case Key.Up when Keyboard.Modifiers == ModifierKeys.Control:
                _viewModel.MoveCategoryItem(category, -1);
                e.Handled = true;
                break;
            case Key.Down when Keyboard.Modifiers == ModifierKeys.Control:
                _viewModel.MoveCategoryItem(category, 1);
                e.Handled = true;
                break;
        }
    }

    private void DeleteCategoryMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (GetContextMenuTarget(sender) is CategoryViewModel category)
        {
            _viewModel.DeleteCategoryItem(category);
        }
    }

    private static object? GetContextMenuTarget(object sender)
    {
        if (sender is System.Windows.Controls.MenuItem { Parent: System.Windows.Controls.ContextMenu menu })
        {
            return menu.Tag;
        }

        return null;
    }
}
