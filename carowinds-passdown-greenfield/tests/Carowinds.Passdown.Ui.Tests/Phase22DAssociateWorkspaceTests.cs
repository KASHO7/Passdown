using System.Globalization;
using System.Text.RegularExpressions;
using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.PersonalSync;
using Carowinds.Passdown.Desktop.Converters;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 22D: Associate workspace refinement and operational-count formatting. View-model tests use the
/// fake service and a manual debounce; markup tests read AssociateView.axaml (bound values are never
/// asserted from a constructed view — see the deterministic-partition notes). No real Window here, so
/// this class runs in the mixed Ui partition.
/// </summary>
public sealed class Phase22DAssociateWorkspaceTests
{
    private static readonly DateOnly Today = new(2026, 8, 21);
    private static readonly DateTimeOffset FixedNow = new(2026, 8, 21, 15, 0, 0, TimeSpan.Zero);

    private static (AssociateViewModel ViewModel, FakeAssociatePassdownService Service, ManualDebounceScheduler Scheduler) Create(int? attendance = null, int? preSolds = null)
    {
        var service = new FakeAssociatePassdownService();
        if (attendance is not null || preSolds is not null)
        {
            service.WorkspaceFactory = date =>
            {
                var workspace = FakeAssociatePassdownService.DefaultWorkspace(date);
                return workspace with { Draft = workspace.Draft with { ProjectedAttendance = attendance, PreSolds = preSolds } };
            };
        }

        var scheduler = new ManualDebounceScheduler();
        return (new AssociateViewModel(service, new FakeClock(FixedNow), autosaveDelay: scheduler.Delay), service, scheduler);
    }

    private static string Markup(string view = "AssociateView") =>
        Regex.Replace(File.ReadAllText(MarkupFiles.Find($"src/Carowinds.Passdown.Desktop/Views/{view}.axaml")), "<!--.*?-->", string.Empty, RegexOptions.Singleline);

    // ------------------------------------------------------------------ count editors (Associate)

    [Fact]
    public async Task LoadedCounts_ShowGrouped_StoredValuesStayIntegers()
    {
        var (viewModel, _, _) = Create(38500, 21240);
        await viewModel.PendingLoad;

        Assert.Equal("38,500", viewModel.ProjectedAttendanceText);
        Assert.Equal("21,240", viewModel.PreSoldsText);
        Assert.Equal(38500, viewModel.Workspace!.Draft.ProjectedAttendance);
        Assert.Equal(21240, viewModel.Workspace.Draft.PreSolds);
        Assert.Null(viewModel.ProjectedAttendanceError);
    }

    [Fact]
    public async Task LoadedMissingCounts_StayEmpty_NeverZero()
    {
        var (viewModel, _, _) = Create();
        await viewModel.PendingLoad;

        Assert.True(string.IsNullOrEmpty(viewModel.ProjectedAttendanceText));
        Assert.True(string.IsNullOrEmpty(viewModel.PreSoldsText));
    }

    [Fact]
    public async Task LoadedZero_ShowsZero()
    {
        var (viewModel, _, _) = Create(0, 250);
        await viewModel.PendingLoad;

        Assert.Equal("0", viewModel.ProjectedAttendanceText);
        Assert.Equal("250", viewModel.PreSoldsText);
    }

    [Fact]
    public async Task Typing_IsNeverRewritten_UntilTheFieldLosesFocus()
    {
        var (viewModel, service, scheduler) = Create();
        await viewModel.PendingLoad;

        foreach (var keystroke in new[] { "3", "38", "385", "3850", "38500" })
        {
            viewModel.ProjectedAttendanceText = keystroke;
            Assert.Equal(keystroke, viewModel.ProjectedAttendanceText);
        }

        scheduler.ElapseLatest();
        await viewModel.PendingAutosave;
        Assert.Equal(38500, service.SaveCalls.Single().Draft.ProjectedAttendance);
        Assert.Equal("38500", viewModel.ProjectedAttendanceText); // autosave never rewrites the box either.

        viewModel.RegroupCountFields();
        Assert.Equal("38,500", viewModel.ProjectedAttendanceText);
    }

    [Fact]
    public async Task Regroup_IsDisplayOnly_NoExtraSave_NoDirtyState()
    {
        var (viewModel, service, scheduler) = Create();
        await viewModel.PendingLoad;
        viewModel.ProjectedAttendanceText = "38500";
        viewModel.PreSoldsText = "21240";
        scheduler.ElapseLatest();
        await viewModel.PendingAutosave;
        var savesBefore = service.SaveCalls.Count;
        var stateBefore = viewModel.AutosaveState;

        viewModel.RegroupCountFields();

        Assert.Equal("38,500", viewModel.ProjectedAttendanceText);
        Assert.Equal("21,240", viewModel.PreSoldsText);
        Assert.Equal(stateBefore, viewModel.AutosaveState);
        scheduler.ElapseLatest();
        await viewModel.PendingAutosave;
        Assert.Equal(savesBefore, service.SaveCalls.Count);
    }

    [Fact]
    public async Task EditingAGroupedValueInPlace_ParsesTheDigitsTyped()
    {
        var (viewModel, service, scheduler) = Create(38500, null);
        await viewModel.PendingLoad;

        viewModel.ProjectedAttendanceText = "38,5001"; // caret at the end, one more digit.
        Assert.Null(viewModel.ProjectedAttendanceError);
        scheduler.ElapseLatest();
        await viewModel.PendingAutosave;

        Assert.Equal(385001, service.SaveCalls.Single().Draft.ProjectedAttendance);
        viewModel.RegroupCountFields();
        Assert.Equal("385,001", viewModel.ProjectedAttendanceText);
    }

    [Theory]
    [InlineData("abc", "Enter a whole number.")]
    [InlineData("1.5", "Enter a whole number.")]
    [InlineData("-5", "Enter a number 0 or greater.")]
    public async Task InvalidEntry_KeepsTheSameValidation_AndIsNotRegrouped(string text, string error)
    {
        var (viewModel, service, scheduler) = Create();
        await viewModel.PendingLoad;

        viewModel.ProjectedAttendanceText = text;
        Assert.Equal(error, viewModel.ProjectedAttendanceError);
        viewModel.RegroupCountFields();

        Assert.Equal(text, viewModel.ProjectedAttendanceText);
        Assert.Equal(error, viewModel.ProjectedAttendanceError);
        scheduler.ElapseLatest();
        await viewModel.PendingAutosave;
        Assert.Empty(service.SaveCalls);
    }

    [Fact]
    public async Task ClearingAField_StaysMissing_NotZero()
    {
        var (viewModel, service, scheduler) = Create(38500, null);
        await viewModel.PendingLoad;

        viewModel.ProjectedAttendanceText = string.Empty;
        viewModel.RegroupCountFields();
        scheduler.ElapseLatest();
        await viewModel.PendingAutosave;

        Assert.True(string.IsNullOrEmpty(viewModel.ProjectedAttendanceText));
        Assert.Null(service.SaveCalls.Single().Draft.ProjectedAttendance);
    }

    // ------------------------------------------------------------------ section state

    [Fact]
    public async Task SwitchingSections_KeepsEditsDateAndShows_AndNeverChecksOnline()
    {
        var (viewModel, service, _) = Create();
        await viewModel.PendingLoad;
        viewModel.ProjectedAttendanceText = "12000";
        viewModel.DailyFeatureText = @"What is \(x^2\)?";
        var date = viewModel.SelectedDateForPicker;

        viewModel.ShowProductsSectionCommand.Execute(null);
        viewModel.ShowNotesSectionCommand.Execute(null);
        viewModel.ShowOverviewSectionCommand.Execute(null);

        Assert.Equal("12000", viewModel.ProjectedAttendanceText);
        Assert.Equal(@"What is \(x^2\)?", viewModel.DailyFeatureText);
        Assert.Equal(date, viewModel.SelectedDateForPicker);
        Assert.Empty(service.CheckOnlineCalls);
        Assert.Single(service.LoadCalls);
    }

    [Fact]
    public async Task RailNotesCount_ShowsOnlyWhenThereAreNotes()
    {
        var (viewModel, _, _) = Create();
        await viewModel.PendingLoad;
        Assert.False(viewModel.HasOperationalNotesCount);

        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        viewModel.OperationalNotesText = "Gate 3 scanner slow";

        Assert.True(viewModel.HasOperationalNotesCount);
        Assert.Equal(1, viewModel.OperationalNotesCount);
        Assert.Contains(nameof(AssociateViewModel.HasOperationalNotesCount), changed);
    }

    // ------------------------------------------------------------------ other count surfaces

    [Theory]
    [InlineData(38500, "38,500")]
    [InlineData(21240, "21,240")]
    [InlineData(1000000, "1,000,000")]
    [InlineData(0, "0")]
    public void Dashboard_FormatsCounts(int count, string expected)
    {
        var snapshot = FakeOperationsDashboardService.DefaultSnapshot(Today) with { ProjectedAttendance = count, PreSolds = count };
        var presentation = OperationsDashboardPresentation.Build(snapshot);

        Assert.Equal(expected, presentation.AttendanceText);
        Assert.Equal(expected, presentation.PreSoldsText);
    }

    [Fact]
    public void Dashboard_MissingCounts_StayNotEntered()
    {
        var presentation = OperationsDashboardPresentation.Build(FakeOperationsDashboardService.DefaultSnapshot(Today) with { ProjectedAttendance = null, PreSolds = null });

        Assert.Equal("Not entered", presentation.AttendanceText);
        Assert.Equal("Not entered", presentation.PreSoldsText);
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    [InlineData("hi-IN")]
    public void HistoryConverter_FormatsStoredCounts_InEnUs(string culture)
    {
        var converter = OperationalCountTextConverter.Instance;
        var host = CultureInfo.GetCultureInfo(culture);

        Assert.Equal("Projected attendance: 38,500", converter.Convert(38500, typeof(string), "Projected attendance", host));
        Assert.Equal("Pre-solds: 21,240", converter.Convert(21240, typeof(string), "Pre-solds", host));
        Assert.Equal("Pre-solds: 0", converter.Convert(0, typeof(string), "Pre-solds", host));
        Assert.Equal("Projected attendance: not recorded", converter.Convert(null, typeof(string), "Projected attendance", host));
    }

    [Fact]
    public void HistoryMarkup_RendersCountsThroughTheSharedConverter()
    {
        var markup = Markup("HistoryView");

        Assert.Contains("SelectedDetail.Snapshot.Attendance.ProjectedAttendance, Converter={x:Static converters:OperationalCountTextConverter.Instance}, ConverterParameter='Projected attendance'", markup);
        Assert.Contains("SelectedDetail.Snapshot.Attendance.PreSolds, Converter={x:Static converters:OperationalCountTextConverter.Instance}, ConverterParameter='Pre-solds'", markup);
        Assert.DoesNotContain("StringFormat='Projected attendance: {0}'", markup);
    }

    [Fact]
    public void SyncConflictComparison_GroupsCounts_MissingIsDash()
    {
        var local = AssociateDraftPayload.CreateDefault() with { ProjectedAttendance = 38500, PreSolds = null };
        var remote = AssociateDraftPayload.CreateDefault() with { ProjectedAttendance = 21240, PreSolds = 1000 };

        var detail = new DraftConflictDetail(Today, local, remote, true, true, Guid.NewGuid(), DateTimeOffset.UtcNow, false);
        var rows = detail.BuildFieldComparisons().ToDictionary(r => r.Label);

        Assert.Equal("38,500", rows["Projected Attendance"].LocalValue);
        Assert.Equal("21,240", rows["Projected Attendance"].RemoteValue);
        Assert.Equal("—", rows["Pre-Solds"].LocalValue);
        Assert.Equal("1,000", rows["Pre-Solds"].RemoteValue);
    }

    // ------------------------------------------------------------------ Associate markup

    [Fact]
    public void Toolbar_HasOneAccentAction_CreatePdf_AndCheckOnlineIsQuiet()
    {
        var markup = Markup();
        var header = markup[..markup.IndexOf("x:Name=\"AssociateFeedback\"", StringComparison.Ordinal)];

        var primaries = Regex.Matches(header, "<Button [^>]*Classes=\"primaryAction\"[^>]*>", RegexOptions.Singleline);
        var primary = Assert.Single(primaries);
        Assert.Contains("CreatePdfCommand", primary.Value);

        // Phase 35B: Check Online is a labeled item in the Actions menu — explicit, never automatic, never an accent.
        var actions = header[header.IndexOf("x:Name=\"PassdownActionsButton\"", StringComparison.Ordinal)..];
        Assert.Contains("Classes=\"secondaryAction\"", header[header.IndexOf("x:Name=\"PassdownActionsButton\"", StringComparison.Ordinal)..][..120]);
        var checkOnline = Regex.Match(actions, "<MenuItem Header=\"Check Online[^\"]*\"[^>]*>", RegexOptions.Singleline).Value;
        Assert.Contains("Command=\"{Binding CheckOnlineCommand}\"", checkOnline);
        Assert.Contains("AutomationProperties.Name=\"Check this date online\"", checkOnline);
        Assert.Contains("Does not run automatically.", checkOnline);
    }

    [Fact]
    public void Toolbar_KeepsEveryActionInTheSameOrder()
    {
        var markup = Markup();
        // RC.19 Stage 3: date navigation, the draft status, Print, the Actions menu and its items, then Create PDF last.
        string[] order =
        [
            "AutomationProperties.Name=\"Previous day\"", "AutomationProperties.Name=\"Operating date\"", "AutomationProperties.Name=\"Next day\"",
            "AutomationProperties.Name=\"Today\"", "AutomationProperties.Name=\"Save status\"",
            "AutomationProperties.Name=\"Print Passdown\"", "AutomationProperties.Name=\"Passdown actions\"", "AutomationProperties.Name=\"Save PDF\"",
            "AutomationProperties.Name=\"Copy operations summary\"", "AutomationProperties.Name=\"Copy today's pricing\"",
            "AutomationProperties.Name=\"Copy operations summary and pricing\"", "AutomationProperties.Name=\"Classic PDF style\"",
            "AutomationProperties.Name=\"Check this date online\"", "AutomationProperties.Name=\"Open Season Price History\"",
            "AutomationProperties.Name=\"Create PDF\"",
        ];
        var positions = order.Select(o => markup.IndexOf(o, StringComparison.Ordinal)).ToList();

        Assert.DoesNotContain(-1, positions);
        Assert.Equal(positions.OrderBy(p => p), positions);
        Assert.Contains("x:Name=\"AssociateActionBar\" Orientation=\"Horizontal\"", markup); // WrapPanel still wraps.
    }

    [Fact]
    public void SaveAndOfficialStatus_AreSeparate_LabeledIndicators()
    {
        var markup = Markup();

        Assert.Single(Regex.Matches(markup, "x:Name=\"SaveStatusChip\""));
        Assert.Single(Regex.Matches(markup, Regex.Escape("{Binding SaveStatusText")));
        Assert.Contains("<TextBlock Text=\"Draft\" Classes=\"muted\"", markup);
        Assert.Contains("x:Name=\"AssociateOfficialDataStatusText\"", markup);
        // Phase 35B: the draft's save state sits on the toolbar; official-data freshness is quiet source information
        // beside the section tabs — still two separate indicators, never merged.
        var toolbar = markup[markup.IndexOf("x:Name=\"PassdownToolbar\"", StringComparison.Ordinal)..markup.IndexOf("x:Name=\"AssociateFeedback\"", StringComparison.Ordinal)];
        Assert.Contains("x:Name=\"SaveStatusChip\"", toolbar);
        Assert.DoesNotContain("AssociateOfficialDataStatusText", toolbar);
        var meta = markup[markup.IndexOf("x:Name=\"WorkspaceMeta\"", StringComparison.Ordinal)..];
        Assert.Contains("x:Name=\"AssociateOfficialDataStatusText\"", meta[..meta.IndexOf("</DockPanel>", StringComparison.Ordinal)]);
        Assert.DoesNotContain("Text=\"Draft: \"", markup); // the old duplicate status strip is gone.
    }

    [Fact]
    public void Feedback_StaysVisibleOnEverySection_NothingCriticalRemoved()
    {
        var markup = Markup();
        var feedbackStart = markup.IndexOf("x:Name=\"AssociateFeedback\"", StringComparison.Ordinal);
        var feedbackEnd = markup.IndexOf("x:Name=\"AssociateBodyGrid\"", StringComparison.Ordinal);
        var feedback = markup[feedbackStart..feedbackEnd];

        foreach (var binding in new[] { "HasMultiPagePdfWarning", "RefreshStatusMessage", "RefreshResultMessage", "RefreshHadFailures", "PdfExportMessage", "CopyMessage", "LoadErrorMessage", "SyncConflictMessage", "NoteChangeMessage", "SaveBlockedMessage" })
        {
            Assert.Contains("{Binding " + binding, feedback);
        }

        Assert.Equal(4, Regex.Matches(feedback, "PassdownErrorBrush").Count); // load error + sync conflict + Phase 23A save-blocked + a failed note change keep the error color.
    }

    [Fact]
    public void EveryPre22DBinding_IsStillPresent()
    {
        var markup = Markup();
        string[] required =
        [
            "ParkHours.HeadlineText", "ParkHours.BadgeText", "ParkHours.VerificationText", "ParkHours.StaleNoteText", "ParkHours.WaterparkHeadlineText",
            "ParkHours.NorthGateText", "ParkHours.AvenueText", "NorthGateOverrideText", "AvenueOverrideText", "ResetNorthGateOverrideCommand", "ResetAvenueOverrideCommand",
            "ProjectedAttendanceText", "ProjectedAttendanceError", "PreSoldsText", "PreSoldsError", "EarlyRideTimeStatusText", "EarlyRideTimeEditor.OpenErtEditorCommand",
            "DailyFeatureTypeOptions", "SelectedDailyFeatureTypeOption", "DailyFeatureText", "EarlyRideTimeEditor.IsErtEditorOpen", "UsesManualHours", "UsesPrivateBuyoutHours", "UseHoursCommand",
            "PrivateBuyoutDetails", "ManualHoursWarningText", "PrivateBuyoutHoursWarningText", "IncludeShows", "ShowsStatusText",
            // Phase 35D: the schedule freshness reads as the Shows heading's second line (date · freshness), built from ShowsFreshnessText.
            "ShowsSubtitleText", "ShowRows",
            "SelectAllShowsCommand", "ClearShowsCommand", "StateNote", "Venue",
            // Phase 35D: the times column binds the compact preview plus "+N more"; the full list is in AllTimes (expanded tiles) and TimesAccessibleName.
            "TimesPreviewText", "MoreTimesText", "AllTimes", "TimesAccessibleName", "IncludeDailyAdmission", "IncludeFastLane", "IncludePromotions",
            "IncludeSeasonPasses", "IncludeAddOns", "IncludeHauntedAttractions", "IncludeOperationalNotes", "OpenPriceHistoryCommand", "HistoricalPricingNotice",
            "ProductSections", "Status.StatusText", "Status.DetailText", "OfficialPriceText", "ComparisonPriceText", "PriceQualifier", "BundleNoteText",
            "VerificationNoteText", "ViewPriceHistoryCommand",
            // Phase 35C: the per-row override TextBox, placeholder, inline error and Use official link moved into the one
            // anchored price popover (EffectivePriceText + EditPriceCommand on the row; EditText/ErrorText/UseOfficialCommand there).
            "EffectivePriceText", "EditPriceCommand", "EditText", "ErrorText", "UseOfficialCommand", "AddCustomProductCommand", "CustomProducts", "OperationalNotesText", "SelectedOperationalNotes",
            "AvailableOperationalNoteSuggestions", "ReplaceCommand", "AddCommand", "OperationalNotesCount", "IsOverviewSectionSelected",
            "IsProductsSectionSelected", "IsNotesSectionSelected",
        ];

        foreach (var binding in required)
        {
            Assert.Contains("{Binding " + binding, markup);
        }
    }

    [Fact]
    public void Regions_MarkOnlyWhatDiffers_InWords_AndKeepTheSourceCheckTime()
    {
        var markup = Markup();

        // RC.19 Stage 3 (owner-approved): no tag for the usual case; a changed gate time or price is marked in words beside its official value.
        Assert.DoesNotContain("sourceTag", markup);
        Assert.Equal(3, Regex.Matches(markup, "<TextBlock Text=\"Changed\" />").Count); // North Gate, Avenue, a price
        foreach (var binding in new[]
                 {
                     "NorthGateIsOverridden", "AvenueIsOverridden", "NorthGateNormalText", "AvenueNormalText", "ShowsHoursBadge", "OfficialHoursNote", "HasOverride", "OfficialPriceText",
                     "ParkHours.VerificationText", "ParkHours.StaleNoteText", "VerificationNoteText", "Status.StatusText", "ShowsSubtitleText",
                 })
        {
            Assert.Contains("{Binding " + binding, markup);
        }

        Assert.Contains("Text=\"User-entered items are not official Carowinds prices.", markup);
        Assert.Contains("AutomationProperties.Name=\"Park hours\"", markup);
        Assert.Contains("AutomationProperties.Name=\"Attendance\"", markup);
        Assert.True(markup.IndexOf("AutomationProperties.Name=\"Park hours\"", StringComparison.Ordinal) < markup.IndexOf("AutomationProperties.Name=\"Attendance\"", StringComparison.Ordinal));
    }

    [Fact]
    public void CountInputs_RegroupOnBlur_AndKeepTheirNames()
    {
        var markup = Markup();

        foreach (var name in new[] { "ProjectedAttendanceTextBox", "PreSoldsTextBox" })
        {
            var box = Regex.Match(markup, $"<TextBox x:Name=\"{name}\"[^>]*/>", RegexOptions.Singleline).Value;
            Assert.Contains("Classes=\"countInput\"", box);
            Assert.Contains("LostFocus=\"CountTextBox_OnLostFocus\"", box);
            Assert.DoesNotContain("UpdateSourceTrigger", box); // same per-keystroke binding (and autosave) as before.
        }

        Assert.Contains("AutomationProperties.Name=\"Projected attendance\"", markup);
        Assert.Contains("AutomationProperties.Name=\"Pre-solds\"", markup);
        Assert.Contains("Selector=\"TextBox.countInput\"", markup);
    }

    [Fact]
    public void MathPicker_KeepsTabOrderAfterTheEditor_AndPreviewHangsOffIt()
    {
        var markup = Markup();
        var editor = markup.IndexOf("<TextBox x:Name=\"DailyFeatureTextBox\"", StringComparison.Ordinal);
        var preview = markup.IndexOf("<controls:DailyFeatureMathPreview", StringComparison.Ordinal);
        var picker = markup.IndexOf("<controls:MathSymbolPicker", StringComparison.Ordinal);
        var typeCombo = markup.IndexOf("AutomationProperties.Name=\"Daily Feature type\"", StringComparison.Ordinal);

        Assert.True(typeCombo < editor && editor < preview && preview < picker);
        Assert.Contains("Classes=\"attachedPreview\"", markup);
        Assert.Contains("Selector=\"controls|DailyFeatureMathPreview.attachedPreview\"", markup);
    }

    /// <summary>
    /// Phase 35D (was Phase 22D's "name; times · venue"): each show is one hairline row in three columns — name over
    /// venue, the scheduled performances (a compact preview plus "+N more"), and View times for a long schedule, whose
    /// expanded list shows every time. Still a divided row, never a card.
    /// </summary>
    [Fact]
    public void ShowsRows_AreHairlineRows_WithNameVenueTimesAndExpansion()
    {
        var markup = Markup();
        var template = Regex.Match(markup, "<DataTemplate x:DataType=\"vm:AssociateShowRowViewModel\">.*?</DataTemplate>", RegexOptions.Singleline).Value;

        Assert.Contains("Classes=\"listRow\"", template);
        Assert.Contains("{Binding Name}", template);
        Assert.Contains("{Binding VenueText}", template);
        Assert.Contains("{Binding TimesPreviewText, Mode=OneWay}", template); // Run.Text binds TwoWay by default
        Assert.Contains("{Binding MoreTimesText, Mode=OneWay}", template);
        Assert.Contains("ItemsSource=\"{Binding AllTimes}\"", template);
        Assert.Contains("IsVisible=\"{Binding IsExpanded}\"", template);
        Assert.Contains("Command=\"{Binding ToggleExpandedCommand}\"", template);
        Assert.Contains("{Binding AccessibleName}", template);
        Assert.Contains("AutomationProperties.Name=\"{Binding TimesAccessibleName}\"", template);
        Assert.True(template.IndexOf("{Binding Name}", StringComparison.Ordinal) < template.IndexOf("{Binding VenueText}", StringComparison.Ordinal));
        Assert.True(template.IndexOf("{Binding VenueText}", StringComparison.Ordinal) < template.IndexOf("{Binding TimesPreviewText", StringComparison.Ordinal));
        Assert.DoesNotContain("Classes=\"panel\"", template);
        Assert.DoesNotContain("Classes=\"inset\"", template);
    }

    [Fact]
    public void Products_HaveARightAlignedOfficialPriceColumn()
    {
        var markup = Markup();
        var template = Regex.Match(markup, "<DataTemplate x:DataType=\"vm:ProductRowViewModel\">.*?</DataTemplate>", RegexOptions.Singleline).Value;

        Assert.Contains("Text=\"{Binding OfficialPriceText}\" Classes=\"officialPrice\"", template);
        Assert.Contains("ColumnDefinitions=\"40,*,100,170,84\"", template); // Print · Product · Official · Prints as · Details
        Assert.Contains("Text=\"Official\" Classes=\"columnHeader\"", markup);
        Assert.Contains("Text=\"Prints as\"", markup);
        Assert.Contains("Selector=\"TextBlock.officialPrice\"", markup);
    }

    [Fact]
    public void NoteRows_AreHairlineRows_NotBoxedCards()
    {
        var markup = Markup();

        foreach (var type in new[] { "AssociateSelectedOperationalNoteRowViewModel", "AssociateOperationalNoteSuggestionRowViewModel" })
        {
            var template = Regex.Match(markup, $"<DataTemplate x:DataType=\"vm:{type}\">.*?</DataTemplate>", RegexOptions.Singleline).Value;
            Assert.Contains("<Border Classes=\"listRow\"", template);
            Assert.DoesNotContain("Classes=\"inset\"", template);
        }
    }

    [Fact]
    public void SectionTabs_KeepTheirSections_WithTheNotesCount()
    {
        var markup = Markup();

        // Phase 31E: Shows joined — Overview, Products, Shows, Notes. Phase 35B: the rail became section tabs.
        Assert.Equal(4, Regex.Matches(markup, "<Button Classes=\"sectionTab\"").Count);
        Assert.Contains("{Binding HasOperationalNotesCount}", markup);
        Assert.Contains("AutomationProperties.Name=\"Notes section\"", markup);
        Assert.Contains("StringFormat='Operational notes: {0}'", markup);
    }

    [Fact]
    public void AssociateMarkup_UsesThemeTokensOnly()
    {
        Assert.DoesNotMatch(new Regex("=\"#[0-9A-Fa-f]{3,8}\""), Markup());
    }

    // ------------------------------------------------------------------ Season Price History

    [Fact]
    public void PriceHistoryList_PaintsThePopupSurface()
    {
        var markup = Markup("PriceHistoryView");
        Assert.Matches(new Regex("<ListBox x:Name=\"ProductList\" Classes=\"selectableRows popupList\""), markup);

        var styles = File.ReadAllText(MarkupFiles.Find("src/Carowinds.Passdown.Desktop/Themes/PassdownStyles.axaml"));
        var popupList = Regex.Match(styles, "<Style Selector=\"ListBox.popupList\">.*?</Style>", RegexOptions.Singleline).Value;
        Assert.Contains("{DynamicResource PassdownPopupSurfaceBrush}", popupList);
        Assert.Contains("ListBox.selectableRows ListBoxItem:selected:pointerover", styles);
        Assert.Contains("ListBox.popupList ListBoxItem", styles);
    }
}
