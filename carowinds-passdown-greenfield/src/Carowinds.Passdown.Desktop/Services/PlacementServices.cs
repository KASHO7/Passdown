using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Carowinds.Passdown.Application.Associate;
using Carowinds.Passdown.Application.Calendar;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Desktop.Presentation;

namespace Carowinds.Passdown.Desktop.Services;

/// <summary>
/// Phase 40 redesign / 40C (spec §24A.2): a month of effective park operation for Placement from the Operations
/// Calendar's local read model (saved official data plus each date's saved manual-hours, private-buyout and Avenue /
/// North Gate overrides; no HTTP is reachable from it). The Calendar's own operating-state classification is kept as it
/// is and the text is formatted by <see cref="ParkHoursPresentation"/>, so Placement never interprets hours itself.
/// One read per month grid, which also covers the neighbouring days the grid shows.
/// </summary>
public sealed class PlacementHoursSource(IOperationsCalendarService calendar)
{
    public async Task<IReadOnlyDictionary<DateOnly, PlacementParkDay>> LoadMonthAsync(DateOnly month)
    {
        var first = new DateOnly(month.Year, month.Month, 1);
        var snapshot = await calendar.LoadAsync(first, first).ConfigureAwait(true);
        var result = new Dictionary<DateOnly, PlacementParkDay>();
        foreach (var day in snapshot.Days)
        {
            result[day.Date] = From(day.OperatingState, day.ParkHours);
        }

        return result;
    }

    internal static PlacementParkDay From(OperationsCalendarOperatingState state, AssociateParkHoursView view)
    {
        var hours = ParkHoursPresentation.Build(view);
        return state switch
        {
            OperationsCalendarOperatingState.Open
                or OperationsCalendarOperatingState.CustomHours
                or OperationsCalendarOperatingState.PrivateBuyout => new PlacementParkDay(
                    state,
                    view.Effective.Opening is not null && view.Effective.Closing is not null ? hours.HeadlineText : null,
                    hours.AvenueText,
                    hours.NorthGateText,
                    view.Effective.IsAvenueOverridden,
                    view.Effective.IsNorthGateOverridden),
            _ => new PlacementParkDay(state),
        };
    }
}

/// <summary>
/// RC.19 Stage 4 (spec §8): today's placement for the Dashboard, from the files and saved hours Placement itself reads. Never writes. A file that
/// can't be read, or a restore that isn't finished, is said and never shown as "nothing placed".
/// </summary>
public sealed class PlacementDayStatusReader(IPlacementStore store, IPlacementRulesStore? rulesStore = null, PlacementHoursSource? hoursSource = null, IPlacementRestoreRecovery? restore = null)
{
    public async Task<DashboardPlacementStatus> ReadAsync(DateOnly date)
    {
        if (restore is not null && restore.Check() != PlacementRestoreState.None)
        {
            return new DashboardPlacementStatus(null, "A backup is only partly restored. Open Placement to finish it.");
        }

        if (await store.CheckAsync().ConfigureAwait(true) is PlacementFileStatus.Malformed or PlacementFileStatus.UnsupportedVersion or PlacementFileStatus.Inaccessible)
        {
            return new DashboardPlacementStatus(null, "The saved placement couldn't be read. Open Placement for details.");
        }

        var locations = await store.LoadLocationsAsync().ConfigureAwait(true);
        var day = await store.LoadDayAsync(date).ConfigureAwait(true);
        var hours = hoursSource is null ? null : (await hoursSource.LoadMonthAsync(date).ConfigureAwait(true)).GetValueOrDefault(date);
        var rules = rulesStore is null ? PlacementRuleSet.Defaults : (await rulesStore.LoadAsync().ConfigureAwait(true)).Rules;
        return new DashboardPlacementStatus(PlacementDayProgress.For(date, hours ?? PlacementParkDay.NotChecked, locations, day, rules));
    }
}

/// <summary>Phase 40 (spec §24A.6): places the placement picture on the clipboard.</summary>
public interface IPlacementImageCopier
{
    bool IsSupported { get; }

    /// <summary>Throws on failure.</summary>
    Task CopyAsync(byte[] png);
}

/// <summary>Phase 40 (spec §24A.7): asks the user for the placement workbook.</summary>
public interface IPlacementWorkbookPicker
{
    /// <summary>The chosen file's local path, or null when cancelled.</summary>
    Task<string?> PickAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Phase 40: decodes the rendered PNG with Avalonia's own image decoder (already in the app) into top-down BGRA pixels
/// and hands both to the platform clipboard writer, which stores PNG and CF_DIB together.
/// </summary>
public sealed class AvaloniaPlacementImageCopier(IImageClipboardWriter writer) : IPlacementImageCopier
{
    public bool IsSupported => writer.IsSupported;

    public Task CopyAsync(byte[] png)
    {
        ArgumentNullException.ThrowIfNull(png);
        using var stream = new MemoryStream(png);
        using var bitmap = new Bitmap(stream);
        var width = bitmap.PixelSize.Width;
        var height = bitmap.PixelSize.Height;
        var stride = width * 4;
        var pixels = new byte[stride * height];

        // CopyPixels copies in the decoded bitmap's own format (BGRA on Windows); RGBA is swapped below.
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            bitmap.CopyPixels(new PixelRect(bitmap.PixelSize), handle.AddrOfPinnedObject(), pixels.Length, stride);
        }
        finally
        {
            handle.Free();
        }

        if (bitmap.Format is { } format && format == PixelFormat.Rgba8888)
        {
            for (var i = 0; i < pixels.Length; i += 4)
            {
                (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
            }
        }

        writer.WriteImage(png, width, height, pixels);
        return Task.CompletedTask;
    }
}

/// <summary>Phase 40: <see cref="IPlacementWorkbookPicker"/> backed by Avalonia's native file picker (same pattern as the other pickers).</summary>
public sealed class AvaloniaPlacementWorkbookPicker : IPlacementWorkbookPicker
{
    public async Task<string?> PickAsync(CancellationToken cancellationToken = default)
    {
        var topLevel = global::Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
        if (topLevel?.StorageProvider is not { } storageProvider)
        {
            return null;
        }

        var files = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose the Admissions placement workbook",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Excel workbook") { Patterns = ["*.xlsx"] }],
        });

        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }
}
