using System.Reflection;
using Carowinds.Passdown.Application.Persistence;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Desktop;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Microsoft.Extensions.DependencyInjection;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// The store of other finalized versions is an optional parameter of the sync, so forgetting to register it would go unnoticed: the app would
/// again throw away the PDFs of other computers (docs/finalized-history-preservation.md).
/// </summary>
public class FinalizedVersionCompositionTests
{
    [Fact]
    public void TheApp_GivesTheSyncTheStoreOfOtherFinalizedVersions()
    {
        var provider = App.BuildServiceProvider();
        var sync = Assert.IsType<PersonalSyncService>(provider.GetRequiredService<IPersonalSyncService>());
        var stores = typeof(PersonalSyncService).GetFields(BindingFlags.Instance | BindingFlags.NonPublic).Where(field => field.FieldType == typeof(IFinalizedPassdownVersionRepository));
        Assert.Same(provider.GetRequiredService<IFinalizedPassdownVersionRepository>(), Assert.Single(stores).GetValue(sync));
    }
}
