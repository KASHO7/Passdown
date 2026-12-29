using Carowinds.Passdown.Application.Placement;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Desktop.Services;

/// <summary>
/// Phase 40D: the one in-memory copy of the Admissions roster, shared by Settings → Admissions Roster and Placement. It
/// reads the file once and keeps the result, so typing and navigation never read the disk; every change is saved through
/// <see cref="IAdmissionsRosterStore"/> and only then becomes current, and <see cref="Changed"/> tells the other screens.
/// </summary>
public sealed class AdmissionsRosterState(IAdmissionsRosterStore? store = null, ILogger<AdmissionsRosterState>? logger = null)
{
    private Task? _load;
    private int _saves;

    public event EventHandler? Changed;

    public AdmissionsRoster Current { get; private set; } = AdmissionsRoster.Empty;

    /// <summary>Phase 43D2A: what reading the roster file found. The roster is changed only when it is Missing or Valid.</summary>
    public PlacementFileStatus Status { get; private set; } = PlacementFileStatus.Missing;

    public bool CanChange => Status is PlacementFileStatus.Missing or PlacementFileStatus.Valid;

    /// <summary>Loads the roster the first time; later calls return at once.</summary>
    public Task EnsureLoadedAsync() => _load ??= LoadAsync();

    /// <summary>Phase 43D3A: the file was replaced by a restored backup.</summary>
    public Task ReloadAsync() => _load = LoadAsync();

    private async Task LoadAsync()
    {
        if (store is null)
        {
            return;
        }

        AdmissionsRosterLoadResult result;
        int saves;
        do
        {
            saves = _saves; // a change saved while reading must not be replaced by what was there before it
            result = await store.LoadAsync().ConfigureAwait(true);
        }
        while (saves != _saves);

        Current = result.Roster;
        Status = result.Status;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Phase 43D2A: saves one action and takes over the roster as saved afterwards, which includes changes made elsewhere and
    /// by an earlier click still being saved. Null when it could not be saved; with conflicts nothing was changed.
    /// </summary>
    public async Task<AdmissionsRosterEditResult?> ApplyAsync(AdmissionsRosterEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        await EnsureLoadedAsync().ConfigureAwait(true);
        if (!CanChange)
        {
            return null;
        }

        AdmissionsRosterEditResult result;
        if (store is null)
        {
            result = edit.ApplyTo(Current);
        }
        else
        {
            try
            {
                result = await store.ApplyEditAsync(edit).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger?.LogWarning("The Admissions roster could not be saved ({ExceptionType}).", ex.GetType().Name);
                return null;
            }
        }

        _saves++;
        Current = result.Roster;
        Changed?.Invoke(this, EventArgs.Empty);
        return result;
    }
}
