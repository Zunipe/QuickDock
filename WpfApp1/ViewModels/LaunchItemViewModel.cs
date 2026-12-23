using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using WpfApp1.Models;
using WpfApp1.Services;

namespace WpfApp1.ViewModels;

public partial class LaunchItemViewModel : ObservableObject
{
    private readonly LaunchItem _item;
    private CancellationTokenSource? _iconLoadCancellation;
    private int _iconRequestVersion;

    public LaunchItemViewModel(LaunchItem item)
    {
        _item = item;
        Icon = IconHelper.GetPlaceholderIcon();
        RefreshIcon();
    }

    public LaunchItem Model => _item;

    public string Id => _item.Id;

    public string Name
    {
        get => _item.Name;
        set
        {
            if (_item.Name != value)
            {
                _item.Name = value;
                OnPropertyChanged();
            }
        }
    }

    public string Path => _item.Path;

    public LaunchItemType ItemType => _item.ItemType;

    [ObservableProperty]
    private ImageSource? _icon;

    public void RefreshIcon()
    {
        var requestVersion = Interlocked.Increment(ref _iconRequestVersion);
        var cancellation = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _iconLoadCancellation, cancellation);
        previous?.Cancel();
        previous?.Dispose();

        _ = LoadIconAsync(requestVersion, cancellation.Token);
    }

    public void UpdateCustomIcon(string? iconPath)
    {
        _item.CustomIconPath = iconPath;
        RefreshIcon();
    }

    private async Task LoadIconAsync(int requestVersion, CancellationToken cancellationToken)
    {
        try
        {
            var icon = await IconHelper.GetIconAsync(_item, cancellationToken: cancellationToken);
            if (cancellationToken.IsCancellationRequested
                || requestVersion != Volatile.Read(ref _iconRequestVersion))
            {
                return;
            }

            Icon = icon;
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            if (requestVersion == Volatile.Read(ref _iconRequestVersion))
            {
                Icon = IconHelper.GetPlaceholderIcon();
            }
        }
    }
}
