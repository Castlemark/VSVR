using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.Client.NoObf;
using Vintagestory.Server;

namespace VulkanStory.Game;

internal sealed class DialogWorkspaceChestFixture
{
    private const string Marker = "vulkanstory-dialog-workspace-fixture";
    private readonly string token = Guid.NewGuid().ToString("N");
    private readonly ServerMain server = Performance.WorldgenPipeline.IntegratedServer
        ?? throw new InvalidOperationException("The disposable world's server is unavailable.");
    private readonly long playerId;
    private BlockPos? position;
    private BlockEntity? placed;
    private EnumGameMode? originalMode;

    internal DialogWorkspaceChestFixture(ClientMain world) => playerId = world.player.Entity.EntityId;

    internal void PrepareInventory(bool creative = false) => OnServer((_, player) =>
    {
        if (creative ? player!.WorldData.CurrentGameMode == EnumGameMode.Creative :
            player!.WorldData.CurrentGameMode is EnumGameMode.Survival or EnumGameMode.Guest) return;
        originalMode = player.WorldData.CurrentGameMode;
        SetMode(player, creative ? EnumGameMode.Creative : EnumGameMode.Survival);
    });

    private static void SetMode(IPlayer player, EnumGameMode mode)
    {
        player.WorldData.CurrentGameMode = mode;
        ((IServerPlayer)player).BroadcastPlayerData();
    }

    internal bool IsFixture(ItemSlot slot, int quantity = 2) =>
        slot.StackSize == quantity && slot.Itemstack?.Attributes.GetString(Marker) == token;

    internal void Open(bool allowUnsupportedSpot = false) => OnServer((world, player) =>
    {
        var accessor = world.BlockAccessor;
        var origin = player!.Entity.Pos.AsBlockPos;
        Block chest = world.GetBlock(new AssetLocation("game:chest-east")) ??
            throw new InvalidOperationException("Stock chest block is unavailable.");
        var flint = world.GetItem(new AssetLocation("game:flint")) ??
            throw new InvalidOperationException("Stock flint is unavailable.");
        var candidates = from x in Enumerable.Range(-3, 7)
                    from z in Enumerable.Range(-3, 7)
                    from y in Enumerable.Range(-2, 5)
                    let distance = x * x + y * y + z * z
                    where distance is >= 4 and <= 12
                    orderby distance
            let candidate = origin.AddCopy(x, y, z)
            where accessor.GetChunkAtBlockPos(candidate) != null &&
            accessor.GetBlock(candidate, BlockLayersAccess.Solid).BlockId == 0 &&
            accessor.GetBlock(candidate, BlockLayersAccess.Fluid).BlockId == 0 &&
            accessor.GetBlockEntity(candidate) == null
            select candidate;
        var spot = candidates.FirstOrDefault(candidate =>
            accessor.GetBlock(candidate.DownCopy(), BlockLayersAccess.Solid).SideSolid[BlockFacing.UP.Index]);
        // The visibility route just needs to open a real chest, not to transfer
        // items at ground level. Stock chest placement accepts dry air, too.
        if (spot == null && allowUnsupportedSpot) spot = candidates.FirstOrDefault();
        if (spot == null) throw new InvalidOperationException("No dry, empty stock chest location in reach.");
        position = spot;
        var selection = new BlockSelection { Position = spot, Face = BlockFacing.UP, HitPosition = new Vec3d(.5, .5, .5) };
        string failure = "";
        if (!chest.TryPlaceBlock(world, player, new ItemStack(chest), selection, ref failure))
            throw new InvalidOperationException($"Stock chest placement failed: {failure}");
        placed = accessor.GetBlockEntity(spot) ?? throw new InvalidOperationException("Placed chest has no block entity.");
        var slots = ChestInventory();
        var stack = new ItemStack(flint, 2);
        stack.Attributes.SetString(Marker, token);
        var storage = slots[0] ?? throw new InvalidOperationException("The stock chest has no initial slot.");
        storage.Itemstack = stack;
        storage.MarkDirty();
        if (!accessor.GetBlock(spot).OnBlockInteractStart(world, player, selection))
            throw new InvalidOperationException("Stock chest interaction did not open the fixture.");
    });

    internal bool IsReturnedOnServer(int slotId)
    {
        bool returned = false;
        OnServer((_, player) => returned = ChestInventory()[slotId] is { } slot && IsFixture(slot) &&
            player!.InventoryManager.MouseItemSlot.Empty);
        return returned;
    }

    internal bool NoDroppedStackOnServer()
    {
        bool none = false;
        OnServer((world, player) => none = !world.GetEntitiesAround(player!.Entity.Pos.XYZ, 12, 12)
            .OfType<EntityItem>().Any(item => item.Itemstack?.Attributes.GetString(Marker) == token));
        return none;
    }

    private IInventory ChestInventory() =>
        placed != null && AccessTools.Property(placed.GetType(), "Inventory")?.GetValue(placed) is IInventory inventory
            ? inventory : throw new InvalidOperationException("Placed chest has no stock inventory.");

    internal void Restore() => OnServer((world, player) =>
    {
        if (originalMode is { } mode)
        {
            if (player == null) throw new InvalidOperationException("Could not restore the disposable player's game mode.");
            SetMode(player, mode);
            originalMode = null;
        }
        try
        {
            if (player != null)
            {
                CleanPlayerSlots(player);
                CleanGround(world, player);
            }
        }
        finally
        {
            if (position != null)
            {
                var accessor = world.BlockAccessor;
                if (ReferenceEquals(accessor.GetBlockEntity(position), placed) && placed != null)
                    accessor.SetBlock(0, position);
                if (accessor.GetBlock(position, BlockLayersAccess.Solid).BlockId != 0 ||
                    accessor.GetBlock(position, BlockLayersAccess.Fluid).BlockId != 0 ||
                    accessor.GetBlockEntity(position) != null)
                    throw new InvalidOperationException("Chest fixture location could not be restored to empty air.");
                position = null;
                placed = null;
            }
        }
    }, requirePlayer: false);

    private void CleanGround(IWorldAccessor world, IPlayer player)
    {
        foreach (var entity in world.GetEntitiesAround(player.Entity.Pos.XYZ, 12, 12))
            if (entity is EntityItem item && item.Itemstack?.Attributes.GetString(Marker) == token)
            {
                item.Die(EnumDespawnReason.Removed);
                world.Logger.Notification("Dialog Workspace: removed a dropped fixture stack.");
            }
    }

    private void CleanPlayerSlots(IPlayer player)
    {
        var manager = player.InventoryManager;
        RemoveMarker(manager.MouseItemSlot);
        foreach (string name in new[] { "backpack", "craftinggrid", "hotbar" })
            if (manager.GetOwnInventory(name) is { } inventory)
                foreach (var slot in inventory)
                    RemoveMarker(slot);

        void RemoveMarker(ItemSlot slot)
        {
            var value = slot?.Itemstack?.Attributes.GetString(Marker);
            if (value != token) return;
            slot!.Itemstack = null;
            slot.MarkDirty();
        }
    }

    private void OnServer(Action<IWorldAccessor, IPlayer?> action, bool requirePlayer = true)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        server.EnqueueMainThreadTask(() =>
        {
            try
            {
                IWorldAccessor world = server;
                var player = world.AllOnlinePlayers.SingleOrDefault(p => p.Entity.EntityId == playerId);
                if (requirePlayer && player == null) throw new InvalidOperationException("Disposable world player is unavailable.");
                action(world, player);
                completion.SetResult();
            }
            catch (Exception error) { completion.SetException(error); }
        });
        completion.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
    }
}
