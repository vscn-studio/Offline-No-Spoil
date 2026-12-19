using System;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;

namespace VSCNStudio.OfflineNoSpoil;

internal sealed class PerishReconciler
{
    private readonly ICoreAPI api;
    private readonly OfflineNoSpoilConfig config;
    private readonly InventoryGeneric scratchInventory;
    private ItemStack? scratchStack;
    private float scratchFactor = 1f;
    private ItemStack? playerStack;
    private float playerFactor = 1f;

    internal PerishReconciler(ICoreAPI api, OfflineNoSpoilConfig config)
    {
        this.api = api;
        this.config = config;
        scratchInventory = new InventoryGeneric(1, "offlinenospoil-scratch", api);
        scratchInventory.OnAcquireTransitionSpeed += ScratchTransitionFactor;
    }

    internal bool ReconcilePlayerSlot(ItemSlot slot, InventoryBase inventory, double skippedHours)
    {
        return ReconcileRootSlot(slot, skippedHours, (stack, factor) =>
        {
            playerStack = stack;
            playerFactor = factor;
            inventory.OnAcquireTransitionSpeed += PlayerTransitionFactor;
            try
            {
                slot.MarkDirty();
            }
            finally
            {
                inventory.OnAcquireTransitionSpeed -= PlayerTransitionFactor;
                playerStack = null;
                playerFactor = 1f;
            }
        });
    }

    internal bool ReconcileContainerSlot(
        ItemSlot slot,
        double skippedHours,
        OfflineNoSpoilContainerBehavior behavior)
    {
        return ReconcileRootSlot(slot, skippedHours, (stack, factor) =>
        {
            behavior.SetProcessingStack(stack, factor);
            try
            {
                slot.MarkDirty();
            }
            finally
            {
                behavior.ClearProcessingStack();
            }
        });
    }

    /// <summary>
    /// Returns a bounded approximation of the work required to update one root slot.
    /// The same nested-stack limit is used by reconciliation, so a single slot can
    /// never consume more work units than this estimate.
    /// </summary>
    internal int EstimateSlotWork(ItemStack? stack)
    {
        if (stack?.Collectible is null) return 1;

        int remainingNested = config.MaxNestedStacksPerSlot;
        return CountStackWork(stack, 0, ref remainingNested);
    }

    internal static float ComputePerishFactor(double lastUpdatedHours, double now, double skippedHours)
    {
        if (!double.IsFinite(lastUpdatedHours) || !double.IsFinite(now) || !double.IsFinite(skippedHours)) return 1f;
        double elapsed = now - lastUpdatedHours;
        if (elapsed <= 0.000001 || skippedHours <= 0) return 1f;
        double protectedPart = Math.Min(elapsed, skippedHours);
        return (float)Math.Clamp(1d - protectedPart / elapsed, 0d, 1d);
    }

    private bool ReconcileRootSlot(ItemSlot slot, double skippedHours, Action<ItemStack, float> markDirty)
    {
        ItemStack? stack = slot.Itemstack;
        if (stack?.Collectible is null) return false;

        int remainingNested = config.MaxNestedStacksPerSlot;
        bool nestedChanged = ReconcileContents(stack, skippedHours, 0, ref remainingNested);
        bool rootPerishable = IsPerishable(stack);
        if (!rootPerishable && !nestedChanged) return false;

        float factor = rootPerishable ? GetFactor(stack, skippedHours) : 1f;
        markDirty(stack, factor);
        return true;
    }

    private bool ReconcileContents(ItemStack parent, double skippedHours, int depth, ref int remaining)
    {
        if (depth >= config.MaxNestedDepth || remaining <= 0) return false;
        ITreeAttribute? contents = parent.Attributes?.GetTreeAttribute("contents");
        if (contents is null) return false;

        bool changed = false;
        foreach (ItemstackAttribute attribute in contents.Values.OfType<ItemstackAttribute>())
        {
            if (remaining-- <= 0) break;
            ItemStack? nested = attribute.value;
            if (nested?.Collectible is null) continue;

            changed |= ReconcileContents(nested, skippedHours, depth + 1, ref remaining);
            if (!IsPerishable(nested)) continue;

            scratchStack = nested;
            scratchFactor = GetFactor(nested, skippedHours);
            scratchInventory[0].Itemstack = nested;
            try
            {
                nested.Collectible.UpdateAndGetTransitionStates(api.World, scratchInventory[0]);
                attribute.value = scratchInventory[0].Itemstack;
                changed = true;
            }
            finally
            {
                scratchInventory[0].Itemstack = null;
                scratchStack = null;
                scratchFactor = 1f;
            }
        }

        return changed;
    }

    private int CountStackWork(ItemStack stack, int depth, ref int remaining)
    {
        int work = 1;
        if (depth >= config.MaxNestedDepth || remaining <= 0) return work;

        ITreeAttribute? contents = stack.Attributes?.GetTreeAttribute("contents");
        if (contents is null) return work;

        foreach (ItemstackAttribute attribute in contents.Values.OfType<ItemstackAttribute>())
        {
            if (remaining-- <= 0) break;
            ItemStack? nested = attribute.value;
            if (nested?.Collectible is null) continue;
            work += CountStackWork(nested, depth + 1, ref remaining);
        }

        return work;
    }

    private bool IsPerishable(ItemStack stack)
    {
        try
        {
            TransitionableProperties[]? properties = stack.Collectible.GetTransitionableProperties(api.World, stack, null);
            return properties?.Any(property => property?.Type == EnumTransitionType.Perish) == true;
        }
        catch
        {
            return false;
        }
    }

    private float GetFactor(ItemStack stack, double skippedHours)
    {
        ITreeAttribute? state = stack.Attributes?.GetTreeAttribute("transitionstate")
            ?? stack.Attributes?.GetTreeAttribute("transitionState");
        if (state is null) return 1f;
        return ComputePerishFactor(
            state.GetDouble("lastUpdatedTotalHours", 0),
            api.World.Calendar.TotalHours,
            skippedHours);
    }

    private float ScratchTransitionFactor(EnumTransitionType type, ItemStack stack, float currentMultiplier)
    {
        return type == EnumTransitionType.Perish && ReferenceEquals(stack, scratchStack) ? scratchFactor : 1f;
    }

    private float PlayerTransitionFactor(EnumTransitionType type, ItemStack stack, float currentMultiplier)
    {
        return type == EnumTransitionType.Perish && ReferenceEquals(stack, playerStack) ? playerFactor : 1f;
    }
}
