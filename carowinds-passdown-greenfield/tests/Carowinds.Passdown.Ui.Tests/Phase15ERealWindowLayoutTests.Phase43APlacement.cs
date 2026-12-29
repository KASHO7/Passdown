using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.Controls;
using Carowinds.Passdown.Desktop.ViewModels;
using Carowinds.Passdown.Desktop.Views;
using Carowinds.Passdown.Ui.Tests.TestSupport;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>
/// Phase 43A (owner-reported P1 defect): a name picked from a Placement suggestion list must stay the assignment — through
/// leaving and returning to the section, date and Day/Week changes, roster changes, the next save and a restart — and must
/// never be replaced by the partial text that was typed to find it. Driven with real pointer and keyboard input in a real
/// (headless) window. A partial of this run-alone class. Synthetic names only; headless is not Windows evidence.
/// </summary>
public partial class Phase15ERealWindowLayoutTests
{
    private const string GuestServices = "guest-services";

    private sealed class PlacementHarness(Window window, PlacementViewModel placement, PlacementViewModelTests.InMemoryPlacementStore store,
        Carowinds.Passdown.Desktop.Services.AdmissionsRosterState roster)
    {
        public Carowinds.Passdown.Desktop.Services.AdmissionsRosterState Roster { get; } = roster;

        public Window Window { get; } = window;

        public PlacementViewModel Placement { get; } = placement;

        public PlacementViewModelTests.InMemoryPlacementStore Store { get; } = store;

        public static async Task<PlacementHarness> OpenAsync(AdmissionsRoster? roster = null, Action<PlacementViewModelTests.InMemoryPlacementStore>? seed = null,
            Carowinds.Passdown.Desktop.Services.IPlacementImageCopier? copier = null, Func<Documents.Placement.PlacementTable, byte[]>? renderPng = null)
        {
            var (placement, store, state, _) = await Phase40DPlacementRosterTests.CreateAsync(roster, seed, copier: copier, renderPng: renderPng);
            var window = new Window { Width = 1280, Height = 860, Content = new PlacementView { DataContext = placement } };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            return new PlacementHarness(window, placement, store, state);
        }

        public PlacementRowViewModel Row(string id) => Placement.DayEditor!.Rows.Single(r => r.LocationId == id);

        /// <summary>The Day view's field for a location's shift ("Open"/"Close"), or a Breaker / Float slot ("AM 1" …).</summary>
        public AutoCompleteBox DayField(string id, string shift) => Window.GetVisualDescendants().OfType<AutoCompleteBox>().First(b => b.IsEffectivelyVisible && (
            b.DataContext is PlacementRowViewModel row && row.LocationId == id && Equals(b.Tag, shift)
            || b.DataContext is PlacementBreakerViewModel breaker && id == "breaker" && breaker.Slot == shift));

        public string FieldValue(string id, string shift) => id == "breaker"
            ? Placement.DayEditor!.Breakers.Single(b => b.Slot == shift).Name
            : shift == "Open" ? Row(id).Open : Row(id).Close;

        public string? Stored(string id, string shift)
        {
            var day = Store.Days.GetValueOrDefault(Placement.Date);
            if (id == "breaker")
            {
                var index = Placement.DayEditor!.Breakers.ToList().FindIndex(b => b.Slot == shift);
                return day is null || day.Breakers.Count <= index ? null : day.Breakers[index];
            }

            var assignment = day?.For(id);
            return shift == "Open" ? assignment?.Open : assignment?.Close;
        }

        public void Click(Control control)
        {
            var point = control.TranslatePoint(new Point(10, control.Bounds.Height / 2), Window)!.Value;
            Window.MouseDown(point, MouseButton.Left);
            Window.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }

        public void Type(string text)
        {
            Window.KeyTextInput(text);
            Dispatcher.UIThread.RunJobs();
        }

        public void Key(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            Window.KeyPressQwerty(key, modifiers);
            Dispatcher.UIThread.RunJobs();
        }

        /// <summary>Clicks <paramref name="name"/> in the field's open suggestion list with the mouse (press, then release).</summary>
        public void ClickSuggestion(AutoCompleteBox box, string name)
        {
            Assert.True(box.IsDropDownOpen, "the suggestion list should be open");
            var list = box.GetVisualDescendants().OfType<Popup>().Single().Child!;
            var item = list.GetVisualDescendants().OfType<ListBoxItem>().First(i => Equals(i.Content, name));
            var top = TopLevel.GetTopLevel(item)!;
            var point = item.TranslatePoint(new Point(8, item.Bounds.Height / 2), top)!.Value;
            top.MouseDown(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            top.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }

        /// <summary>As the shell does: the section is hidden and saved, another section shows, then Placement is shown and re-read.</summary>
        public async Task LeaveAndReturnAsync()
        {
            var view = (Control)Window.Content!;
            view.IsVisible = false;
            Assert.True(await Placement.DeactivateAsync());
            Dispatcher.UIThread.RunJobs();
            view.IsVisible = true;
            await Placement.ActivateAsync();
            Dispatcher.UIThread.RunJobs();
        }

        public void Close()
        {
            Window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static AdmissionsRoster SimilarPrefixRoster() => AdmissionsRoster.Empty
        .Add("Synthetic Patel", AdmissionsRosterGroup.SupervisorAndAbove)
        .Add("Synthetic Patton", AdmissionsRosterGroup.TeamLead)
        .Add("Synthetic Pate", AdmissionsRosterGroup.TeamLead)
        .Add("Synthetic Vance", AdmissionsRosterGroup.TeamLead)
        .Add("Synthetic Valdez", AdmissionsRosterGroup.TeamLead);

    /// <summary>
    /// The owner's reproduction: type part of a name, click the full name in the list, switch to another section, come back.
    /// Before the fix the field went back to the typed text (the stack ran from the re-read's new suggestion list through the
    /// box's cleared list selection to its stale search text), and the next save of that date stored it.
    /// </summary>
    [Theory]
    [InlineData(GuestServices, "Open", "Pa", "Synthetic Patel")]
    [InlineData(GuestServices, "Close", "Va", "Synthetic Vance")]
    [InlineData(PlacementEligibility.AdmissionsOneId, "Open", "Pat", "Synthetic Patel")]
    [InlineData("breaker", "AM 1", "Va", "Synthetic Valdez")]
    [InlineData("breaker", "PM 2", "Pa", "Synthetic Patton")]
    public async Task Phase43A_MousePick_SurvivesLeavingAndReturning_AndTheNextSave(string id, string shift, string typed, string picked)
    {
        var h = await PlacementHarness.OpenAsync(SimilarPrefixRoster());
        try
        {
            // Every Day name field (Open, Close, Breaker / Float) is the guarded field.
            Assert.All(h.Window.GetVisualDescendants().OfType<AutoCompleteBox>(), b => Assert.IsType<PlacementNameBox>(b));
            var box = h.DayField(id, shift);
            h.Click(box);
            h.Type(typed);
            Assert.Equal(typed, h.FieldValue(id, shift));
            h.ClickSuggestion(box, picked);
            Assert.Equal(picked, box.Text);
            Assert.Equal(picked, h.FieldValue(id, shift));

            await h.LeaveAndReturnAsync();

            Assert.Equal(picked, h.FieldValue(id, shift));
            Assert.Equal(picked, h.DayField(id, shift).Text);
            Assert.Equal(picked, h.Stored(id, shift));

            // Another edit on the same date saves the whole date: the picked name must be what is written.
            h.Row("access-control").Open = "Synthetic Manual Entry";
            Assert.True(await h.Placement.FlushAsync());
            Assert.Equal(picked, h.Stored(id, shift));
            Assert.Equal(picked, h.FieldValue(id, shift));
        }
        finally
        {
            h.Close();
        }
    }

    /// <summary>Keyboard choice (arrow then Enter, or arrow then Tab) behaves the same, with an immediate section switch.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Phase43A_KeyboardPick_EnterOrTab_SurvivesLeavingAndReturning(bool tab)
    {
        var h = await PlacementHarness.OpenAsync(SimilarPrefixRoster());
        try
        {
            var box = h.DayField(GuestServices, "Close");
            h.Click(box);
            h.Type("Pat");
            h.Key(PhysicalKey.ArrowDown);
            h.Key(PhysicalKey.ArrowDown);
            var picked = box.Text;
            Assert.StartsWith("Synthetic Pat", picked);
            h.Key(tab ? PhysicalKey.Tab : PhysicalKey.Enter);
            Assert.Equal(picked, h.Row(GuestServices).Close);

            await h.LeaveAndReturnAsync();

            Assert.Equal(picked, h.Row(GuestServices).Close);
            Assert.Equal(picked, h.Stored(GuestServices, "Close"));
        }
        finally
        {
            h.Close();
        }
    }

    /// <summary>A picked name survives stepping to another date and back, Day → Week → Day, and a roster change.</summary>
    [Fact]
    public async Task Phase43A_MousePick_SurvivesDateDayWeekAndRosterChanges()
    {
        var h = await PlacementHarness.OpenAsync(SimilarPrefixRoster());
        try
        {
            var box = h.DayField(GuestServices, "Open");
            h.Click(box);
            h.Type("Va");
            h.ClickSuggestion(box, "Synthetic Valdez");
            var date = h.Placement.Date;

            await h.Placement.NextCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            await h.Placement.PreviousCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(date, h.Placement.Date);
            Assert.Equal("Synthetic Valdez", h.Row(GuestServices).Open);

            await h.Placement.ShowWeekCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            await h.Placement.ShowDayCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Synthetic Valdez", h.Row(GuestServices).Open);

            // Pick again, then the roster changes (new suggestion lists for every field) while the section stays open.
            box = h.DayField(GuestServices, "Open");
            h.Click(box);
            box.GetVisualDescendants().OfType<TextBox>().First().SelectAll();
            h.Type("Pa");
            h.ClickSuggestion(box, "Synthetic Pate");
            Assert.Equal("Synthetic Pate", h.Row(GuestServices).Open);
            var breaker = h.DayField("breaker", "AM 1");
            h.Click(breaker);
            h.Type("Va");
            h.ClickSuggestion(breaker, "Synthetic Vance");
            Assert.True(await h.Roster.SaveAsync(h.Roster.Current.Add("Synthetic Newhire", AdmissionsRosterGroup.TeamLead)));
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("Synthetic Newhire", h.Row(GuestServices).Suggestions);
            Assert.Equal("Synthetic Pate", h.Row(GuestServices).Open);
            Assert.Equal("Synthetic Pate", h.DayField(GuestServices, "Open").Text);
            Assert.Equal("Synthetic Vance", h.FieldValue("breaker", "AM 1"));
            await h.LeaveAndReturnAsync();
            Assert.Equal("Synthetic Vance", h.Stored("breaker", "AM 1"));
            Assert.Equal("Synthetic Pate", h.Row(GuestServices).Open);
            Assert.Equal("Synthetic Pate", h.Stored(GuestServices, "Open"));
        }
        finally
        {
            h.Close();
        }
    }

    /// <summary>Replacing a picked person, clearing the field, and a typed name not on the roster all still work.</summary>
    [Fact]
    public async Task Phase43A_ReplaceClearAndManualEntry_StillWork()
    {
        var h = await PlacementHarness.OpenAsync(SimilarPrefixRoster());
        try
        {
            var open = h.DayField(GuestServices, "Open");
            h.Click(open);
            h.Type("Pa");
            h.ClickSuggestion(open, "Synthetic Patel");

            // Replace: select everything and pick someone else.
            h.Click(open);
            open.GetVisualDescendants().OfType<TextBox>().First().SelectAll();
            h.Type("Va");
            h.ClickSuggestion(open, "Synthetic Vance");
            Assert.Equal("Synthetic Vance", h.Row(GuestServices).Open);

            // Clear a second picked field.
            var close = h.DayField(GuestServices, "Close");
            h.Click(close);
            h.Type("Pat");
            h.ClickSuggestion(close, "Synthetic Patton");
            h.Click(close);
            var closeBox = close.GetVisualDescendants().OfType<TextBox>().First();
            Assert.True(closeBox.IsFocused);
            closeBox.SelectAll();
            h.Key(PhysicalKey.Backspace);
            Assert.Equal(string.Empty, h.Row(GuestServices).Close);

            // A typed name that is not on the roster (allowed outside Admissions One), never picked from the list.
            var manual = h.DayField("access-control", "Open");
            h.Click(manual);
            h.Type("Synthetic Walk-in");
            h.Key(PhysicalKey.Tab);

            await h.LeaveAndReturnAsync();

            Assert.Equal("Synthetic Vance", h.Row(GuestServices).Open);
            Assert.Equal(string.Empty, h.Row(GuestServices).Close);
            Assert.Equal("Synthetic Walk-in", h.Row("access-control").Open);
            Assert.Equal("Synthetic Vance", h.Stored(GuestServices, "Open"));
            Assert.True(string.IsNullOrEmpty(h.Stored(GuestServices, "Close")));
            Assert.Equal("Synthetic Walk-in", h.Stored("access-control", "Open"));
        }
        finally
        {
            h.Close();
        }
    }

    /// <summary>Several picks in a row across fields, then an immediate switch: each field keeps its own full name.</summary>
    [Fact]
    public async Task Phase43A_RapidPicksAcrossFields_EachKeepsItsName()
    {
        var h = await PlacementHarness.OpenAsync(SimilarPrefixRoster());
        try
        {
            (string Id, string Shift, string Typed, string Picked)[] picks =
            [
                (GuestServices, "Open", "Pa", "Synthetic Patel"),
                (GuestServices, "Close", "Pa", "Synthetic Patton"),
                ("access-control", "Open", "Va", "Synthetic Vance"),
                ("access-control", "Close", "Va", "Synthetic Valdez"),
                ("breaker", "AM 2", "Pa", "Synthetic Pate"),
                ("breaker", "PM 1", "Va", "Synthetic Vance"),
            ];
            foreach (var (id, shift, typed, picked) in picks)
            {
                var box = h.DayField(id, shift);
                h.Click(box);
                h.Type(typed);
                h.ClickSuggestion(box, picked);
            }

            await h.LeaveAndReturnAsync();

            foreach (var (id, shift, _, picked) in picks)
            {
                Assert.Equal(picked, h.FieldValue(id, shift));
                Assert.Equal(picked, h.Stored(id, shift));
            }
        }
        finally
        {
            h.Close();
        }
    }

    /// <summary>
    /// Admissions One still offers only Supervisor &amp; Above; a picked supervisor survives, and the copies built from the
    /// day (picture and Morning Message) carry the picked names, not the typed text. Then a restart reads them back.
    /// </summary>
    [Fact]
    public async Task Phase43A_RestrictionsCopiesAndRestart_UseThePickedNames()
    {
        var h = await PlacementHarness.OpenAsync(SimilarPrefixRoster());
        try
        {
            var a1 = h.DayField(PlacementEligibility.AdmissionsOneId, "Open");
            Assert.DoesNotContain("Synthetic Patton", h.Row(PlacementEligibility.AdmissionsOneId).Suggestions);
            h.Click(a1);
            h.Type("Pat");
            Assert.DoesNotContain(a1.GetVisualDescendants().OfType<Popup>().Single().Child!.GetVisualDescendants().OfType<ListBoxItem>(),
                i => Equals(i.Content, "Synthetic Patton"));
            h.ClickSuggestion(a1, "Synthetic Patel");
            var breaker = h.DayField("breaker", "AM 1");
            h.Click(breaker);
            h.Type("Va");
            h.ClickSuggestion(breaker, "Synthetic Vance");

            await h.LeaveAndReturnAsync();

            var day = h.Placement.DayEditor!.CurrentDay();
            Assert.Equal("Synthetic Patel", day.For(PlacementEligibility.AdmissionsOneId)!.Open);
            Assert.Equal("Synthetic Vance", day.Breakers[0]);
            Assert.False(h.Row(PlacementEligibility.AdmissionsOneId).OpenShowsError);

            // Shutdown flush, then a new section over the same files (a restart).
            Assert.True(await h.Placement.FlushAsync());
            var stored = h.Store.Days[h.Placement.Date];
            var (restarted, _, _, _) = await Phase40DPlacementRosterTests.CreateAsync(SimilarPrefixRoster(), seed: s => s.Days[h.Placement.Date] = stored);
            Assert.Equal("Synthetic Patel", restarted.DayEditor!.Rows.Single(r => r.LocationId == PlacementEligibility.AdmissionsOneId).Open);
            Assert.Equal("Synthetic Vance", restarted.DayEditor.Breakers[0].Name);
        }
        finally
        {
            h.Close();
        }
    }

    /// <summary>Week cells: a mouse pick in the cell's suggestion box stays after leaving and returning (it already did; kept as a guard).</summary>
    [Fact]
    public async Task Phase43A_WeekCellMousePick_SurvivesLeavingAndReturning()
    {
        var h = await PlacementHarness.OpenAsync(SimilarPrefixRoster());
        try
        {
            await h.Placement.ShowWeekCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            var slot = h.Window.GetVisualDescendants().OfType<PlacementNameSlot>().First(s => s.IsEffectivelyVisible && Equals(s.Tag, "Close")
                && s.DataContext is PlacementRowViewModel { LocationId: GuestServices } row && h.Placement.WeekDays[0].Rows.Contains(row));
            var row = (PlacementRowViewModel)slot.DataContext!;
            h.Click(slot);
            var box = slot.GetVisualDescendants().OfType<AutoCompleteBox>().Single();
            Assert.IsType<PlacementNameBox>(box);
            h.Type("Va");
            h.ClickSuggestion(box, "Synthetic Valdez");
            Assert.Equal("Synthetic Valdez", row.Close);

            await h.LeaveAndReturnAsync();

            Assert.Equal("Synthetic Valdez", h.Placement.WeekDays[0].Rows.Single(r => r.LocationId == GuestServices).Close);
            Assert.Equal("Synthetic Valdez", h.Store.Days[h.Placement.WeekDays[0].Date].For(GuestServices)!.Close);
        }
        finally
        {
            h.Close();
        }
    }

    /// <summary>
    /// Phase 43B: after the owner's reproduction (type, click, leave, return), the picture the Morning Message copies is the
    /// one with the full name — byte for byte — and not the one the typed fragment would give.
    /// </summary>
    [Fact]
    public async Task Phase43B_MousePick_TheMorningMessagePictureHasTheFullName()
    {
        const string picked = "Synthetic Patel";
        var h = await PlacementHarness.OpenAsync(SimilarPrefixRoster());
        try
        {
            var box = h.DayField(GuestServices, "Open");
            h.Click(box);
            h.Type("Pa");
            h.ClickSuggestion(box, picked);
            await h.LeaveAndReturnAsync();
            h.Row("access-control").Open = "Synthetic Manual Entry"; // the next save is what used to store the fragment
            Assert.True(await h.Placement.FlushAsync());
            var date = h.Placement.Date;

            var writer = new PlacementViewModelTests.FakeFormattedWriter();
            var associate = new AssociateViewModel(new TestSupport.FakeAssociatePassdownService(),
                new TestSupport.FakeClock(new DateTimeOffset(date.ToDateTime(new TimeOnly(17, 0)), TimeSpan.Zero)), placementStore: h.Store, formattedClipboardWriter: writer);
            await associate.PendingLoad;
            Assert.Equal(date, associate.SelectedDate);
            await TestSupport.UiThreadPump.RunAsync(() => associate.OpenMorningMessageCommand.ExecuteAsync(null));
            await TestSupport.UiThreadPump.RunAsync(() => associate.MorningMessage.CopyFormattedCommand.ExecuteAsync(null));

            var locations = await h.Store.LoadLocationsAsync();
            string Picture(string name) => Convert.ToBase64String(Documents.Placement.PlacementImageRenderer.RenderPng(Documents.Placement.PlacementTableBuilder.Build(
                date, PlacementParkDay.NotChecked, locations,
                new PlacementDay([new PlacementAssignment("access-control", "Synthetic Manual Entry", "", false), new PlacementAssignment(GuestServices, name, "", false)], ["", "", "", ""]), PlacementRuleSet.Defaults)));
            var html = Assert.Single(writer.Writes).Html;
            Assert.Contains(Picture(picked), html, StringComparison.Ordinal);
            Assert.DoesNotContain(Picture("Pa"), html, StringComparison.Ordinal);
        }
        finally
        {
            h.Close();
        }
    }

    /// <summary>Phase 43B2 (gap left by Phase 43A): after type, click, leave and return, Placement's own Copy Picture draws and copies the full name.</summary>
    [Theory]
    [InlineData(GuestServices, "Open")]
    [InlineData(GuestServices, "Close")]
    [InlineData("breaker", "AM 1")]
    public async Task Phase43B2_MousePick_CopyPictureHasTheFullName(string id, string shift)
    {
        const string picked = "Synthetic Patel";
        var copier = new PlacementViewModelTests.FakeCopier();
        Documents.Placement.PlacementTable? drawn = null;
        var h = await PlacementHarness.OpenAsync(SimilarPrefixRoster(), copier: copier, renderPng: table =>
        {
            drawn = table;
            return [0x43, 0x42];
        });
        try
        {
            var box = h.DayField(id, shift);
            h.Click(box);
            h.Type("Pa");
            h.ClickSuggestion(box, picked);
            await h.LeaveAndReturnAsync();
            if (id == "breaker")
            {
                // Breaker / Float fields were affected by a roster change rather than by leaving (Phase 43A §2).
                Assert.True(await h.Roster.SaveAsync(h.Roster.Current.Add("Synthetic Newhire", AdmissionsRosterGroup.TeamLead)));
                Dispatcher.UIThread.RunJobs();
            }

            drawn = null;
            await TestSupport.UiThreadPump.RunAsync(() => h.Placement.CopyImageCommand.ExecuteAsync(null));

            Assert.Equal([0x43, 0x42], Assert.Single(copier.Copies));
            var names = drawn!.Rows.SelectMany(r => r.OpenLines.Concat(r.CloseLines)).Concat(drawn.Breakers.Select(b => b.Name)).Where(n => n.StartsWith("Synthetic", StringComparison.Ordinal) || n == "Pa");
            Assert.Equal([picked], names);
        }
        finally
        {
            h.Close();
        }
    }
    /// <summary>
    /// Phase 43D1: a mouse or keyboard pick on a screen that holds an older copy of the date is saved as the full name beside
    /// the other change, the fields and text boxes follow the saved date, and the typed search text is never stored.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Phase43D1_Pick_OnAStaleScreen_KeepsTheFullNameAndTheOtherChange(bool keyboard)
    {
        var h = await PlacementHarness.OpenAsync(SimilarPrefixRoster());
        try
        {
            h.Store.Days[h.Placement.Date] = new PlacementDay([new PlacementAssignment(GuestServices, "", "Synthetic Elsewhere", false)], ["", "", "", "Synthetic Float"]);
            var box = h.DayField(GuestServices, "Open");
            h.Click(box);
            h.Type("Pate");
            if (keyboard)
            {
                h.Key(PhysicalKey.ArrowDown);
                h.Key(PhysicalKey.Enter);
            }
            else
            {
                h.ClickSuggestion(box, "Synthetic Patel");
            }

            var picked = box.Text!;
            Assert.StartsWith("Synthetic Pate", picked);
            Assert.True(await h.Placement.FlushAsync());
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Synthetic Elsewhere", h.DayField(GuestServices, "Close").Text);
            Assert.Equal("Synthetic Float", h.DayField("breaker", "PM 2").Text);

            await h.Placement.NextCommand.ExecuteAsync(null);
            await h.Placement.PreviousCommand.ExecuteAsync(null);
            await h.LeaveAndReturnAsync();
            Assert.Equal(picked, h.DayField(GuestServices, "Open").Text);
            Assert.Equal(new PlacementAssignment(GuestServices, picked, "Synthetic Elsewhere", false), h.Store.Days[h.Placement.Date].For(GuestServices));
            Assert.Equal("Synthetic Float", h.Stored("breaker", "PM 2"));
        }
        finally
        {
            h.Close();
        }
    }

    /// <summary>Phase 43D1: the two choices are on screen only while a field is in conflict, and work with the mouse.</summary>
    [Fact]
    public async Task Phase43D1_Conflict_ShowsTheTwoChoices_AndAClickSettlesIt()
    {
        var h = await PlacementHarness.OpenAsync(SimilarPrefixRoster());
        try
        {
            Button? Choice(string text) => h.Window.GetVisualDescendants().OfType<Button>().SingleOrDefault(b => Equals(b.Content, text) && b.IsEffectivelyVisible);
            Assert.Null(Choice("Keep My Entry"));
            // Another test in this class can leave the application without a theme; a button then has no background to click.
            h.Window.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
            Dispatcher.UIThread.RunJobs();
            h.Store.Days[h.Placement.Date] = new PlacementDay([new PlacementAssignment(GuestServices, "Synthetic Elsewhere", "", false)], []);
            var box = h.DayField(GuestServices, "Open");
            h.Click(box);
            h.Type("Va");
            h.ClickSuggestion(box, "Synthetic Vance");
            Assert.False(await h.Placement.FlushAsync());
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Synthetic Vance", box.Text);
            Assert.NotNull(Choice("Keep My Entry"));
            h.Click(Choice("Use Saved Value")!);
            Assert.Equal("Synthetic Elsewhere", h.DayField(GuestServices, "Open").Text);
            Assert.Null(Choice("Use Saved Value"));
            Assert.Equal("Synthetic Elsewhere", h.Stored(GuestServices, "Open"));
        }
        finally
        {
            h.Close();
        }
    }
}
