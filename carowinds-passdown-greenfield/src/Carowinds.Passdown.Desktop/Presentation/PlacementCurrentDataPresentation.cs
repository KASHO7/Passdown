using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Application.Placement.Sync;

namespace Carowinds.Passdown.Desktop.Presentation;

/// <summary>Phase 43D4A: what checking the current Placement files found, in words. Counts only, no names.</summary>
public sealed record PlacementCurrentDataPresentation(string Title, string Text, IReadOnlyList<string> Lines, bool CanKeep)
{
    private const string Stays = "Nothing was changed. Placement stays closed until this is solved; everything else in the app works as before.";
    private const string Copy = "A copy of everything is kept with the Placement backups on this computer, for whoever helps you.";

    public static PlacementCurrentDataPresentation From(PlacementCurrentData found)
    {
        ArgumentNullException.ThrowIfNull(found);
        var (title, text) = found.Status switch
        {
            PlacementCurrentDataStatus.Ready => (
                "This data can be used",
                "All files can be read, and together they are exactly one state that was saved on this computer before. If you continue, Placement uses them as they are; nothing in them is changed. Placement Sync stays off, and starts again only after you compare and confirm. Personal Sync isn't affected."),
            PlacementCurrentDataStatus.NotValid => ("A file can't be used", $"At least one file is damaged or was written by a newer version of the app, so this can't be finished here. {Copy} {Stays}"),
            PlacementCurrentDataStatus.NotConsistent => (
                "The files may not belong together",
                $"Each file can be read, but nothing on this computer shows that they were saved together. They may be partly from the backup and partly from before, so they can't be used. {Copy} {Stays}"),
            PlacementCurrentDataStatus.NeedsHelp => (
                "This needs help", $"The files belong together, but this computer's record of earlier synchronization was written by a newer version of the app and isn't replaced. Update the app, then check again. {Copy} {Stays}"),
            PlacementCurrentDataStatus.Busy => ("Placement is busy", "Another window of the app is using Placement. Nothing was checked. Try again in a moment."),
            _ => ("No copy could be made", $"The files have to be copied before they are checked, and that didn't work, so nothing was checked. Make sure this computer has free space and no other window of the app is open, then check again. {Stays}"),
        };
        return new PlacementCurrentDataPresentation(title, text, [.. Describe(found)], found.Status == PlacementCurrentDataStatus.Ready);
    }

    private static IEnumerable<string> Describe(PlacementCurrentData found)
    {
        foreach (var (file, status) in found.Files)
        {
            var (name, contents) = file switch
            {
                PlacementDataFile.Placement => ("Placements and locations", $"{PlacementSyncPresentation.Count(found.Dates, "date")}, {PlacementSyncPresentation.Count(found.Locations, "location")}"),
                PlacementDataFile.Rules => ("Operating rules", "can be read"),
                _ => ("Admissions roster", PlacementSyncPresentation.Count(found.People, "person", "people")),
            };
            yield return name + ": " + status switch
            {
                PlacementFileStatus.Valid => contents,
                PlacementFileStatus.Missing => "there is no file",
                PlacementFileStatus.UnsupportedVersion => "written by a newer version of the app",
                PlacementFileStatus.Inaccessible => "can't be opened",
                _ => "damaged",
            };
        }

        if (found.UnknownLocations > 0)
        {
            yield return $"{PlacementSyncPresentation.Count(found.UnknownLocations, "location")} with entries or rules {(found.UnknownLocations == 1 ? "is" : "are")} not in the list of locations. Nothing about {(found.UnknownLocations == 1 ? "it" : "them")} is removed.";
        }

        if (found.UnreadableEntries > 0)
        {
            yield return $"{PlacementSyncPresentation.Count(found.UnreadableEntries, "file")} of entries that weren't saved can't be read. {(found.UnreadableEntries == 1 ? "It stays where it is." : "They stay where they are.")}";
        }
    }
}
