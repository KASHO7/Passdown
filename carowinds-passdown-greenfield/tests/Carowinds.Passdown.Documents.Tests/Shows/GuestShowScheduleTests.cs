using Carowinds.Passdown.Application.Retrieval;
using Carowinds.Passdown.Application.Shows;
using Carowinds.Passdown.Documents.Shows;
using Carowinds.Passdown.Documents.Tests.Associate.TestSupport;
using UglyToad.PdfPig;

namespace Carowinds.Passdown.Documents.Tests.Shows;

/// <summary>
/// Phase 41A (docs/phase41a-guest-shows-printing.md): the guest Shows printout — which dates may print, what is
/// printed (names, venues, every time, the source note; never ids or internal data), ordering, de-duplication, Eastern
/// time and DST, and the real QuestPDF output (US Letter, one page normally, clean pagination, no blank pages).
/// Synthetic show data only. Set <c>GUEST_SHOWS_REFERENCE_DIR</c> to write the review renders there.
/// </summary>
public sealed class GuestShowScheduleTests
{
    /// <summary>Thursday 2026-07-02 10:05 AM EDT.</summary>
    private static readonly DateTimeOffset SummerNow = new(2026, 7, 2, 14, 5, 0, TimeSpan.Zero);

    /// <summary>Friday 2026-12-11 6:05 AM EST.</summary>
    private static readonly DateTimeOffset WinterNow = new(2026, 12, 11, 11, 5, 0, TimeSpan.Zero);

    private static readonly DateOnly July4 = new(2026, 7, 4);

    private static TimeOnly T(int hour, int minute = 0) => new(hour, minute);

    private static readonly ScheduledShow Bubbles = new("SHOW-030-00178", "Gazillion Bubble Show", "Carowinds Theatre", [T(13, 15), T(14, 45), T(16, 30)]);
    private static readonly ScheduledShow Parade = new("SHOW-030-00174", "Splash Parade", null, [T(17), T(12)]);
    private static readonly ScheduledShow Trivia = new("SHOW-030-00182", "Uncle Sam's American Trivia", "Plaza", [T(10, 30), T(11, 30)]);
    private static readonly ScheduledShow LateNight = new("SHOW-030-00190", "Late Night Dance Party", "County Fair Stage", [T(0, 15), T(23, 30)]);

    private static ShowScheduleView Scheduled(DateOnly date, DateTimeOffset verifiedAt, params ScheduledShow[] shows) =>
        new(date, ShowScheduleState.Scheduled, shows, false, verifiedAt, verifiedAt);

    private static GuestShowScheduleDocumentModel Model(params ScheduledShow[] shows) =>
        GuestShowScheduleBuilder.Build(Scheduled(July4, SummerNow, shows), SummerNow).Document!;

    private static readonly GuestShowSchedulePdfGenerator Generator = new();

    // ---- Which dates can print -------------------------------------------------------------------------

    [Fact]
    public void Scheduled_IsPrintable_ForTheExactSelectedDate_InFull()
    {
        var plan = GuestShowScheduleBuilder.Build(Scheduled(July4, SummerNow, Bubbles), SummerNow);

        Assert.True(plan.CanPrint);
        Assert.Equal(GuestShowScheduleAvailability.Available, plan.Availability);
        Assert.Equal(July4, plan.Date);
        Assert.Equal(July4, plan.Document!.Date);
        Assert.Equal("Saturday, July 4, 2026", plan.DateText);
        Assert.Equal("Saturday, July 4, 2026", plan.Document.DateText);
        Assert.Null(plan.Message);
        Assert.Null(plan.Caution);
    }

    [Theory]
    [InlineData(ShowScheduleState.NoShows, GuestShowScheduleAvailability.NoShows, "No shows are scheduled for Saturday, July 4, 2026")]
    [InlineData(ShowScheduleState.ParkClosed, GuestShowScheduleAvailability.ParkClosed, "The park is closed on Saturday, July 4, 2026")]
    [InlineData(ShowScheduleState.NotPublished, GuestShowScheduleAvailability.NotPublished, "is not published yet")]
    [InlineData(ShowScheduleState.NotChecked, GuestShowScheduleAvailability.NotAvailable, "hasn't been checked yet")]
    [InlineData(ShowScheduleState.CouldNotCheck, GuestShowScheduleAvailability.NotAvailable, "no verified schedule is saved on this computer")]
    [InlineData(ShowScheduleState.HistoricalNotAvailable, GuestShowScheduleAvailability.NotAvailable, "No show schedule was recorded for this past date")]
    public void WithoutVerifiedPerformances_NothingPrints_AndTheReasonIsHonest(ShowScheduleState state, GuestShowScheduleAvailability expected, string messagePart)
    {
        var plan = GuestShowScheduleBuilder.Build(new ShowScheduleView(July4, state, [], state == ShowScheduleState.CouldNotCheck, null, null), SummerNow);

        Assert.False(plan.CanPrint);
        Assert.Null(plan.Document);
        Assert.Equal(expected, plan.Availability);
        Assert.Contains(messagePart, plan.Message);
        if (state != ShowScheduleState.NoShows)
        {
            Assert.DoesNotContain("No shows are scheduled", plan.Message); // only a confirmed empty schedule says so
        }
    }

    [Fact]
    public void StaleVerifiedSchedule_StillPrints_WithAnInAppCaution_AndThePaperSaysWhenItWasChecked()
    {
        var verifiedAt = SummerNow.AddDays(-1);
        var view = Scheduled(July4, verifiedAt, Bubbles) with { LastCheckFailed = true, LastCheckedAt = SummerNow };

        var plan = GuestShowScheduleBuilder.Build(view, SummerNow);

        Assert.True(plan.CanPrint);
        Assert.Equal("The latest online check failed. This printout uses the official schedule last verified July 1, 2026 at 10:05 AM ET.", plan.Caution);
        Assert.Contains("as checked July 1, 2026 at 10:05 AM ET", plan.Document!.SourceNote);
        Assert.DoesNotContain("failed", plan.Document.SourceNote); // debug detail stays out of the guest handout
    }

    [Fact]
    public void PastDate_WithARecordedSchedule_Prints_AndSaysItIsAPastDate()
    {
        var plan = GuestShowScheduleBuilder.Build(Scheduled(July4, SummerNow, Bubbles), SummerNow.AddDays(5));

        Assert.True(plan.CanPrint);
        Assert.Equal("This is a past date. The printout shows the schedule recorded for it.", plan.Caution);
    }

    [Fact]
    public void SourceNote_UsesEasternTime_AcrossDaylightSaving()
    {
        var summer = GuestShowScheduleBuilder.Build(Scheduled(July4, SummerNow, Bubbles), SummerNow).Document!;
        var winterDate = new DateOnly(2026, 12, 12);
        var winter = GuestShowScheduleBuilder.Build(Scheduled(winterDate, WinterNow, Bubbles), WinterNow).Document!;

        Assert.Equal("Show times are from the official Carowinds schedule as checked July 2, 2026 at 10:05 AM ET. Performances and times are subject to change.", summer.SourceNote);
        Assert.Equal("Show times are from the official Carowinds schedule as checked December 11, 2026 at 6:05 AM ET. Performances and times are subject to change.", winter.SourceNote);
        Assert.Equal("Saturday, December 12, 2026", winter.DateText);
    }

    // ---- What prints, and in what order ------------------------------------------------------------------

    [Fact]
    public void Rows_AreOneShowEach_OrderedByFirstPerformance_WithEveryTime()
    {
        var model = Model(LateNight, Bubbles, Parade, Trivia);

        Assert.Equal(["Uncle Sam's American Trivia", "Splash Parade", "Gazillion Bubble Show", "Late Night Dance Party"], model.Shows.Select(row => row.Name));
        Assert.Equal(["10:30 AM", "11:30 AM"], model.Shows[0].Times);
        Assert.Equal(["12:00 PM", "5:00 PM"], model.Shows[1].Times); // published out of order; printed in order
        Assert.Equal(["1:15 PM", "2:45 PM", "4:30 PM"], model.Shows[2].Times);
        Assert.Equal(["11:30 PM", "12:15 AM"], model.Shows[3].Times); // after midnight belongs to the end of the operating day
    }

    [Fact]
    public void Venues_PrintWhenPublished_AndAreNeverInvented()
    {
        var model = Model(Parade, Trivia);

        Assert.Equal("Plaza", model.Shows.Single(row => row.Name == "Uncle Sam's American Trivia").Venue);
        Assert.Null(model.Shows.Single(row => row.Name == "Splash Parade").Venue);
    }

    [Fact]
    public void DuplicateTimes_AndDuplicateShows_PrintOnce()
    {
        var doubled = Bubbles with { Times = [T(13, 15), T(13, 15), T(14, 45)] };

        var model = Model(doubled, doubled, Parade);

        Assert.Single(model.Shows, row => row.Name == "Gazillion Bubble Show");
        Assert.Equal(["1:15 PM", "2:45 PM"], model.Shows.Single(row => row.Name == "Gazillion Bubble Show").Times);
    }

    [Fact]
    public void ShowsWithoutTimes_AreNotPerformances_AndDisplayTextIsTidied()
    {
        var timeless = new ScheduledShow("SHOW-030-00200", "Character Meet", "Plaza", []);
        var spaced = new ScheduledShow("SHOW-030-00201", "  Spaced   Name ", "Main  Stage ", [T(15)]);

        var model = Model(timeless, spaced);

        var row = Assert.Single(model.Shows);
        Assert.Equal("Spaced Name", row.Name);
        Assert.Equal("Main Stage", row.Venue);
    }

    [Fact]
    public void FileAndPrintNames_CarryTheSelectedDate()
    {
        Assert.Equal("Carowinds-Show-Schedule-2026-07-04.pdf", GuestShowScheduleBuilder.SuggestedFileName(July4));
        Assert.Equal("Carowinds Show Schedule 2026-07-04", GuestShowScheduleBuilder.PrintDocumentName(July4));
    }

    // ---- The generated PDF ----------------------------------------------------------------------------------

    [Fact]
    public void NormalSchedule_IsOneUsLetterPortraitPage_WithTitleDateShowsVenuesTimesAndSourceNote()
    {
        var model = Model(Bubbles, Parade, Trivia, LateNight);
        var pdf = Generator.Generate(model);

        AssertComplete(model, pdf); // every word of every name, also of one that wraps
        Assert.Equal((1, 1, 20f), (pdf.PageCount, pdf.Columns, pdf.TextSize));
        Assert.Equal(July4, pdf.Date);
        using (var document = PdfDocument.Open(pdf.Bytes))
        {
            Assert.Equal(1, document.NumberOfPages);
            var page = document.GetPage(1);
            Assert.Equal(612, page.Width, 0.5);
            Assert.Equal(792, page.Height, 0.5);
        }

        var text = AllText(pdf.Bytes);
        foreach (var expected in new[]
        {
            "Carowinds Show Schedule", "Saturday, July 4, 2026", "SHOW", "SHOWTIMES",
            "Gazillion Bubble Show", "Carowinds Theatre", "1:15 PM", "2:45 PM", "4:30 PM",
            "Splash Parade", "12:00 PM", "5:00 PM", "Uncle", "Sam's", "American", "Trivia", "Plaza", "10:30 AM", "11:30 AM",
            "Late", "Night", "Dance", "Party", "11:30 PM", "12:15 AM",
            "Performances and times are subject to change.",
        })
        {
            Assert.Contains(expected, text);
        }

        Assert.DoesNotContain("Page 1", text); // page numbers only when there is more than one page
    }

    [Fact]
    public void InternalIdentifiers_AndOperationalData_NeverReachThePaper()
    {
        var text = AllText(Generator.Generate(Model(Bubbles, Parade, Trivia)).Bytes);

        foreach (var forbidden in new[] { "SHOW-030", "fims", "name:", "Selected", "Passdown", "Attendance", "Notes", "Placement", "$", "Weather", "latest check failed" })
        {
            Assert.DoesNotContain(forbidden, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void LongShowAndVenueNames_WrapRatherThanClip()
    {
        const string longName = "An Extraordinarily Long Seasonal Entertainment Showcase Title That Must Wrap Across Several Lines Cleanly";
        const string longVenue = "The Very Long Venue Name Beside The Main Gate Plaza Entrance And Fountain";
        var show = new ScheduledShow("SHOW-030-00300", longName, longVenue, [T(11), T(12), T(13), T(14), T(15), T(16), T(17), T(18), T(19)]);

        var pdf = Generator.Generate(Model(show));

        Assert.Equal(1, pdf.PageCount);
        var words = PdfInspector.Words(pdf.Bytes, 1);
        var missing = (longName + " " + longVenue).Split(' ').Where(word => !words.Contains(word)).ToList();
        Assert.Empty(missing);

        // Wrapped: the name's first and last words sit on different lines, inside the left column.
        var first = PdfInspector.FindWordBox(pdf.Bytes, 1, "Extraordinarily")!.Value;
        var last = PdfInspector.FindWordBox(pdf.Bytes, 1, "Cleanly")!.Value;
        Assert.True(last.Top < first.Top);
        var timesColumnLeft = PdfInspector.FindWordBox(pdf.Bytes, 1, "11:00")!.Value.Left;
        foreach (var word in longName.Split(' ').Distinct())
        {
            Assert.True(PdfInspector.FindWordBox(pdf.Bytes, 1, word)!.Value.Right < timesColumnLeft, $"'{word}' runs into the times column");
        }

        // Every one of the nine times survives the wrapped times list.
        foreach (var time in new[] { "11:00", "12:00", "1:00", "2:00", "3:00", "4:00", "5:00", "6:00", "7:00" })
        {
            Assert.Contains(time, words);
        }
    }

    [Fact]
    public void LongSchedule_PaginatesCleanly_EveryShowOnce_NoBlankPages_HeadingsOnEveryPage()
    {
        var shows = Enumerable.Range(1, 40)
            .Select(i => new ScheduledShow($"SHOW-030-{i:00000}", $"Synthetic Show {i:00}", i % 3 == 0 ? null : $"Synthetic Venue {i:00}", Enumerable.Range(0, 1 + (i % 6)).Select(k => T(10 + k, i % 60)).ToList()))
            .ToArray();

        var pdf = Generator.Generate(Model(shows));

        Assert.True(pdf.PageCount > 1);
        Assert.Equal(PdfInspector.CountPages(pdf.Bytes), pdf.PageCount);
        var all = string.Empty;
        for (var page = 1; page <= pdf.PageCount; page++)
        {
            var text = PageText(pdf.Bytes, page);
            Assert.Contains("Carowinds Show Schedule", text);
            Assert.Contains("SHOWTIMES", text); // the column labels repeat
            Assert.Contains("Synthetic Show", text); // no blank or heading-only page
            Assert.Contains($"Page {page} of {pdf.PageCount}", text);
            if (page > 1)
            {
                Assert.Contains("(continued)", text);
            }

            all += "\n" + text;
        }

        for (var i = 1; i <= 40; i++)
        {
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(all, $"Synthetic Show {i:00}(?!\\d)"));
        }

        Assert.Contains("subject to change", PageText(pdf.Bytes, pdf.PageCount));
    }

    [Fact]
    public void ABusyDayOfTwelveShows_StillFitsOnePage()
    {
        var shows = Enumerable.Range(1, 12)
            .Select(i => new ScheduledShow($"SHOW-030-{i:00000}", $"Synthetic Show {i:00}", $"Synthetic Venue {i:00}", Enumerable.Range(0, 2 + (i % 3)).Select(k => T(11 + (2 * k), 15 * (i % 4))).ToList()))
            .ToArray();

        Assert.Equal(1, Generator.Generate(Model(shows)).PageCount);
    }

    // ---- RC.19 Stage 8: one page with the largest readable text ---------------------------------------------

    /// <summary>Like the approved prototype's busy day: some long names, some without a venue, one to six times each.</summary>
    private static ScheduledShow[] Mixed(int count, int longNameEvery = 12) => [.. Enumerable.Range(1, count).Select(i => new ScheduledShow(
        $"SHOW-030-{i:00000}",
        i % longNameEvery == 0 ? $"Synthetic Seasonal Showcase With An Unusually Long Title {i:00}" : $"Synthetic Show {i:00}",
        i % 4 == 0 ? null : $"Synthetic Venue {i:00}",
        [.. Enumerable.Range(0, 1 + (i % 6)).Select(k => T(10 + (2 * k), (i * 5) % 60))]))];

    /// <summary>Everything printed exactly as often as the model has it, in readable sizes, inside the page and never over another word.</summary>
    private static void AssertComplete(GuestShowScheduleDocumentModel model, GuestShowSchedulePdf pdf)
    {
        using var document = PdfDocument.Open(pdf.Bytes);
        Assert.Equal(document.NumberOfPages, pdf.PageCount);
        Assert.InRange(pdf.TextSize, GuestShowSchedulePdfGenerator.SmallestTextSize, 20);
        var printed = new List<string>();
        foreach (var page in document.GetPages())
        {
            Assert.NotEmpty(page.Letters);
            Assert.True(page.Letters.Min(l => l.PointSize) >= 8.99, $"{page.Letters.Min(l => l.PointSize)} pt");
            var words = page.GetWords().ToList();
            printed.AddRange(words.SelectMany(w => w.Text.Replace('\u00A0', ' ').Split(' ')));
            Assert.All(words, w => Assert.True(w.BoundingBox.Left >= 40 && w.BoundingBox.Right <= 572 && w.BoundingBox.Bottom >= 36 && w.BoundingBox.Top <= 756, $"'{w.Text}' at {w.BoundingBox}"));
            for (var i = 0; i < words.Count; i++)
            {
                for (var j = i + 1; j < words.Count; j++)
                {
                    var (a, b) = (words[i].BoundingBox, words[j].BoundingBox);
                    Assert.False(Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left) > 0.5 && Math.Min(a.Top, b.Top) - Math.Max(a.Bottom, b.Bottom) > 0.5, $"'{words[i].Text}' over '{words[j].Text}'");
                }
            }
        }

        var counts = printed.CountBy(w => w).ToDictionary();
        foreach (var expected in model.Shows.SelectMany(s => $"{s.Name} {s.Venue} {string.Join(' ', s.Times)}".Split(' ', StringSplitOptions.RemoveEmptyEntries)).CountBy(w => w))
        {
            Assert.True(counts.GetValueOrDefault(expected.Key) >= expected.Value, $"'{expected.Key}' printed {counts.GetValueOrDefault(expected.Key)} of {expected.Value} times");
        }

        Assert.Contains("change.", printed);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(6, 1)]
    [InlineData(12, 1)]
    [InlineData(16, 1)] // two pages before RC.19
    [InlineData(20, 1)]
    [InlineData(26, 2)]
    [InlineData(60, 3)]
    public void Schedules_FitOnePageWhileReadable_AndAreAlwaysComplete(int shows, int mostPages)
    {
        var model = Model(Mixed(shows));
        var pdf = Generator.Generate(model);

        AssertComplete(model, pdf);
        Assert.InRange(pdf.PageCount, 1, mostPages);
        Assert.Equal(pdf.PageCount > 1, AllText(pdf.Bytes).Contains($"Page 1 of {pdf.PageCount}", StringComparison.Ordinal));
    }

    [Fact]
    public void FewerShows_GetLargerText_UpToALimit()
    {
        var sizes = new[] { 3, 6, 9, 12, 16, 20 }.Select(n => Generator.Generate(Model(Mixed(n))).TextSize).ToList();

        Assert.Equal(20, sizes[0]);
        Assert.Equal(sizes.OrderDescending(), sizes);
        Assert.True(sizes[^1] < sizes[0]);
    }

    [Fact]
    public void ManyTimesAndVeryLongWords_AreNeverCut()
    {
        var many = new ScheduledShow("SHOW-030-00400", "Synthetic All Day Show", "Synthetic Plaza", [.. Enumerable.Range(0, 44).Select(k => T(10 + (k / 4), k % 4 * 15))]);
        var model = Model([many, .. Mixed(9)]);
        AssertComplete(model, Generator.Generate(model));

        var word = string.Concat(Enumerable.Repeat("Synthetic", 7)); // 63 letters without a space
        var pdf = Generator.Generate(Model(new ScheduledShow("SHOW-030-00401", word, word + "Venue", [T(11)]), Bubbles));
        Assert.Contains(word, string.Concat(PdfInspector.Words(pdf.Bytes, 1)), StringComparison.Ordinal);
        Assert.Contains(word + "Venue", string.Concat(PdfInspector.Words(pdf.Bytes, 1)), StringComparison.Ordinal);
    }

    [Fact]
    public void AShowLongerThanAPage_StillPrintsEveryTime()
    {
        var all = new ScheduledShow("SHOW-030-00402", "Synthetic Endless Show", null, [.. Enumerable.Range(0, 720).Select(k => T(10, 0).AddMinutes(k))]);
        var model = Model(all, Parade);
        var pdf = Generator.Generate(model);

        AssertComplete(model, pdf);
        Assert.True(pdf.PageCount > 1);
    }

    [Fact]
    public void SameModel_GivesTheSameDocument()
    {
        var model = Model(Bubbles, Parade, Trivia);

        var first = Generator.Generate(model).Bytes;
        var second = Generator.Generate(model).Bytes;

        Assert.Equal(PdfInspector.WithoutGenerationTimestamps(first), PdfInspector.WithoutGenerationTimestamps(second));
    }

    [Fact]
    public void AnEmptySchedule_IsNeverRendered()
    {
        var empty = new GuestShowScheduleDocumentModel(July4, "Saturday, July 4, 2026", [], "note");

        Assert.Throws<ArgumentException>(() => Generator.Generate(empty));
    }

    [Fact]
    public void ReferenceRenders_AreWrittenOnlyWhenRequested()
    {
        var directory = Environment.GetEnvironmentVariable("GUEST_SHOWS_REFERENCE_DIR");
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "guest-shows-normal.pdf"), Generator.Generate(Model(Trivia, Parade, Bubbles, LateNight)).Bytes);
        var busy = Enumerable.Range(1, 26)
            .Select(i => new ScheduledShow($"SHOW-030-{i:00000}", i % 7 == 0 ? $"Synthetic Seasonal Showcase With An Unusually Long Name {i:00}" : $"Synthetic Show {i:00}", i % 4 == 0 ? null : $"Synthetic Venue {i:00}", Enumerable.Range(0, 1 + (i % 7)).Select(k => T(10 + k, (i * 5) % 60)).ToList()))
            .ToArray();
        File.WriteAllBytes(Path.Combine(directory, "guest-shows-busy.pdf"), Generator.Generate(Model(busy)).Bytes);
        foreach (var count in new[] { 6, 12, 16, 20, 26, 60 })
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var pdf = Generator.Generate(Model(Mixed(count)));
            File.WriteAllBytes(Path.Combine(directory, $"guest-shows-{count:00}.pdf"), pdf.Bytes);
            File.AppendAllText(Path.Combine(directory, "sizes.txt"), $"{count} shows: {pdf.PageCount} page(s), {pdf.Columns} column(s), {pdf.TextSize} pt, {watch.ElapsedMilliseconds} ms\n");
        }
    }

    /// <summary>One page's words in reading order, joined by single spaces (PdfPig's raw page text runs lines together).</summary>
    private static string PageText(byte[] pdf, int page) => string.Join(' ', PdfInspector.Words(pdf, page)).Replace('\u00A0', ' ');

    private static string AllText(byte[] pdf) =>
        string.Join('\n', Enumerable.Range(1, PdfInspector.CountPages(pdf)).Select(page => PageText(pdf, page)));
}
