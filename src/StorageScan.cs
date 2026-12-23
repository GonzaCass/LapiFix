using System.IO;
using System.Security.Cryptography;

namespace LapiFix;

internal sealed record LargeFile(string Path, long Size, DateTime Modified = default, int Group = 0)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string SizeLabel => $"{Size / 1_048_576d:N0} MiB";
    public string Detail => Group > 0 ? $"Grupo {Group} · {Path}" : Path;
}

internal sealed record StorageResult(long Inspected, long Matched, IReadOnlyList<LargeFile> Largest);
internal enum StorageMode { Large, Old, Duplicate }

internal static class StorageScan
{
    internal static StorageResult Run(string path, long minimumBytes, CancellationToken cancellation) =>
        Search(path, StorageMode.Large, minimumBytes, cancellation);

    internal static StorageResult Search(string path, StorageMode mode, long minimumBytes, CancellationToken cancellation)
    {
        const int limit = 100;
        long inspected = 0;
        long matched = 0;
        var largest = new PriorityQueue<LargeFile, long>();
        var duplicateCandidates = new Dictionary<long, List<LargeFile>>();
        DateTime oldThreshold = DateTime.UtcNow.AddDays(-90);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        var directory = new DirectoryInfo(path);
        if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("Elegí la carpeta de destino directamente para analizar sus archivos.");

        foreach (var file in directory.EnumerateFiles("*", options))
        {
            cancellation.ThrowIfCancellationRequested();
            long size;
            DateTime modified;
            try
            {
                size = file.Length;
                modified = file.LastWriteTimeUtc;
            }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            inspected++;
            if (mode == StorageMode.Old ? modified > oldThreshold : size < minimumBytes) continue;
            var entry = new LargeFile(file.FullName, size, modified);
            if (mode == StorageMode.Duplicate)
            {
                if (size == 0) continue;
                if (!duplicateCandidates.TryGetValue(size, out var sameSize))
                    duplicateCandidates[size] = sameSize = [];
                sameSize.Add(entry);
                continue;
            }
            matched++;
            if (largest.Count < limit)
                largest.Enqueue(entry, size);
            else if (largest.TryPeek(out _, out long smallest) && size > smallest)
                largest.EnqueueDequeue(entry, size);
        }
        cancellation.ThrowIfCancellationRequested();
        if (mode == StorageMode.Duplicate)
        {
            var duplicates = new List<LargeFile>(limit);
            int group = 0;
            foreach (var candidates in duplicateCandidates.OrderByDescending(item => item.Key).Select(item => item.Value))
            {
                if (candidates.Count < 2) continue;
                var signatures = new Dictionary<string, List<LargeFile>>();
                foreach (var file in candidates)
                {
                    cancellation.ThrowIfCancellationRequested();
                    string? signature = ReadSignature(file, cancellation);
                    if (signature is null) continue;
                    if (!signatures.TryGetValue(signature, out var sameSignature))
                        signatures[signature] = sameSignature = [];
                    sameSignature.Add(file);
                }
                foreach (var identical in signatures.Values.Where(items => items.Count > 1))
                {
                    group++;
                    matched += identical.Count;
                    int space = limit - duplicates.Count;
                    if (space < 2) continue;
                    foreach (var file in identical.Take(space))
                        duplicates.Add(file with { Group = group });
                }
            }
            return new StorageResult(inspected, matched, duplicates);
        }
        var files = largest.UnorderedItems.Select(item => item.Element).OrderByDescending(item => item.Size)
            .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        return new StorageResult(inspected, matched, files);
    }

    private static string? ReadSignature(LargeFile file, CancellationToken cancellation)
    {
        try
        {
            using var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan);
            if (stream.Length != file.Size || File.GetLastWriteTimeUtc(file.Path) != file.Modified) return null;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[64 * 1024];
            int count;
            while ((count = stream.Read(buffer)) > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, count);
            }
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }
}
