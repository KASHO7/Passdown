using System.Text.RegularExpressions;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.MorningMessage;
using Carowinds.Passdown.Desktop.Controls;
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
        Assert.Contains("<p><b>Park Hours:</b> 11:00 AM - 8:00 PM<br>", html, StringComparison.Ordinal);
        Assert.Contains("<br>Park Ticket: $59.00", html, StringComparison.Ordinal); // Phase 43B: ticket names are regular weight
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

    /// <summary>Phase 43B (spec §24.6): the preview control shows the copied message's emphasis over exactly the plain words.</summary>
    [Fact]
    public async Task Preview_ShowsTheEmphasisCopyFormattedUses_AndSelectsThePlainWords()
    {
        var h = await CreateAsync();
        await h.Associate.OpenMorningMessageCommand.ExecuteAsync(null);
        h.Message.BreakPlan = "Admission One: Synthetic A 3:15 covered by Synthetic B";
        h.Message.Reminders = "- Continue audits";
        await h.Message.CopyFormattedCommand.ExecuteAsync(null);
        var (html, plain) = Assert.Single(h.Writer.Writes);

        var purple = new SolidColorBrush(Color.Parse("#8054B3"));
        var block = new MorningMessagePreviewBlock { Runs = h.Message.PreviewRuns, BreakTimeBrush = purple };
        var runs = block.Inlines!.OfType<Run>().ToList();
        var copiedBold = Regex.Matches(html, "<b>(.*?)</b>").Select(m => Regex.Replace(m.Groups[1].Value, "<[^>]+>", string.Empty));

        Assert.Equal(copiedBold, runs.Where(r => r.FontWeight == FontWeight.Bold).Select(r => r.Text));
        Assert.Equal("3:15", Assert.Single(runs, r => ReferenceEquals(r.Foreground, purple)).Text); // Phase 43B2: only the break time is coloured
        var dark = new SolidColorBrush(Color.Parse("#B794E0"));
        block.BreakTimeBrush = dark; // a theme switch while open
        Assert.Equal("3:15", Assert.Single(block.Inlines!.OfType<Run>(), r => ReferenceEquals(r.Foreground, dark)).Text);
        Assert.Equal(plain, string.Concat(runs.Select(r => r.Text)));
        block.SelectAll();
        Assert.Equal(plain, block.SelectedText);

        Assert.Contains("<controls:MorningMessagePreviewBlock x:Name=\"PreviewText\" Runs=\"{Binding PreviewRuns}\"",
            File.ReadAllText(MarkupFiles.Find("src/Carowinds.Passdown.Desktop/Views/MorningMessageView.axaml")), StringComparison.Ordinal);

        Assert.Contains("BreakTimeBrush=\"{DynamicResource PassdownBreakTimeBrush}\"",
            File.ReadAllText(MarkupFiles.Find("src/Carowinds.Passdown.Desktop/Views/MorningMessageView.axaml")), StringComparison.Ordinal);

        h.Message.Reminders = "- Changed while open";
        block.Runs = h.Message.PreviewRuns;
        Assert.Equal(h.Message.PreviewText, string.Concat(block.Inlines!.OfType<Run>().Select(r => r.Text)));
        Assert.Contains("• Changed while open", h.Message.PreviewText, StringComparison.Ordinal);
    }

    /// <summary>Phase 43B2: the break-time colour is readable (4.5:1) on the dialog surface in both themes.</summary>
    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void BreakTimeColour_IsReadableOnTheDialog(string theme)
    {
        var tokens = File.ReadAllText(MarkupFiles.Find("src/Carowinds.Passdown.Desktop/Themes/PassdownTokens.axaml"));
        var section = tokens[tokens.IndexOf($"<ResourceDictionary x:Key=\"{theme}\">", StringComparison.Ordinal)..];
        double Luminance(string key)
        {
            var colour = Color.Parse(Regex.Match(section, $"x:Key=\"{key}\" Color=\"(#[0-9A-F]{{6}})\"").Groups[1].Value);
            static double Channel(byte value) => value / 255d is var c && c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            return 0.2126 * Channel(colour.R) + 0.7152 * Channel(colour.G) + 0.0722 * Channel(colour.B);
        }

        var (text, surface) = (Luminance("PassdownBreakTimeBrush"), Luminance("PassdownPopupSurfaceBrush"));
        Assert.True((Math.Max(text, surface) + 0.05) / (Math.Min(text, surface) + 0.05) >= 4.5);
    }
}
