using System.Diagnostics;

namespace Carowinds.Passdown.Infrastructure.Tests.Packaging;

/// <summary>Needs PowerShell. Without it the test is reported as skipped, never as passed.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class PowerShellFactAttribute : FactAttribute
{
    public PowerShellFactAttribute()
    {
        if (BackupHelper.PowerShell is null)
        {
            Skip = "PowerShell was not found on this computer.";
        }
    }
}

/// <summary>
/// Runs the real functions of packaging/windows/OperationalDataBackup.ps1. Only what a test computer doesn't have is imitated: a second drive (everything
/// below a folder "drive") and the list of running programs. No path of the real application is ever used.
/// </summary>
internal static class BackupHelper
{
    private static int s_runs; // every run is a minute later than the one before: names hold the time

    public static string ScriptPath { get; } = Path.Combine(ReleasePackageValidator.RepositoryRoot, "packaging", "windows", "OperationalDataBackup.ps1");

    public static string? PowerShell { get; } = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator)
        .SelectMany(folder => OperatingSystem.IsWindows() ? [Path.Combine(folder, "powershell.exe")] : new[] { Path.Combine(folder, "pwsh") }).FirstOrDefault(File.Exists);

    /// <summary>What the lines wrote, trimmed. A refusal of the helper is the text after "STOP: ".</summary>
    public static async Task<string> RunAsync(string root, string live, string drive, string lines)
    {
        var file = Path.Combine(root, $"run-{Guid.NewGuid():N}.ps1");
        await File.WriteAllTextAsync(file, $$"""
            . '{{ScriptPath}}'
            $live = '{{live}}'; $drive = '{{drive}}'
            function Get-LiveFolder { return $live }
            function Get-VolumeOf([string]$Path) { if (Test-Within $Path ([IO.Path]::GetDirectoryName($drive))) { return 'drive' } else { return 'computer' } }
            function Get-AppProcess { return @() }
            function Get-Now { return [DateTime]::Now.AddMinutes({{Interlocked.Increment(ref s_runs)}}) }
            function Write-Host { }
            try {
            {{lines}}
            } catch { "$($_.Exception.Message)" }
            """);
        var start = new ProcessStartInfo(PowerShell!) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", file })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var (output, errors) = (process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        return ((await output) + (await errors)).Trim();
    }
}
