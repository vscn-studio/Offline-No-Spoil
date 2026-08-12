using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;

namespace VSCNStudio.OfflineNoSpoil;

public sealed class OfflineNoSpoilContainerBehavior : BlockEntityBehavior
{
    private const long PolicyValidationIntervalMilliseconds = 5000;
    private const string PolicyKey = "offlineNoSpoilAccessPolicy";
    private const string LastOpenerKey = "offlineNoSpoilLastOpenerUid";
    private const string AppliedProtectedKey = "offlineNoSpoilAppliedProtectedHours";
    private const string VisitorExposureKey = "offlineNoSpoilVisitorExposureHours";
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
    private long nextPolicyValidationMilliseconds;
    private ItemStack? processingStack;
    private float processingFactor = 1f;

    public OfflineNoSpoilContainerBehavior(BlockEntity blockEntity) : base(blockEntity)
    {
    }

    internal bool IsActive { get; private set; }
    internal bool IsQueued { get; set; }
    internal int EstimatedSlotCost => inventory is null ? 1 : Math.Max(1, Math.Min(inventory.Count, modSystem?.Config.MaxSlotsPerContainer ?? 1));

    public override void Initialize(ICoreAPI api, JsonObject properties)
    {
        base.Initialize(api, properties);
        if (api.Side != EnumAppSide.Server || Blockentity is not BlockEntityContainer container) return;

        modSystem = api.ModLoader.GetModSystem<OfflineNoSpoilModSystem>();
        if (modSystem is null || !modSystem.IsContainerEligible(Block.Code.ToString())) return;
        inventory = container.Inventory;
        inventory.OnAcquireTransitionSpeed -= OnAcquireTransitionSpeed;
        inventory.OnAcquireTransitionSpeed += OnAcquireTransitionSpeed;
        inventory.OnInventoryOpened -= OnInventoryOpened;
        inventory.OnInventoryOpened += OnInventoryOpened;
        inventory.OnInventoryClosed -= OnInventoryClosed;
        inventory.OnInventoryClosed += OnInventoryClosed;
        IsActive = true;

        if (!EnsureCurrentPolicy(out AccessPolicySnapshot snapshot, out _)) return;
        if (!hasBaseline)
        {
            ResetBaseline(snapshot);
            return;
        }

        RequestReconcile();
    }

    public override void ToTreeAttributes(ITreeAttribute tree)
    {
        base.ToTreeAttributes(tree);
        tree.RemoveAttribute(LegacyOwnerKey);
        tree.RemoveAttribute(LegacyAppliedOfflineKey);
        tree.RemoveAttribute(PolicyKey);
        tree.RemoveAttribute(LastOpenerKey);
        tree.RemoveAttribute(AppliedProtectedKey);
        tree.RemoveAttribute(VisitorExposureKey);
        if (!string.IsNullOrEmpty(accessPolicyKey)) tree.SetString(PolicyKey, accessPolicyKey);
        if (!string.IsNullOrEmpty(lastOpenerUid)) tree.SetString(LastOpenerKey, lastOpenerUid);
        if (hasBaseline)
        {
            tree.SetDouble(AppliedProtectedKey, appliedProtectedHours);
            tree.SetDouble(VisitorExposureKey, visitorExposureHours);
        }
    }

    public override void FromTreeAttributes(ITreeAttribute tree, IWorldAccessor worldAccessForResolve)
    {
        base.FromTreeAttributes(tree, worldAccessForResolve);
        accessPolicyKey = tree.GetString(PolicyKey, null);
        lastOpenerUid = SanitizePlayerUid(tree.GetString(LastOpenerKey, tree.GetString(LegacyOwnerKey, null)));
        hasBaseline = tree.HasAttribute(AppliedProtectedKey) || tree.HasAttribute(LegacyAppliedOfflineKey);
        appliedProtectedHours = Sanitize(tree.GetDouble(AppliedProtectedKey, tree.GetDouble(LegacyAppliedOfflineKey, 0)));
        visitorExposureHours = Sanitize(tree.GetDouble(VisitorExposureKey, 0));
    }

    public override void OnBlockRemoved()
    {
        Cleanup();
        base.OnBlockRemoved();
    }

    public override void OnBlockUnloaded()
    {
        Cleanup();
        base.OnBlockUnloaded();
    }

    internal void RequestReconcile()
    {
        if (!IsActive || protectionDisabled || modSystem is null || string.IsNullOrEmpty(accessPolicyKey)) return;
        pending = true;
        modSystem.EnqueueContainer(this);
    }

    internal void Reconcile(PerishReconciler reconciler)
    {
        if (!IsActive || protectionDisabled || modSystem is null || inventory is null) return;
        if (!EnsureCurrentPolicy(out AccessPolicySnapshot snapshot, out _)) return;
        if (inventory.Count > modSystem.Config.MaxSlotsPerContainer)
        {
            DisableProtection();
            modSystem.WarnContainerOnce(this,
                $"Inventory has {inventory.Count} slots, above the configured per-container limit of {modSystem.Config.MaxSlotsPerContainer}; it will use normal perish rates");
            return;
        }

        AccumulateViewerExposure(snapshot);
        double protectedHours = Math.Max(0, snapshot.TotalProtectedHours - appliedProtectedHours - visitorExposureHours);
        double skippedHours = modSystem.GetContainerSkippedHours(protectedHours);
        bool changed = false;

        foreach (ItemSlot slot in inventory)
        {
            if (slot.Empty) continue;
            changed |= reconciler.ReconcileContainerSlot(slot, skippedHours, this);
        }

        bool stateChanged = Math.Abs(snapshot.TotalProtectedHours - appliedProtectedHours) > 0.000001 ||
                            visitorExposureHours > 0.000001 || !hasBaseline;
        appliedProtectedHours = snapshot.TotalProtectedHours;
        visitorExposureHours = 0;
        viewerStartProtectedHours = snapshot.TotalProtectedHours;
        seenPolicyRevision = snapshot.Revision;
        hasBaseline = true;
        pending = false;

        if (changed || stateChanged) Blockentity.MarkDirty(false);
        if (modSystem.TryGetAccessPolicySnapshot(accessPolicyKey!, out AccessPolicySnapshot current) &&
            current.Revision != seenPolicyRevision)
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
    }

    internal void OnViewerDisconnected(string playerUid)
    {
        RemoveViewer(playerUid);
    }

    private float OnAcquireTransitionSpeed(EnumTransitionType transitionType, ItemStack stack, float currentMultiplier)
    {
        try
        {
            if (transitionType != EnumTransitionType.Perish) return 1f;
            if (ReferenceEquals(stack, processingStack)) return processingFactor;
            if (!IsActive || protectionDisabled || modSystem is null) return 1f;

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

            if (pending || snapshot.Revision != seenPolicyRevision)
            {
                RequestReconcile();
                return protectionDisabled ? 1f : 0f;
            }

            if (!snapshot.IsProtected) return 1f;
            return activeViewers.Any(modSystem.IsPlayerOnline) ? 1f : modSystem.Config.ContainerSpoilMultiplier;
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
        if (!IsActive || protectionDisabled || modSystem is null || string.IsNullOrEmpty(player.PlayerUID)) return;
        if (!string.Equals(lastOpenerUid, player.PlayerUID, StringComparison.Ordinal))
        {
            lastOpenerUid = player.PlayerUID;
            Blockentity.MarkDirty(false);
        }

        if (!EnsureCurrentPolicy(out AccessPolicySnapshot snapshot, out _)) return;
        if (!activeViewers.Add(player.PlayerUID)) return;
        modSystem.RegisterViewer(player.PlayerUID, this);
        if (activeViewers.Count == 1)
            viewerStartProtectedHours = snapshot.TotalProtectedHours;
        RequestReconcile();
    }

    private void OnInventoryClosed(IPlayer player)
    {
        RemoveViewer(player.PlayerUID);
    }

    private void RemoveViewer(string playerUid)
    {
        if (!activeViewers.Contains(playerUid)) return;
        if (TryGetSnapshot(out AccessPolicySnapshot snapshot)) AccumulateViewerExposure(snapshot);
        activeViewers.Remove(playerUid);
        modSystem?.UnregisterViewer(playerUid, this);
        if (activeViewers.Count > 0 && TryGetSnapshot(out snapshot))
            viewerStartProtectedHours = snapshot.TotalProtectedHours;
        RequestReconcile();
    }

    private void AccumulateViewerExposure(AccessPolicySnapshot snapshot)
    {
        if (activeViewers.Count == 0) return;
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
            !modSystem.TryResolveContainerPolicy(Pos, lastOpenerUid, out ContainerAccessPolicy? policy, out AccessPolicySnapshot current))
        {
            bool hadPolicy = !string.IsNullOrEmpty(accessPolicyKey) || hasBaseline;
            ClearPolicy();
            if (hadPolicy) Blockentity.MarkDirty(false);
            policyChanged = hadPolicy;
            return false;
        }

        if (!string.Equals(accessPolicyKey, policy!.Key, StringComparison.Ordinal))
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
        hasBaseline = true;
        pending = false;
        protectionDisabled = false;
    }

    private void ClearPolicy()
    {
        if (modSystem is not null && !string.IsNullOrEmpty(accessPolicyKey))
            modSystem.UnregisterAccessPolicy(accessPolicyKey, this);
        accessPolicyKey = null;
        hasBaseline = false;
        pending = false;
        visitorExposureHours = 0;
    }

    private void Cleanup()
    {
        if (!IsActive) return;
        if (TryGetSnapshot(out AccessPolicySnapshot snapshot)) AccumulateViewerExposure(snapshot);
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
        }

        activeViewers.Clear();
        IsActive = false;
        pending = false;
        processingStack = null;
    }

    private static double Sanitize(double value)
    {
        return double.IsFinite(value) && value >= 0 ? value : 0;
    }

    private static string? SanitizePlayerUid(string? playerUid)
    {
        return !string.IsNullOrWhiteSpace(playerUid) && playerUid.Length <= 256 ? playerUid : null;
    }
}
