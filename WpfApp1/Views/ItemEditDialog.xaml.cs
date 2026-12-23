using System.Windows;
using Microsoft.Win32;
using WpfApp1.Models;
using WpfApp1.Services;
using WpfApp1.ViewModels;

namespace WpfApp1.Views;

public partial class ItemEditDialog : Window
{
    private readonly LaunchItemViewModel _item;
    private string? _customIconPath;
    private CancellationTokenSource? _previewLoadCancellation;
    private int _previewRequestVersion;

    public ItemEditDialog(LaunchItemViewModel item)
    {
        InitializeComponent();
        _item = item;
        NameBox.Text = item.Name;
        PathBox.Text = item.Path;
        IconPreview.Source = item.Icon ?? IconHelper.GetPlaceholderIcon();
        _customIconPath = item.Model.CustomIconPath;
        Closed += (_, _) => CancelPreviewLoad();
        RefreshPreview();
    }

    private void PickIcon_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择图标",
            Filter = "图片文件|*.png;*.jpg;*.jpeg;*.ico;*.bmp|所有文件|*.*"
        };

        if (dialog.ShowDialog() == true)
        {
            _customIconPath = dialog.FileName;
            RefreshPreview();
        }
    }

    private void ResetIcon_Click(object sender, RoutedEventArgs e)
    {
        _customIconPath = null;
        RefreshPreview();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (string.IsNullOrEmpty(name))
        {
            NameBox.Focus();
            DialogHelper.ShowInfo("名称不能为空。", "编辑项目");
            return;
        }

        _item.Name = name;
        _item.UpdateCustomIcon(_customIconPath);
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void RefreshPreview()
    {
        var requestVersion = Interlocked.Increment(ref _previewRequestVersion);
        var cancellation = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _previewLoadCancellation, cancellation);
        previous?.Cancel();
        previous?.Dispose();

        var previewItem = new LaunchItem
        {
            Path = _item.Path,
            ItemType = _item.ItemType,
            CustomIconPath = _customIconPath
        };
        _ = LoadPreviewAsync(previewItem, requestVersion, cancellation.Token);
    }

    private async Task LoadPreviewAsync(
        LaunchItem previewItem,
        int requestVersion,
        CancellationToken cancellationToken)
    {
        try
        {
            var icon = await IconHelper.GetIconAsync(
                previewItem,
                size: 64,
                cancellationToken);
            if (!cancellationToken.IsCancellationRequested
                && requestVersion == Volatile.Read(ref _previewRequestVersion))
            {
                IconPreview.Source = icon;
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void CancelPreviewLoad()
    {
        Interlocked.Increment(ref _previewRequestVersion);
        var cancellation = Interlocked.Exchange(ref _previewLoadCancellation, null);
        cancellation?.Cancel();
        cancellation?.Dispose();
    }
}
