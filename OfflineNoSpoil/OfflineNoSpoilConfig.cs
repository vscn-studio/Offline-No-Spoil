using System;
using System.Collections.Generic;
using System.Linq;

namespace VSCNStudio.OfflineNoSpoil;

public sealed class OfflineNoSpoilConfig
{
    public bool Enabled { get; set; } = true;
    public bool ProtectPlayerInventory { get; set; } = true;
    public bool ProtectPlacedContainers { get; set; } = true;
    public float PlayerInventorySpoilMultiplier { get; set; } = 0f;
    public float ContainerSpoilMultiplier { get; set; } = 0f;
    public double? MaxPlayerSkippedHours { get; set; }
    public double? MaxContainerSkippedHours { get; set; }
    public int MaxPlayerSlotsPerTick { get; set; } = 64;
    public int MaxPlayerSlotsPerSession { get; set; } = 512;
    public int MaxContainerSlotsPerTick { get; set; } = 256;
    public int MaxSlotsPerContainer { get; set; } = 256;
    public int MaxNestedDepth { get; set; } = 8;
    public int MaxNestedStacksPerSlot { get; set; } = 256;
    public int MaxPendingContainerJobs { get; set; } = 20000;
    public int MaxOwnerContainersScheduledPerEvent { get; set; } = 2048;
    public string[] PlayerInventoryClasses { get; set; } = new[] { "hotbar", "backpack" };
    public string[] ContainerBlockCodePatterns { get; set; } = new[]
    {
        "game:chest-*",
        "game:trunk-*",
        "game:crate*",
        "game:barrel*",
        "game:storagevessel-*",
        "game:stationarybasket-*",
        "game:shelf-*",
        "game:bookshelf*",
        "game:displaycase-*",
        "game:talldisplaycase-*",
        "game:scrollrack*",
        "game:woodbucket*",
        "chiseltools:chiseledchest-*",
        "chiseltools:chiseledstoragevessel-*",
        "chiseltools:chiseledbarrel*",
        "chiseltools:chiseledshelf-*"
    };

    internal void Validate()
    {
        PlayerInventorySpoilMultiplier = ClampMultiplier(PlayerInventorySpoilMultiplier);
        ContainerSpoilMultiplier = ClampMultiplier(ContainerSpoilMultiplier);
        MaxPlayerSkippedHours = ValidateOptionalHours(MaxPlayerSkippedHours);
        MaxContainerSkippedHours = ValidateOptionalHours(MaxContainerSkippedHours);
        MaxPlayerSlotsPerTick = Math.Clamp(MaxPlayerSlotsPerTick, 1, 4096);
        MaxPlayerSlotsPerSession = Math.Clamp(MaxPlayerSlotsPerSession, MaxPlayerSlotsPerTick, 16384);
        MaxContainerSlotsPerTick = Math.Clamp(MaxContainerSlotsPerTick, 1, 4096);
        MaxSlotsPerContainer = Math.Clamp(MaxSlotsPerContainer, 1, MaxContainerSlotsPerTick);
        MaxNestedDepth = Math.Clamp(MaxNestedDepth, 1, 16);
        MaxNestedStacksPerSlot = Math.Clamp(MaxNestedStacksPerSlot, 1, 2048);
        MaxPendingContainerJobs = Math.Clamp(MaxPendingContainerJobs, 100, 100000);
        MaxOwnerContainersScheduledPerEvent = Math.Clamp(MaxOwnerContainersScheduledPerEvent, 1, 8192);
        PlayerInventoryClasses = NormalizeValues(PlayerInventoryClasses, 64);
        ContainerBlockCodePatterns = NormalizeValues(ContainerBlockCodePatterns, 256);
    }

    private static float ClampMultiplier(float value)
    {
        return float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0f;
    }

    private static double? ValidateOptionalHours(double? value)
    {
        return value is > 0 && double.IsFinite(value.Value) ? value : null;
    }

    private static string[] NormalizeValues(IEnumerable<string>? values, int limit)
    {
        return (values ?? Array.Empty<string>())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .Where(value => value.Length <= 160)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .ToArray();
    }
}
