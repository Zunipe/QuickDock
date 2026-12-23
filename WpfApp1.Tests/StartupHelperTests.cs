using WpfApp1.Services;

namespace WpfApp1.Tests;

public sealed class StartupHelperTests
{
    [Theory]
    [InlineData("\"C:\\Apps\\QuickDock.exe\"", "C:\\Apps\\QuickDock.exe", true)]
    [InlineData("C:\\APPS\\quickdock.exe", "C:\\Apps\\QuickDock.exe", true)]
    [InlineData("\"C:\\Apps\\QuickDock.exe\" --minimized", "C:\\Apps\\QuickDock.exe", false)]
    [InlineData("\"C:\\Old\\QuickDock.exe\"", "C:\\New\\QuickDock.exe", false)]
    [InlineData("", "C:\\Apps\\QuickDock.exe", false)]
    public void IsRegisteredCommandForExecutable_RequiresExactCurrentExecutable(
        string registeredCommand,
        string executablePath,
        bool expected)
    {
        var result = StartupHelper.IsRegisteredCommandForExecutable(
            registeredCommand,
            executablePath);

        Assert.Equal(expected, result);
    }
}
