using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Carowinds.Passdown.Application.Finalization;
using Carowinds.Passdown.Application.PersonalSync;

namespace Carowinds.Passdown.Infrastructure.PersonalSync;

/// <param name="SyncSpaceId">The folder's identity from its manifest; empty when it has none yet.</param>
/// <param name="UnknownNames">Other record files and PDFs, whose names say neither date nor record.</param>
public sealed record HistoryFolderListing(Guid SyncSpaceId, IReadOnlyList<HistoryFolderFile> Files, IReadOnlyList<string> UnknownNames);

/// <summary>How one look at a file went: either <paramref name="Read"/> or <paramref name="Unchecked"/>.</summary>
public sealed record HistoryFileLook(HistoryFileMemory? Read, HistoryFileUnchecked? Unchecked, long BytesRead);

/// <summary>All the History check may do with the sync folder. There is nothing here that writes, creates, moves or removes.</summary>
public interface IHistoryFolderReader
{
    /// <summary>Reads the manifest and lists the History folder. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> unless both are complete.</summary>
    HistoryFolderListing List(string root);

    /// <summary>One complete look at a file. Doesn't throw for what can happen to a file.</summary>
    /// <param name="content">Gets what was read. Only to be used when the look has a result.</param>
    HistoryFileLook Look(string root, HistoryFolderFile file, CancellationToken cancellationToken, MemoryStream? content = null);
}

public class HistoryFolderReader : IHistoryFolderReader
{
    /// <summary>
    /// Windows' marks for a file whose content isn't on this computer: offline, recall on open, recall on data access. Opening one downloads it.
    /// Microsoft doesn't promise that every program sees them (docs/finalized-history-preservation.md, to be checked on Windows).
    /// </summary>
    private const FileAttributes CloudOnlyMarks = (FileAttributes)(0x1000 | 0x40000 | 0x400000);

    private const int PieceSize = 128 * 1024;

    /// <summary>Nothing may be hidden: a file that is there but not shown would be called missing.</summary>
    private static readonly EnumerationOptions Everything = new() { IgnoreInaccessible = false, AttributesToSkip = 0, RecurseSubdirectories = false };

    public HistoryFolderListing List(string root)
    {
        // The app's own services for the settings and the manifest are not used: they write a test file and can make a manifest.
        var manifestFile = new FileInfo(SyncPathService.GetManifestFilePath(root));
        if (IsCloudOnly(manifestFile))
        {
            throw new IOException("The manifest is only in the cloud.");
        }

        SyncManifest? manifest;
        using (var stream = Open(manifestFile.FullName))
        {
            if (stream.Length > SyncFileReader.MaxJsonFileBytes)
            {
                throw new IOException("The manifest is too large.");
            }

            try
            {
                manifest = JsonSerializer.Deserialize<SyncManifest>(stream, SyncManifestSerializer.Options);
            }
            catch (JsonException ex)
            {
                throw new IOException("The manifest can't be used.", ex);
            }
        }

        if (manifest is null || manifest.SyncSchemaVersion > SyncManifestSerializer.CurrentSyncSchemaVersion)
        {
            throw new IOException("The manifest can't be used.");
        }

        var files = new Dictionary<string, HistoryFolderFile>(StringComparer.OrdinalIgnoreCase);
        var unknown = new List<string>();
        try
        {
            foreach (var file in new DirectoryInfo(SyncPathService.GetHistoryDirectoryPath(root)).EnumerateFiles("*", Everything))
            {
                if (file.Extension.ToLowerInvariant() is not (".json" or ".pdf"))
                {
                    continue;
                }

                if (SyncPathService.TryParseHistoryFileName(Path.GetFileNameWithoutExtension(file.Name), out _, out _))
                {
                    files.TryAdd(file.Name, ToFile(file));
                }
                else
                {
                    unknown.Add(file.Name);
                }
            }
        }
        catch (DirectoryNotFoundException)
        {
            // The manifest beside it could be read, so the folder itself is there and has no History in it.
        }

        return new HistoryFolderListing(manifest.SyncSpaceId, files.Values.ToList(), unknown.Order(StringComparer.OrdinalIgnoreCase).ToList());
    }

    public HistoryFileLook Look(string root, HistoryFolderFile file, CancellationToken cancellationToken, MemoryStream? content = null)
    {
        var path = Path.Combine(SyncPathService.GetHistoryDirectoryPath(root), file.Name);
        var isRecord = HistoryFolderRules.IsRecord(file.Name);
        long bytes = 0;
        var piece = ArrayPool<byte>.Shared.Rent(PieceSize);
        try
        {
            var before = ToFile(new FileInfo(path)); // the marks can have changed since the listing
            if (before.IsCloudOnly)
            {
                return new HistoryFileLook(null, HistoryFileUnchecked.CloudOnly, 0);
            }

            if (!IsSame(before, file))
            {
                return new HistoryFileLook(null, HistoryFileUnchecked.Changing, 0);
            }

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var text = content ?? (isRecord ? new MemoryStream((int)file.Size) : null);
            var head = new byte[5];
            var tail = new byte[1024];
            using (var stream = Open(path))
            {
                int count;
                while (bytes <= file.Size && (count = stream.Read(piece, 0, (int)Math.Min(PieceSize, file.Size + 1 - bytes))) > 0) // one byte more shows that it has grown
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    bytes += count;
                    hash.AppendData(piece, 0, count);
                    text?.Write(piece, 0, count);
                    if (bytes - count < head.Length)
                    {
                        piece.AsSpan(0, Math.Min(count, head.Length - (int)(bytes - count))).CopyTo(head.AsSpan((int)(bytes - count)));
                    }

                    var last = piece.AsSpan(Math.Max(0, count - tail.Length), Math.Min(count, tail.Length));
                    tail.AsSpan(last.Length).CopyTo(tail);
                    last.CopyTo(tail.AsSpan(tail.Length - last.Length));
                }
            }

            if (bytes != file.Size || !IsSame(ToFile(new FileInfo(path)), file))
            {
                return new HistoryFileLook(null, HistoryFileUnchecked.Changing, bytes);
            }

            var facts = !isRecord ? null : ReadRecord(text!.GetBuffer().AsMemory(0, (int)text.Length), file.Name);
            return new HistoryFileLook(
                new HistoryFileMemory
                {
                    Sha256 = Convert.ToHexStringLower(hash.GetHashAndReset()),
                    Size = file.Size,
                    ModifiedUtc = file.ModifiedUtc,
                    Record = facts,
                    WasHere = true,
                    LooksComplete = !isRecord && head.AsSpan().SequenceEqual("%PDF-"u8) && tail.AsSpan().IndexOf("%%EOF"u8) >= 0,
                },
                null, bytes);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new HistoryFileLook(null, HistoryFileUnchecked.Changing, bytes); // the next listing says whether it is gone
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new HistoryFileLook(null, HistoryFileUnchecked.Unavailable, bytes);
        }
        catch (OperationCanceledException)
        {
            return new HistoryFileLook(null, HistoryFileUnchecked.TooSlow, bytes);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(piece);
        }
    }

    /// <summary>Others may go on writing, replacing and deleting the file meanwhile.</summary>
    protected virtual Stream Open(string path) => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.SequentialScan);

    protected virtual bool IsCloudOnly(FileInfo file) => (file.Attributes & CloudOnlyMarks) != 0; // throws when it can't be told

    private HistoryFolderFile ToFile(FileInfo file) => new(file.Name, file.Length, file.LastWriteTimeUtc, IsCloudOnly(file));

    private static bool IsSame(HistoryFolderFile a, HistoryFolderFile b) => a.Size == b.Size && a.ModifiedUtc == b.ModifiedUtc;

    /// <summary>The same demands as when a sync takes the file in. The version numbers come first: a newer format isn't damage.</summary>
    internal static HistoryRecordFacts ReadRecord(ReadOnlyMemory<byte> json, string fileName)
    {
        var unusable = new HistoryRecordFacts(HistoryRecordFileState.Unusable);
        try
        {
            var text = Encoding.UTF8.GetString(json.Span).TrimStart('\uFEFF');
            using (var document = JsonDocument.Parse(text))
            {
                if (IsNewer(document.RootElement, nameof(SyncEnvelope.SyncSchemaVersion), SyncEnvelopeSerializer.CurrentSyncSchemaVersion)
                    || IsNewer(document.RootElement, nameof(SyncEnvelope.PayloadSchemaVersion), FinalizedPassdownSyncPayload.CurrentSchemaVersion)
                    || (document.RootElement.TryGetProperty(nameof(SyncEnvelope.Payload), out var inner)
                        && IsNewer(inner, nameof(FinalizedPassdownSyncPayload.SnapshotSchemaVersion), FinalizedPassdownSnapshot.CurrentSchemaVersion)))
                {
                    return new HistoryRecordFacts(HistoryRecordFileState.NewerVersion);
                }
            }

            var envelope = SyncEnvelopeSerializer.Deserialize(text);
            var payload = FinalizedPassdownSyncPayloadSerializer.Deserialize(envelope.Payload);
            if (!SyncPathService.TryParseHistoryFileName(Path.GetFileNameWithoutExtension(fileName), out var date, out var id)
                || envelope.EntityType != SyncEntityType.FinalizedPassdown
                || envelope.EntityId != SyncEntityIdentity.ForFinalizedPassdown(id)
                || envelope.IsDeleted
                || !SyncPayloadValidator.IsValidFinalizedPassdown(payload)
                || payload.Id != id
                || payload.PassdownDate != date
                || payload.ContentHash != envelope.ContentHash
                || FinalizedPassdownSnapshotSerializer.ComputeContentHash(payload.SnapshotJson) != payload.ContentHash)
            {
                return unusable;
            }

            FinalizedPassdownSnapshotSerializer.Deserialize(payload.SnapshotJson);
            return new HistoryRecordFacts(HistoryRecordFileState.Usable, envelope.DeviceId, payload.ToIdentity());
        }
        catch (Exception ex) when (SyncPayloadValidator.IsPayloadDecodeFailure(ex))
        {
            return unusable;
        }

        static bool IsNewer(JsonElement element, string name, int current) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var version) && version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out var number) && number > current;
    }
}
