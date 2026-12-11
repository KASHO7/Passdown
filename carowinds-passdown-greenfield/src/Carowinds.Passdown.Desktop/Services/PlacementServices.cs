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
/// Phase 40 (spec §24A.2): one date's park hours for Placement, read from saved official data only. Avenue and North Gate
/// opening times are shown in Day view when known.
/// </summary>
public sealed record PlacementHours(string? HoursText, bool IsClosed, bool IsKnown, string? AvenueText = null, string? NorthGateText = null)
{
    public static PlacementHours Unknown { get; } = new(null, IsClosed: false, IsKnown: false);

    /// <summary>Short text for a Week or Month header: the hours, "Park closed" or "Hours not checked".</summary>
    public string ShortText => IsClosed ? "Park closed" : HoursText ?? "Hours not checked";
}

/// <summary>
/// Phase 40 redesign (spec §24A.2): a month of park hours for Placement from the Operations Calendar's local read model
/// (saved official data and saved overrides; no HTTP is reachable from it), formatted like the Calendar. One read per
/// month grid, which also covers the neighbouring days the grid shows.
/// </summary>
public sealed class PlacementHoursSource(IOperationsCalendarService calendar)
{
    public async Task<IReadOnlyDictionary<DateOnly, PlacementHours>> LoadMonthAsync(DateOnly month)
    {
        var first = new DateOnly(month.Year, month.Month, 1);
        var snapshot = await calendar.LoadAsync(first, first).ConfigureAwait(true);
        var result = new Dictionary<DateOnly, PlacementHours>();
        foreach (var day in snapshot.Days)
        {
            result[day.Date] = From(day.ParkHours);
        }

        return result;
    }

    internal static PlacementHours From(AssociateParkHoursView view)
    {
        var hours = ParkHoursPresentation.Build(view);
        return hours.BadgeKind switch
        {
            ParkHoursBadgeKind.Closed => new PlacementHours(null, IsClosed: true, IsKnown: true),
            ParkHoursBadgeKind.NotChecked => PlacementHours.Unknown,
            _ => new PlacementHours(hours.HeadlineText, IsClosed: false, IsKnown: true, hours.AvenueText, hours.NorthGateText),
        };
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
