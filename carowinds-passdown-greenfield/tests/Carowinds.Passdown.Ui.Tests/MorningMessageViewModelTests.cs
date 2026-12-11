using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.MorningMessage;
using Carowinds.Passdown.Desktop.Services;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Documents.Associate;
using Carowinds.Passdown.Domain;
using Carowinds.Passdown.Domain.Hours;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>Phase 39 (spec §24): the Morning Message overlay as reached from Associate Passdown.</summary>
public sealed class MorningMessageViewModelTests
{
    private static readonly DateOnly Today = new(2026, 8, 21);
    private static readonly DateTimeOffset FixedNow = new(2026, 8, 21, 15, 0, 0, TimeSpan.Zero);

    private sealed class FakeFormattedWriter : IFormattedClipboardWriter
    {
        public bool IsSupported { get; set; } = true;

        public Exception? FailWith { get; set; }

        public List<(string Html, string Plain)> Writes { get; } = [];

        public void Write(string htmlFragment, string plainText)
        {
            if (FailWith is { } failure)
            {
                throw failure;
            }

            Writes.Add((htmlFragment, plainText));
        }
    }

    private sealed record Harness(
        AssociateViewModel Associate,
        FakeAssociatePassdownService Service,
        FakeClipboardService Clipboard,
        FakeFormattedWriter Writer,
        InMemoryMorningMessageStore Store,
        ManualDebounceScheduler Scheduler)
    {
        public MorningMessageViewModel Message => Associate.MorningMessage;
    }

    private static async Task<Harness> CreateAsync()
    {
        var service = new FakeAssociatePassdownService { OfficialHours = (new TimeOnly(11, 0), new TimeOnly(20, 0)) };
        service.WorkspaceFactory = date => FakeAssociatePassdownService.DefaultWorkspace(date) with
        {
            Draft = service.StoredDraft(date) ?? AssociateDraftPayload.CreateDefault(),
            ParkHours = new AssociateParkHoursView(
                ParkHoursCalculator.Calculate(false, new TimeOnly(11, 0), new TimeOnly(20, 0), false, null, null, false, null, null),
                AssociateVerificationInfo.NotCheckedYet, false, new TimeOnly(11, 0), new TimeOnly(20, 0)),
            Products =
            [
                Product("reg", "Park Ticket", SourceCategory.DatedAdmissionTickets, 59m),
                Product("reserve", "Fast Lane Reserve", SourceCategory.DatedFastLane, 65m),
                Product("gold", "Gold Season Pass", SourceCategory.SeasonPasses, 129m),
            ],
        };

        var clipboard = new FakeClipboardService();
        var writer = new FakeFormattedWriter();
        var store = new InMemoryMorningMessageStore();
        var scheduler = new ManualDebounceScheduler();
        var associate = new AssociateViewModel(
            service, new FakeClock(FixedNow), autosaveDelay: scheduler.Delay, clipboardService: clipboard,
            morningMessageStore: store, formattedClipboardWriter: writer);
        await associate.PendingLoad;
        return new Harness(associate, service, clipboard, writer, store, scheduler);
    }

    private static AssociateProduct Product(string suffix, string name, SourceCategory category, decimal price) => new(
        AssociateProductIdentity.ForDatedProduct(category, suffix), name, category, IsCustom: false, price,
        OfficialDisplayPrice: null, ComparisonPriceAmount: null, PriceQualifier: null, DateSpecific: true, Today,
        new AssociateVerificationInfo(AssociateVerificationState.Verified, FixedNow, null, null), IncludeOnPdf: true, DisplayPriceOverride: null);

    [Fact]
    public async Task Open_ShowsThePassdownForTheOpenDate_WithoutSavingTheDraftOrCheckingOnline()
    {
        var h = await CreateAsync();
        var savesBefore = h.Service.SaveCalls.Count;
        var checksBefore = h.Service.CheckOnlineCalls.Count;

        await h.Associate.OpenMorningMessageCommand.ExecuteAsync(null);

        Assert.True(h.Message.IsOpen);
        Assert.StartsWith("Good Morning!\r\n\r\nPark Hours: 11:00 AM - 8:00 PM\r\nAvenue: 10:15 AM\r\nNorth Gate: 10:30 AM", h.Message.PreviewText, StringComparison.Ordinal);
        Assert.Contains("Daily Admission\r\nPark Ticket: $59.00\r\n\r\nFast Lane\r\nFast Lane Reserve: $65.00", h.Message.PreviewText, StringComparison.Ordinal);
        Assert.DoesNotContain("Gold Season Pass", h.Message.PreviewText, StringComparison.Ordinal);
        Assert.Contains(h.Message.Notices, notice => notice.Contains("Weather is left out", StringComparison.Ordinal));
        Assert.Equal(savesBefore, h.Service.SaveCalls.Count);
        Assert.Equal(checksBefore, h.Service.CheckOnlineCalls.Count);
        Assert.Equal(Today, h.Associate.SelectedDate);
    }

    [Fact]
    public async Task Open_IncludesUnsavedPassdownEdits()
    {
        var h = await CreateAsync();
        h.Associate.ProjectedAttendanceText = "13000";

        await h.Associate.OpenMorningMessageCommand.ExecuteAsync(null);

        Assert.Contains("Projected Attendance: 13,000", h.Message.PreviewText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CopyFormatted_WritesHtmlAndTheSamePlainText()
    {
        var h = await CreateAsync();
        await h.Associate.OpenMorningMessageCommand.ExecuteAsync(null);
        h.Message.Reminders = "- Continue audits";

        await h.Message.CopyFormattedCommand.ExecuteAsync(null);

        var (html, plain) = Assert.Single(h.Writer.Writes);
        Assert.Contains("<ul><li>Continue audits</li></ul>", html, StringComparison.Ordinal);
        Assert.Contains("<b>Park Hours:</b>", html, StringComparison.Ordinal);
        Assert.Equal(h.Message.PreviewText, plain);
        Assert.Empty(h.Clipboard.Texts);
        Assert.False(h.Message.StatusIsError);
    }

    [Fact]
    public async Task CopyFormatted_FallsBackToPlainText_AndSaysSo()
    {
        var h = await CreateAsync();
        h.Writer.FailWith = new InvalidOperationException("busy");
        await h.Associate.OpenMorningMessageCommand.ExecuteAsync(null);

        await h.Message.CopyFormattedCommand.ExecuteAsync(null);

        Assert.Equal(h.Message.PreviewText, Assert.Single(h.Clipboard.Texts));
        Assert.Contains("plain text", h.Message.StatusMessage, StringComparison.Ordinal);
        Assert.False(h.Message.StatusIsError);
    }

    [Fact]
    public async Task CopyFormatted_OnAPlatformWithoutFormattedCopy_CopiesPlainText()
    {
        var h = await CreateAsync();
        h.Writer.IsSupported = false;
        await h.Associate.OpenMorningMessageCommand.ExecuteAsync(null);

        await h.Message.CopyFormattedCommand.ExecuteAsync(null);

        Assert.Empty(h.Writer.Writes);
        Assert.Single(h.Clipboard.Texts);
    }

    [Fact]
    public async Task ClipboardFailure_ShowsAShortError_NeverThrows()
    {
        var h = await CreateAsync();
        h.Clipboard.FailWith = new InvalidOperationException("locked");
        await h.Associate.OpenMorningMessageCommand.ExecuteAsync(null);

        await h.Message.CopyPlainTextCommand.ExecuteAsync(null);

        Assert.True(h.Message.StatusIsError);
        Assert.Equal("Couldn't copy to the clipboard. Try again.", h.Message.StatusMessage);
    }

    [Fact]
    public async Task MessageText_IsSavedPerDate_AfterTheDebounce_AndNeverInTheDraft()
    {
        var h = await CreateAsync();
        await h.Associate.OpenMorningMessageCommand.ExecuteAsync(null);
        var savesBefore = h.Service.SaveCalls.Count;

        h.Message.OdNotes = "- Outgate will be open";
        h.Scheduler.ElapseLatest();
        await h.Message.PendingSave;

        Assert.Equal("- Outgate will be open", (await h.Store.LoadContentAsync(Today)).OdNotes);
        Assert.Equal(MorningMessageContent.Empty, await h.Store.LoadContentAsync(Today.AddDays(1)));
        Assert.Equal(savesBefore, h.Service.SaveCalls.Count);
    }

    [Fact]
    public async Task Close_FlushesUnsavedText_AndReopenRestoresIt()
    {
        var h = await CreateAsync();
        await h.Associate.OpenMorningMessageCommand.ExecuteAsync(null);
        h.Message.BreakPlan = "Admission One: A 3:15 covered by B";
        h.Message.Greeting = "Gooood Morning!";

        await h.Message.CloseCommand.ExecuteAsync(null);
        Assert.False(h.Message.IsOpen);

        await h.Associate.OpenMorningMessageCommand.ExecuteAsync(null);
        Assert.Equal("Admission One: A 3:15 covered by B", h.Message.BreakPlan);
        Assert.StartsWith("Gooood Morning!", h.Message.PreviewText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChangingTheAssociateDate_ClosesTheMessage_AndKeepsItsTextOnItsOwnDate()
    {
        var h = await CreateAsync();
        await h.Associate.OpenMorningMessageCommand.ExecuteAsync(null);
        h.Message.Reminders = "- For today only";

        h.Associate.SelectedDate = Today.AddDays(1);
        await h.Associate.PendingLoad;
        await h.Message.PendingSave;

        Assert.False(h.Message.IsOpen);
        Assert.Equal("- For today only", (await h.Store.LoadContentAsync(Today)).Reminders);
        Assert.Equal(MorningMessageContent.Empty, await h.Store.LoadContentAsync(Today.AddDays(1)));
    }

    [Fact]
    public async Task ReusePreviousReminders_CopiesTheMostRecentEarlierDate_OnlyWhenPressed()
    {
        var h = await CreateAsync();
        await h.Store.SaveContentAsync(Today.AddDays(-2), MorningMessageContent.Empty with { Reminders = "- Older" });
        await h.Store.SaveContentAsync(Today.AddDays(-1), MorningMessageContent.Empty with { Reminders = "- Yesterday" });
        await h.Associate.OpenMorningMessageCommand.ExecuteAsync(null);
        Assert.Equal(string.Empty, h.Message.Reminders);

        await h.Message.ReusePreviousRemindersCommand.ExecuteAsync(null);

        Assert.Equal("- Yesterday", h.Message.Reminders);
    }

    [Theory]
    [InlineData(AssociateTeamsCopyKind.OperationsSummary)]
    [InlineData(AssociateTeamsCopyKind.OperationsAndPricing)]
    public async Task OriginalCopyActions_StillCopyPlainTextOnly(AssociateTeamsCopyKind kind)
    {
        var h = await CreateAsync();

        await h.Associate.CopyForTeamsCommand.ExecuteAsync(kind);

        Assert.Single(h.Clipboard.Texts);
        Assert.Empty(h.Writer.Writes);
    }
}
