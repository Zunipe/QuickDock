using System.Windows;

namespace WpfApp1.Services;

public static class DialogHelper
{
    private static int _openModalCount;

    public static System.Windows.Window? OwnerWindow => System.Windows.Application.Current.MainWindow;

    public static bool HasOpenModal => Volatile.Read(ref _openModalCount) > 0;

    public static event Action<bool>? ModalStateChanged;

    public static bool? ShowDialog(System.Windows.Window dialog)
    {
        return WithModalScope(() =>
        {
            PrepareDialog(dialog);
            dialog.ShowActivated = true;

            bool? result = null;
            WithOwnerTopmostSuspended(() => result = dialog.ShowDialog());
            return result;
        });
    }

    public static MessageBoxResult ShowQuestion(string message, string title = "QuickDock")
    {
        return WithModalScope(() =>
        {
            MessageBoxResult result = MessageBoxResult.No;
            WithOwnerTopmostSuspended(() =>
            {
                result = System.Windows.MessageBox.Show(
                    OwnerWindow,
                    message,
                    title,
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
            });
            return result;
        });
    }

    public static void ShowInfo(string message, string title = "QuickDock")
    {
        WithModalScope(() =>
        {
            System.Windows.MessageBox.Show(OwnerWindow, message, title, MessageBoxButton.OK, MessageBoxImage.Information);
            return true;
        });
    }

    public static void ShowWarning(string message, string title = "QuickDock")
    {
        WithModalScope(() =>
        {
            System.Windows.MessageBox.Show(OwnerWindow, message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return true;
        });
    }

    public static void PrepareDialog(System.Windows.Window dialog)
    {
        dialog.Owner = OwnerWindow;
        dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
    }

    private static T WithModalScope<T>(Func<T> action)
    {
        var count = Interlocked.Increment(ref _openModalCount);
        try
        {
            if (count == 1)
            {
                ModalStateChanged?.Invoke(true);
            }

            return action();
        }
        finally
        {
            count = Interlocked.Decrement(ref _openModalCount);
            if (count == 0)
            {
                ModalStateChanged?.Invoke(false);
            }
        }
    }

    private static void WithOwnerTopmostSuspended(Action action)
    {
        var owner = OwnerWindow;
        var wasTopmost = owner?.Topmost == true;

        if (wasTopmost && owner != null)
        {
            owner.Topmost = false;
        }

        try
        {
            action();
        }
        finally
        {
            if (wasTopmost && owner != null)
            {
                owner.Topmost = true;
                owner.Activate();
            }
        }
    }
}
