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

    public event EventHandler? Changed;

    public AdmissionsRoster Current { get; private set; } = AdmissionsRoster.Empty;

    /// <summary>False when the roster file exists but could not be read: the roster then shows as empty and is not changed.</summary>
    public bool IsReadable { get; private set; } = true;

    /// <summary>Loads the roster the first time; later calls return at once.</summary>
    public Task EnsureLoadedAsync() => _load ??= LoadAsync();

    private async Task LoadAsync()
    {
        if (store is null)
        {
            return;
        }

        var result = await store.LoadAsync().ConfigureAwait(true);
        Current = result.Roster;
        IsReadable = result.IsReadable;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Saves <paramref name="updated"/> and makes it current. False (nothing changed) when it could not be saved.</summary>
    public async Task<bool> SaveAsync(AdmissionsRoster updated)
    {
        ArgumentNullException.ThrowIfNull(updated);
        await EnsureLoadedAsync().ConfigureAwait(true);
        if (!IsReadable)
        {
            return false;
        }

        if (store is not null)
        {
            try
            {
                await store.SaveAsync(updated).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger?.LogWarning("The Admissions roster could not be saved ({ExceptionType}).", ex.GetType().Name);
                return false;
            }
        }

        Current = updated;
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }
}
