using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Desktop.Services;

/// <summary>
/// The one order in which the app closes, for a closed window and for an update that is being installed. Phase 43D4A: an update used to
/// end the app without stopping Placement synchronization, because the desktop lifetime doesn't ask again when it is told to shut down.
/// </summary>
/// <param name="save">Saves the edits on screen; false when something typed would be lost, or, for an update (true), isn't saved.</param>
/// <param name="stopPlacement">Bounded by itself (<see cref="Application.Placement.Sync.PlacementSyncCoordinator.ClosingLimit"/>).</param>
/// <param name="stopPersonalSync">Bounded by itself as well (<see cref="Application.PersonalSync.PersonalSyncCoordinator.ClosingLimit"/>), and beside the Placement one, so the two waits don't add up.</param>
/// <param name="stopOthers">The other background work. Not part of an update: none of it writes shared files, and the updater is waiting.</param>
/// <param name="hold">Text could not be saved: keeps the window open and says why. False when the user was already told about exactly this text.</param>
/// <param name="resume">The app goes on after an update that was postponed at its last save, and so does synchronization.</param>
/// <param name="shutdown">Ends the app.</param>
/// <param name="stopInput">Closing is decided: from here on nothing more can be typed, because it would no longer be saved.</param>
internal sealed class AppShutdownSequence(
    Func<bool, Task<bool>> save, Func<Task> stopPlacement, Func<Task> stopPersonalSync, Func<Task> stopOthers, Func<bool> hold, Action resume, Action shutdown, ILogger logger,
    Action? stopInput = null)
{
    private bool _isRunning;
    private bool _isOver;
    private bool _warningFailed;

    /// <summary>What is running now, or ran last: true when it ended the app.</summary>
    internal Task<bool> Pending { get; private set; } = Task.FromResult(false);

    /// <summary>The window is being closed. Returns whether that request has to be cancelled, because the app ends by itself when all is saved.</summary>
    public bool OnRequested()
    {
        if (_isOver)
        {
            return false;
        }

        if (!_isRunning)
        {
            _isRunning = true;
            Pending = CloseAsync();
        }

        return true;
    }

    /// <summary>
    /// The updater is running and waits for this app to end; the edits were saved just before. False when something could not be saved
    /// after all: the app then stays open. Starts nothing while the window is closing already: that ends the app too.
    /// </summary>
    public async Task<bool> CloseForUpdateAsync()
    {
        if (_isOver)
        {
            return true;
        }

        if (!_isRunning)
        {
            _isRunning = true;
            Pending = CloseForUpdateCoreAsync();
        }

        return await Pending.ConfigureAwait(true);
    }

    private async Task<bool> CloseAsync()
    {
        var saved = await save(false).ConfigureAwait(true);
        if (!saved && Hold())
        {
            _isRunning = false;
            logger.LogWarning("Close held back once: there are changes that could not be saved.");
            return false;
        }

        if (!saved)
        {
            logger.LogWarning("Closing with changes that could not be saved (closed again after the warning).");
        }

        stopInput?.Invoke(); // RC.19 Stage 3: stopping takes up to a few seconds, in which the window is still on screen

        // Phase 43D4: edits are saved by now; saved changes get one last pass beside the other stops, for at most two seconds.
        var sync = Task.WhenAll(stopPlacement(), stopPersonalSync());
        await stopOthers().ConfigureAwait(true);
        await sync.ConfigureAwait(true);
        return End();
    }

    private async Task<bool> CloseForUpdateCoreAsync()
    {
        await Task.WhenAll(stopPlacement(), stopPersonalSync()).ConfigureAwait(true);
        if (!await save(true).ConfigureAwait(true)) // something typed in the moment since
        {
            logger.LogWarning("Not closed for the update: there are changes that could not be saved.");
            _isRunning = false;
            resume();
            return false;
        }

        return End();
    }

    private bool Hold()
    {
        try
        {
            return hold();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The warning about unsaved changes could not be shown.");
            var isFirst = !_warningFailed;
            _warningFailed = true;
            return isFirst; // the window stays open once, and can still be closed
        }
    }

    private bool End()
    {
        _isOver = true;
        shutdown();
        return true;
    }
}
