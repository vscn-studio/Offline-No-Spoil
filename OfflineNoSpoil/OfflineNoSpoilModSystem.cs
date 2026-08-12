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
    private readonly AccessPolicyTracker accessPolicyTracker = new();
    private readonly Queue<OfflineNoSpoilContainerBehavior> containerJobs = new();
    private readonly Queue<PlayerInventoryJob> playerJobs = new();
    private readonly Dictionary<string, HashSet<OfflineNoSpoilContainerBehavior>> containersByAccessPolicy = new(StringComparer.Ordinal);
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
            if (tickListenerId != 0) serverApi.Event.UnregisterGameTickListener(tickListenerId);
        }

        containerJobs.Clear();
        playerJobs.Clear();
        containersByAccessPolicy.Clear();
        containersByViewer.Clear();
        base.Dispose();
    }

    internal PlayerSnapshot GetPlayerSnapshot(string playerUid)
    {
        return tracker.GetSnapshot(playerUid, CurrentHours);
    }

    internal bool IsPlayerOnline(string playerUid) => tracker.IsOnline(playerUid);

    internal bool TryResolveContainerPolicy(
        Vintagestory.API.MathTools.BlockPos position,
        string? lastOpenerUid,
        out ContainerAccessPolicy? policy,
        out AccessPolicySnapshot snapshot)
    {
        policy = null;
        snapshot = default;
        if (serverApi is null) return false;

        try
        {
            LandClaim[] claims = serverApi.World.Claims.Get(position) ?? Array.Empty<LandClaim>();
            if (!TryCreateContainerPolicy(position, claims, lastOpenerUid, out policy)) return false;
            bool online = HasAuthorizedPlayerOnline(policy!);
            if (!accessPolicyTracker.EnsurePolicy(policy!, CurrentHours, online)) return false;
            return accessPolicyTracker.TryGetCurrentSnapshot(policy!.Key, CurrentHours, out snapshot);
        }
        catch (Exception exception)
        {
            WarnOnce($"claim:{position}", $"Failed to resolve container protection at {position}; affected containers will use normal perish rates: {exception.Message}");
            policy = null;
            snapshot = default;
            return false;
        }
    }

    internal bool TryGetAccessPolicySnapshot(string policyKey, out AccessPolicySnapshot snapshot)
    {
        snapshot = default;
        try
        {
            return accessPolicyTracker.TryGetCurrentSnapshot(policyKey, CurrentHours, out snapshot);
        }
        catch (Exception exception)
        {
            WarnOnce($"policy:{policyKey}", $"Failed to evaluate a container access policy; affected containers will use normal perish rates: {exception.Message}");
            return false;
        }
    }

    internal bool IsContainerEligible(string blockCode)
    {
        return Config.Enabled && Config.ProtectPlacedContainers &&
               GlobMatcher.MatchesAny(blockCode, Config.ContainerBlockCodePatterns);
    }

    internal double GetContainerSkippedHours(double protectedHours)
    {
        return CalculateSkippedHours(protectedHours, Config.ContainerSpoilMultiplier, Config.MaxContainerSkippedHours);
    }

    internal void RegisterAccessPolicy(string policyKey, OfflineNoSpoilContainerBehavior behavior)
    {
        if (!containersByAccessPolicy.TryGetValue(policyKey, out HashSet<OfflineNoSpoilContainerBehavior>? values))
        {
            values = new HashSet<OfflineNoSpoilContainerBehavior>();
            containersByAccessPolicy[policyKey] = values;
        }
        values.Add(behavior);
    }

    internal void UnregisterAccessPolicy(string policyKey, OfflineNoSpoilContainerBehavior behavior)
    {
        RemoveIndexedValue(containersByAccessPolicy, policyKey, behavior);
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
            behavior.DisableProtection();
            WarnOnce("container-queue-full", "Container reconciliation queue reached its safety limit. New affected containers will use normal perish rates.");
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
                accessPolicyTracker.Import(null, CurrentHours);
                return;
            }
            if (data.Length > MaxStateBytes) throw new InvalidOperationException("Persisted state exceeds the 16 MiB safety limit.");

            string json = Encoding.UTF8.GetString(data);
            OfflineStateStore? store = JsonConvert.DeserializeObject<OfflineStateStore>(json);
            tracker.Import(store, CurrentHours);
            accessPolicyTracker.Import(store?.AccessPolicies, CurrentHours);
        }
        catch (Exception exception)
        {
            tracker.Import(null, CurrentHours);
            accessPolicyTracker.Import(null, CurrentHours);
            serverApi.Logger.Error($"[OfflineNoSpoil] Failed to load player offline state; starting with an empty state. {exception}");
        }
    }

    private void OnGameWorldSave()
    {
        if (serverApi is null) return;
        try
        {
            OfflineStateStore store = tracker.Export();
            store.AccessPolicies = accessPolicyTracker.Export(CurrentHours);
            string json = JsonConvert.SerializeObject(store, Formatting.None);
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
            NotifyAccessStateChanged(player);
            if (!Config.Enabled || !Config.ProtectPlayerInventory) return;

            double skippedHours = CalculateSkippedHours(result.OfflineSessionHours, 0, null);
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
            NotifyAccessStateChanged(player);
            RemoveDisconnectedViewer(player.PlayerUID);
        }
        catch (Exception exception)
        {
            WarnOnce($"player-disconnect:{player.PlayerUID}", $"Failed to record disconnect state for {player.PlayerName}: {exception.Message}");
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
                behavior.DisableProtection();
                WarnContainerOnce(behavior, "Container reconciliation failed; it will use normal perish rates", exception);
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

    private void NotifyAccessStateChanged(IPlayer player)
    {
        int[] groupIds = (player.Groups ?? Array.Empty<PlayerGroupMembership>())
            .Select(membership => membership.GroupUid)
            .Where(groupId => groupId > 0)
            .Distinct()
            .ToArray();
        int scheduled = 0;
        foreach (string policyKey in accessPolicyTracker.GetAffectedPolicyKeys(player.PlayerUID, groupIds))
        {
            if (!accessPolicyTracker.TryGetPolicy(policyKey, out ContainerAccessPolicy? policy)) continue;
            bool online = HasAuthorizedPlayerOnline(policy!);
            accessPolicyTracker.SetAuthorizedPlayerOnline(policyKey, online, CurrentHours);
            if (!containersByAccessPolicy.TryGetValue(policyKey, out HashSet<OfflineNoSpoilContainerBehavior>? containers))
                continue;
            foreach (OfflineNoSpoilContainerBehavior behavior in containers.ToArray())
            {
                if (scheduled >= Config.MaxOwnerContainersScheduledPerEvent) break;
                behavior.RequestReconcile();
                scheduled++;
            }
        }
    }

    private bool HasAuthorizedPlayerOnline(ContainerAccessPolicy policy)
    {
        if (serverApi is null) return false;
        if (policy.PlayerUids.Any(tracker.IsOnline)) return true;
        if (policy.GroupIds.Length == 0) return false;
        foreach (IPlayer player in serverApi.World.AllOnlinePlayers)
        {
            if (!tracker.IsOnline(player.PlayerUID)) continue;
            foreach (PlayerGroupMembership membership in player.Groups ?? Array.Empty<PlayerGroupMembership>())
            {
                if (Array.BinarySearch(policy.GroupIds, membership.GroupUid) >= 0) return true;
            }
        }
        return false;
    }

    private bool TryCreateContainerPolicy(
        Vintagestory.API.MathTools.BlockPos position,
        LandClaim[] claims,
        string? lastOpenerUid,
        out ContainerAccessPolicy? policy)
    {
        policy = null;
        if (claims.Length == 1 && ContainerAccessPolicy.TryCreate(claims[0], out policy)) return true;
        if (!ShouldProtectFallbackContainer(claims)) return false;
        return ContainerAccessPolicy.TryCreateFallback(GetFallbackScopeKey(position), lastOpenerUid, out policy);
    }

    private bool ShouldProtectFallbackContainer(LandClaim[] claims)
    {
        if (claims.Length == 0) return Config.ProtectUnclaimedContainers;
        if (claims.Length > 1) return Config.ProtectOverlappingClaimContainers;
        if (claims[0].AllowUseEveryone) return Config.ProtectPublicClaimContainers;
        return Config.ProtectUnknownClaimContainers;
    }

    private static string GetFallbackScopeKey(Vintagestory.API.MathTools.BlockPos position)
    {
        return position.ToString();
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
