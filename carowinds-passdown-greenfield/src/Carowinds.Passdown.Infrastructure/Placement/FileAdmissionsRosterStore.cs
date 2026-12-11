using System.Text.Json;
using Carowinds.Passdown.Application.Placement;
using Carowinds.Passdown.Infrastructure.PersonalSync;
using Microsoft.Extensions.Logging;

namespace Carowinds.Passdown.Infrastructure.Placement;

/// <summary>
/// Phase 40D (owner decision R1, 2026-12-11): <see cref="IAdmissionsRosterStore"/> backed by <c>admissions-roster.json</c>
/// beside the placement files under <see cref="AppPaths.LocalApplicationDataDirectory"/>. Its own file, so the placement
/// file keeps its version 1 format and an earlier build simply never reads the roster. Atomic writes, serialized saves; a
/// file that exists but cannot be read (or was written by a newer version) is never replaced. Never synchronized; names
/// are never logged (only exception types and versions).
/// </summary>
public sealed class FileAdmissionsRosterStore(string filePath, ILogger<FileAdmissionsRosterStore>? logger = null) : IAdmissionsRosterStore
{
    public const int CurrentVersion = 1;

    public static string DefaultPath { get; } = Path.Combine(AppPaths.LocalApplicationDataDirectory, "admissions-roster.json");

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = null,
    };

    private readonly SemaphoreSlim _gate = new(1, 1);

    public string FilePath { get; } = filePath;

    public async Task<AdmissionsRosterLoadResult> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(FilePath))
        {
            return new AdmissionsRosterLoadResult(AdmissionsRoster.Empty, IsReadable: true, Existed: false);
        }

        try
        {
            var json = await File.ReadAllTextAsync(FilePath, cancellationToken).ConfigureAwait(false);
            var file = JsonSerializer.Deserialize<StoreFile>(json, Options) ?? throw new InvalidDataException("empty");
            if (file.Version is > CurrentVersion)
            {
                logger?.LogWarning("Admissions roster file is from a newer version ({Version}); not changing it.", file.Version);
                return new AdmissionsRosterLoadResult(AdmissionsRoster.Empty, IsReadable: false, Existed: true);
            }

            return new AdmissionsRosterLoadResult(ToRoster(file), IsReadable: true, Existed: true);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException)
        {
            logger?.LogWarning("Admissions roster file could not be read ({ExceptionType}).", ex.GetType().Name);
            return new AdmissionsRosterLoadResult(AdmissionsRoster.Empty, IsReadable: false, Existed: true);
        }
    }

    public async Task SaveAsync(AdmissionsRoster roster, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(roster);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (File.Exists(FilePath))
            {
                var current = await LoadAsync(cancellationToken).ConfigureAwait(false);
                if (!current.IsReadable)
                {
                    throw new InvalidDataException("The Admissions roster file on this computer could not be read, so it was not changed.");
                }
            }

            var file = new StoreFile(
                CurrentVersion,
                roster.Members.Select(m => (MemberEntry?)new MemberEntry(m.Id, m.DisplayName, m.Group.ToString(), m.IsActive)).ToList());
            await AtomicFileWriter.WriteTextAsync(FilePath, JsonSerializer.Serialize(file, Options), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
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
