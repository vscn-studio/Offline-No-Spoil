using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace VSCNStudio.OfflineNoSpoil;

/// <summary>
/// Optional, reflection-only integration for FoodShelves.  FoodShelves uses
/// direct world interactions instead of InventoryBase.Open/Close, so its
/// successful mutations must be treated as atomic container uses.
/// </summary>
internal static class OfflineNoSpoilFoodShelvesCompatibility
{
    private const string BaseContainerTypeName = "FoodShelves.BEBaseFSContainer";
    private static readonly Type[] InteractionParameters =
        { typeof(IPlayer), typeof(BlockSelection), typeof(string) };

    [ThreadStatic]
    private static Dictionary<BlockEntityContainer, FoodShelvesPatchState>? activeInteractions;

    private static int runtimeWarningEmitted;

    internal static bool IsFoodShelvesCode(string? blockCode) =>
        !string.IsNullOrWhiteSpace(blockCode) &&
        blockCode.StartsWith("foodshelves:", StringComparison.OrdinalIgnoreCase);

    internal static int Install(Harmony harmony)
    {
        Type baseContainerType = AccessTools.TypeByName(BaseContainerTypeName)
            ?? throw new TypeLoadException($"Could not find {BaseContainerTypeName}.");
        return Install(harmony, baseContainerType);
    }

    internal static int Install(Harmony harmony, Type baseContainerType)
    {
        if (!typeof(BlockEntityContainer).IsAssignableFrom(baseContainerType))
            throw new TypeLoadException($"{baseContainerType.FullName} is not a BlockEntityContainer.");

        MethodInfo[] interactions = FindInteractionMethods(baseContainerType).ToArray();
        if (interactions.Length == 0)
            throw new MissingMethodException(baseContainerType.FullName, "OnInteract(IPlayer, BlockSelection, string)");
        MethodInfo initialize = AccessTools.DeclaredMethod(baseContainerType, nameof(BlockEntity.Initialize), new[] { typeof(ICoreAPI) })
            ?? throw new MissingMethodException(baseContainerType.FullName, "Initialize(ICoreAPI)");

        var prefix = new HarmonyMethod(typeof(OfflineNoSpoilFoodShelvesCompatibility), nameof(InteractionPrefix));
        var postfix = new HarmonyMethod(typeof(OfflineNoSpoilFoodShelvesCompatibility), nameof(InteractionPostfix));
        var finalizer = new HarmonyMethod(typeof(OfflineNoSpoilFoodShelvesCompatibility), nameof(InteractionFinalizer));
        foreach (MethodInfo interaction in interactions)
            harmony.Patch(interaction, prefix: prefix, postfix: postfix, finalizer: finalizer);

        harmony.Patch(
            initialize,
            postfix: new HarmonyMethod(typeof(OfflineNoSpoilFoodShelvesCompatibility), nameof(InitializePostfix)));

        return interactions.Length;
    }

    internal static IEnumerable<MethodInfo> FindInteractionMethods(Type baseContainerType)
    {
        foreach (Type type in GetLoadableTypes(baseContainerType.Assembly)
                     .Where(baseContainerType.IsAssignableFrom)
                     .Distinct())
        {
            MethodInfo? method = AccessTools.DeclaredMethod(type, "OnInteract", InteractionParameters);
            if (method is not null && method.ReturnType == typeof(bool)) yield return method;
        }
    }

    private static IEnumerable<Type> GetLoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            return exception.Types.OfType<Type>();
        }
    }

    private static void InteractionPrefix(
        object __instance,
        IPlayer __0,
        out FoodShelvesPatchState? __state)
    {
        __state = null;
        try
        {
            if (__instance is not BlockEntityContainer container || container.Api?.Side != EnumAppSide.Server)
                return;

            activeInteractions ??= new Dictionary<BlockEntityContainer, FoodShelvesPatchState>();
            // Overrides commonly call the patched base method.  Only the
            // outermost call may reconcile and commit the interaction.
            if (activeInteractions.ContainsKey(container)) return;

            OfflineNoSpoilContainerBehavior? behavior = container.GetBehavior<OfflineNoSpoilContainerBehavior>();
            if (behavior is null) return;

            behavior.PrepareDirectContainerUse();
            FoodShelvesInteractionState interaction = FoodShelvesInteractionState.Capture(container, __0);
            __state = new FoodShelvesPatchState(container, behavior, __0, interaction);
            activeInteractions[container] = __state;
        }
        catch (Exception exception)
        {
            WarnRuntimeOnce(__instance as BlockEntity, exception);
        }
    }

    private static void InteractionPostfix(FoodShelvesPatchState? __state)
    {
        CompletePatch(__state);
    }

    private static Exception? InteractionFinalizer(Exception? __exception, FoodShelvesPatchState? __state)
    {
        CompletePatch(__state);
        return __exception;
    }

    private static void CompletePatch(FoodShelvesPatchState? state)
    {
        if (state is null || state.Completed) return;
        state.Completed = true;
        try
        {
            if (state.Interaction.HasChanged(state.Container, out bool doorKnown, out bool doorOpen, out bool doorChanged))
                state.Behavior.RecordDirectContainerUse(state.Player);
            if (doorKnown && doorChanged)
            {
                state.Behavior.SetExternalOpenState(doorOpen);
                state.Behavior.SendCurrentTooltip(state.Player);
            }
        }
        catch (Exception exception)
        {
            WarnRuntimeOnce(state.Container, exception);
        }
        finally
        {
            activeInteractions?.Remove(state.Container);
        }
    }

    private static void InitializePostfix(object __instance)
    {
        try
        {
            if (__instance is not BlockEntityContainer container || container.Api?.Side != EnumAppSide.Server)
                return;
            OfflineNoSpoilContainerBehavior? behavior = container.GetBehavior<OfflineNoSpoilContainerBehavior>();
            if (behavior is null) return;

            // FoodShelves subscribes its transition handler after the block
            // entity base initializer has initialized behaviors.
            behavior.MoveTransitionHandlerLast();
            if (FoodShelvesInteractionState.TryReadDoorOpen(container, out bool doorOpen))
                behavior.SetExternalOpenState(doorOpen);
        }
        catch (Exception exception)
        {
            WarnRuntimeOnce(__instance as BlockEntity, exception);
        }
    }

    private static void WarnRuntimeOnce(BlockEntity? blockEntity, Exception exception)
    {
        if (Interlocked.Exchange(ref runtimeWarningEmitted, 1) != 0) return;
        blockEntity?.Api?.Logger.Warning(
            $"[OfflineNoSpoil] FoodShelves interaction integration failed and will safely fall back to normal container behavior. {exception.Message}");
    }

    private sealed class FoodShelvesPatchState
    {
        internal FoodShelvesPatchState(
            BlockEntityContainer container,
            OfflineNoSpoilContainerBehavior behavior,
            IPlayer player,
            FoodShelvesInteractionState interaction)
        {
            Container = container;
            Behavior = behavior;
            Player = player;
            Interaction = interaction;
        }

        internal BlockEntityContainer Container { get; }
        internal OfflineNoSpoilContainerBehavior Behavior { get; }
        internal IPlayer Player { get; }
        internal FoodShelvesInteractionState Interaction { get; }
        internal bool Completed { get; set; }
    }
}

internal sealed class FoodShelvesInteractionState
{
    private readonly IWorldAccessor world;
    private readonly ItemSlot activeSlot;
    private readonly ItemStack? activeStack;
    private readonly ItemStack?[] contents;
    private readonly PropertyInfo? doorProperty;
    private readonly bool doorOpen;

    private FoodShelvesInteractionState(BlockEntityContainer container, IPlayer player)
    {
        world = container.Api.World;
        activeSlot = player.InventoryManager.ActiveHotbarSlot;
        activeStack = activeSlot.Itemstack?.Clone();
        contents = container.Inventory.Select(slot => slot.Itemstack?.Clone()).ToArray();
        doorProperty = FindDoorProperty(container.GetType());
        doorOpen = TryReadDoorOpen(container, doorProperty, out bool open) && open;
    }

    internal static FoodShelvesInteractionState Capture(BlockEntityContainer container, IPlayer player) =>
        new(container, player);

    internal bool HasChanged(
        BlockEntityContainer current,
        out bool doorKnown,
        out bool currentDoorOpen,
        out bool doorChanged)
    {
        doorKnown = TryReadDoorOpen(current, doorProperty, out currentDoorOpen);
        doorChanged = doorKnown && currentDoorOpen != doorOpen;
        if (doorChanged || !StacksEqual(activeStack, activeSlot.Itemstack)) return true;
        if (contents.Length != current.Inventory.Count) return true;

        for (int index = 0; index < contents.Length; index++)
            if (!StacksEqual(contents[index], current.Inventory[index].Itemstack)) return true;
        return false;
    }

    internal static bool TryReadDoorOpen(BlockEntityContainer container, out bool open) =>
        TryReadDoorOpen(container, FindDoorProperty(container.GetType()), out open);

    private static PropertyInfo? FindDoorProperty(Type type)
    {
        PropertyInfo? property = type.GetProperty("DoorOpen", BindingFlags.Instance | BindingFlags.Public);
        return property?.PropertyType == typeof(bool) && property.CanRead ? property : null;
    }

    private static bool TryReadDoorOpen(
        BlockEntityContainer container,
        PropertyInfo? property,
        out bool open)
    {
        open = false;
        if (property is null || !property.DeclaringType!.IsInstanceOfType(container)) return false;
        open = (bool)(property.GetValue(container) ?? false);
        return true;
    }

    private bool StacksEqual(ItemStack? before, ItemStack? after)
    {
        if (before is null || after is null) return before is null && after is null;
        return before.StackSize == after.StackSize && before.Equals(world, after);
    }
}
