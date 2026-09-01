using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace VSCNStudio.OfflineNoSpoil;

internal static class OfflineNoSpoilTooltipRuntime
{
    private static OfflineNoSpoilTooltipPacket? playerState;
    private static readonly Dictionary<PositionKey, OfflineNoSpoilTooltipPacket> containers = new();

    internal static void Apply(OfflineNoSpoilTooltipPacket packet)
    {
        if (packet.Kind == TooltipStateKind.PlayerInventory)
        {
            playerState = packet.Clear ? null : packet;
            return;
        }

        if (packet.ClearAllContainers)
        {
            containers.Clear();
            return;
        }

        PositionKey key = new(packet.X, packet.Y, packet.Z);
        if (packet.Clear) containers.Remove(key);
        else containers[key] = packet;
    }

    internal static void Clear()
    {
        playerState = null;
        containers.Clear();
    }

    internal static bool TryBuildLine(ItemSlot slot, IWorldAccessor world, out string line)
    {
        line = string.Empty;
        if (slot is null) return false;
        ItemStack? stack = slot.Itemstack;
        if (stack?.Collectible is null || !IsPerishable(stack, world)) return false;
        IInventory? slotInventory = slot.Inventory;

        OfflineNoSpoilTooltipPacket? state = null;
        if (slotInventory is not null && playerState is not null &&
            (playerState.PlayerInventoryClasses ?? Array.Empty<string>()).Contains(
                slotInventory.ClassName ?? string.Empty, StringComparer.OrdinalIgnoreCase))
        {
            state = playerState;
        }
        else if (slotInventory is InventoryBase inventory && inventory.Pos is not null)
        {
            PositionKey key = new(inventory.Pos.X, inventory.Pos.Y, inventory.Pos.Z);
            containers.TryGetValue(key, out state);
        }

        if (state is null || !state.ShowInfo) return false;
        line = state.Kind == TooltipStateKind.PlayerInventory
            ? BuildPlayerLine(state)
            : BuildContainerLine(state);
        return !string.IsNullOrEmpty(line);
    }

    private static bool IsPerishable(ItemStack stack, IWorldAccessor world)
    {
        try
        {
            return stack.Collectible.GetTransitionableProperties(world, stack, null)
                ?.Any(property => property?.Type == EnumTransitionType.Perish) == true;
        }
        catch
        {
            return false;
        }
    }

    private static string BuildPlayerLine(OfflineNoSpoilTooltipPacket state)
    {
        if (!state.PlayerProtected) return Lang.Get("offlinenospoil:tooltip-player-normal");
        string rate = FormatRate(state.PlayerMultiplier);
        string cap = state.PlayerCapEnabled ? FormatHours(state.PlayerCapHours) : Lang.Get("offlinenospoil:tooltip-no-cap");
        return Lang.Get("offlinenospoil:tooltip-player", rate, cap);
    }

    private static string BuildContainerLine(OfflineNoSpoilTooltipPacket state)
    {
        if (!state.ProtectionAvailable) return Lang.Get("offlinenospoil:tooltip-container-normal");
        string closed = state.ClosedProtected
            ? FormatRate(state.ContainerMultiplier)
            : Lang.Get("offlinenospoil:tooltip-normal");
        string cap = state.ClosedProtected && state.ContainerCapEnabled
            ? Lang.Get("offlinenospoil:tooltip-cap-suffix", FormatHours(state.ContainerCapHours))
            : string.Empty;
        return Lang.Get("offlinenospoil:tooltip-container", closed, cap);
    }

    private static string FormatRate(float multiplier)
    {
        float value = Math.Clamp(float.IsFinite(multiplier) ? multiplier : 1f, 0f, 1f);
        return value <= 0.000001f
            ? Lang.Get("offlinenospoil:tooltip-paused")
            : Lang.Get("offlinenospoil:tooltip-percent", Math.Round(value * 100, 1));
    }

    private static string FormatHours(double hours)
    {
        if (!double.IsFinite(hours) || hours <= 0) return Lang.Get("offlinenospoil:tooltip-no-cap");
        if (hours >= 24 && Math.Abs(hours % 24) < 0.000001)
            return Lang.Get("offlinenospoil:tooltip-days", Math.Round(hours / 24, 1));
        return Lang.Get("offlinenospoil:tooltip-hours", Math.Round(hours, 1));
    }

    private readonly record struct PositionKey(int X, int Y, int Z);
}
