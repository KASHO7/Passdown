using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.MorningMessage;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Documents.Associate;
using Carowinds.Passdown.Documents.MorningMessage;
using Carowinds.Passdown.Documents.Placement;
using Carowinds.Passdown.Domain.Ert;

namespace Carowinds.Passdown.Documents.Tests.MorningMessage;

/// <summary>Phase 39 (spec §24.4–§24.6): Morning Message content, order, omission and both renderings.</summary>
public sealed class MorningMessageBuilderTests
{
    private static readonly DateOnly Date = new(2026, 12, 5);

    private static AssociatePassdownDocumentModel Model(
        int? projected = 13000,
        int? preSolds = 663,
        bool unverified = false,
        IReadOnlyList<PdfProductCategory>? categories = null) => new(
        Date,
        "Saturday, December 5, 2026",
        new PdfParkHours(PdfParkHoursStatus.Open, "12:00 PM - 9:00 PM", null, "9:45 AM", "9:15 AM", null, null),
        new PdfAttendance(projected, preSolds),
        new PdfEarlyRideTime(EffectiveErtKind.Configured, null, null, ["Afterburn"], null),
        new PdfDailyFeature(null, null),
        [],
        categories ??
        [
            new PdfProductCategory("Daily Admission", ProductDisplaySection.DailyAdmission, PdfProductSectionTier.KeySelling,
                [Row("Park Ticket", "$55.00"), Row("No Price", null)]),
            new PdfProductCategory("Fast Lane", ProductDisplaySection.FastLane, PdfProductSectionTier.KeySelling,
                [Row("Fast Lane Reserve", "$49.00")]),
            new PdfProductCategory("Season Passes", ProductDisplaySection.SeasonPasses, PdfProductSectionTier.Reference,
                [Row("Gold Season Pass", "$129.00")]),
        ],
        unverified,
        "Generated");

    private static PdfProductRow Row(string name, string? price) => new(name, price, null, null, null);

    private static PdfWeatherOutlook Weather(DateOnly? date = null) => new(
        date ?? Date, PdfWeatherIcon.None, "41–52°F", "Partly cloudy", null, "Rain chance up to 20%", null, "NWS forecast 10:05 AM", "NWS 10:05 AM");

    private static readonly MorningMessageContent Content = new(
        string.Empty,
        "Admission One: Sample A 3:15 covered by Sample B\nToll Plaza: Sample C NB",
        "- PreK registration is closed\n  - Sub point\n- Continue audits",
        "- Outgate will be open");

    private static MorningMessageDocument Build(
        AssociatePassdownDocumentModel? model = null,
        MorningMessageContent? content = null,
        MorningMessagePreferences? preferences = null,
        PdfWeatherOutlook? weather = null) =>
        MorningMessageBuilder.Build(model ?? Model(), content ?? Content, preferences ?? MorningMessagePreferences.BuiltIn, weather ?? Weather());

    [Fact]
    public void Sections_FollowTheApprovedOrder()
    {
        var kinds = Build().Sections.Select(section => section.Kind);

        Assert.Equal(
        [
            MorningMessageSectionKind.Greeting, MorningMessageSectionKind.Operations, MorningMessageSectionKind.DapPlacement,
            MorningMessageSectionKind.Prices, MorningMessageSectionKind.BreakPlan, MorningMessageSectionKind.Reminders,
            MorningMessageSectionKind.OdNotes,
        ], kinds);
    }

    [Fact]
    public void PlainText_MatchesTheTeamsPostLayout()
    {
        var text = MorningMessagePlainTextRenderer.Render(Build());

        Assert.Equal(
            "Good Morning!\r\n\r\n"
            + "Park Hours: 12:00 PM - 9:00 PM\r\nAvenue: 9:15 AM\r\nNorth Gate: 9:45 AM\r\nProjected Attendance: 13,000\r\nPre-solds: 663\r\nERT: Afterburn\r\n"
            + "Weather: 41–52°F, Partly cloudy, Rain chance up to 20%\r\n\r\n"
            + "DAP/Placement\r\n\r\n"
            + "Daily Admission\r\nPark Ticket: $55.00\r\n\r\nFast Lane\r\nFast Lane Reserve: $49.00\r\n\r\n"
            + "Tentative Break Plan:\r\nAdmission One: Sample A 3:15 covered by Sample B\r\nToll Plaza: Sample C NB\r\n\r\n"
            + "Reminders:\r\n• PreK registration is closed\r\n    ◦ Sub point\r\n• Continue audits\r\n\r\n"
            + "OD Notes:\r\n• Outgate will be open",
            text);
    }

    [Fact]
    public void Operations_UseTheSameWordingAsCopyForTeams()
    {
        var model = Model();
        var operations = Build(model).Sections.Single(section => section.Kind == MorningMessageSectionKind.Operations);
        var lines = operations.Blocks.OfType<MorningMessageLine>().Where(line => line.Label != "Weather").Select(line => $"{line.Label}: {line.Text}");

        Assert.Equal(AssociateTeamsTextFormatter.FormatOperationsSummary(model), string.Join("\r\n", lines));
    }

    [Fact]
    public void Prices_OnlyDailyAdmissionAndFastLane_PricedRowsOnly()
    {
        var text = MorningMessagePlainTextRenderer.Render(Build());

        Assert.DoesNotContain("Gold Season Pass", text, StringComparison.Ordinal);
        Assert.DoesNotContain("No Price", text, StringComparison.Ordinal);
    }

    [Fact]
    public void NoSelectedPrices_LeavesThePricesSectionOut_AndSaysWhy()
    {
        var document = Build(Model(categories: []));

        Assert.DoesNotContain(document.Sections, section => section.Kind == MorningMessageSectionKind.Prices);
        Assert.Contains(document.Notices, notice => notice.Contains("Prices are left out", StringComparison.Ordinal));
    }

    /// <summary>Owner decision (Phase 43B2): the message carries no pricing note and no gap where it was; the app still says so beside the preview.</summary>
    [Fact]
    public void UnverifiedPrices_AddNothingToTheMessage_ButTheAppStillSaysSo()
    {
        var unverified = Build(Model(unverified: true));
        var verified = Build(Model());

        Assert.Equal(MorningMessagePlainTextRenderer.Render(verified), MorningMessagePlainTextRenderer.Render(unverified));
        Assert.Equal(MorningMessageHtmlRenderer.Render(verified), MorningMessageHtmlRenderer.Render(unverified));
        Assert.Equal(MorningMessagePlainTextRenderer.RenderRuns(verified), MorningMessagePlainTextRenderer.RenderRuns(unverified));
        Assert.DoesNotContain("re-verified", MorningMessageHtmlRenderer.Render(unverified), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<i>", MorningMessageHtmlRenderer.Render(unverified), StringComparison.Ordinal);
        Assert.Contains("Some prices are the last confirmed official prices (not re-verified today).", unverified.Notices);
        Assert.DoesNotContain(verified.Notices, notice => notice.Contains("not re-verified", StringComparison.Ordinal));
    }

    /// <summary>Owner decision 2026-12-10: the Teams weather line carries no source or issue time, and never parentheses.</summary>
    [Fact]
    public void WeatherLine_HasNoSourceOrTime()
    {
        var text = MorningMessageBuilder.WeatherText(Weather());

        Assert.Equal("41–52°F, Partly cloudy, Rain chance up to 20%", text);
        Assert.DoesNotContain("NWS", text, StringComparison.Ordinal);
        Assert.DoesNotContain("(", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Weather_IsLeftOut_WhenMissing_ForAnotherDate_OrSwitchedOff()
    {
        Assert.DoesNotContain("Weather:", MorningMessagePlainTextRenderer.Render(MorningMessageBuilder.Build(Model(), Content, MorningMessagePreferences.BuiltIn, null)), StringComparison.Ordinal);
        Assert.DoesNotContain("Weather:", MorningMessagePlainTextRenderer.Render(Build(weather: Weather(Date.AddDays(1)))), StringComparison.Ordinal);
        Assert.DoesNotContain("Weather:", MorningMessagePlainTextRenderer.Render(Build(preferences: MorningMessagePreferences.BuiltIn with { IncludeWeather = false })), StringComparison.Ordinal);
    }

    [Fact]
    public void EmptyTextSections_AreLeftOut_DapHeadingFollowsItsPreference()
    {
        var document = Build(content: MorningMessageContent.Empty, preferences: MorningMessagePreferences.BuiltIn with { IncludeDapPlacementHeading = false });

        Assert.DoesNotContain(document.Sections, section => section.Kind is MorningMessageSectionKind.BreakPlan or MorningMessageSectionKind.Reminders
            or MorningMessageSectionKind.OdNotes or MorningMessageSectionKind.DapPlacement);
    }

    [Fact]
    public void DapNote_ShowsTheSection_EvenWithTheHeadingSwitchedOff()
    {
        var document = Build(content: Content with { DapNote = "See images" }, preferences: MorningMessagePreferences.BuiltIn with { IncludeDapPlacementHeading = false });

        Assert.Contains(document.Sections, section => section.Kind == MorningMessageSectionKind.DapPlacement);
    }

    [Theory]
    [InlineData("* Star bullet", 1)]
    [InlineData("• Dot bullet", 1)]
    [InlineData("  - Indented first bullet", 1)]
    public void FreeText_RecognisesBulletMarkers(string line, int level)
    {
        var bullet = Assert.IsType<MorningMessageBullet>(Assert.Single(MorningMessageBuilder.FreeText(line, labelled: false)));
        Assert.Equal(level, bullet.Level);
    }

    [Fact]
    public void FreeText_BreakPlanLabels_SplitAtTheFirstColonSpace_NotAtTimes()
    {
        var line = Assert.IsType<MorningMessageLine>(Assert.Single(MorningMessageBuilder.FreeText("Guest Services: Sample 4:30 - 5:30 covered by Sample", labelled: true)));

        Assert.Equal("Guest Services", line.Label);
        Assert.Equal("Sample 4:30 - 5:30 covered by Sample", line.Text);
        Assert.Null(Assert.IsType<MorningMessageLine>(Assert.Single(MorningMessageBuilder.FreeText("Kashyap 3:15 covered later", labelled: true))).Label);
    }

    [Fact]
    public void Html_UsesOnlyTeamsSafeTags_AndBoldLabels_AndNestedBullets()
    {
        var html = MorningMessageHtmlRenderer.Render(Build());

        Assert.Contains("<b>Park Hours:</b> 12:00 PM - 9:00 PM<br>", html, StringComparison.Ordinal);
        Assert.Contains("<b><span style=\"color:#6AAF3D\">Admission One:</span></b> Sample A <b><span style=\"color:#8054B3\">3:15</span></b> covered by Sample B", html, StringComparison.Ordinal);
        Assert.Contains("<ul><li>PreK registration is closed<ul><li>Sub point</li></ul></li><li>Continue audits</li></ul>", html, StringComparison.Ordinal);
        Assert.Contains("color:#4A90D9", html, StringComparison.Ordinal);
        var tags = System.Text.RegularExpressions.Regex.Matches(html, "</?([a-z]+)").Select(match => match.Groups[1].Value).Distinct();
        Assert.All(tags, tag => Assert.Contains(tag, new[] { "p", "br", "b", "span", "ul", "li" }));
    }

    [Fact]
    public void Html_EncodesTypedText()
    {
        var html = MorningMessageHtmlRenderer.Render(Build(content: Content with { OdNotes = "- <script>alert(1)</script> & more" }));

        Assert.DoesNotContain("<script>", html, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt; &amp; more", html, StringComparison.Ordinal);
    }

    [Fact]
    public void PlainAndHtml_CarryTheSameWordsInTheSameOrder()
    {
        var document = Build(model: Model(unverified: true));
        static string[] Words(string text) => System.Text.RegularExpressions.Regex.Replace(System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(text, "<[^>]+>", " ")), "[•◦]", " ")
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(Words(MorningMessagePlainTextRenderer.Render(document)), Words(MorningMessageHtmlRenderer.Render(document)));
    }

    // Phase 40 (spec §24.4 item 3, §24.6, §24A.6): section spacing and the placement picture.
    private static readonly byte[] SamplePng = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];

    private static MorningMessagePlacementPicture Placement(DateOnly? date = null) => new(date ?? Date, SamplePng);

    [Fact]
    public void Html_PutsABlankParagraphBetweenSections()
    {
        var html = MorningMessageHtmlRenderer.Render(Build());

        Assert.Contains(MorningMessageHtmlRenderer.SectionGap, html, StringComparison.Ordinal);
        Assert.False(html.StartsWith(MorningMessageHtmlRenderer.SectionGap, StringComparison.Ordinal));
        Assert.DoesNotContain(MorningMessageHtmlRenderer.SectionGap + MorningMessageHtmlRenderer.SectionGap, html, StringComparison.Ordinal);
    }

    [Fact]
    public void PlacementPicture_IsEmbeddedInHtml_AndLeftOutOfPlainText_WithANotice()
    {
        var document = MorningMessageBuilder.Build(Model(), Content, MorningMessagePreferences.BuiltIn, Weather(), Placement());

        var html = MorningMessageHtmlRenderer.Render(document);
        var dap = html.IndexOf("DAP/Placement", StringComparison.Ordinal);
        var img = html.IndexOf("<img src=\"data:image/png;base64," + Convert.ToBase64String(SamplePng) + "\"", StringComparison.Ordinal);
        Assert.True(dap >= 0 && img > dap, "the picture sits under the DAP/Placement heading");
        Assert.Contains("width=\"" + MorningMessageHtmlRenderer.PlacementPictureWidth + "\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<table", html, StringComparison.Ordinal);

        var plain = MorningMessagePlainTextRenderer.Render(document);
        Assert.DoesNotContain("base64", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("Admissions Placement", plain, StringComparison.Ordinal);
        Assert.Contains(MorningMessageBuilder.PlacementPictureNotice, document.Notices);
    }

    [Fact]
    public void PlacementPicture_IsLeftOut_WhenSwitchedOff_EmptyOrForAnotherDate()
    {
        static MorningMessageDocument Doc(MorningMessagePreferences preferences, MorningMessagePlacementPicture picture) =>
            MorningMessageBuilder.Build(Model(), Content, preferences, Weather(), picture);

        foreach (var document in new[]
        {
            Doc(MorningMessagePreferences.BuiltIn with { IncludePlacement = false }, Placement()),
            Doc(MorningMessagePreferences.BuiltIn, Placement(Date.AddDays(1))),
            Doc(MorningMessagePreferences.BuiltIn, new MorningMessagePlacementPicture(Date, [])),
        })
        {
            Assert.DoesNotContain("<img", MorningMessageHtmlRenderer.Render(document), StringComparison.Ordinal);
            Assert.DoesNotContain(MorningMessageBuilder.PlacementPictureNotice, document.Notices);
        }
    }

    // ----- Phase 43B (spec §24.6): lighter typography — what is bold, and the same emphasis in preview and copy -----

    private static string[] BoldInHtml(string html) => System.Text.RegularExpressions.Regex.Matches(html, "<b>(.*?)</b>")
        .Select(match => System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(match.Groups[1].Value, "<[^>]+>", string.Empty)))
        .ToArray();

    private static string[] BoldInPreview(MorningMessageDocument document) => MorningMessagePlainTextRenderer.RenderRuns(document)
        .Where(run => run.Emphasis != MorningMessageEmphasis.Regular).Select(run => run.Text).ToArray();

    private static readonly string[] ApprovedBold =
    [
        "Good Morning!", "Park Hours:", "Avenue:", "North Gate:", "Projected Attendance:", "Pre-solds:", "ERT:", "Weather:", "DAP/Placement",
        "Daily Admission", "Fast Lane", "Tentative Break Plan:", "Admission One:", "3:15", "Toll Plaza:", "Reminders:", "OD Notes:",
    ];

    /// <summary>The whole list: operations values, ticket names, prices, employee names and typed text are regular (Phase 43B2).</summary>
    [Fact]
    public void Bold_IsOnlyTheGreetingHeadingsOperationsLabelsAndBreaks_InCopyAndPreviewAlike()
    {
        var document = Build(Model(unverified: true), Content with { DapNote = "See the picture" });

        Assert.Equal(ApprovedBold, BoldInHtml(MorningMessageHtmlRenderer.Render(document)));
        Assert.Equal(ApprovedBold, BoldInPreview(document));
    }

    [Fact]
    public void Headings_KeepTheirColoursAndTheGreetingItsSize()
    {
        var html = MorningMessageHtmlRenderer.Render(Build());

        Assert.Contains("<b><span style=\"font-size:18pt\">Good Morning!</span></b>", html, StringComparison.Ordinal);
        Assert.Contains("<b><span style=\"color:#4A90D9\">Tentative Break Plan:</span></b>", html, StringComparison.Ordinal);
        Assert.Contains("<b><span style=\"color:#D24C9A\">Reminders:</span></b>", html, StringComparison.Ordinal);
        Assert.Contains("<b><span style=\"color:#E08A2E\">OD Notes:</span></b>", html, StringComparison.Ordinal);
    }

    /// <summary>A typed warning keeps its words, escaped in the copy.</summary>
    [Fact]
    public void TypedWarnings_KeepTheirWords_Escaped()
    {
        var document = Build(content: Content with { Reminders = "WARNING: <Gate 2> & bridge closed" });

        Assert.Contains("WARNING: &lt;Gate 2&gt; &amp; bridge closed", MorningMessageHtmlRenderer.Render(document), StringComparison.Ordinal);
        Assert.Contains("WARNING: <Gate 2> & bridge closed", MorningMessagePlainTextRenderer.Render(document), StringComparison.Ordinal);
    }

    // ----- Phase 43B2: break times -----

    [Theory]
    [InlineData("Admission One: Sample A 3:15 covered by Sample B", "3:15")]
    [InlineData("Admission One: Sample A 3:15 covered by Sample B, Sample C 3:45 covered by Sample B", "3:15|3:45")]
    [InlineData("Guest Services: Sample A 4:30 - 5:30 PM covered by Sample B", "4:30 - 5:30 PM")]
    [InlineData("Guest Services: Sample A 4:30pm covered by Sample B", "4:30pm")]
    [InlineData("Sample A 5:15 covered by Sample B", "5:15")] // no location typed
    [InlineData("Toll Plaza: Sample A covered by Sample B", "")] // no time yet
    [InlineData("Toll Plaza: Sample A", "")]
    [InlineData("Toll Plaza:", "")]
    [InlineData("South Gate: Sample7 1270 2-3 $4:50 9:75 25:10 1:2:30", "")] // numbers that are not times
    [InlineData("All breaks end before the 6:00 parade", "")] // a sentence, not a break
    public void BreakTimes_AreTheOnlyMarkedText_AndTheLineIsUnchanged(string typed, string expected)
    {
        var line = Assert.IsType<MorningMessageLine>(Assert.Single(MorningMessageBuilder.FreeText(typed, labelled: true)));

        Assert.Equal(expected, string.Join('|', line.Parts().Where(part => part.IsBreakTime).Select(part => part.Text)));
        Assert.Equal(line.Text, string.Concat(line.Parts().Select(part => part.Text)));
        Assert.All(line.Parts(), part => Assert.NotEmpty(part.Text));

        var document = Build(content: MorningMessageContent.Empty with { BreakPlan = typed });
        Assert.EndsWith("Tentative Break Plan:\r\n" + typed, MorningMessagePlainTextRenderer.Render(document), StringComparison.Ordinal);
        var purple = System.Text.RegularExpressions.Regex.Matches(MorningMessageHtmlRenderer.Render(document), "<b><span style=\"color:#8054B3\">(.*?)</span></b>").Select(match => match.Groups[1].Value);
        Assert.Equal(expected, string.Join('|', purple));
        Assert.Equal(expected, string.Join('|', MorningMessagePlainTextRenderer.RenderRuns(document).Where(run => run.Emphasis == MorningMessageEmphasis.BreakTime).Select(run => run.Text)));
    }

    /// <summary>Hours, reminders, notes and the DAP note hold times too; only the Break Plan's are coloured. Typed markup beside a time stays escaped.</summary>
    [Fact]
    public void TimesElsewhere_AreNotMarked_AndBreakTextIsEscaped()
    {
        var html = MorningMessageHtmlRenderer.Render(Build(content: new MorningMessageContent(
            "Sample A 2:00 covered by Sample B", "Gate <1>: <b>A</b> & C 3:15 covered by \"D\"", "Sample A 10:30 covered by Sample B", "- Outgate: 8:30 covered")));

        Assert.Equal(1, html.Split("#8054B3").Length - 1);
        Assert.Contains("Gate &lt;1&gt;:</span></b> &lt;b&gt;A&lt;/b&gt; &amp; C <b><span style=\"color:#8054B3\">3:15</span></b> covered by &quot;D&quot;", html, StringComparison.Ordinal);
    }

    [Fact]
    public void PreviewRuns_JoinToExactlyThePlainText_ForEmptyAndLongMessages()
    {
        var none = MorningMessagePreferences.BuiltIn with { Greeting = "", IncludeWeather = false, IncludeDapPlacementHeading = false };
        var longNotes = string.Join('\n', Enumerable.Range(1, 200).Select(i => $"- Sample note {i} with a longer sentence"));
        foreach (var document in new[]
        {
            Build(),
            Build(Model(categories: []), MorningMessageContent.Empty, none),
            Build(content: Content with { OdNotes = longNotes }),
            new MorningMessageDocument(Date, [], []),
        })
        {
            var runs = MorningMessagePlainTextRenderer.RenderRuns(document);
            Assert.Equal(MorningMessagePlainTextRenderer.Render(document), string.Concat(runs.Select(run => run.Text)));
            Assert.All(runs, run => Assert.NotEmpty(run.Text));
        }

        Assert.Equal(["Park Hours:", "Avenue:", "North Gate:", "Projected Attendance:", "Pre-solds:", "ERT:"], BoldInPreview(Build(Model(categories: []), MorningMessageContent.Empty, none)));
        Assert.Contains("Sample note 200 ", MorningMessageHtmlRenderer.Render(Build(content: Content with { OdNotes = longNotes })), StringComparison.Ordinal);
    }
}
