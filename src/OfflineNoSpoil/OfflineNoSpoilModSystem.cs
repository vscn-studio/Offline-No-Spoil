using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using HarmonyLib;
using Newtonsoft.Json;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace VSCNStudio.OfflineNoSpoil;

public sealed class OfflineNoSpoilModSystem : ModSystem
{
    internal const string BehaviorName = "OfflineNoSpoil";
    internal const string CrockBehaviorName = "OfflineNoSpoil:CrockUse";
    private const string HarmonyId = "vscnstudio.offlinenospoil.crockuse";
    private const string ConfigFile = "offlinenospoil.json";
    private const string StateDataKey = "offlinenospoil-player-state-v1";
    private const int HardMaxStateBytes = 128 * 1024 * 1024;

    private OfflinePlayerTracker tracker = new();
    private AccessPolicyTracker accessPolicyTracker = new();
    private readonly Queue<OfflineNoSpoilContainerBehavior> containerJobs = new();
    private readonly Queue<OfflineNoSpoilContainerBehavior> deferredContainerJobs = new();
    private readonly HashSet<OfflineNoSpoilContainerBehavior> deferredContainerSet = new();
    private readonly Queue<PlayerInventoryJob> playerJobs = new();
    private readonly Dictionary<string, int> activePlayerJobRevisions = new(StringComparer.Ordinal);
    private readonly Queue<PlayerInventoryContinuation> pendingPlayerContinuations = new();
    private readonly Dictionary<string, PlayerInventoryContinuation> pendingPlayerContinuationsByUid = new(StringComparer.Ordinal);
    private readonly HashSet<string> pendingPlayerContinuationQueuedUids = new(StringComparer.Ordinal);
    private readonly Queue<string> stalePlayerContinuationUids = new();
    private readonly HashSet<string> stalePlayerContinuationSet = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<OfflineNoSpoilContainerBehavior>> containersByAccessPolicy = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<OfflineNoSpoilContainerBehavior>> containersByViewer = new(StringComparer.Ordinal);
    private readonly HashSet<OfflineNoSpoilContainerBehavior> loadedContainers = new();
    private readonly Dictionary<int, int> onlineMembersByGroup = new();
    private readonly Queue<AccessPolicyUpdateJob> accessPolicyJobs = new();
    private readonly HashSet<string> accessPolicyJobKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AccessPolicyContinuation> accessPolicyContinuations = new(StringComparer.Ordinal);
    private readonly Queue<AccessEventContinuation> accessEventContinuations = new();
    private readonly Dictionary<string, AccessEventContinuation> pendingAccessEventsByPlayer = new(StringComparer.Ordinal);
    private readonly HashSet<string> accessEventQueuedPlayers = new(StringComparer.Ordinal);
    private readonly HashSet<string> emittedWarnings = new(StringComparer.Ordinal);
    private ICoreServerAPI? serverApi;
    private ICoreClientAPI? clientApi;
    private IServerNetworkChannel? tooltipServerChannel;
    private IClientNetworkChannel? tooltipClientChannel;
    private PerishReconciler? reconciler;
    private long tickListenerId;
    private int groupRefreshTicks;
    private Harmony? harmony;
    private readonly Dictionary<string, int[]> onlineGroupsByPlayer = new(StringComparer.Ordinal);

    internal OfflineNoSpoilConfig Config { get; private set; } = new();

    // The behavior name is included in synchronized block definitions. Load
    // the registration on both sides so clients can resolve it without
    // running any of the server-only protection logic.
    public override bool ShouldLoad(EnumAppSide forSide) => true;

    public override void Start(ICoreAPI api)
    {
        base.Start(api);
        api.RegisterBlockEntityBehaviorClass(BehaviorName, typeof(OfflineNoSpoilContainerBehavior));
        api.RegisterBlockBehaviorClass(CrockBehaviorName, typeof(OfflineNoSpoilCrockBehavior));
        api.RegisterCollectibleBehaviorClass("OfflineNoSpoil:Tooltip", typeof(OfflineNoSpoilTooltipBehavior));
        api.Network.RegisterChannel("offlinenospoil.tooltip")
            .RegisterMessageType<OfflineNoSpoilTooltipPacket>();
    }

    public override void AssetsFinalize(ICoreAPI api)
    {
        base.AssetsFinalize(api);
        if (api.Side == EnumAppSide.Server || api.Side == EnumAppSide.Client)
        {
            foreach (Block block in api.World.Blocks)
            {
                if (block?.EntityClass is null) continue;
                Type? entityType = api.ClassRegistry.GetBlockEntity(block.EntityClass);
                if (entityType is null || !typeof(BlockEntityContainer).IsAssignableFrom(entityType)) continue;

                BlockEntityBehaviorType[] existing = block.BlockEntityBehaviors ?? Array.Empty<BlockEntityBehaviorType>();
                if (!existing.Any(type => string.Equals(type.Name, BehaviorName, StringComparison.OrdinalIgnoreCase)))
                {
                    block.BlockEntityBehaviors = existing
                        .Append(new BlockEntityBehaviorType { Name = BehaviorName })
                        .ToArray();
                }

                if (block is BlockCrock &&
                    block.BlockBehaviors?.Any(behavior => behavior is OfflineNoSpoilCrockBehavior) != true)
                {
                    block.BlockBehaviors = (block.BlockBehaviors ?? Array.Empty<BlockBehavior>())
                        .Append(new OfflineNoSpoilCrockBehavior(block))
                        .ToArray();
                }
            }
        }

        if (api.Side == EnumAppSide.Client)
        {
            foreach (CollectibleObject collectible in api.World.Collectibles)
            {
                if (collectible is null || collectible.CollectibleBehaviors?.Any(behavior => behavior is OfflineNoSpoilTooltipBehavior) == true) continue;
                collectible.CollectibleBehaviors = (collectible.CollectibleBehaviors ?? Array.Empty<CollectibleBehavior>())
                    .Append(new OfflineNoSpoilTooltipBehavior(collectible))
                    .ToArray();
            }
        }
    }

    public override void StartServerSide(ICoreServerAPI api)
    {
        base.StartServerSide(api);
        serverApi = api;
        tooltipServerChannel = api.Network.GetChannel("offlinenospoil.tooltip");
        Config = LoadConfig(api);
        tracker = new OfflinePlayerTracker(Config);
        accessPolicyTracker = new AccessPolicyTracker(Config);
        reconciler = new PerishReconciler(api, Config);
        harmony = new Harmony(HarmonyId);
        OfflineNoSpoilCrockPatch.Install(harmony);
        InstallFoodShelvesCompatibility(api, harmony, Config.EnableFoodShelvesCompatibility);

        api.Event.SaveGameLoaded += OnSaveGameLoaded;
        api.Event.GameWorldSave += OnGameWorldSave;
        api.Event.PlayerNowPlaying += OnPlayerNowPlaying;
        api.Event.PlayerDisconnect += OnPlayerDisconnect;
        tickListenerId = api.Event.RegisterGameTickListener(OnServerTick, 50);
        RegisterCommands(api);

        api.Logger.Notification("[OfflineNoSpoil] Loaded. Work is budgeted and successful item/container operations are not logged.");
    }

    public override void StartClientSide(ICoreClientAPI api)
    {
        base.StartClientSide(api);
        clientApi = api;
        OfflineNoSpoilTooltipRuntime.Clear();
        tooltipClientChannel = api.Network.GetChannel("offlinenospoil.tooltip")
            .SetMessageHandler<OfflineNoSpoilTooltipPacket>(OnTooltipState);

        // FoodShelves containers render their own block info and variant mesh,
        // so its compatibility hooks must also be active on the client.
        harmony ??= new Harmony(HarmonyId);
        InstallFoodShelvesCompatibility(api, harmony, true);
    }

    private static void InstallFoodShelvesCompatibility(ICoreAPI api, Harmony harmony, bool enabled)
    {
        if (!api.ModLoader.IsModEnabled("foodshelves")) return;
        try
        {
            int patchedMethods = OfflineNoSpoilFoodShelvesCompatibility.Install(harmony);
            api.Logger.Notification($"[OfflineNoSpoil] FoodShelves compatibility installed ({patchedMethods} interaction methods). Enabled={enabled}.");
        }
        catch (Exception exception)
        {
            api.Logger.Warning($"[OfflineNoSpoil] FoodShelves compatibility could not be installed; FoodShelves containers will use normal perish rates unless handled by standard inventory events. {exception.Message}");
        }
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

        harmony?.UnpatchAll(HarmonyId);
        harmony = null;

        containerJobs.Clear();
        clientApi = null;
        tooltipClientChannel = null;
        OfflineNoSpoilTooltipRuntime.Clear();
        tooltipServerChannel = null;
        deferredContainerJobs.Clear();
        deferredContainerSet.Clear();
        playerJobs.Clear();
        activePlayerJobRevisions.Clear();
        pendingPlayerContinuations.Clear();
        pendingPlayerContinuationsByUid.Clear();
        pendingPlayerContinuationQueuedUids.Clear();
        stalePlayerContinuationUids.Clear();
        stalePlayerContinuationSet.Clear();
        containersByAccessPolicy.Clear();
        containersByViewer.Clear();
        loadedContainers.Clear();
        onlineMembersByGroup.Clear();
        onlineGroupsByPlayer.Clear();
        accessPolicyJobs.Clear();
        accessPolicyJobKeys.Clear();
        accessPolicyContinuations.Clear();
        accessEventContinuations.Clear();
        pendingAccessEventsByPlayer.Clear();
        accessEventQueuedPlayers.Clear();
        base.Dispose();
    }

    internal PlayerSnapshot GetPlayerSnapshot(string playerUid)
    {
        return tracker.GetSnapshot(playerUid, CurrentHours);
    }

    internal void SendPlayerTooltipState(IServerPlayer player)
    {
        tooltipServerChannel?.SendPacket(new OfflineNoSpoilTooltipPacket
        {
            Kind = TooltipStateKind.PlayerInventory,
            ShowInfo = Config.ShowOfflineNoSpoilInfo,
            PlayerProtected = Config.Enabled && Config.ProtectPlayerInventory,
            PlayerMultiplier = Config.PlayerInventorySpoilMultiplier,
            PlayerCapEnabled = Config.MaxPlayerPerishHours is > 0,
            PlayerCapHours = Config.MaxPlayerPerishHours ?? 0,
            PlayerInventoryClasses = Config.PlayerInventoryClasses ?? Array.Empty<string>()
        }, player);
    }

    internal void SendContainerTooltipState(
        IServerPlayer player,
        Vintagestory.API.MathTools.BlockPos position,
        string inventoryId,
        AccessPolicySnapshot snapshot,
        bool protectionAvailable = true,
        bool isCrock = false,
        string? lastUserName = null,
        bool currentlyProtected = false)
    {
        tooltipServerChannel?.SendPacket(new OfflineNoSpoilTooltipPacket
        {
            Kind = TooltipStateKind.Container,
            ShowInfo = Config.ShowOfflineNoSpoilInfo,
            ContainerMultiplier = Config.ContainerSpoilMultiplier,
            ContainerCapEnabled = Config.MaxContainerPerishHours is > 0,
            ContainerCapHours = Config.MaxContainerPerishHours ?? 0,
            X = position.X, Y = position.Y, Z = position.Z,
            InventoryId = inventoryId ?? string.Empty,
            ProtectionAvailable = protectionAvailable,
            ClosedProtected = Config.Enabled && Config.ProtectPlacedContainers && currentlyProtected,
            IsCrock = isCrock,
            LastUserName = SanitizePlayerName(lastUserName)
        }, player);
    }

    internal string? ResolvePlayerName(string? playerUid)
    {
        if (serverApi is null || string.IsNullOrWhiteSpace(playerUid)) return null;
        try
        {
            string? name = serverApi.World.PlayerByUid(playerUid)?.PlayerName
                ?? serverApi.PlayerData.GetPlayerDataByUid(playerUid)?.LastKnownPlayername;
            return string.IsNullOrWhiteSpace(name) || name.Length > 256 ? null : name;
        }
        catch
        {
            return null;
        }
    }

    internal void ClearContainerTooltipState(IServerPlayer player, Vintagestory.API.MathTools.BlockPos position, string inventoryId)
    {
        tooltipServerChannel?.SendPacket(new OfflineNoSpoilTooltipPacket
        {
            Kind = TooltipStateKind.Container, Clear = true,
            InventoryId = inventoryId ?? string.Empty,
            X = position.X, Y = position.Y, Z = position.Z
        }, player);
    }

    internal void ClearAllContainerTooltipStates(IServerPlayer player)
    {
        tooltipServerChannel?.SendPacket(new OfflineNoSpoilTooltipPacket
        {
            Kind = TooltipStateKind.Container,
            ClearAllContainers = true
        }, player);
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
            if (!TryCreateContainerPolicy(position, claims, lastOpenerUid, out policy, out ContainerPolicyFailureReason policyFailure))
            {
                if (policyFailure != ContainerPolicyFailureReason.None)
                    WarnOnce($"policy-create:{position}:{policyFailure}", $"Container protection policy could not be created at {position}: {policyFailure}. The container will use normal perish rates.");
                return false;
            }
            ContainerAccessPolicy resolvedPolicy = policy!;
            bool online = HasAuthorizedPlayerOnline(resolvedPolicy);
            if (!accessPolicyTracker.EnsurePolicy(resolvedPolicy, CurrentHours, online, out AccessPolicyEnsureFailureReason ensureFailure))
            {
                WarnOnce($"policy-capacity:{resolvedPolicy.Key}:{ensureFailure}", $"Container protection policy capacity was reached ({ensureFailure}) at {position}. The container will use normal perish rates until capacity is available.");
                return false;
            }
            return accessPolicyTracker.TryGetCurrentSnapshot(resolvedPolicy.Key, CurrentHours, out snapshot);
        }
        catch (Exception exception)
        {
            WarnOnce($"claim:{position}", $"Failed to resolve container protection at {position}; affected containers will use normal perish rates: {exception.Message}");
            policy = null;
            snapshot = default;
            return false;
        }
    }

    internal bool TryResolveCrockPolicy(
        Vintagestory.API.MathTools.BlockPos position,
        string? lastUserUid,
        bool hasBeenUsed,
        bool isSealed,
        out ContainerAccessPolicy? policy,
        out AccessPolicySnapshot snapshot)
    {
        policy = null;
        snapshot = default;
        if (serverApi is null || (!hasBeenUsed && !isSealed)) return false;

        try
        {
            LandClaim[] claims = serverApi.World.Claims.Get(position) ?? Array.Empty<LandClaim>();
            bool created = false;
            ContainerPolicyFailureReason failureReason = ContainerPolicyFailureReason.None;
            if (claims.Length == 1)
            {
                created = ContainerAccessPolicy.TryCreate(
                    claims[0], Config.MaxClaimPolicyPrincipals, out policy, out failureReason);
                if (!created && failureReason == ContainerPolicyFailureReason.TooManyPrincipals)
                {
                    WarnOnce($"crock-policy:{position}:{failureReason}",
                        $"Crock claim policy could not be created at {position}: {failureReason}. It will use normal perish rates.");
                    return false;
                }
            }

            if (!created)
            {
                if (!ShouldProtectFallbackContainer(claims)) return false;
                created = hasBeenUsed
                    ? ContainerAccessPolicy.TryCreateFallback(GetFallbackScopeKey(position), lastUserUid, out policy)
                    : ContainerAccessPolicy.TryCreateUnattendedFallback(GetFallbackScopeKey(position), out policy);
            }
            if (!created || policy is null) return false;

            bool online = HasAuthorizedPlayerOnline(policy);
            if (!accessPolicyTracker.EnsurePolicy(policy, CurrentHours, online, out AccessPolicyEnsureFailureReason failure))
            {
                WarnOnce($"crock-policy:{position}:{failure}",
                    $"Crock protection policy could not be established at {position}: {failure}. It will use normal perish rates.");
                return false;
            }
            return accessPolicyTracker.TryGetCurrentSnapshot(policy.Key, CurrentHours, out snapshot);
        }
        catch (Exception exception)
        {
            WarnOnce($"crock-policy:{position}",
                $"Failed to resolve crock protection at {position}; it will use normal perish rates: {exception.Message}");
            policy = null;
            snapshot = default;
            return false;
        }
    }

    internal bool ReconcileContainerBeforeUse(OfflineNoSpoilContainerBehavior behavior)
    {
        if (reconciler is null) return false;

        int remainingPasses = behavior.InventorySlotCount + 1;
        while (remainingPasses-- > 0)
        {
            ContainerReconcileResult result = behavior.Reconcile(reconciler, Config.MaxContainerWorkPerTick);
            if (result.IsComplete) return true;
            if (result.WorkUsed == 0 && result.SlotsProcessed == 0)
            {
                behavior.DisableProtection();
                WarnContainerOnce(behavior,
                    $"One directly accessed container slot requires more than the configured per-tick work budget of {Config.MaxContainerWorkPerTick}; it will use normal perish rates");
                return false;
            }
        }

        behavior.DisableProtection();
        WarnContainerOnce(behavior, "Direct container reconciliation exceeded its bounded slot count; it will use normal perish rates");
        return false;
    }

    private void OnTooltipState(OfflineNoSpoilTooltipPacket packet)
    {
        clientApi?.Event.EnqueueMainThreadTask(
            () => OfflineNoSpoilTooltipRuntime.Apply(packet),
            "offlinenospoil:apply-tooltip-state");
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
               (GlobMatcher.MatchesAny(blockCode, Config.ContainerBlockCodePatterns) ||
                (Config.EnableFoodShelvesCompatibility && OfflineNoSpoilFoodShelvesCompatibility.IsFoodShelvesCode(blockCode)));
    }

    private static string SanitizePlayerName(string? playerName)
    {
        if (string.IsNullOrWhiteSpace(playerName) || playerName.Length > 256) return string.Empty;
        return playerName.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);
    }

    internal bool IsContainerEligible(Block block)
    {
        return Config.Enabled && Config.ProtectPlacedContainers &&
               (block is BlockCrock || GlobMatcher.MatchesAny(block.Code.ToString(), Config.ContainerBlockCodePatterns) ||
                (Config.EnableFoodShelvesCompatibility && OfflineNoSpoilFoodShelvesCompatibility.IsFoodShelvesCode(block.Code.ToString())));
    }

    internal void RegisterLoadedContainer(OfflineNoSpoilContainerBehavior behavior)
    {
        loadedContainers.Add(behavior);
    }

    internal void RefreshLoadedContainerTooltip(OfflineNoSpoilContainerBehavior behavior)
    {
        if (serverApi is null) return;
        foreach (IServerPlayer player in serverApi.World.AllOnlinePlayers.OfType<IServerPlayer>())
            behavior.RefreshTooltip(player);
    }

    internal void UnregisterLoadedContainer(OfflineNoSpoilContainerBehavior behavior)
    {
        loadedContainers.Remove(behavior);
    }

    internal double GetContainerSkippedHours(double protectedHours)
    {
        return Config.MaxContainerPerishHours is { } perishCap
            ? CalculateSkippedHoursFromPerishCap(protectedHours, Config.ContainerSpoilMultiplier, perishCap)
            : CalculateSkippedHours(protectedHours, Config.ContainerSpoilMultiplier, Config.MaxContainerSkippedHours);
    }

    internal void RegisterAccessPolicy(string policyKey, OfflineNoSpoilContainerBehavior behavior)
    {
        if (!containersByAccessPolicy.TryGetValue(policyKey, out HashSet<OfflineNoSpoilContainerBehavior>? values))
        {
            values = new HashSet<OfflineNoSpoilContainerBehavior>();
            containersByAccessPolicy[policyKey] = values;
        }
        if (values.Add(behavior)) accessPolicyTracker.RegisterReference(policyKey, CurrentHours);
    }

    internal void UnregisterAccessPolicy(string policyKey, OfflineNoSpoilContainerBehavior behavior)
    {
        if (!containersByAccessPolicy.TryGetValue(policyKey, out HashSet<OfflineNoSpoilContainerBehavior>? values)) return;
        if (!values.Remove(behavior)) return;
        accessPolicyTracker.ReleaseReference(policyKey, CurrentHours);
        if (values.Count == 0)
        {
            containersByAccessPolicy.Remove(policyKey);
            accessPolicyContinuations.Remove(policyKey);
        }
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
            if (deferredContainerSet.Add(behavior))
            {
                if (deferredContainerJobs.Count < Config.MaxDeferredContainerJobs)
                {
                    deferredContainerJobs.Enqueue(behavior);
                }
                else
                {
                    deferredContainerSet.Remove(behavior);
                    WarnOnce("container-deferred-queue-full", "Container reconciliation deferred queue reached its safety limit. Additional reconciliations will retry on the next policy or inventory event; live spoilage still follows the configured protection multiplier.");
                }
            }
            WarnOnce("container-queue-full", "Container reconciliation queue reached its safety limit. New reconciliations are deferred; live container spoilage still follows the configured protection multiplier.");
            return false;
        }

        behavior.IsQueued = true;
        containerJobs.Enqueue(behavior);
        return true;
    }

    private void PromoteDeferredContainerJobs()
    {
        while (containerJobs.Count < Config.MaxPendingContainerJobs && deferredContainerJobs.Count > 0)
        {
            OfflineNoSpoilContainerBehavior behavior = deferredContainerJobs.Dequeue();
            deferredContainerSet.Remove(behavior);
            if (!behavior.IsActive || behavior.IsQueued) continue;
            behavior.IsQueued = true;
            containerJobs.Enqueue(behavior);
        }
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

    private void RegisterCommands(ICoreServerAPI api)
    {
        api.ChatCommands
            .GetOrCreate("offlinenospoil")
            .WithDescription("Offline No Spoil server controls")
            .RequiresPrivilege(Privilege.controlserver)
            .BeginSubCommand("reload")
            .WithDescription("Reload offlinenospoil.json without restarting the server")
            .HandleWith(_ => ReloadConfig());
    }

    private TextCommandResult ReloadConfig()
    {
        if (serverApi is null) return TextCommandResult.Error("Offline No Spoil server API is not ready.");

        OfflineNoSpoilConfig previous = Config;
        try
        {
            OfflineNoSpoilConfig reloaded = LoadConfig(serverApi);
            Config = reloaded;
            tracker.Reconfigure(reloaded);
            accessPolicyTracker.Reconfigure(reloaded);
            reconciler = new PerishReconciler(serverApi, reloaded);

            OfflineNoSpoilContainerBehavior[] loadedContainerSnapshot = loadedContainers.ToArray();
            foreach (OfflineNoSpoilContainerBehavior behavior in loadedContainerSnapshot)
                behavior.RefreshConfiguration();

            Dictionary<string, IServerPlayer> onlinePlayers = serverApi.World.AllOnlinePlayers
                .OfType<IServerPlayer>()
                .Where(player => !string.IsNullOrEmpty(player.PlayerUID))
                .ToDictionary(player => player.PlayerUID, StringComparer.Ordinal);
            foreach (IServerPlayer serverPlayer in onlinePlayers.Values)
            {
                ClearAllContainerTooltipStates(serverPlayer);
                SendPlayerTooltipState(serverPlayer);
            }
            foreach ((string playerUid, HashSet<OfflineNoSpoilContainerBehavior> behaviors) in containersByViewer)
            {
                if (!onlinePlayers.TryGetValue(playerUid, out IServerPlayer? serverPlayer)) continue;
                foreach (OfflineNoSpoilContainerBehavior behavior in behaviors)
                    behavior.RefreshTooltip(serverPlayer);
            }

            serverApi.Logger.Notification($"[OfflineNoSpoil] Configuration reloaded. Enabled={reloaded.Enabled}, PlayerMultiplier={reloaded.PlayerInventorySpoilMultiplier}, ContainerMultiplier={reloaded.ContainerSpoilMultiplier}.");
            return TextCommandResult.Success("Offline No Spoil configuration reloaded.");
        }
        catch (Exception exception)
        {
            Config = previous;
            serverApi.Logger.Error($"[OfflineNoSpoil] Failed to reload configuration; keeping the previous configuration. {exception}");
            return TextCommandResult.Error("Offline No Spoil configuration reload failed; previous settings remain active.");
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
            if (data.Length > HardMaxStateBytes)
                throw new InvalidOperationException($"Persisted state exceeds the hard {HardMaxStateBytes} byte safety limit.");
            if (data.Length > Config.MaxStateBytes)
                WarnOnce("state-over-config-limit", $"Persisted state is {data.Length} bytes, above the configured {Config.MaxStateBytes} byte target; it will be loaded and compacted on the next save.");

            string json = Encoding.UTF8.GetString(data);
            OfflineStateStore? store = JsonConvert.DeserializeObject<OfflineStateStore>(json);
            tracker.Import(store, CurrentHours);
            accessPolicyTracker.Import(
                store?.AccessPolicies,
                CurrentHours,
                store?.NextAccessPolicyEpoch,
                store?.AccessPolicyLifecycleHours);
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
            OfflineStateStore store = tracker.Export(CurrentHours);
            store.AccessPolicies = accessPolicyTracker.Export(CurrentHours);
            store.NextAccessPolicyEpoch = accessPolicyTracker.NextEpochForPersistence;
            store.AccessPolicyLifecycleHours = accessPolicyTracker.LifecycleHoursForPersistence;
            var activePolicyKeys = new HashSet<string>(containersByAccessPolicy
                .Where(pair => pair.Value.Count > 0)
                .Select(pair => pair.Key), StringComparer.Ordinal);
            byte[] data = SerializeStateWithinLimit(store, Config.MaxStateBytes, activePolicyKeys, out string[] discardedPolicyKeys);
            if (discardedPolicyKeys.Length > 0)
                accessPolicyTracker.RemoveUnboundPolicies(discardedPolicyKeys);
            if (discardedPolicyKeys.Length > 0)
                WarnOnce("state-policy-trimmed", $"Trimmed {discardedPolicyKeys.Length} idle access-policy records while saving to stay within the configured {Config.MaxStateBytes} byte limit.");
            serverApi.WorldManager.SaveGame.StoreData(StateDataKey, data);
        }
        catch (Exception exception)
        {
            try
            {
                OfflineStateStore fallback = tracker.Export(CurrentHours);
                fallback.AccessPolicies.Clear();
                fallback.NextAccessPolicyEpoch = accessPolicyTracker.NextEpochForPersistence;
                fallback.AccessPolicyLifecycleHours = accessPolicyTracker.LifecycleHoursForPersistence;
                byte[] data = SerializeStateWithinLimit(fallback, Config.MaxStateBytes, new HashSet<string>(StringComparer.Ordinal), out _);
                serverApi.WorldManager.SaveGame.StoreData(StateDataKey, data);
                serverApi.Logger.Error($"[OfflineNoSpoil] Failed to save access-policy state; saved player inventory state without policies. Containers will establish new baselines after restart. {exception}");
            }
            catch (Exception fallbackException)
            {
                serverApi.Logger.Error($"[OfflineNoSpoil] Failed to save player offline state. {exception}\nFallback save also failed: {fallbackException}");
            }
        }
    }

    private static byte[] SerializeStateWithinLimit(
        OfflineStateStore store,
        int maxBytes,
        HashSet<string> activePolicyKeys,
        out string[] discardedPolicyKeys)
    {
        var discarded = new List<string>();
        byte[] data = SerializeState(store);
        if (data.Length <= maxBytes)
        {
            discardedPolicyKeys = Array.Empty<string>();
            return data;
        }

        // Active policy records are never removed here.  The tracker has already removed TTL-expired
        // records; this second pass deterministically discards only the oldest remaining idle records.
        string[] candidates = store.AccessPolicies
                     .Where(pair => !activePolicyKeys.Contains(pair.Key))
                     .OrderBy(pair => pair.Value.LastReferencedHours ?? double.MinValue)
                     .ThenBy(pair => pair.Key, StringComparer.Ordinal)
                     .Select(pair => pair.Key)
                     .ToArray();

        // Find the smallest deterministic prefix that brings the serialized
        // payload under the configured limit.  This reduces save-time trimming
        // from one serialization per policy (O(N^2)) to O(log N) probes.
        int low = 0;
        int high = candidates.Length;
        while (low < high)
        {
            int probe = low + ((high - low) / 2);
            var removed = new Dictionary<string, PersistedAccessPolicyState>(StringComparer.Ordinal);
            for (int i = 0; i < probe; i++)
            {
                string key = candidates[i];
                if (store.AccessPolicies.Remove(key, out PersistedAccessPolicyState? value)) removed[key] = value;
            }
            data = SerializeState(store);
            foreach ((string key, PersistedAccessPolicyState value) in removed) store.AccessPolicies[key] = value;
            if (data.Length <= maxBytes) high = probe;
            else low = probe + 1;
        }

        for (int i = 0; i < low; i++)
        {
            string key = candidates[i];
            if (store.AccessPolicies.Remove(key)) discarded.Add(key);
        }
        data = SerializeState(store);
        if (data.Length <= maxBytes)
        {
            discardedPolicyKeys = discarded.ToArray();
            return data;
        }

        discardedPolicyKeys = discarded.ToArray();
        throw new InvalidOperationException($"Persistent player state alone exceeds the configured {maxBytes} byte safety limit.");
    }

    private static byte[] SerializeState(OfflineStateStore store)
    {
        return Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(store, Formatting.None));
    }

    private void OnPlayerNowPlaying(IServerPlayer player)
    {
        if (serverApi is null || string.IsNullOrEmpty(player.PlayerUID)) return;
        try
        {
            OnlineResult result = tracker.MarkOnline(player.PlayerUID, CurrentHours);
            SendPlayerTooltipState(player);
            foreach (OfflineNoSpoilContainerBehavior behavior in loadedContainers.ToArray())
                behavior.RefreshTooltip(player);
            AddOnlineGroupMemberships(player);
            QueueAccessStateChanged(player);
            if (!Config.Enabled || !Config.ProtectPlayerInventory)
            {
                if (result.SessionNeedsReconciliation)
                    tracker.CompleteOnlineSession(player.PlayerUID, result.Revision);
                return;
            }

            if (!result.SessionNeedsReconciliation)
            {
                // A duplicate login event may arrive while the existing job
                // is still queued. Keep that job alive and avoid completing
                // its session from the duplicate event.
                return;
            }

            double skippedHours = CalculateSkippedHours(
                result.OfflineSessionHours, Config.PlayerInventorySpoilMultiplier, Config.MaxSpoilageHours);
            if (Config.MaxPlayerPerishHours is { } perishCap)
                skippedHours = CalculateSkippedHoursFromPerishCap(
                    result.OfflineSessionHours, Config.PlayerInventorySpoilMultiplier, perishCap);
            if (skippedHours <= 0.000001)
            {
                tracker.CompleteOnlineSession(player.PlayerUID, result.Revision);
                return;
            }
            CaptureAndEnqueuePlayerInventory(player, result.Revision, skippedHours);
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
            if (tracker.MarkOffline(player.PlayerUID, CurrentHours) == 0)
                WarnOnce($"player-state-capacity:{player.PlayerUID}", $"Player offline-state capacity is full; {player.PlayerName}'s offline session cannot be recorded until capacity is increased or completed records are reclaimed.");
            DiscardPendingPlayerContinuation(player.PlayerUID);
            RemoveOnlineGroupMemberships(player);
            QueueAccessStateChanged(player);
            RemoveDisconnectedViewer(player.PlayerUID);
            ClearAllContainerTooltipStates(player);
        }
        catch (Exception exception)
        {
            WarnOnce($"player-disconnect:{player.PlayerUID}", $"Failed to record disconnect state for {player.PlayerName}: {exception.Message}");
        }
    }

    private void OnServerTick(float deltaTime)
    {
        if (++groupRefreshTicks >= 20)
        {
            groupRefreshTicks = 0;
            RefreshOnlineGroupMemberships();
        }
        PromoteDeferredContainerJobs();
        ProcessAccessEventContinuations();
        ProcessPendingPlayerContinuations();
        ProcessStalePlayerContinuations();
        ProcessPlayerJobs();
        ProcessContainerJobs();
        ProcessAccessPolicyJobs();
    }

    private void ProcessPlayerJobs()
    {
        if (reconciler is null) return;
        int slotBudget = Config.MaxPlayerSlotsPerTick;
        int workBudget = Config.MaxPlayerWorkPerTick;
        int jobsThisTick = playerJobs.Count;
        while (slotBudget > 0 && workBudget > 0 && jobsThisTick-- > 0 && playerJobs.Count > 0)
        {
            PlayerInventoryJob job = playerJobs.Dequeue();
            if (!tracker.IsOnline(job.PlayerUid))
            {
                RemoveActivePlayerJob(job);
                continue;
            }

            PlayerSnapshot playerState = tracker.GetSnapshot(job.PlayerUid, CurrentHours);
            if (playerState.Revision != job.SessionRevision)
            {
                RemoveActivePlayerJob(job);
                continue;
            }

            int sessionSlotBudget = Config.MaxPlayerSlotsPerSession;
            bool completed = false;
            while (sessionSlotBudget-- > 0 && slotBudget > 0 && workBudget > 0)
            {
                if (!TryGetNextPlayerSlot(job, out SlotSnapshot snapshot))
                {
                    completed = true;
                    break;
                }

                int work = Math.Max(1, reconciler.EstimateSlotWork(snapshot.OriginalStack));
                if (work > workBudget)
                {
                    if (work <= Config.MaxPlayerWorkPerTick)
                    {
                        // The slot fits a fresh tick but not the remaining
                        // budget in this one. Keep it pending instead of
                        // silently forfeiting its offline protection.
                        job.PendingSlot = snapshot;
                        break;
                    }

                    WarnOnce($"player-work-budget:{job.PlayerUid}:{snapshot.Inventory.InventoryID}:{snapshot.Inventory.GetSlotId(snapshot.Slot)}",
                        $"Skipped a player inventory slot that exceeds the configured per-tick work budget of {Config.MaxPlayerWorkPerTick}; it will use normal perish rates.");
                    job.CommitPendingSlot();
                    slotBudget--;
                    continue;
                }

                slotBudget--;
                workBudget -= work;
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
                job.CommitPendingSlot();
            }

            if (completed || job.IsExhausted)
            {
                RemoveActivePlayerJob(job);
                tracker.CompleteOnlineSession(job.PlayerUid, job.SessionRevision);
            }
            else
            {
                // A job is visited at most once per tick.  This makes
                // MaxPlayerSlotsPerSession a fairness/yield budget rather
                // than a hard cap that can leave later slots unprotected.
                playerJobs.Enqueue(job);
            }
        }
    }

    private void ProcessContainerJobs()
    {
        if (reconciler is null) return;
        int slotBudget = Config.MaxContainerSlotsPerTick;
        int workBudget = Config.MaxContainerWorkPerTick;
        while (containerJobs.Count > 0 && slotBudget > 0 && workBudget > 0)
        {
            OfflineNoSpoilContainerBehavior behavior = containerJobs.Peek();

            containerJobs.Dequeue();
            behavior.IsQueued = false;
            if (!behavior.IsActive || !behavior.IsReconcilePending) continue;

            try
            {
                ContainerReconcileResult result = behavior.Reconcile(reconciler, workBudget);
                if (!result.IsComplete) behavior.RequestReconcile();
                if (!result.IsComplete && result.WorkUsed == 0 && result.SlotsProcessed == 0)
                {
                    behavior.DisableProtection();
                    WarnContainerOnce(behavior,
                        $"One container slot requires more than the configured per-tick work budget of {Config.MaxContainerWorkPerTick}; it will use normal perish rates");
                    continue;
                }
                workBudget -= result.WorkUsed;
                slotBudget -= result.SlotsProcessed;
            }
            catch (Exception exception)
            {
                behavior.DisableProtection();
                WarnContainerOnce(behavior, "Container reconciliation failed; it will use normal perish rates", exception);
            }

        }
    }

    private void CaptureAndEnqueuePlayerInventory(IServerPlayer player, int revision, double skippedHours)
    {
        // PlayerNowPlaying can be raised more than once while a session is
        // still being reconciled. Keep one job per revision so duplicate
        // events cannot apply the same offline interval twice.
        if (activePlayerJobRevisions.TryGetValue(player.PlayerUID, out int activeRevision) &&
            activeRevision == revision)
            return;
        if (pendingPlayerContinuationsByUid.TryGetValue(player.PlayerUID, out PlayerInventoryContinuation? pending) &&
            pending.SessionRevision == revision)
            return;

        var supportedClasses = new HashSet<string>(Config.PlayerInventoryClasses, StringComparer.OrdinalIgnoreCase);
        var slots = new List<SlotSnapshot>();
        foreach (IInventory inventory in player.InventoryManager.Inventories.Values)
        {
            if (inventory is not InventoryBase inventoryBase || !supportedClasses.Contains(inventory.ClassName)) continue;
            // Capture the login-time stack reference for every slot. The
            // queue can drain over many ticks, but newly acquired items must
            // not inherit the previous offline interval.
            foreach (ItemSlot slot in inventoryBase)
                slots.Add(new SlotSnapshot(inventoryBase, slot, slot.Itemstack));
        }

        if (slots.Count > 0)
        {
            var job = new PlayerInventoryJob(player.PlayerUID, revision, skippedHours, slots);
            EnqueuePlayerJobOrContinuation(job);
        }
        else
        {
            tracker.CompleteOnlineSession(player.PlayerUID, revision);
        }
    }

    private void EnqueuePlayerJobOrContinuation(PlayerInventoryJob job)
    {
        if (playerJobs.Count < Config.MaxPendingPlayerJobs)
        {
            playerJobs.Enqueue(job);
            activePlayerJobRevisions[job.PlayerUid] = job.SessionRevision;
            return;
        }

        // Keep the login-time snapshot in a separate bounded continuation
        // queue. Retrying by re-reading a later live inventory would allow
        // items acquired after login to inherit an older offline interval.
        if (!pendingPlayerContinuationsByUid.ContainsKey(job.PlayerUid) &&
            pendingPlayerContinuationsByUid.Count >= Config.MaxDeferredPlayerJobs)
        {
            WarnOnce("player-deferred-queue-full", "Deferred player inventory queue reached its safety limit; this login session will use normal perish rates.");
            tracker.CompleteOnlineSession(job.PlayerUid, job.SessionRevision);
            return;
        }
        var continuation = new PlayerInventoryContinuation(job);
        pendingPlayerContinuationsByUid[job.PlayerUid] = continuation;
        if (pendingPlayerContinuationQueuedUids.Add(job.PlayerUid))
            pendingPlayerContinuations.Enqueue(continuation);
        WarnOnce("player-queue-full", "Player inventory queue reached its safety limit; login-time inventory snapshots remain pending and will be retried after the queue drains.");
    }

    private void ProcessPendingPlayerContinuations()
    {
        while (playerJobs.Count < Config.MaxPendingPlayerJobs && pendingPlayerContinuations.Count > 0)
        {
            PlayerInventoryContinuation continuation = pendingPlayerContinuations.Dequeue();
            pendingPlayerContinuationQueuedUids.Remove(continuation.PlayerUid);
            if (!pendingPlayerContinuationsByUid.TryGetValue(continuation.PlayerUid, out PlayerInventoryContinuation? latest) ||
                latest.SessionRevision != continuation.SessionRevision)
            {
                // A fast disconnect/reconnect can replace this player's
                // snapshot while an older queue entry is still waiting.
                // Re-queue the current revision after discarding the stale
                // entry so the new session cannot become unreachable.
                if (latest is not null && pendingPlayerContinuationQueuedUids.Add(latest.PlayerUid))
                    pendingPlayerContinuations.Enqueue(latest);
                continue;
            }

            if (!tracker.IsOnline(continuation.PlayerUid) ||
                tracker.GetSnapshot(continuation.PlayerUid, CurrentHours).Revision != continuation.SessionRevision)
            {
                pendingPlayerContinuationsByUid.Remove(continuation.PlayerUid);
                continue;
            }

            playerJobs.Enqueue(continuation.Job);
            activePlayerJobRevisions[continuation.PlayerUid] = continuation.SessionRevision;
            pendingPlayerContinuationsByUid.Remove(continuation.PlayerUid);
        }
    }

    private void ProcessStalePlayerContinuations()
    {
        while (stalePlayerContinuationUids.Count > 0)
        {
            string playerUid = stalePlayerContinuationUids.Dequeue();
            stalePlayerContinuationSet.Remove(playerUid);
            if (!pendingPlayerContinuationsByUid.TryGetValue(playerUid, out PlayerInventoryContinuation? continuation))
                continue;
            if (tracker.IsOnline(playerUid) &&
                tracker.GetSnapshot(playerUid, CurrentHours).Revision == continuation.SessionRevision)
                continue;
            pendingPlayerContinuationsByUid.Remove(playerUid);
        }
    }

    private static bool TryGetNextPlayerSlot(PlayerInventoryJob job, out SlotSnapshot snapshot)
    {
        if (job.PendingSlot is SlotSnapshot pending)
        {
            snapshot = pending;
            return true;
        }

        while (job.SlotIndex < job.Slots.Count)
        {
            snapshot = job.Slots[job.SlotIndex++];
            if (snapshot.OriginalStack is null) continue;
            job.PendingSlot = snapshot;
            return true;
        }

        snapshot = default;
        return false;
    }

    private void RemoveActivePlayerJob(PlayerInventoryJob job)
    {
        if (activePlayerJobRevisions.TryGetValue(job.PlayerUid, out int revision) && revision == job.SessionRevision)
            activePlayerJobRevisions.Remove(job.PlayerUid);
    }

    private void DiscardPendingPlayerContinuation(string playerUid)
    {
        if (!pendingPlayerContinuationsByUid.ContainsKey(playerUid) || !stalePlayerContinuationSet.Add(playerUid)) return;
        stalePlayerContinuationUids.Enqueue(playerUid);
    }

    private void QueueAccessStateChanged(IPlayer player)
    {
        if (string.IsNullOrEmpty(player.PlayerUID)) return;
        AccessEventContinuation continuation = new(player.PlayerUID, GetPlayerGroupIds(player));
        if (pendingAccessEventsByPlayer.ContainsKey(player.PlayerUID))
        {
            pendingAccessEventsByPlayer[player.PlayerUID] = continuation;
            return;
        }
        if (pendingAccessEventsByPlayer.Count >= Config.MaxPendingAccessEvents)
        {
            WarnOnce("access-event-pending-full", "Pending access-policy events reached its safety limit; this event will be recovered by periodic online-group refresh and container validation.");
            return;
        }
        pendingAccessEventsByPlayer[player.PlayerUID] = continuation;
        if (accessEventContinuations.Count >= Config.MaxPendingAccessEvents)
        {
            WarnOnce("access-event-queue-full", "Access-policy event queue reached its safety limit; the latest event for this player will be retried after the queue drains.");
            return;
        }
        EnqueueAccessEvent(continuation);
    }

    private void ProcessAccessEventContinuations()
    {
        PromotePendingAccessEvents();
        int budget = Config.MaxAccessPoliciesPerEvent;
        while (budget > 0 && accessEventContinuations.Count > 0)
        {
            AccessEventContinuation continuation = accessEventContinuations.Dequeue();
            accessEventQueuedPlayers.Remove(continuation.PlayerUid);
            if (pendingAccessEventsByPlayer.TryGetValue(continuation.PlayerUid, out AccessEventContinuation latest))
                continuation = latest;
            pendingAccessEventsByPlayer.Remove(continuation.PlayerUid);
            int requested = Math.Min(budget, Config.MaxAccessPoliciesPerEvent);
            IReadOnlyList<string> keys = accessPolicyTracker.GetAffectedPolicyKeys(
                continuation.PlayerUid,
                continuation.GroupIds,
                requested,
                continuation.AfterPolicyKey,
                out bool hasMore);
            foreach (string policyKey in keys)
            {
                if (accessPolicyJobKeys.Add(policyKey)) accessPolicyJobs.Enqueue(new AccessPolicyUpdateJob(policyKey));
            }
            budget -= keys.Count;
            if (hasMore && keys.Count > 0)
            {
                AccessEventContinuation next = continuation with { AfterPolicyKey = keys[^1] };
                pendingAccessEventsByPlayer[continuation.PlayerUid] = next;
                EnqueueAccessEvent(next);
            }
        }
        PromotePendingAccessEvents();
    }

    private void EnqueueAccessEvent(AccessEventContinuation continuation)
    {
        if (!accessEventQueuedPlayers.Add(continuation.PlayerUid)) return;
        accessEventContinuations.Enqueue(continuation);
    }

    private void PromotePendingAccessEvents()
    {
        if (accessEventContinuations.Count >= Config.MaxPendingAccessEvents) return;
        foreach (AccessEventContinuation continuation in pendingAccessEventsByPlayer.Values.ToArray())
        {
            if (accessEventContinuations.Count >= Config.MaxPendingAccessEvents) break;
            EnqueueAccessEvent(continuation);
        }
    }

    private void ProcessAccessPolicyJobs()
    {
        int policyBudget = Config.MaxAccessPoliciesPerEvent;
        int containerBudget = Config.MaxOwnerContainersScheduledPerEvent;
        while (policyBudget > 0 && accessPolicyJobs.Count > 0)
        {
            AccessPolicyUpdateJob job = accessPolicyJobs.Dequeue();
            accessPolicyJobKeys.Remove(job.PolicyKey);

            if (!accessPolicyTracker.TryGetPolicy(job.PolicyKey, out ContainerAccessPolicy? policy)) continue;
            bool online = HasAuthorizedPlayerOnline(policy!);
            accessPolicyTracker.SetAuthorizedPlayerOnline(job.PolicyKey, online, CurrentHours);
            policyBudget--;
            if (!containersByAccessPolicy.TryGetValue(job.PolicyKey, out HashSet<OfflineNoSpoilContainerBehavior>? containers))
            {
                accessPolicyContinuations.Remove(job.PolicyKey);
                continue;
            }

            if (containerBudget <= 0)
            {
                if (accessPolicyJobKeys.Add(job.PolicyKey)) accessPolicyJobs.Enqueue(job);
                break;
            }

            OfflineNoSpoilContainerBehavior[] behaviors = containers
                .Where(behavior => behavior.IsActive)
                .OrderBy(behavior => behavior.Pos.ToString(), StringComparer.Ordinal)
                .ToArray();
            string? afterContainerKey = accessPolicyContinuations.TryGetValue(job.PolicyKey, out AccessPolicyContinuation continuation)
                ? continuation.AfterContainerKey
                : null;
            int next = 0;
            string? lastScheduledKey = afterContainerKey;
            while (next < behaviors.Length)
            {
                if (containerBudget <= 0) break;
                string containerKey = behaviors[next].Pos.ToString();
                next++;
                if (afterContainerKey is not null && string.CompareOrdinal(containerKey, afterContainerKey) <= 0) continue;
                behaviors[next - 1].RequestReconcile();
                lastScheduledKey = containerKey;
                containerBudget--;
            }

            bool hasMore = next < behaviors.Length;
            if (hasMore)
            {
                accessPolicyContinuations[job.PolicyKey] = new AccessPolicyContinuation(lastScheduledKey);
                if (accessPolicyJobKeys.Add(job.PolicyKey)) accessPolicyJobs.Enqueue(job);
            }
            else
            {
                accessPolicyContinuations.Remove(job.PolicyKey);
            }
        }
    }

    private bool HasAuthorizedPlayerOnline(ContainerAccessPolicy policy)
    {
        if (policy.IsUnattendedFallback) return false;
        if (policy.PlayerUids.Any(tracker.IsOnline)) return true;
        return policy.GroupIds.Any(groupId => onlineMembersByGroup.TryGetValue(groupId, out int count) && count > 0);
    }

    private void AddOnlineGroupMemberships(IPlayer player)
    {
        if (onlineGroupsByPlayer.TryGetValue(player.PlayerUID, out int[]? previous))
        {
            foreach (int groupId in previous)
            {
                if (!onlineMembersByGroup.TryGetValue(groupId, out int count)) continue;
                if (count <= 1) onlineMembersByGroup.Remove(groupId);
                else onlineMembersByGroup[groupId] = count - 1;
            }
        }
        int[] groups = GetPlayerGroupIds(player);
        onlineGroupsByPlayer[player.PlayerUID] = groups;
        foreach (int groupId in groups)
            onlineMembersByGroup[groupId] = onlineMembersByGroup.TryGetValue(groupId, out int count) ? count + 1 : 1;
    }

    private void RemoveOnlineGroupMemberships(IPlayer player)
    {
        if (!onlineGroupsByPlayer.Remove(player.PlayerUID, out int[]? groups))
            groups = GetPlayerGroupIds(player);
        foreach (int groupId in groups)
        {
            if (!onlineMembersByGroup.TryGetValue(groupId, out int count)) continue;
            if (count <= 1) onlineMembersByGroup.Remove(groupId);
            else onlineMembersByGroup[groupId] = count - 1;
        }
    }

    private void RefreshOnlineGroupMemberships()
    {
        if (serverApi is null) return;
        var current = new Dictionary<string, int[]>(StringComparer.Ordinal);
        foreach (IPlayer player in serverApi.World.AllOnlinePlayers)
        {
            if (string.IsNullOrEmpty(player.PlayerUID)) continue;
            current[player.PlayerUID] = GetPlayerGroupIds(player);
        }

        var affectedGroups = new HashSet<int>();
        foreach ((string uid, int[] previous) in onlineGroupsByPlayer)
        {
            if (!current.TryGetValue(uid, out int[]? next))
            {
                foreach (int groupId in previous) affectedGroups.Add(groupId);
                continue;
            }

            foreach (int groupId in previous.Except(next)) affectedGroups.Add(groupId);
            foreach (int groupId in next.Except(previous)) affectedGroups.Add(groupId);
        }
        foreach ((string uid, int[] next) in current)
        {
            if (!onlineGroupsByPlayer.ContainsKey(uid))
                foreach (int groupId in next) affectedGroups.Add(groupId);
        }

        onlineMembersByGroup.Clear();
        onlineGroupsByPlayer.Clear();
        foreach ((string uid, int[] groups) in current)
        {
            onlineGroupsByPlayer[uid] = groups;
            foreach (int groupId in groups)
                onlineMembersByGroup[groupId] = onlineMembersByGroup.TryGetValue(groupId, out int count) ? count + 1 : 1;
        }

        foreach (int groupId in affectedGroups)
            QueueAccessStateChangedForGroup(groupId);
    }

    private void QueueAccessStateChangedForGroup(int groupId)
    {
        if (accessPolicyTracker.GetAffectedPolicyKeysForGroup(groupId) is not { Count: > 0 } keys) return;
        foreach (string policyKey in keys)
            if (accessPolicyJobKeys.Add(policyKey)) accessPolicyJobs.Enqueue(new AccessPolicyUpdateJob(policyKey));
    }

    private static int[] GetPlayerGroupIds(IPlayer player)
    {
        return (player.Groups ?? Array.Empty<PlayerGroupMembership>())
            .Select(membership => membership.GroupUid)
            .Where(groupId => groupId > 0)
            .Distinct()
            .ToArray();
    }

    private bool TryCreateContainerPolicy(
        Vintagestory.API.MathTools.BlockPos position,
        LandClaim[] claims,
        string? lastOpenerUid,
        out ContainerAccessPolicy? policy,
        out ContainerPolicyFailureReason failureReason)
    {
        policy = null;
        failureReason = ContainerPolicyFailureReason.None;
        if (claims.Length == 1)
        {
            if (ContainerAccessPolicy.TryCreate(claims[0], Config.MaxClaimPolicyPrincipals, out policy, out failureReason)) return true;

            // Public and structurally incomplete claims deliberately use the last-opener policy.
            // A private claim that exceeds the configured principal limit must not silently change semantics.
            if (failureReason == ContainerPolicyFailureReason.TooManyPrincipals) return false;
        }

        if (!ShouldProtectFallbackContainer(claims)) return false;
        bool unattended = string.Equals(Config.FallbackContainerProtectionMode, "WhenUnattended", StringComparison.OrdinalIgnoreCase)
            // FoodShelves sealed containers need an initial policy before the
            // first interaction; once used, lastOpenerUid is recorded normally.
            || (lastOpenerUid is null && IsFoodShelvesContainer(position));
        bool created = unattended
            ? ContainerAccessPolicy.TryCreateUnattendedFallback(GetFallbackScopeKey(position), out policy)
            : ContainerAccessPolicy.TryCreateFallback(GetFallbackScopeKey(position), lastOpenerUid, out policy);
        if (created)
        {
            failureReason = ContainerPolicyFailureReason.None;
            return true;
        }

        failureReason = ContainerPolicyFailureReason.InvalidFallback;
        return false;
    }

    private bool ShouldProtectFallbackContainer(LandClaim[] claims)
    {
        if (claims.Length == 0) return Config.ProtectUnclaimedContainers;
        if (claims.Length > 1) return Config.ProtectOverlappingClaimContainers;
        if (claims[0].AllowUseEveryone) return Config.ProtectPublicClaimContainers;
        return Config.ProtectUnknownClaimContainers;
    }

    private bool IsFoodShelvesContainer(Vintagestory.API.MathTools.BlockPos position)
    {
        try
        {
            return Config.EnableFoodShelvesCompatibility &&
                OfflineNoSpoilFoodShelvesCompatibility.IsFoodShelvesCode(
                    serverApi?.World.BlockAccessor.GetBlock(position)?.Code.ToString());
        }
        catch
        {
            return false;
        }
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

    internal static double CalculateSkippedHours(double offlineHours, float spoilMultiplier, double? maximum)
    {
        if (!double.IsFinite(offlineHours) || offlineHours <= 0) return 0;
        double skipped = offlineHours * (1d - Math.Clamp(spoilMultiplier, 0f, 1f));
        if (maximum is > 0 && double.IsFinite(maximum.Value)) skipped = Math.Min(skipped, maximum.Value);
        return double.IsFinite(skipped) && skipped > 0 ? skipped : 0;
    }

    internal static double CalculateSkippedHoursFromPerishCap(double offlineHours, float spoilMultiplier, double maximumPerishHours)
    {
        if (!double.IsFinite(offlineHours) || offlineHours <= 0) return 0;
        double effectivePerish = offlineHours * Math.Clamp(spoilMultiplier, 0f, 1f);
        if (double.IsFinite(maximumPerishHours) && maximumPerishHours > 0)
            effectivePerish = Math.Min(effectivePerish, maximumPerishHours);
        double skipped = offlineHours - effectivePerish;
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
        internal int SlotIndex { get; set; }
        internal SlotSnapshot? PendingSlot { get; set; }
        internal bool IsExhausted => SlotIndex >= Slots.Count && PendingSlot is null;

        internal void CommitPendingSlot()
        {
            PendingSlot = null;
        }
    }

    private sealed class PlayerInventoryContinuation
    {
        internal PlayerInventoryContinuation(PlayerInventoryJob job)
        {
            Job = job;
        }

        internal PlayerInventoryJob Job { get; }
        internal string PlayerUid => Job.PlayerUid;
        internal int SessionRevision => Job.SessionRevision;
    }

    private readonly record struct AccessPolicyUpdateJob(string PolicyKey);
    private readonly record struct AccessPolicyContinuation(string? AfterContainerKey);
    private readonly record struct AccessEventContinuation(
        string PlayerUid,
        int[] GroupIds,
        string? AfterPolicyKey = null);

    private readonly record struct SlotSnapshot(InventoryBase Inventory, ItemSlot Slot, ItemStack? OriginalStack);
}
