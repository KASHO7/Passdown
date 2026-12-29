using Carowinds.Passdown.Application.Updates;

namespace Carowinds.Passdown.Desktop.Services;

/// <summary>
/// Phase 23D: the two things Install Update needs from the running app shell — save everything
/// typed through the existing Phase 23A path, and close the app once the external updater is running.
/// </summary>
public interface IUpdateRestartHost
{
    /// <summary>True only when the edits on screen are confirmed saved (stricter than closing the window: a placement only kept for the next start isn't saved).</summary>
    Task<bool> SaveWorkBeforeRestartAsync();

    /// <summary>Where unsaved text is after a save that reported false, in the words of the screens.</summary>
    IReadOnlyList<string> UnsavedPlaces => [];

    /// <summary>Saves once more and ends the app. False when something could not be saved: the app then stays open and works as before.</summary>
    Task<bool> CloseForUpdateAsync();
}

/// <summary>
/// Phase 23D: filled in by <c>App.OnFrameworkInitializationCompleted</c> once the window and desktop lifetime
/// exist. Until then (and in tests without a shell) saving reports failure, so an install can never proceed
/// without a confirmed save.
/// </summary>
public sealed class DesktopUpdateRestartHost : IUpdateRestartHost
{
    public Func<Task<bool>>? SaveWork { get; set; }

    public Func<IReadOnlyList<string>>? Unsaved { get; set; }

    public Func<Task<bool>>? Close { get; set; }

    public Task<bool> SaveWorkBeforeRestartAsync() => SaveWork?.Invoke() ?? Task.FromResult(false);

    public IReadOnlyList<string> UnsavedPlaces => Unsaved?.Invoke() ?? [];

    public Task<bool> CloseForUpdateAsync() => Close?.Invoke() ?? Task.FromResult(false);
}

/// <summary>Phase 23D: the release notes bundled in this build (ReleaseNotes/release-notes.md, embedded) — available offline.</summary>
public sealed class EmbeddedReleaseNotesSource : IBundledReleaseNotesSource
{
    public const string ResourceName = "Carowinds.Passdown.Desktop.ReleaseNotes.release-notes.md";

    public ReleaseNotesContent? LoadCurrent()
    {
        using var stream = typeof(EmbeddedReleaseNotesSource).Assembly.GetManifestResourceStream(ResourceName);
        if (stream is null)
        {
            return null;
        }

        using var reader = new StreamReader(stream);
        return BundledReleaseNotesParser.Parse(reader.ReadToEnd());
    }
}
