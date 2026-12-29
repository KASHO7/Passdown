using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Desktop.Presentation;
using Carowinds.Passdown.Domain.Hours;

namespace Carowinds.Passdown.Ui.Tests;

/// <summary>docs/park-hours-pricing-reliability.md: hours kept after an answer without hours are shown as older information, never as newly verified or missing.</summary>
public class ParkHoursKeptPresentationTests
{
    private static AssociateParkHoursView View(AssociateVerificationState state, TimeOnly? manualClosing = null)
    {
        TimeOnly opening = new(10, 0), closing = new(19, 0);
        return new AssociateParkHoursView(
            ParkHoursCalculator.Calculate(false, opening, closing, manualClosing is not null, opening, manualClosing, false, null, null, null, null),
            new AssociateVerificationInfo(state, new DateTimeOffset(2026, 8, 20, 19, 10, 0, TimeSpan.Zero), null, null),
            false, opening, closing, null, null);
    }

    [Fact]
    public void KeptHours_StayVisible_WithTheTimeTheyWereVerified_AndTheReason()
    {
        var shown = ParkHoursPresentation.Build(View(AssociateVerificationState.PreviouslyVerified));
        Assert.Equal("10:00 AM – 7:00 PM", shown.HeadlineText);
        Assert.Equal("Open", shown.BadgeText);
        Assert.Matches("^Using information from .*3:10 PM.* — may be out of date$", shown.VerificationText);
        Assert.Equal("The latest check listed no hours for this date. Showing the last verified information.", shown.StaleNoteText);
    }

    [Fact]
    public void OtherWordingIsUnchanged()
    {
        Assert.Equal("Official hours could not be rechecked. Showing the last verified information.", ParkHoursPresentation.Build(View(AssociateVerificationState.Stale)).StaleNoteText);
        Assert.Null(ParkHoursPresentation.Build(View(AssociateVerificationState.Verified)).StaleNoteText);
        Assert.Null(ParkHoursPresentation.Build(View(AssociateVerificationState.PreviouslyVerified, new TimeOnly(16, 0))).StaleNoteText);
    }
}
