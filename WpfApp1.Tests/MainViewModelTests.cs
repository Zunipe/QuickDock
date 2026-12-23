using System.IO;
using WpfApp1.Services;
using WpfApp1.ViewModels;

namespace WpfApp1.Tests;

public sealed class MainViewModelTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "QuickDock.Tests",
        Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void Save_ReportsFailureOnceAndResetsAfterSuccess()
    {
        var store = new DataStore(_directory);
        Directory.CreateDirectory(store.DataFilePath);
        var messages = new List<string>();
        var viewModel = new MainViewModel(
            store,
            syncStartupState: false,
            messages.Add);

        Assert.False(viewModel.Save());
        Assert.False(viewModel.Save());
        Assert.Single(messages);

        Directory.Delete(store.DataFilePath);
        Assert.True(viewModel.Save());

        File.Delete(store.DataFilePath);
        Directory.CreateDirectory(store.DataFilePath);
        Assert.False(viewModel.Save());
        Assert.Equal(2, messages.Count);
    }
}
