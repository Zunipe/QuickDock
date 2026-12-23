using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace WpfApp1.Services;

public static class StartupHelper
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppName = "QuickDock";

    public static bool IsStartupEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            var command = key?.GetValue(AppName) as string;
            return IsRegisteredCommandForExecutable(command, GetCurrentExecutablePath());
        }
        catch
        {
            return false;
        }
    }

    public static bool SetStartup(bool enable)
    {
        return WriteStartupRegistry(enable);
    }

    public static bool HandleStartupCommandLine(string[] args)
    {
        if (args.Contains("--enable-startup", StringComparer.OrdinalIgnoreCase))
        {
            WriteStartupRegistry(true);
            return true;
        }

        if (args.Contains("--disable-startup", StringComparer.OrdinalIgnoreCase))
        {
            WriteStartupRegistry(false);
            return true;
        }

        return false;
    }

    internal static bool IsRegisteredCommandForExecutable(
        string? registeredCommand,
        string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(registeredCommand)
            || string.IsNullOrWhiteSpace(executablePath))
        {
            return false;
        }

        var command = registeredCommand.Trim();
        if (command.StartsWith('"'))
        {
            var closingQuote = command.IndexOf('"', 1);
            if (closingQuote <= 1 || closingQuote != command.Length - 1)
            {
                return false;
            }

            command = command[1..closingQuote];
        }

        try
        {
            var registeredPath = Path.GetFullPath(command);
            var currentPath = Path.GetFullPath(executablePath);
            return string.Equals(registeredPath, currentPath, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool WriteStartupRegistry(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);

            if (enable)
            {
                var executablePath = GetCurrentExecutablePath();
                if (string.IsNullOrWhiteSpace(executablePath))
                {
                    return false;
                }

                key.SetValue(AppName, $"\"{Path.GetFullPath(executablePath)}\"");
            }
            else
            {
                key.DeleteValue(AppName, throwOnMissingValue: false);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string? GetCurrentExecutablePath()
    {
        return Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName;
    }
}
