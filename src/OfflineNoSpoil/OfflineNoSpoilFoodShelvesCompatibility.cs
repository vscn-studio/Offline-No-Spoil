using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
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
    private static readonly Type[] BlockInteractionParameters =
        { typeof(IWorldAccessor), typeof(IPlayer), typeof(BlockSelection) };
    private static readonly Type[] ContainedInteractionParameters =
        { typeof(BlockEntityContainer), typeof(ItemSlot), typeof(IPlayer), typeof(BlockSelection) };

    [ThreadStatic]
    private static Dictionary<BlockEntityContainer, FoodShelvesPatchState>? activeInteractions;

    private static int runtimeWarningEmitted;
    private static int clientSyncLogged;

    internal static bool IsFoodShelvesCode(string? blockCode)
    {
        if (string.IsNullOrWhiteSpace(blockCode)) return false;
        string code = blockCode.Trim();
        if (!code.StartsWith("foodshelves:", StringComparison.OrdinalIgnoreCase)) return false;
        int familyStart = "foodshelves:".Length;
        int familyEnd = code.IndexOf('-', familyStart);
        string family = (familyEnd < 0 ? code : code[..familyEnd])[familyStart..];
        return family.Equals("jar", StringComparison.OrdinalIgnoreCase)
            || family.Equals("jarlarge", StringComparison.OrdinalIgnoreCase)
            || family.Equals("coolingcabinet", StringComparison.OrdinalIgnoreCase)
            || family.Equals("fruitcooler", StringComparison.OrdinalIgnoreCase)
            || family.Equals("meatfreezer", StringComparison.OrdinalIgnoreCase)
            || family.Equals("wallcabinet", StringComparison.OrdinalIgnoreCase)
            || family.Equals("fooddisplaycase", StringComparison.OrdinalIgnoreCase);
    }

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
        // Server and client startup can call Install in the same process. Harmony
        // keeps patches globally by owner, so avoid wrapping the same methods twice.
        if (interactions.Length > 0 &&
            Harmony.GetPatchInfo(interactions[0])?.Owners.Contains(harmony.Id) == true)
            return 0;
        if (interactions.Length == 0)
            throw new MissingMethodException(baseContainerType.FullName, "OnInteract(IPlayer, BlockSelection, string)");
        MethodInfo initialize = AccessTools.DeclaredMethod(baseContainerType, nameof(BlockEntity.Initialize), new[] { typeof(ICoreAPI) })
            ?? throw new MissingMethodException(baseContainerType.FullName, "Initialize(ICoreAPI)");
        MethodInfo? fromTreeAttributes = AccessTools.DeclaredMethod(baseContainerType,
            nameof(BlockEntity.FromTreeAttributes), new[] { typeof(ITreeAttribute), typeof(IWorldAccessor) });
        MethodInfo? getBlockInfo = AccessTools.DeclaredMethod(baseContainerType, nameof(BlockEntity.GetBlockInfo),
            new[] { typeof(IPlayer), typeof(System.Text.StringBuilder) });
        MethodInfo[] blockInteractions = FindBlockInteractionMethods(baseContainerType).ToArray();
        MethodInfo[] containedInteractions = FindContainedInteractionMethods(baseContainerType.Assembly).ToArray();

        var prefix = new HarmonyMethod(typeof(OfflineNoSpoilFoodShelvesCompatibility), nameof(InteractionPrefix));
        var postfix = new HarmonyMethod(typeof(OfflineNoSpoilFoodShelvesCompatibility), nameof(InteractionPostfix));
        var finalizer = new HarmonyMethod(typeof(OfflineNoSpoilFoodShelvesCompatibility), nameof(InteractionFinalizer));
        foreach (MethodInfo interaction in interactions)
            harmony.Patch(interaction, prefix: prefix, postfix: postfix, finalizer: finalizer);

        var blockPrefix = new HarmonyMethod(typeof(OfflineNoSpoilFoodShelvesCompatibility), nameof(BlockInteractionPrefix));
        var blockPostfix = new HarmonyMethod(typeof(OfflineNoSpoilFoodShelvesCompatibility), nameof(BlockInteractionPostfix));
        var blockFinalizer = new HarmonyMethod(typeof(OfflineNoSpoilFoodShelvesCompatibility), nameof(BlockInteractionFinalizer));
        foreach (MethodInfo interaction in blockInteractions)
            harmony.Patch(interaction, prefix: blockPrefix, postfix: blockPostfix, finalizer: blockFinalizer);


        var containedPrefix = new HarmonyMethod(typeof(OfflineNoSpoilFoodShelvesCompatibility), nameof(ContainedInteractionPrefix));
        var containedPostfix = new HarmonyMethod(typeof(OfflineNoSpoilFoodShelvesCompatibility), nameof(ContainedInteractionPostfix));
        var containedFinalizer = new HarmonyMethod(typeof(OfflineNoSpoilFoodShelvesCompatibility), nameof(ContainedInteractionFinalizer));
        foreach (MethodInfo interaction in containedInteractions)
            harmony.Patch(interaction, prefix: containedPrefix, postfix: containedPostfix, finalizer: containedFinalizer);
        harmony.Patch(
            initialize,
            postfix: new HarmonyMethod(typeof(OfflineNoSpoilFoodShelvesCompatibility), nameof(InitializePostfix)));
        if (fromTreeAttributes is not null)
            harmony.Patch(
                fromTreeAttributes,
                prefix: new HarmonyMethod(typeof(OfflineNoSpoilFoodShelvesCompatibility), nameof(FromTreeAttributesPrefix)),
                postfix: new HarmonyMethod(typeof(OfflineNoSpoilFoodShelvesCompatibility), nameof(FromTreeAttributesPostfix)));
        if (getBlockInfo is not null)
            harmony.Patch(
                getBlockInfo,
                postfix: new HarmonyMethod(typeof(OfflineNoSpoilFoodShelvesCompatibility), nameof(GetBlockInfoPostfix)));

        // Coolers override BEBaseFSContainer.GetBlockInfo and therefore do
        // not reach its postfix. Patch their own implementation as well.
        Type? coolerType = AccessTools.TypeByName("FoodShelves.BEBaseFSCooler");
        MethodInfo? coolerInfo = coolerType is null
            ? null
            : AccessTools.DeclaredMethod(coolerType, nameof(BlockEntity.GetBlockInfo),
                new[] { typeof(IPlayer), typeof(System.Text.StringBuilder) });
        if (coolerInfo is not null)
            harmony.Patch(
                coolerInfo,
                postfix: new HarmonyMethod(typeof(OfflineNoSpoilFoodShelvesCompatibility), nameof(GetBlockInfoPostfix)));
        OfflineNoSpoilFoodShelvesMeshPatch.Install(harmony, baseContainerType.Assembly);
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

    internal static IEnumerable<MethodInfo> FindBlockInteractionMethods(Type baseContainerType)
    {
        foreach (Type type in GetLoadableTypes(baseContainerType.Assembly))
        {
            if (type.Namespace is null || !type.Namespace.StartsWith("FoodShelves", StringComparison.Ordinal)) continue;
            MethodInfo? method = AccessTools.DeclaredMethod(type, "OnBlockInteractStart", BlockInteractionParameters);
            if (method is not null && method.ReturnType == typeof(bool)) yield return method;
        }
    }

    internal static IEnumerable<MethodInfo> FindContainedInteractionMethods(Assembly assembly)
    {
        foreach (Type type in GetLoadableTypes(assembly))
        {
            MethodInfo? method = AccessTools.DeclaredMethod(type, "OnContainedInteractStart", ContainedInteractionParameters);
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

            BeginInteraction(container, __0, out __state);
        }
        catch (Exception exception)
        {
            WarnRuntimeOnce(__instance as BlockEntity, exception);
        }
    }

    private static void BlockInteractionPrefix(
        object __instance,
        IWorldAccessor __0,
        IPlayer __1,
        BlockSelection __2,
        out FoodShelvesPatchState? __state)
    {
        __state = null;
        try
        {
            if (__0.Side != EnumAppSide.Server || __2?.Position is null) return;
            if (__0.BlockAccessor.GetBlockEntity(__2.Position) is BlockEntityContainer container)
                BeginInteraction(container, __1, out __state);
        }
        catch (Exception exception)
        {
            WarnRuntimeOnce(__instance as BlockEntity, exception);
        }
    }

    private static void BlockInteractionPostfix(FoodShelvesPatchState? __state, bool __result)
    {
        CompletePatch(__state, __result);
    }

    private static Exception? BlockInteractionFinalizer(Exception? __exception, FoodShelvesPatchState? __state, bool __result)
    {
        CompletePatch(__state, __result);
        return __exception;
    }

    private static void ContainedInteractionPrefix(
        object __instance,
        BlockEntityContainer __0,
        ItemSlot __1,
        IPlayer __2,
        BlockSelection __3,
        out FoodShelvesPatchState? __state)
    {
        __state = null;
        try
        {
            if (__0?.Api?.Side != EnumAppSide.Server) return;
            BeginInteraction(__0, __2, out __state);
        }
        catch (Exception exception)
        {
            WarnRuntimeOnce(__instance as BlockEntity, exception);
        }
    }

    private static void ContainedInteractionPostfix(FoodShelvesPatchState? __state, bool __result)
    {
        CompletePatch(__state, __result);
    }

    private static Exception? ContainedInteractionFinalizer(Exception? __exception, FoodShelvesPatchState? __state, bool __result)
    {
        CompletePatch(__state, __result);
        return __exception;
    }

    private static void BeginInteraction(
        BlockEntityContainer container,
        IPlayer player,
        out FoodShelvesPatchState? state)
    {
        state = null;
        activeInteractions ??= new Dictionary<BlockEntityContainer, FoodShelvesPatchState>();
        // Overrides commonly call a patched base method. Only the outermost
        // entry may reconcile and commit the interaction.
        if (activeInteractions.ContainsKey(container)) return;

        OfflineNoSpoilContainerBehavior? behavior = container.GetBehavior<OfflineNoSpoilContainerBehavior>();
        if (behavior is null) return;

        behavior.PrepareDirectContainerUse();
        FoodShelvesInteractionState interaction = FoodShelvesInteractionState.Capture(container, player);
        state = new FoodShelvesPatchState(container, behavior, player, interaction);
        activeInteractions[container] = state;
    }

    private static void InteractionPostfix(FoodShelvesPatchState? __state, bool __result)
    {
        CompletePatch(__state, __result);
    }

    private static Exception? InteractionFinalizer(Exception? __exception, FoodShelvesPatchState? __state, bool __result)
    {
        CompletePatch(__state, __result);
        return __exception;
    }

    private static void CompletePatch(FoodShelvesPatchState? state, bool successful = false)
    {
        if (state is null || state.Completed) return;
        state.Completed = true;
        try
        {
            bool changed = state.Interaction.HasChanged(state.Container, out bool doorKnown, out bool doorOpen, out bool doorChanged);
            // Some FoodShelves block entry points return success after
            // handling a transfer/door action that is represented by a custom
            // nested state. A successful result is authoritative for the
            // last-user record even if the stack snapshot is unchanged.
            if (changed || successful)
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
            if (__instance is not BlockEntityContainer container || container.Api is null)
                return;
            OfflineNoSpoilContainerBehavior? behavior = container.GetBehavior<OfflineNoSpoilContainerBehavior>();
            if (behavior is null) return;

            // FoodShelves owns client mesh and animation restoration.
            // Do not rebuild its mesh before variant attributes and door state
            // have been deserialized.
            if (container.Api.Side != EnumAppSide.Server)
                return;

            // FoodShelves subscribes its transition handler after the block
            // entity base initializer has initialized behaviors.
            behavior.MoveTransitionHandlerLast();
            if (FoodShelvesInteractionState.TryReadDoorOpen(container, out bool doorOpen))
                behavior.SetExternalOpenState(doorOpen);
            // LateInitialize has now assigned FoodShelves' final inventory ID.
            // Broadcast after that point so client tooltip lookup can use both
            // the stable ID and the position fallback.
            container.Api.ModLoader.GetModSystem<OfflineNoSpoilModSystem>()
                ?.RefreshLoadedContainerTooltip(behavior);
        }
        catch (Exception exception)
        {
            WarnRuntimeOnce(__instance as BlockEntity, exception);
        }
    }

    private static void FromTreeAttributesPrefix(object __instance, IWorldAccessor __1, out bool? __state)
    {
        __state = null;
        if (__1.Side != EnumAppSide.Client || Volatile.Read(ref clientSyncLogged) != 0) return;
        try
        {
            __state = AccessTools.Field(__instance.GetType(), "receivedInitialSync")?.GetValue(__instance) as bool?;
        }
        catch (Exception)
        {
            // Diagnostics must not interrupt FoodShelves' own synchronization.
        }
    }

    private static void FromTreeAttributesPostfix(object __instance, ITreeAttribute __0, IWorldAccessor __1, bool? __state)
    {
        if (__1.Side != EnumAppSide.Client || Interlocked.Exchange(ref clientSyncLogged, 1) != 0) return;

        try
        {
            var entity = (BlockEntity)__instance;
            string treeAttributes = __0["FSAttributes"] is ITreeAttribute saved
                ? DescribeVariantAttributes(saved) : "missing";
            string liveAttributes = AccessTools.Property(__instance.GetType(), "VariantAttributes")?.GetValue(__instance)
                is ITreeAttribute current ? DescribeVariantAttributes(current) : "unavailable";
            bool? receivedInitialSync = AccessTools.Field(__instance.GetType(), "receivedInitialSync")
                ?.GetValue(__instance) as bool?;
            bool hasBlockMesh = AccessTools.Field(__instance.GetType(), "blockMesh")
                ?.GetValue(__instance) is not null;
            bool hasAnimationMesh = AccessTools.Field(__instance.GetType(), "ownMesh")
                ?.GetValue(__instance) is not null;
            __1.Logger.Notification(
                $"[OfflineNoSpoil] FoodShelves client sync: block={entity.Block?.Code}, pos={entity.Pos}, " +
                $"receivedInitialSyncBefore={__state?.ToString() ?? "unknown"}, " +
                $"receivedInitialSyncAfter={receivedInitialSync?.ToString() ?? "unknown"}, " +
                $"treeFSAttributes={treeAttributes}, liveFSAttributes={liveAttributes}, " +
                $"apiReady={entity.Api is not null}, blockMeshPresent={hasBlockMesh}, " +
                $"animationMeshPresent={hasAnimationMesh}.");
        }
        catch (Exception exception)
        {
            __1.Logger.Notification($"[OfflineNoSpoil] FoodShelves client sync diagnostic unavailable: {exception.Message}");
        }
    }

    private static string DescribeVariantAttributes(ITreeAttribute attributes)
    {
        string value = string.Join(",", attributes.Take(8).Select(pair => $"{pair.Key}={pair.Value}"));
        return $"[{value}{(attributes.Count > 8 ? ",..." : string.Empty)}]";
    }

    private static void GetBlockInfoPostfix(
        object __instance,
        IPlayer __0,
        System.Text.StringBuilder __1)
    {
        try
        {
            if (__instance is not BlockEntityContainer container || container.Api?.Side != EnumAppSide.Client)
                return;
            OfflineNoSpoilContainerBehavior? behavior = container.GetBehavior<OfflineNoSpoilContainerBehavior>();
            behavior?.GetBlockInfo(__0, __1);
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
