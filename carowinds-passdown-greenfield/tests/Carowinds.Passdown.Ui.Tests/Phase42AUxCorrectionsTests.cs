using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.Controls;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 42A (docs/phase42a-focused-ux-corrections.md): UX-02 Dashboard Daily Feature math, UX-03 the shared copy/print
/// error style, UX-05 the Week cells' "Closed · assigned" text — the view-model, control and markup contracts. The
/// realized-window checks are in the run-alone <see cref="Phase15ERealWindowLayoutTests"/> partial. Synthetic data only.
/// </summary>
public sealed class Phase42AUxCorrectionsTests
{
    private const string MathFeature = @"If Fury drops \(325\) ft, how long is the free fall? \(t = \sqrt{\frac{2h}{g}}\)";

    private static string Markup(string relative) => File.ReadAllText(MarkupFiles.Find(relative));

    // ---- UX-02: Dashboard Daily Feature ------------------------------------------------------------------------------

    [Fact]
    public void DashboardSummary_PlainText_IsTheSameWrappedTextAsBefore()
    {
        var summary = new DailyFeatureSummaryText { Text = "What is your favorite roller coaster? $5, a_b, x^2" };

        Assert.False(summary.IsShowingMath);
        Assert.Equal("What is your favorite roller coaster? $5, a_b, x^2", summary.PlainView.Text);
        Assert.Equal(2, summary.PlainView.MaxLines);
        Assert.Equal(Avalonia.Media.TextTrimming.CharacterEllipsis, summary.PlainView.TextTrimming);
    }

    [Fact]
    public void DashboardSummary_RenderableMath_IsFormatted_KeepingTheWords_AndNarratorGetsTheText()
    {
        Assert.True(DailyFeatureSummaryText.WaitForRenderer(TimeSpan.FromSeconds(30))); // stays on the test's UI thread
        var summary = new DailyFeatureSummaryText { Text = MathFeature };

        Assert.True(summary.IsShowingMath);
        Assert.Equal(MathFeature, summary.MathView.Text); // the whole text — prose and formulas — laid out together
        Assert.Equal(2, summary.MathView.MaxLines);
        Assert.Equal(MathFeature, AutomationProperties.GetName(summary.MathView));

        summary.MathView.Measure(new Size(600, double.PositiveInfinity));
        Assert.NotNull(summary.MathView.Paragraph);
        Assert.True(summary.MathView.DesiredSize.Height > 0);
    }

    [Theory]
    [InlineData(@"\(\frac{1}{\)")]
    [InlineData(@"Incomplete \(\frac{1}{")]
    [InlineData(@"\(\unknowncommand\)")]
    [InlineData(@"\(" + "{{{{{{{{{{{{{{{{{{{{x}}}}}}}}}}}}}}}}}}}}" + @"\)")]
    public void DashboardSummary_MalformedMath_IsShownAsTyped_NeverEmpty(string source)
    {
        Assert.True(DailyFeatureSummaryText.WaitForRenderer(TimeSpan.FromSeconds(30))); // stays on the test's UI thread
        var summary = new DailyFeatureSummaryText { Text = source };

        Assert.False(summary.IsShowingMath);
        Assert.Equal(source, summary.PlainView.Text);
    }

    [Fact]
    public void DashboardSummary_FollowsTextChanges_BothWays()
    {
        Assert.True(DailyFeatureSummaryText.WaitForRenderer(TimeSpan.FromSeconds(30))); // stays on the test's UI thread
        var summary = new DailyFeatureSummaryText { Text = MathFeature };
        Assert.True(summary.IsShowingMath);

        summary.Text = "Not entered";
        Assert.False(summary.IsShowingMath);
        Assert.Equal("Not entered", summary.PlainView.Text);
        Assert.Null(summary.MathView.Text);

        summary.Text = MathFeature;
        Assert.True(summary.IsShowingMath);
    }

    [Fact]
    public void MathView_LineLimit_TrimsWithAnEllipsis_AndDefaultsToEveryLine()
    {
        const string source = @"Line one \(x^2\) and more words that go on and on to fill several lines of text at this narrow width \(\frac{a}{b}\) and more still to be sure";
        var unlimited = new MathParagraphView { Text = source, FontSize = 11.5 };
        unlimited.Measure(new Size(160, double.PositiveInfinity));
        Assert.True(unlimited.Paragraph!.Lines.Count > 2);
        Assert.False(unlimited.IsTrimmed);

        var limited = new MathParagraphView { Text = source, FontSize = 11.5, MaxLines = 2 };
        limited.Measure(new Size(160, double.PositiveInfinity));
        Assert.True(limited.IsTrimmed);
        Assert.True(limited.DesiredSize.Height < unlimited.DesiredSize.Height);
        Assert.Equal(limited.Paragraph!.Lines.Take(2).Sum(line => line.Height), limited.DesiredSize.Height, 1.0); // layout rounding
    }

    [Fact]
    public void DashboardTruncation_NeverSplitsAFormula_AndPlainTextIsCutAsBefore()
    {
        var prose = new string('a', 130);
        var cutInsideMath = prose + @" \(\frac{2h}{g}\) tail";
        var summary = OperationsDashboardPresentation.TruncateDailyFeature(cutInsideMath, 140);
        Assert.Equal(prose + "…", summary);

        var plain = new string('b', 200);
        Assert.Equal(new string('b', 140) + "…", OperationsDashboardPresentation.TruncateDailyFeature(plain, 140));

        Assert.Equal(MathFeature, OperationsDashboardPresentation.TruncateDailyFeature(MathFeature, 140));
    }

    [Fact]
    public void DashboardMarkup_UsesTheSummaryControl_WithTheSameBindingAndSize()
    {
        var dashboard = Markup("src/Carowinds.Passdown.Desktop/Views/DashboardView.axaml");

        Assert.Single(Regex.Matches(dashboard, "<controls:DailyFeatureSummaryText"));
        Assert.Contains("Text=\"{Binding Presentation.DailyFeatureText}\"", dashboard);
        Assert.Contains("MaxLines=\"2\"", dashboard);
        Assert.Contains("TextElement.FontSize=\"{DynamicResource PassdownFontSizeCaption}\"", dashboard); // RC.19: the shared small size
    }

    // ---- UX-03: shared copy/print error style -------------------------------------------------------------------------

    [Fact]
    public void CopyErrorStyle_IsDefinedOnce_InTheSharedStyles()
    {
        var shared = Markup("src/Carowinds.Passdown.Desktop/Themes/PassdownStyles.axaml");
        Assert.Single(Regex.Matches(shared, "Selector=\"TextBlock\\.copyError\""));
        Assert.Contains("PassdownErrorBrush", Regex.Match(shared, "Selector=\"TextBlock\\.copyError\">[^<]*<Setter[^>]*>").Value);

        foreach (var view in Directory.GetFiles(Path.GetDirectoryName(MarkupFiles.Find("src/Carowinds.Passdown.Desktop/Views/AssociateView.axaml"))!, "*.axaml"))
        {
            Assert.DoesNotContain("Selector=\"TextBlock.copyError\"", File.ReadAllText(view));
        }

        // The class is still used where it was (Passdown, Placement, Morning Message) — only where the style lives moved.
        Assert.Contains("Classes.copyError=", Markup("src/Carowinds.Passdown.Desktop/Views/AssociateView.axaml"));
        Assert.Contains("Classes.copyError=", Markup("src/Carowinds.Passdown.Desktop/Views/PlacementView.axaml"));
        Assert.Contains("Classes.copyError=", Markup("src/Carowinds.Passdown.Desktop/Views/MorningMessageView.axaml"));
    }

    // ---- UX-05: Week "Closed · assigned" ------------------------------------------------------------------------------

    private static readonly DateOnly Today = new(2026, 12, 10); // a Thursday
    private static readonly DateOnly Monday = new(2026, 12, 7);
    private static readonly PlacementParkDay Closed = new(OperationsCalendarOperatingState.Closed);
    private static readonly PlacementParkDay Open = new(OperationsCalendarOperatingState.Open, "12:00 PM – 8:00 PM");

    internal static async Task<PlacementViewModel> ConflictWeekAsync()
    {
        var store = new PlacementViewModelTests.InMemoryPlacementStore();
        store.Days[Monday] = new([new PlacementAssignment("toll-plaza", "Synthetic Brooks", "", false)], ["", "", "", ""]);
        var placement = new PlacementViewModel(
            store, null, null, null,
            month =>
            {
                var map = new Dictionary<DateOnly, PlacementParkDay>();
                for (var d = month; d.Month == month.Month; d = d.AddDays(1))
                {
                    map[d] = d.DayOfWeek == DayOfWeek.Monday ? Closed : Open;
                }

                return Task.FromResult<IReadOnlyDictionary<DateOnly, PlacementParkDay>>(map);
            },
            () => Today,
            delay: (_, _) => Task.CompletedTask,
            renderPng: _ => [1],
            rulesStore: new Phase40CPlacementRulesTests.InMemoryRulesStore(null));
        await placement.ActivateAsync();
        await placement.ShowWeekCommand.ExecuteAsync(null);
        return placement;
    }

    [Fact]
    public async Task WeekConflict_HasWordsForNarrator_AndTheRowMakesRoomForThem()
    {
        var placement = await ConflictWeekAsync();
        var toll = placement.WeekRows.Single(r => r.Cells[0].LocationId == "toll-plaza");
        var cell = toll.Cells[0];

        Assert.True(cell.IsConflict);
        Assert.Equal("Closed · assigned", PlacementRowViewModel.ConflictLabel);
        Assert.StartsWith(cell.Location + ", ", cell.ConflictAutomationName, StringComparison.Ordinal);
        Assert.Contains("closed but has names assigned", cell.ConflictAutomationName, StringComparison.Ordinal);
        Assert.Contains(cell.StatusText, cell.ConflictAutomationName, StringComparison.Ordinal);
        Assert.Equal("Synthetic Brooks", cell.Open); // the name itself is untouched

        // One name plus the label: one line more than the same row without a conflict.
        Assert.Equal(PlacementWeekRowHeight.For(2, PlacementWeekRowHeight.Minimum), toll.Height);

        cell.Open = string.Empty; // resolving the conflict takes the label (and its line) away
        Assert.False(cell.IsConflict);
        Assert.Equal(PlacementWeekRowHeight.For(1, PlacementWeekRowHeight.Minimum), toll.Height);
    }

    [Fact]
    public async Task CleanClosure_HasNoConflictLabel_AndKeepsItsHeight()
    {
        var placement = await ConflictWeekAsync();
        var access = placement.WeekRows.Single(r => r.Cells[0].LocationId == "access-control");

        Assert.All(access.Cells, cell => Assert.False(cell.IsConflict));
        Assert.Equal(PlacementWeekRowHeight.For(1, PlacementWeekRowHeight.Minimum), access.Height);
    }

    [Fact]
    public void WeekMarkup_ShowsTheLabelOnlyForConflicts_AndKeepsTheAmberCue()
    {
        var placement = Markup("src/Carowinds.Passdown.Desktop/Views/PlacementView.axaml");

        Assert.Contains("Classes=\"weekConflict\" Text=\"{x:Static vm:PlacementRowViewModel.ConflictLabel}\"", placement);
        Assert.Contains("IsVisible=\"{Binding IsConflict}\" ToolTip.Tip=\"{Binding StatusText}\"", placement);
        Assert.Contains("AutomationProperties.Name=\"{Binding ConflictAutomationName}\"", placement);
        Assert.Contains("<Style Selector=\"Border.weekDateCell.conflict\">", placement);
        Assert.Single(Regex.Matches(placement, "Classes=\"weekConflict\"")); // Week only; the Day view is unchanged
    }
}
