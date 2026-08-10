using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;

namespace VSCNStudio.OfflineNoSpoil;

public sealed class OfflineNoSpoilContainerBehavior : BlockEntityBehavior
{
    private const string OwnerKey = "offlineNoSpoilOwnerUid";
    private const string AppliedOfflineKey = "offlineNoSpoilAppliedOwnerHours";
    private const string VisitorExposureKey = "offlineNoSpoilVisitorExposureHours";
    private readonly HashSet<string> activeViewers = new(StringComparer.Ordinal);
    private OfflineNoSpoilModSystem? modSystem;
    private InventoryBase? inventory;
    private string? ownerUid;
    private double appliedOwnerOfflineHours;
    private double visitorExposureHours;
    private double viewerStartOwnerOfflineHours;
    private bool hasBaseline;
    private bool pending;
    private bool failedClosed;
    private int seenOwnerRevision;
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

        if (string.IsNullOrEmpty(ownerUid)) return;
        modSystem.RegisterOwner(ownerUid, this);
        PlayerSnapshot snapshot = modSystem.GetPlayerSnapshot(ownerUid);
        if (!hasBaseline)
        {
            appliedOwnerOfflineHours = snapshot.TotalOfflineHours;
            visitorExposureHours = 0;
            hasBaseline = true;
            seenOwnerRevision = snapshot.Revision;
            return;
        }

        RequestReconcile();
    }

    public override void ToTreeAttributes(ITreeAttribute tree)
    {
        base.ToTreeAttributes(tree);
        if (!string.IsNullOrEmpty(ownerUid)) tree.SetString(OwnerKey, ownerUid);
        if (hasBaseline)
        {
            tree.SetDouble(AppliedOfflineKey, appliedOwnerOfflineHours);
            tree.SetDouble(VisitorExposureKey, visitorExposureHours);
        }
    }

    public override void FromTreeAttributes(ITreeAttribute tree, IWorldAccessor worldAccessForResolve)
    {
        base.FromTreeAttributes(tree, worldAccessForResolve);
        ownerUid = tree.GetString(OwnerKey, null);
        hasBaseline = tree.HasAttribute(AppliedOfflineKey);
        appliedOwnerOfflineHours = Sanitize(tree.GetDouble(AppliedOfflineKey, 0));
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

    internal void SetOwner(string playerUid)
    {
        if (!IsActive || modSystem is null || string.IsNullOrWhiteSpace(playerUid)) return;
        if (!string.IsNullOrEmpty(ownerUid)) modSystem.UnregisterOwner(ownerUid, this);
        foreach (string viewer in activeViewers) modSystem.UnregisterViewer(viewer, this);
        activeViewers.Clear();

        ownerUid = playerUid;
        PlayerSnapshot snapshot = modSystem.GetPlayerSnapshot(playerUid);
        appliedOwnerOfflineHours = snapshot.TotalOfflineHours;
        visitorExposureHours = 0;
        viewerStartOwnerOfflineHours = snapshot.TotalOfflineHours;
        seenOwnerRevision = snapshot.Revision;
        hasBaseline = true;
        pending = false;
        failedClosed = false;
        modSystem.RegisterOwner(playerUid, this);
        Blockentity.MarkDirty(false);
    }

    internal void RequestReconcile()
    {
        if (!IsActive || failedClosed || modSystem is null || string.IsNullOrEmpty(ownerUid)) return;
        pending = true;
        modSystem.EnqueueContainer(this);
    }

    internal void Reconcile(PerishReconciler reconciler)
    {
        if (!IsActive || failedClosed || modSystem is null || inventory is null || string.IsNullOrEmpty(ownerUid)) return;
        if (inventory.Count > modSystem.Config.MaxSlotsPerContainer)
        {
            FailClosed();
            modSystem.WarnContainerOnce(this,
                $"Inventory has {inventory.Count} slots, above the configured per-container limit of {modSystem.Config.MaxSlotsPerContainer}; perish transitions are frozen");
            return;
        }

        AccumulateViewerExposure();
        PlayerSnapshot snapshot = modSystem.GetPlayerSnapshot(ownerUid);
        double protectedHours = Math.Max(0, snapshot.TotalOfflineHours - appliedOwnerOfflineHours - visitorExposureHours);
        double skippedHours = modSystem.GetContainerSkippedHours(protectedHours);
        bool changed = false;

        foreach (ItemSlot slot in inventory)
        {
            if (slot.Empty) continue;
            changed |= reconciler.ReconcileContainerSlot(slot, skippedHours, this);
        }

        bool stateChanged = Math.Abs(snapshot.TotalOfflineHours - appliedOwnerOfflineHours) > 0.000001 ||
                            visitorExposureHours > 0.000001 || !hasBaseline;
        appliedOwnerOfflineHours = snapshot.TotalOfflineHours;
        visitorExposureHours = 0;
        viewerStartOwnerOfflineHours = snapshot.TotalOfflineHours;
        seenOwnerRevision = snapshot.Revision;
        hasBaseline = true;
        pending = false;

        if (changed || stateChanged) Blockentity.MarkDirty(false);
        if (modSystem.GetPlayerSnapshot(ownerUid).Revision != seenOwnerRevision) RequestReconcile();
    }

    internal void SetProcessingStack(ItemStack stack, float factor)
    {
        processingStack = stack;
        processingFactor = float.IsFinite(factor) ? Math.Clamp(factor, 0f, 1f) : 0f;
    }

    internal void ClearProcessingStack()
    {
        processingStack = null;
        processingFactor = 1f;
    }

    internal void FailClosed()
    {
        failedClosed = true;
        pending = true;
    }

    internal void OnViewerDisconnected(string playerUid)
    {
        RemoveViewer(playerUid);
    }

    private float OnAcquireTransitionSpeed(EnumTransitionType transitionType, ItemStack stack, float currentMultiplier)
    {
        if (transitionType != EnumTransitionType.Perish) return 1f;
        if (ReferenceEquals(stack, processingStack)) return processingFactor;
        if (!IsActive || modSystem is null || string.IsNullOrEmpty(ownerUid)) return 1f;
        if (failedClosed) return 0f;

        PlayerSnapshot owner = modSystem.GetPlayerSnapshot(ownerUid);
        if (pending || owner.Revision != seenOwnerRevision)
        {
            RequestReconcile();
            return 0f;
        }

        if (!owner.IsOffline) return 1f;
        return activeViewers.Any(modSystem.IsPlayerOnline) ? 1f : modSystem.Config.ContainerSpoilMultiplier;
    }

    private void OnInventoryOpened(IPlayer player)
    {
        if (!IsActive || modSystem is null || string.IsNullOrEmpty(ownerUid) || player.PlayerUID == ownerUid) return;
        if (!activeViewers.Add(player.PlayerUID)) return;
        modSystem.RegisterViewer(player.PlayerUID, this);
        if (activeViewers.Count == 1)
            viewerStartOwnerOfflineHours = modSystem.GetPlayerSnapshot(ownerUid).TotalOfflineHours;
        RequestReconcile();
    }

    private void OnInventoryClosed(IPlayer player)
    {
        RemoveViewer(player.PlayerUID);
    }

    private void RemoveViewer(string playerUid)
    {
        if (!activeViewers.Contains(playerUid)) return;
        AccumulateViewerExposure();
        activeViewers.Remove(playerUid);
        modSystem?.UnregisterViewer(playerUid, this);
        if (activeViewers.Count > 0 && modSystem is not null && !string.IsNullOrEmpty(ownerUid))
            viewerStartOwnerOfflineHours = modSystem.GetPlayerSnapshot(ownerUid).TotalOfflineHours;
        RequestReconcile();
    }

    private void AccumulateViewerExposure()
    {
        if (activeViewers.Count == 0 || modSystem is null || string.IsNullOrEmpty(ownerUid)) return;
        double current = modSystem.GetPlayerSnapshot(ownerUid).TotalOfflineHours;
        visitorExposureHours = Sanitize(visitorExposureHours + Math.Max(0, current - viewerStartOwnerOfflineHours));
        viewerStartOwnerOfflineHours = current;
    }

    private void Cleanup()
    {
        if (!IsActive) return;
        AccumulateViewerExposure();
        if (inventory is not null)
        {
            inventory.OnAcquireTransitionSpeed -= OnAcquireTransitionSpeed;
            inventory.OnInventoryOpened -= OnInventoryOpened;
            inventory.OnInventoryClosed -= OnInventoryClosed;
        }

        if (modSystem is not null)
        {
            if (!string.IsNullOrEmpty(ownerUid)) modSystem.UnregisterOwner(ownerUid, this);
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
}
