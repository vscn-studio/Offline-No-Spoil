using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace VSCNStudio.OfflineNoSpoil;

public sealed class OfflineNoSpoilContainerBehavior : BlockEntityBehavior
{
    private const long PolicyValidationIntervalMilliseconds = 5000;
    private const string PolicyKey = "offlineNoSpoilAccessPolicy";
    private const string LastOpenerKey = "offlineNoSpoilLastOpenerUid";
    private const string CrockUsedKey = "offlineNoSpoilCrockUsed";
    private const string ExternalOpenKey = "offlineNoSpoilExternalOpen";
    private const string AppliedProtectedKey = "offlineNoSpoilAppliedProtectedHours";
    private const string VisitorExposureKey = "offlineNoSpoilVisitorExposureHours";
    private const string PolicyEpochKey = "offlineNoSpoilAccessPolicyEpoch";
    private const string ReconcilePreparedKey = "offlineNoSpoilReconcilePrepared";
    private const string ReconcilePolicyEpochKey = "offlineNoSpoilReconcilePolicyEpoch";
    private const string ReconcileProtectedKey = "offlineNoSpoilReconcileProtectedHours";
    private const string ReconcileSkippedKey = "offlineNoSpoilReconcileSkippedHours";
    private const string ReconcileNextSlotKey = "offlineNoSpoilReconcileNextSlot";
    private const string ReconcileInventoryCountKey = "offlineNoSpoilReconcileInventoryCount";
    private const string ReconcileVisitorExposureKey = "offlineNoSpoilReconcileVisitorExposureAtStart";
    private const string ReconcileRestartKey = "offlineNoSpoilReconcileRestartRequested";
    private const string ReconcileChangedKey = "offlineNoSpoilReconcileChanged";
    private const string ReconcileStateChangedKey = "offlineNoSpoilReconcileStateChanged";
    private const string LegacyOwnerKey = "offlineNoSpoilOwnerUid";
    private const string LegacyAppliedOfflineKey = "offlineNoSpoilAppliedOwnerHours";
    private readonly HashSet<string> activeViewers = new(StringComparer.Ordinal);
    private OfflineNoSpoilModSystem? modSystem;
    private InventoryBase? inventory;
    private string? accessPolicyKey;
    private string? lastOpenerUid;
    private double appliedProtectedHours;
    private double visitorExposureHours;
    private double viewerStartProtectedHours;
    private bool hasBaseline;
    private bool pending;
    private bool protectionDisabled;
    private int seenPolicyRevision;
    private long seenPolicyEpoch;
    private bool reconcilePrepared;
    private bool reconcileChanged;
    private bool reconcileRestartRequested;
    private double reconcileVisitorExposureAtStart;
    private int reconcileNextSlot;
    private double reconcileSkippedHours;
    private double reconcileProtectedHours;
    private long reconcilePolicyEpoch;
    private int reconcileInventorySlotCount = -1;
    private bool reconcileStateChanged;
    private long nextPolicyValidationMilliseconds;
    private ItemStack? processingStack;
    private float processingFactor = 1f;
    private bool crockUsed;
    private bool externalOpen;

    public OfflineNoSpoilContainerBehavior(BlockEntity blockEntity) : base(blockEntity)
    {
    }

    internal bool IsActive { get; private set; }
    internal bool IsQueued { get; set; }
    internal bool IsReconcilePending => pending;
    internal int InventorySlotCount => inventory?.Count ?? 0;
    internal int EstimatedSlotCost => inventory is null ? 1 : Math.Max(1, Math.Min(inventory.Count, modSystem?.Config.MaxSlotsPerContainer ?? 1));

    public override void Initialize(ICoreAPI api, JsonObject properties)
    {
        base.Initialize(api, properties);
        if (Blockentity is not BlockEntityContainer container) return;

        if (api.Side == EnumAppSide.Client)
        {
            inventory = container.Inventory;
            IsActive = true;
            return;
        }

        modSystem = api.ModLoader.GetModSystem<OfflineNoSpoilModSystem>();
        if (modSystem is null) return;
        inventory = container.Inventory;
        inventory.OnAcquireTransitionSpeed -= OnAcquireTransitionSpeed;
        inventory.OnAcquireTransitionSpeed += OnAcquireTransitionSpeed;
        if (!IsCrock)
        {
            inventory.OnInventoryOpened -= OnInventoryOpened;
            inventory.OnInventoryOpened += OnInventoryOpened;
            inventory.OnInventoryClosed -= OnInventoryClosed;
            inventory.OnInventoryClosed += OnInventoryClosed;
        }
        IsActive = true;
        modSystem.RegisterLoadedContainer(this);

        if (!modSystem.IsContainerEligible(Block))
        {
            protectionDisabled = true;
            return;
        }

        if (!EnsureCurrentPolicy(out AccessPolicySnapshot snapshot, out _)) return;
        if (!hasBaseline)
        {
            ResetBaseline(snapshot);
            return;
        }

        // A restored transaction is already at a committed cursor.  Enqueue it
        // without treating the load itself as a viewer/policy restart.
        RequestReconcileWithoutRestart();
    }

    public override void ToTreeAttributes(ITreeAttribute tree)
    {
        base.ToTreeAttributes(tree);
        tree.RemoveAttribute(LegacyOwnerKey);
        tree.RemoveAttribute(LegacyAppliedOfflineKey);
        tree.RemoveAttribute(PolicyKey);
        tree.RemoveAttribute(LastOpenerKey);
        tree.RemoveAttribute(CrockUsedKey);
        tree.RemoveAttribute(ExternalOpenKey);
        tree.RemoveAttribute(AppliedProtectedKey);
        tree.RemoveAttribute(VisitorExposureKey);
        tree.RemoveAttribute(PolicyEpochKey);
        tree.RemoveAttribute(ReconcilePreparedKey);
        tree.RemoveAttribute(ReconcilePolicyEpochKey);
        tree.RemoveAttribute(ReconcileProtectedKey);
        tree.RemoveAttribute(ReconcileSkippedKey);
        tree.RemoveAttribute(ReconcileNextSlotKey);
        tree.RemoveAttribute(ReconcileInventoryCountKey);
        tree.RemoveAttribute(ReconcileVisitorExposureKey);
        tree.RemoveAttribute(ReconcileRestartKey);
        tree.RemoveAttribute(ReconcileChangedKey);
        tree.RemoveAttribute(ReconcileStateChangedKey);
        if (!string.IsNullOrEmpty(accessPolicyKey)) tree.SetString(PolicyKey, accessPolicyKey);
        if (!string.IsNullOrEmpty(lastOpenerUid)) tree.SetString(LastOpenerKey, lastOpenerUid);
        if (IsCrock && crockUsed) tree.SetBool(CrockUsedKey, true);
        if (externalOpen) tree.SetBool(ExternalOpenKey, true);
        if (hasBaseline)
        {
            tree.SetDouble(AppliedProtectedKey, appliedProtectedHours);
            tree.SetDouble(VisitorExposureKey, visitorExposureHours);
            if (seenPolicyEpoch > 0) tree.SetLong(PolicyEpochKey, seenPolicyEpoch);
        }
        if (reconcilePrepared)
        {
            tree.SetBool(ReconcilePreparedKey, true);
            tree.SetLong(ReconcilePolicyEpochKey, reconcilePolicyEpoch);
            tree.SetDouble(ReconcileProtectedKey, reconcileProtectedHours);
            tree.SetDouble(ReconcileSkippedKey, reconcileSkippedHours);
            tree.SetInt(ReconcileNextSlotKey, reconcileNextSlot);
            tree.SetInt(ReconcileInventoryCountKey, reconcileInventorySlotCount);
            tree.SetDouble(ReconcileVisitorExposureKey, reconcileVisitorExposureAtStart);
            tree.SetBool(ReconcileRestartKey, reconcileRestartRequested);
            tree.SetBool(ReconcileChangedKey, reconcileChanged);
            tree.SetBool(ReconcileStateChangedKey, reconcileStateChanged);
        }
    }

    public override void FromTreeAttributes(ITreeAttribute tree, IWorldAccessor worldAccessForResolve)
    {
        base.FromTreeAttributes(tree, worldAccessForResolve);
        accessPolicyKey = tree.GetString(PolicyKey, null);
        lastOpenerUid = SanitizePlayerUid(tree.GetString(LastOpenerKey, tree.GetString(LegacyOwnerKey, null)));
        crockUsed = tree.GetBool(CrockUsedKey, false);
        externalOpen = tree.GetBool(ExternalOpenKey, false);
        hasBaseline = tree.HasAttribute(AppliedProtectedKey) || tree.HasAttribute(LegacyAppliedOfflineKey);
        appliedProtectedHours = Sanitize(tree.GetDouble(AppliedProtectedKey, tree.GetDouble(LegacyAppliedOfflineKey, 0)));
        visitorExposureHours = Sanitize(tree.GetDouble(VisitorExposureKey, 0));
        seenPolicyEpoch = tree.HasAttribute(PolicyEpochKey)
            ? Math.Max(0, tree.GetLong(PolicyEpochKey, 0))
            : 0;

        reconcilePrepared = tree.GetBool(ReconcilePreparedKey, false);
        reconcilePolicyEpoch = Math.Max(0, tree.GetLong(ReconcilePolicyEpochKey, 0));
        reconcileProtectedHours = Sanitize(tree.GetDouble(ReconcileProtectedKey, 0));
        reconcileSkippedHours = Sanitize(tree.GetDouble(ReconcileSkippedKey, 0));
        reconcileNextSlot = Math.Max(0, tree.GetInt(ReconcileNextSlotKey, 0));
        reconcileInventorySlotCount = tree.GetInt(ReconcileInventoryCountKey, -1);
        reconcileVisitorExposureAtStart = Sanitize(tree.GetDouble(ReconcileVisitorExposureKey, 0));
        reconcileRestartRequested = tree.GetBool(ReconcileRestartKey, false);
        reconcileChanged = tree.GetBool(ReconcileChangedKey, false);
        reconcileStateChanged = tree.GetBool(ReconcileStateChangedKey, false);
        if (!reconcilePrepared) ClearReconcileState();

        // Earlier versions persisted only the policy key and accumulated hours.
        // They cannot establish that the restored tracker record is the same
        // generation, so initialization must create a fresh baseline.
        if (hasBaseline && seenPolicyEpoch == 0) hasBaseline = false;
    }

    public override void OnBlockRemoved()
    {
        Cleanup(false);
        base.OnBlockRemoved();
    }

    public override void GetBlockInfo(IPlayer forPlayer, StringBuilder dsc)
    {
        base.GetBlockInfo(forPlayer, dsc);
        if (Blockentity.Api?.Side == EnumAppSide.Client && inventory is not null &&
            OfflineNoSpoilTooltipRuntime.TryBuildContainerLine(inventory, out string line))
        {
            // FoodShelves custom GetBlockInfo implementations may reach this
            // behavior through more than one base call. Keep one copy while
            // still appending the status when its own text is absent.
            if (dsc.Length == 0 || !dsc.ToString().Contains(line, StringComparison.Ordinal))
                dsc.AppendLine().Append(line).AppendLine();
        }
    }

    public override void OnBlockUnloaded()
    {
        Cleanup(true);
        base.OnBlockUnloaded();
    }

    internal void RequestReconcile()
    {
        if (!IsActive || protectionDisabled || modSystem is null ||
            !modSystem.IsContainerEligible(Block) || string.IsNullOrEmpty(accessPolicyKey)) return;
        if (reconcilePrepared && !reconcileRestartRequested)
        {
            reconcileRestartRequested = true;
            Blockentity.MarkDirty(false);
        }
        pending = true;
        modSystem.EnqueueContainer(this);
    }

    internal void PrepareCrockUse()
    {
        if (!IsCrock || !IsActive || modSystem is null || protectionDisabled) return;
        if (!EnsureCurrentPolicy(out _, out _)) return;
        pending = true;
        modSystem.ReconcileContainerBeforeUse(this);
    }

    internal void PrepareDirectContainerUse()
    {
        if (IsCrock || !IsActive || modSystem is null || !modSystem.IsContainerEligible(Block)) return;
        if (protectionDisabled) RefreshConfiguration();
        if (protectionDisabled || !EnsureCurrentPolicy(out _, out _)) return;
        pending = true;
        modSystem.ReconcileContainerBeforeUse(this);
    }

    internal void RecordCrockUse(IPlayer player)
    {
        if (!IsCrock || !IsActive || modSystem is null || string.IsNullOrEmpty(player.PlayerUID)) return;
        bool identityChanged = !crockUsed || !string.Equals(lastOpenerUid, player.PlayerUID, StringComparison.Ordinal);
        crockUsed = true;
        lastOpenerUid = player.PlayerUID;
        ClearActiveViewers();

        if (protectionDisabled && modSystem.IsContainerEligible(Block)) RefreshConfiguration();
        if (protectionDisabled)
        {
            if (identityChanged) Blockentity.MarkDirty(false);
            SendCurrentTooltip(player);
            return;
        }

        bool policyChanged = false;
        bool resolved = EnsureCurrentPolicy(out AccessPolicySnapshot snapshot, out policyChanged);
        if (resolved && !policyChanged) ResetBaseline(snapshot);
        if (identityChanged && !policyChanged) Blockentity.MarkDirty(false);
        SendTooltip(player, snapshot, resolved);
    }

    internal void RecordDirectContainerUse(IPlayer player)
    {
        if (IsCrock || !IsActive || modSystem is null || string.IsNullOrEmpty(player.PlayerUID) ||
            !modSystem.IsContainerEligible(Block)) return;

        bool identityChanged = !string.Equals(lastOpenerUid, player.PlayerUID, StringComparison.Ordinal);
        lastOpenerUid = player.PlayerUID;
        if (protectionDisabled) RefreshConfiguration();
        if (protectionDisabled)
        {
            if (identityChanged) Blockentity.MarkDirty(false);
            SendCurrentTooltip(player);
            return;
        }

        bool resolved = EnsureCurrentPolicy(out AccessPolicySnapshot snapshot, out bool policyChanged);
        if (resolved && !policyChanged) ResetBaseline(snapshot);
        if (identityChanged && !policyChanged) Blockentity.MarkDirty(false);
        SendTooltip(player, snapshot, resolved);
    }

    internal void SetExternalOpenState(bool isOpen)
    {
        if (IsCrock || !IsActive || modSystem is null || externalOpen == isOpen) return;

        AccessPolicySnapshot snapshot = default;
        bool hasSnapshot = !protectionDisabled && TryGetSnapshot(out snapshot);
        if (hasSnapshot && HasActiveExposure) AccumulateViewerExposure(snapshot);

        externalOpen = isOpen;
        if (isOpen)
        {
            if (hasSnapshot && !HasOnlineViewer) viewerStartProtectedHours = snapshot.TotalProtectedHours;
        }
        else
        {
            if (hasSnapshot && HasOnlineViewer) viewerStartProtectedHours = snapshot.TotalProtectedHours;
            RequestReconcile();
        }
        Blockentity.MarkDirty(false);
    }

    internal void SendCurrentTooltip(IPlayer player)
    {
        if (modSystem is null || player is not IServerPlayer) return;
        AccessPolicySnapshot snapshot = default;
        bool available = !protectionDisabled && EnsureCurrentPolicy(out snapshot, out _);
        SendTooltip(player, snapshot, available);
    }

    internal void MoveTransitionHandlerLast()
    {
        if (inventory is null) return;
        inventory.OnAcquireTransitionSpeed -= OnAcquireTransitionSpeed;
        inventory.OnAcquireTransitionSpeed += OnAcquireTransitionSpeed;
    }

    internal ContainerReconcileResult Reconcile(PerishReconciler reconciler, int availableWork)
    {
        if (!IsActive || protectionDisabled || modSystem is null ||
            !modSystem.IsContainerEligible(Block) || inventory is null)
            return ContainerReconcileResult.Completed(0, 0);
        if (availableWork <= 0) return ContainerReconcileResult.Pending(0, 0);

        if (reconcilePrepared)
        {
            if (!TryGetSnapshot(out AccessPolicySnapshot snapshot) || !CanResumeReconcile(snapshot))
            {
                if (!EnsureCurrentPolicy(out snapshot, out _)) return ContainerReconcileResult.Completed(0, 0);
                ResetBaseline(snapshot);
                // The persisted transaction no longer matches this container's
                // policy generation or shape.  Drop it and start a fresh,
                // zero-watermark transaction against the current snapshot.
                BeginReconcile(snapshot);
            }
        }
        else
        {
            if (!EnsureCurrentPolicy(out AccessPolicySnapshot snapshot, out _)) return ContainerReconcileResult.Completed(0, 0);
            BeginReconcile(snapshot);
        }

        if (inventory.Count > modSystem.Config.MaxSlotsPerContainer)
        {
            DisableProtection();
            modSystem.WarnContainerOnce(this,
                $"Inventory has {inventory.Count} slots, above the configured per-container limit of {modSystem.Config.MaxSlotsPerContainer}; it will use normal perish rates");
            return ContainerReconcileResult.Completed(0, 0);
        }

        int usedWork = 0;
        int processedSlots = 0;
        while (reconcileNextSlot < inventory.Count)
        {
            ItemSlot slot = inventory[reconcileNextSlot];
            int slotWork = Math.Max(1, reconciler.EstimateSlotWork(slot.Itemstack));
            if (usedWork > 0 && slotWork > availableWork - usedWork) break;
            if (usedWork == 0 && slotWork > availableWork) return ContainerReconcileResult.Pending(0, 0);

            usedWork += slotWork;
            processedSlots++;
            if (!slot.Empty)
                reconcileChanged |= reconciler.ReconcileContainerSlot(slot, reconcileSkippedHours, this);
            // Commit only after this slot has completed successfully so a
            // reload resumes at the first uncommitted slot.
            reconcileNextSlot++;
            Blockentity.MarkDirty(false);
        }

        if (reconcileNextSlot < inventory.Count) return ContainerReconcileResult.Pending(usedWork, processedSlots);

        CompleteReconcile();
        return ContainerReconcileResult.Completed(usedWork, processedSlots);
    }

    private void BeginReconcile(AccessPolicySnapshot snapshot)
    {
        AccumulateViewerExposure(snapshot);
        double protectedHours = Math.Max(0, snapshot.TotalProtectedHours - appliedProtectedHours - visitorExposureHours);
        reconcileSkippedHours = modSystem!.GetContainerSkippedHours(protectedHours);
        reconcileProtectedHours = snapshot.TotalProtectedHours;
        reconcileStateChanged = Math.Abs(snapshot.TotalProtectedHours - appliedProtectedHours) > 0.000001 ||
                               visitorExposureHours > 0.000001 || !hasBaseline;
        reconcileNextSlot = 0;
        reconcileChanged = false;
        reconcileRestartRequested = false;
        reconcileVisitorExposureAtStart = visitorExposureHours;
        reconcilePolicyEpoch = snapshot.Epoch;
        reconcileInventorySlotCount = inventory?.Count ?? -1;
        reconcilePrepared = true;
        pending = true;
        Blockentity.MarkDirty(false);
    }

    private void CompleteReconcile()
    {
        appliedProtectedHours = reconcileProtectedHours;
        visitorExposureHours = reconcileRestartRequested
            ? Math.Max(0, visitorExposureHours - reconcileVisitorExposureAtStart)
            : 0;
        viewerStartProtectedHours = reconcileProtectedHours;
        if (TryGetSnapshot(out AccessPolicySnapshot snapshot))
        {
            seenPolicyRevision = snapshot.Revision;
            seenPolicyEpoch = snapshot.Epoch;
        }
        hasBaseline = true;
        pending = false;
        reconcilePrepared = false;
        reconcileNextSlot = 0;
        reconcileSkippedHours = 0;
        reconcileProtectedHours = 0;
        reconcilePolicyEpoch = 0;
        reconcileInventorySlotCount = -1;

        if (reconcileChanged || reconcileStateChanged) Blockentity.MarkDirty(false);
        reconcileChanged = false;
        reconcileStateChanged = false;
        reconcileRestartRequested = false;
        reconcileVisitorExposureAtStart = 0;
        if (modSystem is not null && !string.IsNullOrEmpty(accessPolicyKey) &&
            modSystem.TryGetAccessPolicySnapshot(accessPolicyKey, out AccessPolicySnapshot current) &&
            (current.Revision != seenPolicyRevision || current.Epoch != seenPolicyEpoch))
            RequestReconcile();
    }

    internal void SetProcessingStack(ItemStack stack, float factor)
    {
        processingStack = stack;
        processingFactor = float.IsFinite(factor) ? Math.Clamp(factor, 0f, 1f) : 1f;
    }

    internal void ClearProcessingStack()
    {
        processingStack = null;
        processingFactor = 1f;
    }

    internal void DisableProtection()
    {
        protectionDisabled = true;
        pending = false;
        reconcilePrepared = false;
        reconcileRestartRequested = false;
        reconcileChanged = false;
        reconcileStateChanged = false;
        reconcileNextSlot = 0;
        reconcileSkippedHours = 0;
        reconcileProtectedHours = 0;
        reconcileVisitorExposureAtStart = 0;
        reconcilePolicyEpoch = 0;
        reconcileInventorySlotCount = -1;
        Blockentity.MarkDirty(false);
    }

    internal void OnViewerDisconnected(string playerUid)
    {
        RemoveViewer(playerUid);
    }

    internal void RefreshTooltip(IServerPlayer player)
    {
        if (modSystem is null) return;
        if (protectionDisabled)
        {
            SendTooltip(player, default, false);
            return;
        }

        if (EnsureCurrentPolicy(out AccessPolicySnapshot snapshot, out _))
            SendTooltip(player, snapshot, true);
        else
            SendTooltip(player, default, false);
    }

    private float OnAcquireTransitionSpeed(EnumTransitionType transitionType, ItemStack stack, float currentMultiplier)
    {
        try
        {
            if (transitionType != EnumTransitionType.Perish) return 1f;
            if (ReferenceEquals(stack, processingStack)) return processingFactor;
            if (!IsActive || protectionDisabled || modSystem is null ||
                !modSystem.IsContainerEligible(Block)) return 1f;

            if (IsCrock && !CrockUseRules.ShouldHaveProtectionPolicy(crockUsed, ((BlockEntityCrock)Blockentity).Sealed))
                return 1f;

            AccessPolicySnapshot snapshot;
            if (Environment.TickCount64 >= nextPolicyValidationMilliseconds)
            {
                if (!EnsureCurrentPolicy(out snapshot, out bool policyChanged)) return 1f;
                if (policyChanged) return 1f;
            }
            else if (!TryGetSnapshot(out snapshot))
            {
                return 1f;
            }

            if (pending || snapshot.Revision != seenPolicyRevision || snapshot.Epoch != seenPolicyEpoch)
            {
                RequestReconcile();
                return protectionDisabled ? 1f : GetLivePerishMultiplier(snapshot);
            }

            return GetLivePerishMultiplier(snapshot);
        }
        catch (Exception exception)
        {
            DisableProtection();
            modSystem?.WarnContainerOnce(this, "Container transition check failed; it will use normal perish rates", exception);
            return 1f;
        }
    }

    private void OnInventoryOpened(IPlayer player)
    {
        if (!IsActive || modSystem is null || string.IsNullOrEmpty(player.PlayerUID)) return;
        if (protectionDisabled && modSystem.IsContainerEligible(Block))
            RefreshConfiguration();
        if (protectionDisabled) return;
        if (!string.Equals(lastOpenerUid, player.PlayerUID, StringComparison.Ordinal))
        {
            lastOpenerUid = player.PlayerUID;
            Blockentity.MarkDirty(false);
        }

        if (!EnsureCurrentPolicy(out AccessPolicySnapshot snapshot, out _))
        {
            if (player is IServerPlayer failedServerPlayer)
                SendTooltip(failedServerPlayer, default, false);
            return;
        }
        bool wasExposed = HasActiveExposure;
        if (activeViewers.Add(player.PlayerUID))
        {
            modSystem.RegisterViewer(player.PlayerUID, this);
            if (!wasExposed)
                viewerStartProtectedHours = snapshot.TotalProtectedHours;
            RequestReconcile();
        }
        if (player is IServerPlayer serverPlayer) SendTooltip(serverPlayer, snapshot, true);
    }

    private void OnInventoryClosed(IPlayer player)
    {
        RemoveViewer(player.PlayerUID);
        if (player is IServerPlayer serverPlayer && modSystem is not null)
        {
            if (TryGetSnapshot(out AccessPolicySnapshot snapshot))
                SendTooltip(serverPlayer, snapshot, true);
            else
                modSystem.ClearContainerTooltipState(serverPlayer, Pos, inventory?.InventoryID ?? string.Empty);
        }
    }

    private void RemoveViewer(string playerUid)
    {
        if (!activeViewers.Contains(playerUid)) return;
        if (TryGetSnapshot(out AccessPolicySnapshot snapshot)) AccumulateViewerExposure(snapshot);
        activeViewers.Remove(playerUid);
        modSystem?.UnregisterViewer(playerUid, this);
        if (HasActiveExposure && TryGetSnapshot(out snapshot))
            viewerStartProtectedHours = snapshot.TotalProtectedHours;
        RequestReconcile();
    }

    private void AccumulateViewerExposure(AccessPolicySnapshot snapshot)
    {
        if (!HasActiveExposure) return;
        visitorExposureHours = Sanitize(
            visitorExposureHours + Math.Max(0, snapshot.TotalProtectedHours - viewerStartProtectedHours));
        viewerStartProtectedHours = snapshot.TotalProtectedHours;
    }

    private bool EnsureCurrentPolicy(out AccessPolicySnapshot snapshot, out bool policyChanged)
    {
        snapshot = default;
        policyChanged = false;
        nextPolicyValidationMilliseconds = Environment.TickCount64 + PolicyValidationIntervalMilliseconds;
        if (modSystem is null ||
            !(IsCrock
                ? modSystem.TryResolveCrockPolicy(Pos, lastOpenerUid, crockUsed, ((BlockEntityCrock)Blockentity).Sealed, out ContainerAccessPolicy? policy, out AccessPolicySnapshot current)
                : modSystem.TryResolveContainerPolicy(Pos, lastOpenerUid, out policy, out current)))
        {
            bool hadPolicy = !string.IsNullOrEmpty(accessPolicyKey) || hasBaseline;
            ClearPolicy();
            if (hadPolicy) Blockentity.MarkDirty(false);
            policyChanged = hadPolicy;
            return false;
        }

        if (!string.Equals(accessPolicyKey, policy!.Key, StringComparison.Ordinal) ||
            (hasBaseline && current.Epoch != seenPolicyEpoch))
        {
            policyChanged = true;
            ClearPolicy();
            accessPolicyKey = policy.Key;
            modSystem.RegisterAccessPolicy(accessPolicyKey, this);
            ResetBaseline(current);
            Blockentity.MarkDirty(false);
        }
        else
        {
            modSystem.RegisterAccessPolicy(accessPolicyKey!, this);
        }

        snapshot = current;
        return true;
    }

    internal void RefreshConfiguration()
    {
        if (!IsActive || modSystem is null || Blockentity.Api?.Side != EnumAppSide.Server) return;

        if (!modSystem.IsContainerEligible(Block))
        {
            ClearPolicy();
            protectionDisabled = true;
            pending = false;
            Blockentity.MarkDirty(false);
            return;
        }

        protectionDisabled = false;
        if (!EnsureCurrentPolicy(out AccessPolicySnapshot snapshot, out _))
        {
            if (IsCrock && !CrockUseRules.ShouldHaveProtectionPolicy(crockUsed, ((BlockEntityCrock)Blockentity).Sealed))
                return;
            protectionDisabled = true;
            return;
        }

        RequestReconcile();
    }

    private bool TryGetSnapshot(out AccessPolicySnapshot snapshot)
    {
        snapshot = default;
        return modSystem is not null && !string.IsNullOrEmpty(accessPolicyKey) &&
               modSystem.TryGetAccessPolicySnapshot(accessPolicyKey, out snapshot);
    }

    private void ResetBaseline(AccessPolicySnapshot snapshot)
    {
        appliedProtectedHours = snapshot.TotalProtectedHours;
        visitorExposureHours = 0;
        viewerStartProtectedHours = snapshot.TotalProtectedHours;
        seenPolicyRevision = snapshot.Revision;
        seenPolicyEpoch = snapshot.Epoch;
        hasBaseline = true;
        pending = false;
        protectionDisabled = false;
        reconcilePrepared = false;
        reconcileChanged = false;
        reconcileRestartRequested = false;
        reconcileVisitorExposureAtStart = 0;
        reconcileNextSlot = 0;
        reconcileSkippedHours = 0;
        reconcileProtectedHours = 0;
        reconcileStateChanged = false;
        reconcilePolicyEpoch = 0;
        reconcileInventorySlotCount = -1;
    }

    private void ClearPolicy()
    {
        if (modSystem is not null && !string.IsNullOrEmpty(accessPolicyKey))
            modSystem.UnregisterAccessPolicy(accessPolicyKey, this);
        accessPolicyKey = null;
        hasBaseline = false;
        seenPolicyEpoch = 0;
        pending = false;
        reconcilePrepared = false;
        reconcileChanged = false;
        reconcileRestartRequested = false;
        reconcileVisitorExposureAtStart = 0;
        visitorExposureHours = 0;
        reconcileNextSlot = 0;
        reconcileSkippedHours = 0;
        reconcileProtectedHours = 0;
        reconcileStateChanged = false;
        reconcilePolicyEpoch = 0;
        reconcileInventorySlotCount = -1;
    }

    private void Cleanup(bool preserveReconcile)
    {
        if (!IsActive) return;
        double exposureBefore = visitorExposureHours;
        if (TryGetSnapshot(out AccessPolicySnapshot snapshot)) AccumulateViewerExposure(snapshot);
        if (preserveReconcile && reconcilePrepared && visitorExposureHours > exposureBefore + 0.000001)
            reconcileRestartRequested = true;
        if (preserveReconcile) AbortReconcileForUnload();
        else ClearReconcileState();
        if (inventory is not null)
        {
            inventory.OnAcquireTransitionSpeed -= OnAcquireTransitionSpeed;
            inventory.OnInventoryOpened -= OnInventoryOpened;
            inventory.OnInventoryClosed -= OnInventoryClosed;
        }

        if (modSystem is not null)
        {
            if (!string.IsNullOrEmpty(accessPolicyKey)) modSystem.UnregisterAccessPolicy(accessPolicyKey, this);
            foreach (string viewer in activeViewers) modSystem.UnregisterViewer(viewer, this);
            modSystem.UnregisterLoadedContainer(this);
        }

        activeViewers.Clear();
        IsActive = false;
        pending = false;
        processingStack = null;
        if (preserveReconcile && (reconcilePrepared || visitorExposureHours > exposureBefore + 0.000001))
            Blockentity.MarkDirty(false);
    }

    private void AbortReconcileForUnload()
    {
        if (!reconcilePrepared) return;

        // Keep transaction fields intact; the next load validates the policy
        // epoch and slot count before resuming at the committed cursor.
        pending = false;
        Blockentity.MarkDirty(false);
    }

    private void RequestReconcileWithoutRestart()
    {
        if (!IsActive || protectionDisabled || modSystem is null || string.IsNullOrEmpty(accessPolicyKey)) return;
        pending = true;
        modSystem.EnqueueContainer(this);
    }

    private bool CanResumeReconcile(AccessPolicySnapshot snapshot)
    {
        return reconcilePrepared && reconcilePolicyEpoch > 0 && reconcilePolicyEpoch == snapshot.Epoch &&
               reconcileInventorySlotCount >= 0 && inventory is not null &&
               reconcileInventorySlotCount == inventory.Count && reconcileNextSlot >= 0 &&
               reconcileNextSlot <= inventory.Count && double.IsFinite(reconcileProtectedHours) &&
               reconcileProtectedHours >= appliedProtectedHours &&
               reconcileProtectedHours <= snapshot.TotalProtectedHours + 0.000001 &&
               double.IsFinite(reconcileSkippedHours) &&
               reconcileSkippedHours >= 0 && double.IsFinite(reconcileVisitorExposureAtStart) &&
               reconcileVisitorExposureAtStart >= 0;
    }

    private void ClearReconcileState()
    {
        reconcilePrepared = false;
        reconcileChanged = false;
        reconcileRestartRequested = false;
        reconcileStateChanged = false;
        reconcileVisitorExposureAtStart = 0;
        reconcileNextSlot = 0;
        reconcileSkippedHours = 0;
        reconcileProtectedHours = 0;
        reconcilePolicyEpoch = 0;
        reconcileInventorySlotCount = -1;
    }

    private void ClearRestoredReconcileState()
    {
        ClearReconcileState();
    }

    private static double Sanitize(double value)
    {
        return double.IsFinite(value) && value >= 0 ? value : 0;
    }

    private static string? SanitizePlayerUid(string? playerUid)
    {
        return !string.IsNullOrWhiteSpace(playerUid) && playerUid.Length <= 256 ? playerUid : null;
    }

    private float GetLivePerishMultiplier(AccessPolicySnapshot snapshot)
    {
        if (!snapshot.IsProtected || modSystem is null) return 1f;
        return externalOpen || HasOnlineViewer ? 1f : modSystem.Config.ContainerSpoilMultiplier;
    }

    private bool HasOnlineViewer => modSystem is not null && activeViewers.Any(modSystem.IsPlayerOnline);

    private bool HasActiveExposure => externalOpen || activeViewers.Count > 0;

    private void SendTooltip(IPlayer player, AccessPolicySnapshot snapshot, bool protectionAvailable)
    {
        if (modSystem is null || player is not IServerPlayer serverPlayer) return;
        modSystem.SendContainerTooltipState(
            serverPlayer,
            Pos,
            inventory?.InventoryID ?? string.Empty,
            snapshot,
            protectionAvailable,
            IsCrock,
            modSystem.ResolvePlayerName(lastOpenerUid),
            snapshot.IsProtected && !externalOpen && !HasOnlineViewer);
    }

    private bool IsCrock => Blockentity is BlockEntityCrock;

    private void ClearActiveViewers()
    {
        if (activeViewers.Count == 0) return;
        foreach (string viewer in activeViewers) modSystem?.UnregisterViewer(viewer, this);
        activeViewers.Clear();
        visitorExposureHours = 0;
    }
}

internal readonly record struct ContainerReconcileResult(int WorkUsed, int SlotsProcessed, bool IsComplete)
{
    internal static ContainerReconcileResult Pending(int workUsed, int slotsProcessed) => new(workUsed, slotsProcessed, false);
    internal static ContainerReconcileResult Completed(int workUsed, int slotsProcessed) => new(workUsed, slotsProcessed, true);
}
