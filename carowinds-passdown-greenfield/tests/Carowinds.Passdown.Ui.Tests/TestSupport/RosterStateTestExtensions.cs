using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.Services;

namespace Carowinds.Passdown.Ui.Tests.TestSupport;

/// <summary>Phase 43D2A: the app has no whole-roster save any more; tests make the change that turns the current roster into the given one.</summary>
internal static class RosterStateTestExtensions
{
    public static async Task<bool> SaveAsync(this AdmissionsRosterState state, AdmissionsRoster updated) =>
        await state.ApplyAsync(AdmissionsRosterEdit.Between(state.Current, updated)) is { Conflicts.Count: 0 };
}
