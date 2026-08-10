using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace VSCNStudio.OfflineNoSpoil;

public sealed class OfflineNoSpoilModSystem : ModSystem
{
    internal const string BehaviorName = "OfflineNoSpoil";
    private const string ConfigFile = "offlinenospoil.json";
    private const string StateDataKey = "offlinenospoil-player-state-v1";
    private const int MaxStateBytes = 16 * 1024 * 1024;

    private readonly OfflinePlayerTracker tracker = new();
    private readonly Queue<OfflineNoSpoilContainerBehavior> containerJobs = new();
    private readonly Queue<PlayerInventoryJob> playerJobs = new();
    private readonly Dictionary<string, HashSet<OfflineNoSpoilContainerBehavior>> containersByOwner = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<OfflineNoSpoilContainerBehavior>> containersByViewer = new(StringComparer.Ordinal);
    private readonly HashSet<string> emittedWarnings = new(StringComparer.Ordinal);
    private ICoreServerAPI? serverApi;
    private PerishReconciler? reconciler;
    private long tickListenerId;

    internal OfflineNoSpoilConfig Config { get; private set; } = new();

    public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Server;

    public override void Start(ICoreAPI api)
    {
        base.Start(api);
        api.RegisterBlockEntityBehaviorClass(BehaviorName, typeof(OfflineNoSpoilContainerBehavior));
    }

    public override void AssetsFinalize(ICoreAPI api)
    {
        base.AssetsFinalize(api);
        foreach (Block block in api.World.Blocks)
        {
            if (block?.EntityClass is null) continue;
            Type? entityType = api.ClassRegistry.GetBlockEntity(block.EntityClass);
            if (entityType is null || !typeof(BlockEntityContainer).IsAssignableFrom(entityType)) continue;

            BlockEntityBehaviorType[] existing = block.BlockEntityBehaviors ?? Array.Empty<BlockEntityBehaviorType>();
            if (existing.Any(type => string.Equals(type.Name, BehaviorName, StringComparison.OrdinalIgnoreCase))) continue;

            block.BlockEntityBehaviors = existing
                .Append(new BlockEntityBehaviorType { Name = BehaviorName })
                .ToArray();
        }
    }

    public override void StartServerSide(ICoreServerAPI api)
    {
        base.StartServerSide(api);
        serverApi = api;
        Config = LoadConfig(api);
        reconciler = new PerishReconciler(api, Config);

        api.Event.SaveGameLoaded += OnSaveGameLoaded;
        api.Event.GameWorldSave += OnGameWorldSave;
        api.Event.PlayerNowPlaying += OnPlayerNowPlaying;
        api.Event.PlayerDisconnect += OnPlayerDisconnect;
        api.Event.DidPlaceBlock += OnBlockPlaced;
        tickListenerId = api.Event.RegisterGameTickListener(OnServerTick, 50);

        api.Logger.Notification("[OfflineNoSpoil] Loaded. Work is budgeted and successful item/container operations are not logged.");
    }

    public override void Dispose()
    {
        if (serverApi is not null)
        {
            serverApi.Event.SaveGameLoaded -= OnSaveGameLoaded;
            serverApi.Event.GameWorldSave -= OnGameWorldSave;
            serverApi.Event.PlayerNowPlaying -= OnPlayerNowPlaying;
            serverApi.Event.PlayerDisconnect -= OnPlayerDisconnect;
            serverApi.Event.DidPlaceBlock -= OnBlockPlaced;
            if (tickListenerId != 0) serverApi.Event.UnregisterGameTickListener(tickListenerId);
        }

        containerJobs.Clear();
        playerJobs.Clear();
        containersByOwner.Clear();
        containersByViewer.Clear();
        base.Dispose();
    }

    internal PlayerSnapshot GetPlayerSnapshot(string playerUid)
    {
        return tracker.GetSnapshot(playerUid, CurrentHours);
    }

    internal bool IsPlayerOnline(string playerUid) => tracker.IsOnline(playerUid);

    internal bool IsContainerEligible(string blockCode)
    {
        return Config.Enabled && Config.ProtectPlacedContainers &&
               GlobMatcher.MatchesAny(blockCode, Config.ContainerBlockCodePatterns);
    }

    internal double GetContainerSkippedHours(double protectedHours)
    {
        return CalculateSkippedHours(protectedHours, Config.ContainerSpoilMultiplier, Config.MaxContainerSkippedHours);
    }

    internal void RegisterOwner(string playerUid, OfflineNoSpoilContainerBehavior behavior)
    {
        if (!containersByOwner.TryGetValue(playerUid, out HashSet<OfflineNoSpoilContainerBehavior>? values))
        {
            values = new HashSet<OfflineNoSpoilContainerBehavior>();
            containersByOwner[playerUid] = values;
        }
        values.Add(behavior);
    }

    internal void UnregisterOwner(string playerUid, OfflineNoSpoilContainerBehavior behavior)
    {
        RemoveIndexedValue(containersByOwner, playerUid, behavior);
    }

    internal void RegisterViewer(string playerUid, OfflineNoSpoilContainerBehavior behavior)
    {
        if (!containersByViewer.TryGetValue(playerUid, out HashSet<OfflineNoSpoilContainerBehavior>? values))
        {
            values = new HashSet<OfflineNoSpoilContainerBehavior>();
            containersByViewer[playerUid] = values;
        }
        values.Add(behavior);
    }

    internal void UnregisterViewer(string playerUid, OfflineNoSpoilContainerBehavior behavior)
    {
        RemoveIndexedValue(containersByViewer, playerUid, behavior);
    }

    internal bool EnqueueContainer(OfflineNoSpoilContainerBehavior behavior)
    {
        if (behavior.IsQueued || !behavior.IsActive) return true;
        if (containerJobs.Count >= Config.MaxPendingContainerJobs)
        {
            behavior.FailClosed();
            WarnOnce("container-queue-full", "Container reconciliation queue reached its safety limit. New affected containers are frozen instead of being processed synchronously.");
            return false;
        }

        behavior.IsQueued = true;
        containerJobs.Enqueue(behavior);
        return true;
    }

    internal void WarnContainerOnce(OfflineNoSpoilContainerBehavior behavior, string message, Exception? exception = null)
    {
        string key = $"container:{behavior.Pos}:{message}";
        if (!TryRememberWarning(key)) return;
        if (exception is null)
            serverApi?.Logger.Warning($"[OfflineNoSpoil] {message} Position: {behavior.Pos}.");
        else
            serverApi?.Logger.Error($"[OfflineNoSpoil] {message} Position: {behavior.Pos}. {exception}");
    }

    private OfflineNoSpoilConfig LoadConfig(ICoreServerAPI api)
    {
        try
        {
            OfflineNoSpoilConfig config = api.LoadModConfig<OfflineNoSpoilConfig>(ConfigFile) ?? new OfflineNoSpoilConfig();
            config.Validate();
            api.StoreModConfig(config, ConfigFile);
            return config;
        }
        catch (Exception exception)
        {
            api.Logger.Error($"[OfflineNoSpoil] Invalid configuration; using safe defaults. {exception}");
            var config = new OfflineNoSpoilConfig();
            config.Validate();
            return config;
        }
    }

    private void OnSaveGameLoaded()
    {
        if (serverApi is null) return;
        try
        {
            byte[]? data = serverApi.WorldManager.SaveGame.GetData(StateDataKey);
            if (data is null || data.Length == 0)
            {
                tracker.Import(null, CurrentHours);
                return;
            }
            if (data.Length > MaxStateBytes) throw new InvalidOperationException("Persisted state exceeds the 16 MiB safety limit.");

            string json = Encoding.UTF8.GetString(data);
            tracker.Import(JsonConvert.DeserializeObject<OfflineStateStore>(json), CurrentHours);
        }
        catch (Exception exception)
        {
            tracker.Import(null, CurrentHours);
            serverApi.Logger.Error($"[OfflineNoSpoil] Failed to load player offline state; starting with an empty state. {exception}");
        }
    }

    private void OnGameWorldSave()
    {
        if (serverApi is null) return;
        try
        {
            string json = JsonConvert.SerializeObject(tracker.Export(), Formatting.None);
            byte[] data = Encoding.UTF8.GetBytes(json);
            if (data.Length > MaxStateBytes) throw new InvalidOperationException("Player state exceeds the 16 MiB safety limit.");
            serverApi.WorldManager.SaveGame.StoreData(StateDataKey, data);
        }
        catch (Exception exception)
        {
            serverApi.Logger.Error($"[OfflineNoSpoil] Failed to save player offline state. {exception}");
        }
    }

    private void OnPlayerNowPlaying(IServerPlayer player)
    {
        if (serverApi is null || string.IsNullOrEmpty(player.PlayerUID)) return;
        try
        {
            OnlineResult result = tracker.MarkOnline(player.PlayerUID, CurrentHours);
            NotifyOwnerStateChanged(player.PlayerUID);
            if (!Config.Enabled || !Config.ProtectPlayerInventory) return;

            double skippedHours = CalculateSkippedHours(
                result.OfflineSessionHours,
                Config.PlayerInventorySpoilMultiplier,
                Config.MaxPlayerSkippedHours);
            if (skippedHours <= 0.000001) return;
            EnqueuePlayerInventory(player, result.Revision, skippedHours);
        }
        catch (Exception exception)
        {
            WarnOnce($"player-join:{player.PlayerUID}", $"Failed to schedule inventory reconciliation for {player.PlayerName}: {exception.Message}");
        }
    }

    private void OnPlayerDisconnect(IServerPlayer player)
    {
        if (string.IsNullOrEmpty(player.PlayerUID)) return;
        try
        {
            tracker.MarkOffline(player.PlayerUID, CurrentHours);
            NotifyOwnerStateChanged(player.PlayerUID);
            RemoveDisconnectedViewer(player.PlayerUID);
        }
        catch (Exception exception)
        {
            WarnOnce($"player-disconnect:{player.PlayerUID}", $"Failed to record disconnect state for {player.PlayerName}: {exception.Message}");
        }
    }

    private void OnBlockPlaced(IServerPlayer player, int oldBlockId, BlockSelection blockSelection, ItemStack withItemStack)
    {
        if (serverApi is null || !Config.Enabled || !Config.ProtectPlacedContainers || blockSelection?.Position is null) return;
        try
        {
            BlockEntity? entity = serverApi.World.BlockAccessor.GetBlockEntity(blockSelection.Position);
            entity?.GetBehavior<OfflineNoSpoilContainerBehavior>()?.SetOwner(player.PlayerUID);
        }
        catch (Exception exception)
        {
            WarnOnce($"place:{blockSelection.Position}", $"Failed to assign container owner at {blockSelection.Position}: {exception.Message}");
        }
    }

    private void OnServerTick(float deltaTime)
    {
        ProcessPlayerJobs();
        ProcessContainerJobs();
    }

    private void ProcessPlayerJobs()
    {
        if (reconciler is null) return;
        int budget = Config.MaxPlayerSlotsPerTick;
        while (budget > 0 && playerJobs.Count > 0)
        {
            PlayerInventoryJob job = playerJobs.Peek();
            if (!tracker.IsOnline(job.PlayerUid) || tracker.GetSnapshot(job.PlayerUid, CurrentHours).Revision != job.SessionRevision)
            {
                playerJobs.Dequeue();
                continue;
            }

            SlotSnapshot snapshot = job.Slots[job.NextSlot++];
            budget--;
            try
            {
                if (ReferenceEquals(snapshot.Slot.Itemstack, snapshot.OriginalStack))
                    reconciler.ReconcilePlayerSlot(snapshot.Slot, snapshot.Inventory, job.SkippedHours);
            }
            catch (Exception exception)
            {
                WarnOnce($"player-slot:{job.PlayerUid}:{snapshot.Inventory.InventoryID}:{snapshot.Inventory.GetSlotId(snapshot.Slot)}",
                    $"Skipped a malformed player inventory slot for {job.PlayerUid}: {exception.Message}");
            }

            if (job.NextSlot >= job.Slots.Count) playerJobs.Dequeue();
        }
    }

    private void ProcessContainerJobs()
    {
        if (reconciler is null) return;
        int budget = Config.MaxContainerSlotsPerTick;
        bool processedAny = false;
        while (containerJobs.Count > 0 && budget > 0)
        {
            OfflineNoSpoilContainerBehavior behavior = containerJobs.Peek();
            int cost = Math.Max(1, behavior.EstimatedSlotCost);
            if (processedAny && cost > budget) break;

            containerJobs.Dequeue();
            behavior.IsQueued = false;
            if (!behavior.IsActive) continue;

            try
            {
                behavior.Reconcile(reconciler);
            }
            catch (Exception exception)
            {
                behavior.FailClosed();
                WarnContainerOnce(behavior, "Container reconciliation failed; its perishable contents were frozen to protect the server and items", exception);
            }

            budget -= Math.Min(cost, budget);
            processedAny = true;
        }
    }

    private void EnqueuePlayerInventory(IServerPlayer player, int revision, double skippedHours)
    {
        if (playerJobs.Count >= 1024)
        {
            WarnOnce("player-queue-full", "Player inventory queue reached its safety limit; additional sessions are skipped instead of blocking the server tick.");
            return;
        }

        var supportedClasses = new HashSet<string>(Config.PlayerInventoryClasses, StringComparer.OrdinalIgnoreCase);
        var slots = new List<SlotSnapshot>(Math.Min(Config.MaxPlayerSlotsPerSession, 64));
        foreach (IInventory inventory in player.InventoryManager.Inventories.Values)
        {
            if (inventory is not InventoryBase inventoryBase || !supportedClasses.Contains(inventory.ClassName)) continue;
            foreach (ItemSlot slot in inventory)
            {
                if (slot.Itemstack is null) continue;
                slots.Add(new SlotSnapshot(inventoryBase, slot, slot.Itemstack));
                if (slots.Count >= Config.MaxPlayerSlotsPerSession) break;
            }
            if (slots.Count >= Config.MaxPlayerSlotsPerSession) break;
        }

        if (slots.Count > 0) playerJobs.Enqueue(new PlayerInventoryJob(player.PlayerUID, revision, skippedHours, slots));
    }

    private void NotifyOwnerStateChanged(string playerUid)
    {
        if (!containersByOwner.TryGetValue(playerUid, out HashSet<OfflineNoSpoilContainerBehavior>? containers)) return;
        int scheduled = 0;
        foreach (OfflineNoSpoilContainerBehavior behavior in containers)
        {
            behavior.RequestReconcile();
            if (++scheduled >= Config.MaxOwnerContainersScheduledPerEvent) break;
        }
    }

    private void RemoveDisconnectedViewer(string playerUid)
    {
        while (containersByViewer.TryGetValue(playerUid, out HashSet<OfflineNoSpoilContainerBehavior>? containers) && containers.Count > 0)
        {
            OfflineNoSpoilContainerBehavior behavior = containers.First();
            behavior.OnViewerDisconnected(playerUid);
        }
    }

    private void WarnOnce(string key, string message)
    {
        if (!TryRememberWarning(key)) return;
        serverApi?.Logger.Warning($"[OfflineNoSpoil] {message}");
    }

    private bool TryRememberWarning(string key)
    {
        return emittedWarnings.Count < 4096 && emittedWarnings.Add(key);
    }

    private static void RemoveIndexedValue(
        Dictionary<string, HashSet<OfflineNoSpoilContainerBehavior>> index,
        string key,
        OfflineNoSpoilContainerBehavior value)
    {
        if (!index.TryGetValue(key, out HashSet<OfflineNoSpoilContainerBehavior>? values)) return;
        values.Remove(value);
        if (values.Count == 0) index.Remove(key);
    }

    private static double CalculateSkippedHours(double offlineHours, float spoilMultiplier, double? maximum)
    {
        if (!double.IsFinite(offlineHours) || offlineHours <= 0) return 0;
        double skipped = offlineHours * (1d - Math.Clamp(spoilMultiplier, 0f, 1f));
        if (maximum is > 0 && double.IsFinite(maximum.Value)) skipped = Math.Min(skipped, maximum.Value);
        return double.IsFinite(skipped) && skipped > 0 ? skipped : 0;
    }

    private double CurrentHours => serverApi?.World.Calendar.TotalHours ?? 0;

    private sealed class PlayerInventoryJob
    {
        internal PlayerInventoryJob(string playerUid, int sessionRevision, double skippedHours, List<SlotSnapshot> slots)
        {
            PlayerUid = playerUid;
            SessionRevision = sessionRevision;
            SkippedHours = skippedHours;
            Slots = slots;
        }

        internal string PlayerUid { get; }
        internal int SessionRevision { get; }
        internal double SkippedHours { get; }
        internal List<SlotSnapshot> Slots { get; }
        internal int NextSlot { get; set; }
    }

    private readonly record struct SlotSnapshot(InventoryBase Inventory, ItemSlot Slot, ItemStack OriginalStack);
}
