using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using WpfApp1.Models;
using WpfApp1.Services;
using WpfApp1.ViewModels;
using WpfApp1.Views;

namespace WpfApp1.Tests;

public sealed class MainWindowLayoutTests
{
    [Fact]
    public void EdgeSnappedWindow_FitsShortcutColumns_WhenExpandedAndSwitchingCategories()
    {
        RunOnStaThread(() =>
        {
            var app = Application.Current ?? new Application
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown
            };
            EnsureThemeResources(app);

            var tempDirectory = Path.Combine(
                Path.GetTempPath(),
                "QuickDock.LayoutTests",
                Guid.NewGuid().ToString("N"));
            MainWindow? window = null;

            try
            {
                var store = new DataStore(tempDirectory);
                Assert.True(store.Save(CreateData()).Success);
                var viewModel = new MainViewModel(store, syncStartupState: false);
                window = new MainWindow(viewModel)
                {
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = 100,
                    Top = 100
                };

                window.Show();
                PumpDispatcher();
                Assert.True(IsExcludedFromAltTab(window), GetExtendedStyleMessage(window));

                var summonService = (EdgeSummonService)typeof(MainWindow)
                    .GetField("_summonService", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .GetValue(window)!;
                summonService.Suspend();

                viewModel.SetExpanded(true);
                PumpDispatcher();
                Assert.True(IsExcludedFromAltTab(window), GetExtendedStyleMessage(window));

                Assert.Equal(360d, viewModel.Settings.ExpandedWidth, 3);
                Assert.Equal(310d, window.Width, 3);
                Assert.InRange(window.ActualWidth, 309d, 311d);
                Assert.InRange(GetShortcutRightWhitespace(window), 0d, 14d);

                foreach (var category in viewModel.Categories)
                {
                    viewModel.SelectedCategory = category;
                    PumpDispatcher();

                    Assert.Equal(360d, viewModel.Settings.ExpandedWidth, 3);
                    Assert.Equal(310d, window.Width, 3);
                    Assert.InRange(window.ActualWidth, 309d, 311d);

                    if (category.Type == CategoryType.Shortcut)
                    {
                        Assert.InRange(GetShortcutRightWhitespace(window), 0d, 14d);
                    }
                }

                viewModel.SetExpanded(false);
                PumpDispatcher();
                Assert.True(IsExcludedFromAltTab(window), GetExtendedStyleMessage(window));

                viewModel.SetExpanded(true);
                PumpDispatcher();
                Assert.True(IsExcludedFromAltTab(window), GetExtendedStyleMessage(window));

                window.HideToTray();
                PumpDispatcher();
                Assert.True(IsExcludedFromAltTab(window), GetExtendedStyleMessage(window));

                window.RestoreFromTray();
                PumpDispatcher();
                Assert.True(IsExcludedFromAltTab(window), GetExtendedStyleMessage(window));
            }
            finally
            {
                if (window?.IsLoaded == true)
                {
                    window.Close();
                    PumpDispatcher();
                }

                if (Directory.Exists(tempDirectory))
                {
                    Directory.Delete(tempDirectory, recursive: true);
                }
            }
        });
    }

    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExAppWindow = 0x00040000;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    private static bool IsExcludedFromAltTab(Window window)
    {
        var extendedStyle = GetExtendedStyle(window);
        return (extendedStyle & WsExToolWindow) != 0
            && (extendedStyle & WsExAppWindow) == 0;
    }

    private static int GetExtendedStyle(Window window)
    {
        var hWnd = new WindowInteropHelper(window).Handle;
        return GetWindowLong(hWnd, GwlExStyle);
    }

    private static string GetExtendedStyleMessage(Window window)
    {
        return $"Extended window style is 0x{GetExtendedStyle(window):X8}.";
    }

    private static AppData CreateData()
    {
        var categories = new List<Category>
        {
            new() { Id = "c0", Name = "A1", Type = CategoryType.Shortcut, SortOrder = 0 },
            new() { Id = "c1", Name = "A2", Type = CategoryType.Shortcut, SortOrder = 1 },
            new() { Id = "c2", Name = "A3", Type = CategoryType.Shortcut, SortOrder = 2 },
            new()
            {
                Id = "n0",
                Name = "N0",
                Type = CategoryType.Note,
                SortOrder = 3,
                NoteText = new string('W', 401)
            }
        };
        var counts = new Dictionary<string, int> { ["c0"] = 9, ["c1"] = 16, ["c2"] = 4 };
        var items = new List<LaunchItem>();

        foreach (var (categoryId, count) in counts)
        {
            for (var i = 0; i < count; i++)
            {
                items.Add(new LaunchItem
                {
                    Id = $"{categoryId}-{i}",
                    CategoryId = categoryId,
                    Name = $"Item {i}",
                    Path = "C:\\Windows\\notepad.exe",
                    SortOrder = i
                });
            }
        }

        return new AppData
        {
            Categories = categories,
            Items = items,
            Settings = new AppSettings
            {
                EnableEdgeSnap = true,
                SnapEdge = SnapEdge.Left,
                ExpandedWidth = 360,
                ExpandedHeight = 480
            }
        };
    }

    private static double GetShortcutRightWhitespace(Window window)
    {
        var shortcutView = FindVisualChildren<ShortcutCategoryView>(window)
            .Single(view => view.IsVisible);
        var scrollViewer = FindVisualChildren<ScrollViewer>(shortcutView)
            .Single();
        var cards = FindVisualChildren<Border>(shortcutView)
            .Where(border => border.IsVisible && border.DataContext is LaunchItemViewModel)
            .ToList();

        Assert.NotEmpty(cards);

        var rightmostCard = cards.Max(card =>
            card.TranslatePoint(new Point(card.ActualWidth, 0), window).X);
        var viewportRight = scrollViewer.TranslatePoint(
            new Point(scrollViewer.ActualWidth, 0),
            window).X;

        return viewportRight - rightmostCard;
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent)
        where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var descendant in FindVisualChildren<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private static void EnsureThemeResources(Application app)
    {
        if (app.Resources.MergedDictionaries.Count > 0)
        {
            return;
        }

        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri(
                "pack://application:,,,/QuickDock;component/Themes/ModernTheme.xaml",
                UriKind.Absolute)
        });
    }

    private static void PumpDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.ApplicationIdle,
            new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure != null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }
}
