using System;
using System.Linq;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;

namespace VSCNStudio.OfflineNoSpoil;

public sealed class OfflineNoSpoilCrockBehavior : BlockBehavior
{
    public OfflineNoSpoilCrockBehavior(Block block) : base(block)
    {
    }

    public override bool OnBlockInteractStart(
        IWorldAccessor world,
        IPlayer byPlayer,
        BlockSelection blockSel,
        ref EnumHandling handling)
    {
        handling = EnumHandling.PassThrough;
        if (world.Side == EnumAppSide.Server && blockSel?.Position is not null &&
            world.BlockAccessor.GetBlockEntity(blockSel.Position) is BlockEntityCrock crock)
            crock.GetBehavior<OfflineNoSpoilContainerBehavior>()?.SendCurrentTooltip(byPlayer);
        return false;
    }

    internal CrockInteractionState? BeginValidatedInteraction(
        IWorldAccessor world,
        IPlayer player,
        BlockSelection selection)
    {
        if (world.Side != EnumAppSide.Server || selection?.Position is null ||
            world.BlockAccessor.GetBlockEntity(selection.Position) is not BlockEntityCrock crock)
            return null;

        ItemSlot activeSlot = player.InventoryManager.ActiveHotbarSlot;
        if (!CrockUseRules.IsPotentialFoodTransfer(crock, activeSlot)) return null;

        OfflineNoSpoilContainerBehavior? protection = crock.GetBehavior<OfflineNoSpoilContainerBehavior>();
        protection?.PrepareCrockUse();
        return CrockInteractionState.Capture(world, crock, activeSlot, selection.Position);
    }

    internal void CompleteValidatedInteraction(
        IWorldAccessor world,
        IPlayer player,
        CrockInteractionState state,
        bool interactionHandled)
    {
        if (!interactionHandled || !state.HasChanged(world)) return;
        if (world.BlockAccessor.GetBlockEntity(state.Position) is not BlockEntityCrock crock) return;

        OfflineNoSpoilContainerBehavior? protection = crock.GetBehavior<OfflineNoSpoilContainerBehavior>();
        protection?.RecordCrockUse(player);
    }
}

internal static class CrockUseRules
{
    internal static bool ShouldHaveProtectionPolicy(bool hasBeenUsed, bool isSealed) => hasBeenUsed || isSealed;

    internal static bool IsPotentialFoodTransfer(BlockEntityCrock crock, ItemSlot activeSlot)
    {
        ItemStack? held = activeSlot.Itemstack;
        if (held?.Collectible?.Attributes?.IsTrue("mealContainer") != true) return false;
        if (held.Collectible is BlockCrock && held.StackSize != 1) return false;

        float heldServings = (float)held.Attributes.GetDecimal("quantityServings", 0);
        if (heldServings <= 0)
        {
            int capacity = held.Collectible.Attributes?["servingCapacity"].AsInt(0) ?? 0;
            return crock.QuantityServings > 0 && capacity > 0 &&
                   Enumerable.Range(0, Math.Min(4, crock.Inventory.Count)).Any(index => !crock.Inventory[index].Empty);
        }

        float crockCapacity = crock.Block.Attributes?["servingCapacity"].AsFloat(0) ?? 0;
        return crock.QuantityServings <= 0 && crockCapacity > 0;
    }
}

internal sealed class CrockInteractionState
{
    private readonly IWorldAccessor world;
    private readonly BlockEntityCrock crock;
    private readonly ItemSlot activeSlot;
    private readonly ItemStack? activeStack;
    private readonly ItemStack?[] contents;
    private readonly float servings;
    private readonly string recipeCode;
    private readonly bool wasSealed;

    private CrockInteractionState(
        IWorldAccessor world,
        BlockEntityCrock crock,
        ItemSlot activeSlot,
        Vintagestory.API.MathTools.BlockPos position)
    {
        this.world = world;
        this.crock = crock;
        this.activeSlot = activeSlot;
        Position = position.Copy();
        activeStack = activeSlot.Itemstack?.Clone();
        contents = crock.Inventory.Select(slot => slot.Itemstack?.Clone()).ToArray();
        servings = crock.QuantityServings;
        recipeCode = crock.RecipeCode ?? string.Empty;
        wasSealed = crock.Sealed;
    }

    internal Vintagestory.API.MathTools.BlockPos Position { get; }

    internal static CrockInteractionState Capture(
        IWorldAccessor world,
        BlockEntityCrock crock,
        ItemSlot activeSlot,
        Vintagestory.API.MathTools.BlockPos position) => new(world, crock, activeSlot, position);

    internal bool HasChanged(IWorldAccessor currentWorld)
    {
        if (!StacksEqual(activeStack, activeSlot.Itemstack)) return true;
        if (currentWorld.BlockAccessor.GetBlockEntity(Position) is not BlockEntityCrock current) return false;
        if (!ReferenceEquals(crock, current) || Math.Abs(servings - current.QuantityServings) > 0.0001f ||
            wasSealed != current.Sealed || !string.Equals(recipeCode, current.RecipeCode ?? string.Empty, StringComparison.Ordinal))
            return true;
        if (contents.Length != current.Inventory.Count) return true;

        for (int index = 0; index < contents.Length; index++)
            if (!StacksEqual(contents[index], current.Inventory[index].Itemstack)) return true;
        return false;
    }

    private bool StacksEqual(ItemStack? before, ItemStack? after)
    {
        if (before is null || after is null) return before is null && after is null;
        return before.StackSize == after.StackSize && before.Equals(world, after);
    }
}

internal static class OfflineNoSpoilCrockPatch
{
    internal static void Install(Harmony harmony)
    {
        var target = AccessTools.Method(typeof(BlockCrock), nameof(BlockCrock.OnBlockInteractStart),
            new[] { typeof(IWorldAccessor), typeof(IPlayer), typeof(BlockSelection) });
        if (target is null) throw new MissingMethodException(typeof(BlockCrock).FullName, nameof(BlockCrock.OnBlockInteractStart));

        harmony.Patch(
            target,
            prefix: new HarmonyMethod(typeof(OfflineNoSpoilCrockPatch), nameof(Prefix)),
            postfix: new HarmonyMethod(typeof(OfflineNoSpoilCrockPatch), nameof(Postfix)));

        var initialize = AccessTools.Method(typeof(BlockEntityCrock), nameof(BlockEntityCrock.Initialize),
            new[] { typeof(ICoreAPI) });
        if (initialize is null) throw new MissingMethodException(typeof(BlockEntityCrock).FullName, nameof(BlockEntityCrock.Initialize));
        harmony.Patch(
            initialize,
            postfix: new HarmonyMethod(typeof(OfflineNoSpoilCrockPatch), nameof(InitializePostfix)));
    }

    private static void Prefix(
        BlockCrock __instance,
        IWorldAccessor world,
        IPlayer byPlayer,
        BlockSelection blockSel,
        out CrockPatchState? __state)
    {
        __state = null;
        OfflineNoSpoilCrockBehavior? behavior = __instance.BlockBehaviors
            .OfType<OfflineNoSpoilCrockBehavior>()
            .FirstOrDefault();
        CrockInteractionState? interaction = behavior?.BeginValidatedInteraction(world, byPlayer, blockSel);
        if (behavior is not null && interaction is not null)
            __state = new CrockPatchState(behavior, interaction);
    }

    private static void Postfix(
        IWorldAccessor world,
        IPlayer byPlayer,
        bool __result,
        CrockPatchState? __state)
    {
        __state?.Behavior.CompleteValidatedInteraction(world, byPlayer, __state.Interaction, __result);
    }

    private static void InitializePostfix(BlockEntityCrock __instance)
    {
        if (__instance.Api?.Side == EnumAppSide.Server)
            __instance.GetBehavior<OfflineNoSpoilContainerBehavior>()?.MoveTransitionHandlerLast();
    }

    private sealed record CrockPatchState(
        OfflineNoSpoilCrockBehavior Behavior,
        CrockInteractionState Interaction);
}
