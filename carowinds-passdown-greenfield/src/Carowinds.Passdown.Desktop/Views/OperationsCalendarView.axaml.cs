using Avalonia.Controls;

namespace Carowinds.Passdown.Desktop.Views;

public partial class OperationsCalendarView : UserControl
{
    /// <summary>Below this month width a day has too little room for the full words.</summary>
    internal const double NarrowMonthWidth = 760;

    internal const double MinDayHeight = 118;

    internal const double MaxDayHeight = 150;

    // The weekday band above the rows and the legend under them.
    private const double AroundTheRows = 96;

    public OperationsCalendarView()
    {
        InitializeComponent();
        CalendarScroll.SizeChanged += (_, e) => ArrangeDays(e.NewSize.Width, e.NewSize.Height);
    }

    /// <summary>
    /// RC.19 Stage 5: room for the days follows the window. The height always counts six weeks, so it stays the same from month to month. Runs only when
    /// the size changes, never for a date or month change.
    /// </summary>
    private void ArrangeDays(double width, double height)
    {
        Classes.Set("narrowDays", width < NarrowMonthWidth);
        var rounded = Math.Clamp(Math.Floor((height - AroundTheRows) / 6), MinDayHeight, MaxDayHeight);
        if (!Equals(Resources["CalendarDayHeight"], rounded))
        {
            Resources["CalendarDayHeight"] = rounded;
        }
    }
}
