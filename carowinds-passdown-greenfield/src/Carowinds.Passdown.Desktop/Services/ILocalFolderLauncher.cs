using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;

namespace Carowinds.Passdown.Desktop.Services;

/// <summary>Shows a folder of this computer in the system's file manager.</summary>
public interface ILocalFolderLauncher
{
    /// <summary>False if it couldn't be shown. Doesn't throw.</summary>
    Task<bool> OpenAsync(string folder);
}

public sealed class AvaloniaLocalFolderLauncher : ILocalFolderLauncher
{
    public async Task<bool> OpenAsync(string folder)
    {
        var launcher = (global::Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow is { } window ? TopLevel.GetTopLevel(window)?.Launcher : null;
        try
        {
            return launcher is not null && Directory.Exists(folder) && await launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(folder)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or PlatformNotSupportedException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
