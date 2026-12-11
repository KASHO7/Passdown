using Carowinds.Passdown.Application.Calendar;

namespace Carowinds.Passdown.Application.Placement;

/// <summary>Phase 40C (spec §24A.2): whether the park operates on a date, as Placement needs it.</summary>
public enum PlacementParkStatus
{
    /// <summary>Open to the public, open on manual hours, or open for a private buyout.</summary>
    Operating,

    /// <summary>Confirmed closed (and no private buyout).</summary>
    Closed,

    /// <summary>Hours not checked, not published or unavailable. Never treated as closed; no hours are invented.</summary>
    Unknown,
}

/// <summary>
/// Phase 40C (spec §24A.2): one date's effective park operation for Placement. It is a projection of the Operations
/// Calendar's own classification (<see cref="OperationsCalendarOperatingState"/>, which comes from the single hours engine
/// <c>ParkHoursCalculator</c> with the date's manual-hours, private-buyout and Avenue / North Gate overrides already
/// applied) plus display text formatted by the Desktop park-hours presenter. Placement never interprets hours itself.
/// </summary>
public sealed record PlacementParkDay(
    OperationsCalendarOperatingState State,
    string? HoursText = null,
    string? AvenueText = null,
    string? NorthGateText = null,
    bool IsAvenueOverridden = false,
    bool IsNorthGateOverridden = false)
{
    public static PlacementParkDay NotChecked { get; } = new(OperationsCalendarOperatingState.NotChecked);

    public PlacementParkStatus Status => State switch
    {
        OperationsCalendarOperatingState.Open
            or OperationsCalendarOperatingState.CustomHours
            or OperationsCalendarOperatingState.PrivateBuyout => PlacementParkStatus.Operating,
        OperationsCalendarOperatingState.Closed => PlacementParkStatus.Closed,
        _ => PlacementParkStatus.Unknown,
    };

    public bool IsOperating => Status == PlacementParkStatus.Operating;

    /// <summary>Confirmed closed. A private buyout is never closed.</summary>
    public bool IsClosed => Status == PlacementParkStatus.Closed;

    public bool IsKnown => Status != PlacementParkStatus.Unknown;

    public bool IsPrivateBuyout => State == OperationsCalendarOperatingState.PrivateBuyout;

    public bool IsManualHours => State == OperationsCalendarOperatingState.CustomHours;

    /// <summary>Short text for a header: the hours, "Park closed", or why the hours are not known.</summary>
    public string ShortText => State switch
    {
        OperationsCalendarOperatingState.Closed => "Park closed",
        OperationsCalendarOperatingState.Open
            or OperationsCalendarOperatingState.CustomHours
            or OperationsCalendarOperatingState.PrivateBuyout => HoursText ?? "Hours not set",
        OperationsCalendarOperatingState.NotPublished => "Hours not published",
        OperationsCalendarOperatingState.Unavailable => "Hours unavailable",
        _ => "Hours not checked",
    };

    /// <summary>"Private buyout" or "Manual hours" when one applies; null on an ordinary day.</summary>
    public string? KindText => State switch
    {
        OperationsCalendarOperatingState.PrivateBuyout => "Private buyout",
        OperationsCalendarOperatingState.CustomHours => "Manual hours",
        _ => null,
    };

    /// <summary>Both entrance times when known, as Day view shows them ("Avenue 11:15 AM · North Gate 11:30 AM").</summary>
    public string? GateText
    {
        get
        {
            var parts = new List<string>(2);
            if (!string.IsNullOrEmpty(AvenueText))
            {
                parts.Add($"Avenue {AvenueText}");
            }

            if (!string.IsNullOrEmpty(NorthGateText))
            {
                parts.Add($"North Gate {NorthGateText}");
            }

            return parts.Count == 0 ? null : string.Join(" · ", parts);
        }
    }

    /// <summary>
    /// Only the entrance times that were changed for this date (early AVE / NG openings), for the picture header; empty on
    /// an ordinary day.
    /// </summary>
    public IReadOnlyList<string> GateOverrideNotes
    {
        get
        {
            var notes = new List<string>(2);
            if (IsAvenueOverridden && !string.IsNullOrEmpty(AvenueText))
            {
                notes.Add($"Avenue opens {AvenueText}");
            }

            if (IsNorthGateOverridden && !string.IsNullOrEmpty(NorthGateText))
            {
                notes.Add($"North Gate opens {NorthGateText}");
            }

            return notes;
        }
    }
}
