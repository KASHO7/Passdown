using Carowinds.Passdown.Application.Placement;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Infrastructure.Placement;

/// <summary>
/// Phase 40D (owner decision R1, 2026-12-11): <see cref="IAdmissionsRosterStore"/> backed by <c>admissions-roster.json</c>
/// beside the placement files under <see cref="AppPaths.LocalApplicationDataDirectory"/>. Its own file, so the placement
/// file keeps its version 1 format and an earlier build simply never reads the roster. Atomic writes, serialized saves; a
/// file that exists but cannot be read (or was written by a newer version) is never replaced. Never synchronized; names
/// are never logged (only exception types and versions).
/// </summary>
/// <param name="records">Phase 43D4A: where open conflicts about people are found; without it nobody is unsettled.</param>
public sealed class FileAdmissionsRosterStore(string filePath, ILogger<FileAdmissionsRosterStore>? logger = null, PlacementSyncRecordReader? records = null) : IAdmissionsRosterStore
{
    public const int CurrentVersion = 1;

    public static string DefaultPath { get; } = Path.Combine(AppPaths.LocalApplicationDataDirectory, "admissions-roster.json");

    private readonly PlacementJsonFile<StoreFile> _file = new(filePath, "The Admissions roster file", CurrentVersion, f => f.Version, logger);

    public string FilePath { get; } = filePath;

    public async Task<AdmissionsRosterLoadResult> LoadAsync(CancellationToken cancellationToken = default)
    {
        var loaded = await LoadSavedAsync(cancellationToken).ConfigureAwait(false);
        return loaded with { Roster = await UnsettledAsync(loaded.Roster, cancellationToken).ConfigureAwait(false) };
    }

    /// <summary>
    /// Phase 43D4A: the roster as it is saved, with what is unsettled, for a save that depends on it. Nobody changes the roster, and
    /// synchronization records nothing about people, until <c>Turn</c> is disposed. A roster that can't be read allows nobody.
    /// </summary>
    internal async Task<(IDisposable Turn, AdmissionsRoster Roster)> HoldAsync(CancellationToken cancellationToken)
    {
        var held = await _file.HoldAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var roster = held.Content is { } file ? ToRoster(file) : AdmissionsRoster.Empty;
            return (held, records is null ? roster : roster.WithUnsettled(await records.UnsettledAsync(roster, cancellationToken).ConfigureAwait(false)));
        }
        catch
        {
            held.Dispose();
            throw;
        }
    }

    /// <summary>Phase 43D4A: only the turn, for synchronization recording something about people.</summary>
    internal async Task<IDisposable> LockAsync(CancellationToken cancellationToken) => await _file.HoldAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>For the screens. When the records can't be opened now, the names stay usable here; a save looks again and decides.</summary>
    private async Task<AdmissionsRoster> UnsettledAsync(AdmissionsRoster roster, CancellationToken cancellationToken)
    {
        try
        {
            return records is null ? roster : roster.WithUnsettled(await records.UnsettledAsync(roster, cancellationToken).ConfigureAwait(false));
        }
        catch (IOException ex)
        {
            logger?.LogWarning("The open roster conflicts could not be read ({ExceptionType}).", ex.GetType().Name);
            return roster;
        }
    }

    /// <summary>Only what the roster file has: for synchronization itself.</summary>
    internal async Task<AdmissionsRosterLoadResult> LoadSavedAsync(CancellationToken cancellationToken)
    {
        var (status, file) = await _file.ReadAsync(cancellationToken).ConfigureAwait(false);
        return status switch
        {
            PlacementFileStatus.Missing => new AdmissionsRosterLoadResult(AdmissionsRoster.Empty, IsReadable: true, Existed: false),
            PlacementFileStatus.Valid => new AdmissionsRosterLoadResult(ToRoster(file!), IsReadable: true, Existed: true)
            {
                Status = HasRepeatedIds(file!) ? PlacementFileStatus.ConflictingIds : PlacementFileStatus.Valid,
            },
            _ => new AdmissionsRosterLoadResult(AdmissionsRoster.Empty, IsReadable: false, Existed: true) { Status = status },
        };
    }

    public async Task<AdmissionsRosterEditResult> ApplyEditAsync(AdmissionsRosterEdit edit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);
        AdmissionsRosterEditResult? result = null;
        await _file.UpdateAsync(file =>
        {
            if (file is not null && HasRepeatedIds(file))
            {
                throw new InvalidDataException("Two people in the Admissions roster file share one id, so it was not changed.");
            }

            var saved = file is null ? AdmissionsRoster.Empty : ToRoster(file);
            result = edit.ApplyTo(saved);
            return result.Changed ? new StoreFile(CurrentVersion, Merge(file?.Members ?? [], saved, result.Roster)) : null;
        }, cancellationToken).ConfigureAwait(false);
        return result! with { Roster = await UnsettledAsync(result.Roster, cancellationToken).ConfigureAwait(false) };
    }

    /// <summary>
    /// Phase 43D2B: writes received values in the same one-at-a-time step as any save; returning the same instance changes nothing. An
    /// entry left out was said by the owner to be the same person as another one, and is removed.
    /// </summary>
    internal Task UpdateAsync(Func<AdmissionsRoster, AdmissionsRoster> change, CancellationToken cancellationToken) => _file.UpdateAsync(file =>
    {
        if (file is not null && HasRepeatedIds(file))
        {
            throw new InvalidDataException("Two people in the Admissions roster file share one id, so it was not changed.");
        }

        var saved = file is null ? AdmissionsRoster.Empty : ToRoster(file);
        var updated = change(saved);
        if (ReferenceEquals(updated, saved))
        {
            return null;
        }

        // An entry the list couldn't show (a repeated name) gives way when that person arrives again in full.
        var entries = (file?.Members ?? [])
            .Where(e => e?.Id is null || (saved.FindById(e.Id) is null) == (updated.FindById(e.Id) is null))
            .ToList();
        return new StoreFile(CurrentVersion, Merge(entries, saved, updated));
    }, cancellationToken);

    private static bool HasRepeatedIds(StoreFile file) =>
        (file.Members ?? []).Select(m => m?.Id).Where(id => !string.IsNullOrWhiteSpace(id)).GroupBy(id => id, StringComparer.Ordinal).Any(g => g.Count() > 1);

    /// <summary>Writes only the details that changed; everyone else's entry stays exactly as it was read, also one the list can't show.</summary>
    private static List<MemberEntry?> Merge(List<MemberEntry?> entries, AdmissionsRoster before, AdmissionsRoster after)
    {
        var merged = entries.ToList();
        foreach (var member in after.Members)
        {
            if (before.FindById(member.Id) is not { } old)
            {
                merged.Add(new MemberEntry(member.Id, member.DisplayName, member.Group.ToString(), member.IsActive));
                continue;
            }

            var index = merged.FindIndex(e => e?.Id == member.Id);
            var entry = merged[index]!;
            merged[index] = entry with
            {
                DisplayName = old.DisplayName == member.DisplayName ? entry.DisplayName : member.DisplayName,
                Group = old.Group == member.Group ? entry.Group : member.Group.ToString(),
                IsActive = old.IsActive == member.IsActive ? entry.IsActive : member.IsActive,
            };
        }

        return merged;
    }

    /// <summary>Skips entries without an id or name, repeated ids and repeated names (first kept); unknown groups read as Team Lead.</summary>
    private static AdmissionsRoster ToRoster(StoreFile file)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var members = new List<AdmissionsRosterMember>();
        foreach (var entry in (file.Members ?? []).Where(e => e is not null && !string.IsNullOrWhiteSpace(e.Id) && !string.IsNullOrWhiteSpace(e.DisplayName))
                     .DistinctBy(e => e!.Id, StringComparer.Ordinal))
        {
            var name = AdmissionsRoster.Clean(entry!.DisplayName);
            if (!names.Add(AdmissionsRoster.Normalize(name)))
            {
                continue;
            }

            members.Add(new AdmissionsRosterMember(
                entry.Id!,
                name,
                Enum.TryParse<AdmissionsRosterGroup>(entry.Group, out var group) && Enum.IsDefined(group) ? group : AdmissionsRosterGroup.TeamLead,
                entry.IsActive ?? true));
        }

        return new AdmissionsRoster(members);
    }

    private sealed record StoreFile(int? Version, List<MemberEntry?>? Members);

    private sealed record MemberEntry(string? Id, string? DisplayName, string? Group, bool? IsActive);
}
