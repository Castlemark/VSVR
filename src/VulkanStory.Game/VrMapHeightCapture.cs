using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.Client.NoObf;

namespace VulkanStory.Game;

internal sealed class VrMapHeightCapture : IDisposable
{
    private static VrMapHeightCapture? active;
    private static readonly AccessTools.FieldRef<ClientSystem, ClientMain> NetworkOwner =
        AccessTools.FieldRefAccess<ClientSystem, ClientMain>("game");
    private readonly ClientMain client;
    private readonly ICoreClientAPI api;
    private readonly IBlockAccessor blocks;
    private readonly ChunkDirtyDelegate onDirty;
    private readonly long listener;
    private readonly object gate = new();
    private readonly Queue<((int X, int Z) Column, int Retries)> pending = new();
    private readonly HashSet<(int X, int Z)> queued = new();
    private readonly int minX, maxX, maxZ;
    private int seedX, seedZ;
    private bool closed;

    internal static Performance.PerformanceFeature PacketObserver() => new("vr-map-heights", s => s.OpenXr,
        () =>
        {
            if (AccessTools.DeclaredMethod(typeof(SystemNetworkProcess), "ProcessInBackground", [typeof(Packet_Server)]) == null)
                throw new MissingMethodException(nameof(SystemNetworkProcess), "ProcessInBackground");
        },
        harmony => harmony.Patch(
            AccessTools.DeclaredMethod(typeof(SystemNetworkProcess), "ProcessInBackground", [typeof(Packet_Server)]),
            prefix: new HarmonyMethod(typeof(VrMapHeightCapture), nameof(BeforePacket)),
            postfix: new HarmonyMethod(typeof(VrMapHeightCapture), nameof(OnPacket)),
            finalizer: new HarmonyMethod(typeof(VrMapHeightCapture), nameof(AfterPacket))));

    private static void BeforePacket(SystemNetworkProcess __instance, Packet_Server __0, out VrMapHeightCapture? __state)
    {
        __state = null;
        if (__0.Id != 17 || Volatile.Read(ref active) is not { } owner ||
            !ReferenceEquals(owner.client, NetworkOwner(__instance))) return;
        Monitor.Enter(owner.gate);
        __state = owner;
    }

    private static void OnPacket(Packet_Server __0, bool __result, VrMapHeightCapture? __state)
    {
        if (!__result || __state is not { closed: false } owner || __0.MapChunk is not { } packet) return;
        var column = (packet.ChunkX, packet.ChunkZ);
        if (!owner.Capture(column)) owner.Enqueue(column, 0);
    }

    private static void AfterPacket(VrMapHeightCapture? __state)
    {
        if (__state != null) Monitor.Exit(__state.gate);
    }

    internal VrMapHeightCapture(ClientMain client, ICoreClientAPI api)
    {
        this.client = client;
        this.api = api;
        blocks = api.World.BlockAccessor;
        Cache = new(Path.Combine(GamePaths.Cache, "vulkanstory-elevation"), api.World.SavegameIdentifier,
            (blocks.MapSizeX, blocks.MapSizeY, blocks.MapSizeZ), api.World.SeaLevel,
            message => api.Logger.Warning("VulkanStory: {0}", message));
        int radius = Math.Min(128, Math.Max(1, ClientSettings.ViewDistance / 32 + 1));
        var pos = api.World.Player.Entity.Pos;
        int x = (int)Math.Floor(pos.X / 32), z = (int)Math.Floor(pos.Z / 32);
        seedX = minX = Math.Max(0, x - radius);
        seedZ = Math.Max(0, z - radius);
        maxX = Math.Min((blocks.MapSizeX - 1) / 32, x + radius);
        maxZ = Math.Min((blocks.MapSizeZ - 1) / 32, z + radius);
        onDirty = (coord, _, _) =>
        {
            if ((uint)coord.Y >= (blocks.MapSizeY + 31) / 32) return;
            Enqueue((coord.X, coord.Z), 0);
        };
        listener = api.Event.RegisterGameTickListener(Tick, 50);
        api.Event.ChunkDirty += onDirty;
        Volatile.Write(ref active, this);
    }

    internal VrMapHeightCache Cache { get; }

    internal bool TryStartElevation(VrMapElevationWorker worker, VrMapElevationWorker.Grid grid,
        (int X, int Y, int Z) size, int seaLevel, out double snapshotMs)
    {
        snapshotMs = 0;
        if (!Monitor.TryEnter(gate)) return false;
        try
        {
            snapshotMs = worker.Start(grid, size, seaLevel, SnapshotColumn);
            return true;
        }
        finally { Monitor.Exit(gate); }

        ushort[]? SnapshotColumn(int x, int z) =>
            SnapshotLiveColumn(blocks, x, z) ?? Cache.Lookup(x, z);
    }

    internal static ushort[]? SnapshotLiveColumn(IBlockAccessor blocks, int x, int z) =>
        blocks.GetMapChunk(x, z)?.RainHeightMap is { Length: VrMapHeightCache.ColumnSize } heights
            ? (ushort[])heights.Clone() : null;

    private void Enqueue((int X, int Z) column, int retries)
    {
        lock (gate)
            if (!closed && pending.Count < 8192 && queued.Add(column)) pending.Enqueue((column, retries));
    }

    private void Drain(int limit, bool retry)
    {
        int count;
        lock (gate) count = Math.Min(pending.Count, limit);
        for (int i = 0; i < count; i++)
        {
            ((int X, int Z) Column, int Retries) entry;
            lock (gate)
            {
                if (!pending.TryDequeue(out entry)) break;
                queued.Remove(entry.Column);
            }
            if (!Capture(entry.Column, final: !retry) && retry && entry.Retries < 8)
                Enqueue(entry.Column, entry.Retries + 1);
        }
    }

    private void Tick(float _)
    {
        Drain(48, retry: true);
        for (int i = 0; i < 16 && seedX <= maxX && seedZ <= maxZ; i++)
        {
            var column = (seedX, seedZ);
            if (!Capture(column)) Enqueue(column, 0);
            if (++seedX > maxX) { seedX = minX; seedZ++; }
        }
    }

    private bool Capture((int X, int Z) column, bool final = false)
    {
        lock (gate)
            return blocks.GetMapChunk(column.X, column.Z)?.RainHeightMap is { Length: VrMapHeightCache.ColumnSize } heights &&
                Cache.Capture(column.X, column.Z, heights, final);
    }

    public void Dispose() => Stop(waitForDisk: true);

    internal void Stop(bool waitForDisk)
    {
        Interlocked.CompareExchange(ref active, null, this);
        lock (gate) closed = true;
        api.Event.ChunkDirty -= onDirty;
        api.Event.UnregisterGameTickListener(listener);
        if (waitForDisk) Drain(256, retry: false);
        var flush = Cache.Stop();
        if (waitForDisk && !flush.Wait(TimeSpan.FromSeconds(1)))
            api.Logger.Warning("VulkanStory: elevation cache is still flushing after world exit.");
    }
}
