using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace VulkanStory.Game;

internal sealed class VrMapHeightCache
{
    internal const int ColumnSize = 32 * 32;
    private const int PageWidth = 8, PageSize = PageWidth * PageWidth, ResidentLimit = 512, PendingLimit = 128;
    private const int ReadLimit = 32, MissingLimit = 16384;
    private const int Magic = 0x31484556;
    private readonly string directory;
    private readonly Action<string> warn;
    private readonly object gate = new();
    private readonly SemaphoreSlim wake = new(0, 1);
    private readonly Dictionary<(int X, int Z), ushort[]?[]> requests = new();
    private readonly HashSet<(int X, int Z)> reads = new();
    private readonly HashSet<(int X, int Z)> missing = new();
    private readonly Dictionary<(int X, int Z), FailedPage> failed = new();
    private readonly Dictionary<(int X, int Z), long> retryReads = new();
    private (int X, int Z)? inFlight;
    private readonly Dictionary<(int X, int Z), LinkedListNode<Page>> resident = new();
    private readonly LinkedList<Page> lru = new();
    private readonly Task worker;
    private bool closing;

    private static readonly Dictionary<string, Task> Writers = new();
    private sealed record Page((int X, int Z) Key, ushort[]?[] Columns);
    private sealed record FailedPage(ushort[]?[] Columns, long RetryAt, bool ReadBeforeWrite);

    internal VrMapHeightCache(string root, string world, (int X, int Y, int Z) size, int seaLevel, Action<string> warn)
    {
        string identity = FormattableString.Invariant($"1|{size.X}|{size.Y}|{size.Z}|{seaLevel}|{world}");
        directory = Path.Combine(root, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))));
        this.warn = warn;
        lock (Writers)
        {
            Writers.TryGetValue(directory, out var previous);
            worker = Task.Run(async () =>
            {
                if (previous != null)
                    await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                await Run().ConfigureAwait(false);
            });
            Writers[directory] = worker;
        }
    }

    internal ushort[]? Lookup(int x, int z)
    {
        var (key, slot) = Address(x, z);
        lock (gate)
        {
            if (failed.TryGetValue(key, out var unsaved)) return unsaved.Columns[slot];
            if (resident.TryGetValue(key, out var node))
            {
                if (lru.First != node)
                {
                    lru.Remove(node);
                    lru.AddFirst(node);
                }
                return node.Value.Columns[slot];
            }
            if (!closing && reads.Count < ReadLimit && inFlight != key &&
                !missing.Contains(key) && !requests.ContainsKey(key) &&
                (!retryReads.TryGetValue(key, out long next) || Environment.TickCount64 >= next) && reads.Add(key))
                Signal();
            return null;
        }
    }

    internal bool Capture(int x, int z, ReadOnlySpan<ushort> heights, bool final = false)
    {
        if (heights.Length != ColumnSize) throw new ArgumentException("Unexpected height column length.", nameof(heights));
        var (key, slot) = Address(x, z);
        lock (gate)
        {
            if (closing) return false;
            if (!requests.TryGetValue(key, out var updates))
            {
                if (inFlight != key &&
                    (failed.TryGetValue(key, out var unsaved) ? unsaved.Columns :
                        resident.TryGetValue(key, out var page) ? page.Value.Columns : null)?[slot] is { } known &&
                    heights.SequenceEqual(known)) return true;
                if (!final && requests.Count >= PendingLimit) return false;
                requests.Add(key, updates = new ushort[]?[PageSize]);
            }
            if (updates[slot] is not { } queued || !heights.SequenceEqual(queued))
                updates[slot] = heights.ToArray();
            Signal();
            return true;
        }
    }

    internal Task Stop()
    {
        lock (gate)
        {
            if (!closing)
            {
                closing = true;
                Signal();
                _ = worker.ContinueWith(completed =>
                {
                    lock (Writers)
                        if (Writers.TryGetValue(directory, out var latest) && latest == completed)
                            Writers.Remove(directory);
                }, TaskScheduler.Default);
            }
            return worker;
        }
    }

    private void Signal()
    {
        if (wake.CurrentCount == 0) wake.Release();
    }

    private async Task Run()
    {
        int wait = Timeout.Infinite;
        while (true)
        {
            await wake.WaitAsync(wait).ConfigureAwait(false);
            if (!Volatile.Read(ref closing)) await Task.Delay(100).ConfigureAwait(false);
            while (true)
            {
                (int X, int Z) key;
                ushort[]?[] batch;
                ushort[]?[]? columns;
                FailedPage? unsaved;
                bool finalRetry;
                lock (gate)
                {
                    long now = Environment.TickCount64;
                    wait = Timeout.Infinite;
                    (int X, int Z)? retry = null;
                    foreach (var (candidate, failure) in failed)
                    {
                        if (closing || failure.RetryAt <= now) { retry = candidate; break; }
                        int delay = (int)(failure.RetryAt - now);
                        if (wait == Timeout.Infinite || delay < wait) wait = delay;
                    }
                    if (requests.Count != 0)
                    {
                        var next = requests.First();
                        (key, batch) = (next.Key, next.Value);
                        requests.Remove(key);
                        reads.Remove(key);
                    }
                    else if (retry is { } due)
                    {
                        key = due;
                        batch = [];
                    }
                    else if (!closing && reads.Count != 0)
                    {
                        key = reads.First();
                        reads.Remove(key);
                        batch = [];
                    }
                    else
                    {
                        if (closing) return;
                        break;
                    }
                    inFlight = key;
                    failed.TryGetValue(key, out unsaved);
                    columns = unsaved?.Columns ?? (resident.TryGetValue(key, out var cached) ? cached.Value.Columns : null);
                    finalRetry = closing && unsaved != null;
                }

                bool readFailed = false;
                bool retryDue = unsaved == null || finalRetry || Environment.TickCount64 >= unsaved.RetryAt;
                if (unsaved is { ReadBeforeWrite: true } && retryDue)
                {
                    var disk = Read(key, out readFailed);
                    for (int i = 0; i < PageSize; i++)
                        if (columns![i] is { } updated) disk[i] = updated;
                    columns = disk;
                }
                else if (columns == null) columns = Read(key, out readFailed);
                else if (batch.Length != 0) columns = (ushort[]?[])columns.Clone();
                bool changed = false;
                for (int i = 0; i < batch.Length; i++)
                {
                    if (batch[i] is not { } update ||
                        (columns[i] is { } prior && prior.AsSpan().SequenceEqual(update))) continue;
                    changed = true;
                    columns[i] = update;
                }
                bool persisted = unsaved == null && !changed;
                if (!persisted && retryDue && !readFailed)
                    persisted = Write(key, columns);
                bool retryCapacityExceeded = false;
                lock (gate)
                {
                    inFlight = null;
                    if (persisted || finalRetry) failed.Remove(key);
                    else if (failed.ContainsKey(key) || failed.Count < PendingLimit)
                        failed[key] = new(columns, retryDue ? Environment.TickCount64 + 5000 : unsaved!.RetryAt,
                            retryDue ? readFailed : unsaved!.ReadBeforeWrite);
                    else
                        retryCapacityExceeded = true;
                    if (!Array.Exists(columns, static column => column != null))
                    {
                        if (readFailed)
                        {
                            if (retryReads.Count >= MissingLimit) retryReads.Clear();
                            retryReads[key] = Environment.TickCount64 + 5000;
                        }
                        else
                        {
                            if (missing.Count >= MissingLimit) missing.Clear();
                            missing.Add(key);
                        }
                        continue;
                    }
                    missing.Remove(key);
                    retryReads.Remove(key);
                    if (resident.Remove(key, out var old)) lru.Remove(old);
                    if (persisted)
                    {
                        resident.Add(key, lru.AddFirst(new Page(key, columns)));
                        if (resident.Count > ResidentLimit)
                        {
                            resident.Remove(lru.Last!.Value.Key);
                            lru.RemoveLast();
                        }
                    }
                }
                if (retryCapacityExceeded) warn("Elevation cache retry capacity exhausted; some changes could not be saved.");
            }
        }
    }

    private static ((int X, int Z) Key, int Slot) Address(int x, int z) =>
        ((x >> 3, z >> 3), (z & 7) * PageWidth + (x & 7));

    private string PagePath((int X, int Z) key) =>
        Path.Combine(directory, string.Create(CultureInfo.InvariantCulture, $"{key.X}_{key.Z}.bin"));

    private ushort[]?[] Read((int X, int Z) key, out bool failed)
    {
        failed = false;
        var columns = new ushort[]?[PageSize];
        try
        {
            string path = PagePath(key);
            if (!File.Exists(path)) return columns;
            using var file = File.OpenRead(path);
            if (file.Length > PageSize * ColumnSize * sizeof(ushort) + 1024)
                throw new InvalidDataException("Oversize elevation page.");
            using var payload = new BrotliStream(file, CompressionMode.Decompress);
            using var header = new BinaryReader(payload);
            if (header.ReadInt32() != Magic || header.ReadInt32() != key.X || header.ReadInt32() != key.Z)
                throw new InvalidDataException("Invalid elevation page header.");
            ulong mask = header.ReadUInt64();
            for (int i = 0; i < PageSize; i++)
            {
                if ((mask & (1UL << i)) == 0) continue;
                var heights = new ushort[ColumnSize];
                payload.ReadExactly(MemoryMarshal.AsBytes(heights.AsSpan()));
                columns[i] = heights;
            }
            if (payload.ReadByte() != -1) throw new InvalidDataException("Unexpected elevation payload.");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException or InvalidOperationException)
        {
            warn($"Discarding corrupt elevation page {key}: {ex.Message}");
            Array.Clear(columns);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            failed = true;
            warn($"Could not read elevation page {key}: {ex.Message}");
            Array.Clear(columns);
        }
        return columns;
    }

    private bool Write((int X, int Z) key, ushort[]?[] columns)
    {
        string path = PagePath(key);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(directory);
            using (var file = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var payload = new BrotliStream(file, CompressionLevel.Fastest))
            using (var header = new BinaryWriter(payload))
            {
                ulong mask = 0;
                for (int i = 0; i < PageSize; i++)
                    if (columns[i] != null) mask |= 1UL << i;
                header.Write(Magic);
                header.Write(key.X);
                header.Write(key.Z);
                header.Write(mask);
                foreach (var column in columns)
                    if (column != null) payload.Write(MemoryMarshal.AsBytes(column.AsSpan()));
            }
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warn($"Could not save elevation page {key}: {ex.Message}");
            try { File.Delete(temp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            { warn($"Could not remove temporary elevation page {key}: {cleanup.Message}"); }
            return false;
        }
    }
}
