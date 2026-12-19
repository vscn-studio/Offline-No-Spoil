using System;
using System.Collections.Generic;
using System.Linq;

namespace VSCNStudio.OfflineNoSpoil;

public sealed class OfflineNoSpoilConfig
{
    public bool Enabled { get; set; } = true;
    public bool ProtectPlayerInventory { get; set; } = true;
    public bool ProtectPlacedContainers { get; set; } = true;
    public bool ProtectUnclaimedContainers { get; set; } = true;
    public bool ProtectPublicClaimContainers { get; set; } = true;
    public bool ProtectOverlappingClaimContainers { get; set; } = true;
    public bool ProtectUnknownClaimContainers { get; set; } = true;
    public ClaimProviderConfig ClaimProviders { get; set; } = new();
    public bool EnableFoodShelvesCompatibility { get; set; } = true;
    public bool ShowOfflineNoSpoilInfo { get; set; } = true;
    public float PlayerInventorySpoilMultiplier { get; set; } = 0f;
    public float ContainerSpoilMultiplier { get; set; } = 0f;
    /// <summary>Deprecated: maximum offline player-inventory time skipped per login session, in game hours.</summary>
    public double? MaxSpoilageHours { get; set; }
    /// <summary>Maximum actual perish time applied to protected containers during one reconciliation, in game hours.</summary>
    public double? MaxContainerPerishHours { get; set; }
    /// <summary>Maximum actual perish time applied to player inventory during one offline session, in game hours.</summary>
    public double? MaxPlayerPerishHours { get; set; }
    /// <summary>Deprecated: maximum protected-container time skipped per reconciliation, in game hours.</summary>
    public double? MaxContainerSkippedHours { get; set; }
    /// <summary>Fallback container policy: LastOpener requires a recorded opener; WhenUnattended protects whenever nobody is viewing.</summary>
    public string FallbackContainerProtectionMode { get; set; } = "LastOpener";
    public int MaxPlayerSlotsPerTick { get; set; } = 64;
    public int MaxPlayerWorkPerTick { get; set; } = 1024;
    public int MaxPlayerSlotsPerSession { get; set; } = 512;
    public int MaxContainerSlotsPerTick { get; set; } = 256;
    public int MaxContainerWorkPerTick { get; set; } = 4096;
    public int MaxSlotsPerContainer { get; set; } = 256;
    public int MaxNestedDepth { get; set; } = 8;
    public int MaxNestedStacksPerSlot { get; set; } = 256;
    public int MaxPendingContainerJobs { get; set; } = 20000;
    public int MaxDeferredContainerJobs { get; set; } = 20000;
    public int MaxPendingPlayerJobs { get; set; } = 1024;
    public int MaxDeferredPlayerJobs { get; set; } = 1024;
    public int MaxOwnerContainersScheduledPerEvent { get; set; } = 2048;
    public int MaxAccessPoliciesPerEvent { get; set; } = 2048;
    public int MaxPendingAccessEvents { get; set; } = 4096;
    public int MaxClaimPolicyPrincipals { get; set; } = 4096;
    public int MaxAccessPolicies { get; set; } = 10000;
    public int MaxAccessPoliciesPerPrincipal { get; set; } = 8192;
    public int MaxAccessPolicyPrincipalReferences { get; set; } = 20000;
    public double AccessPolicyIdleHours { get; set; } = 720;
    public int MaxTrackedPlayers { get; set; } = 100000;
    public double PlayerStateIdleHours { get; set; } = 8760;
    public int MaxStateBytes { get; set; } = 16 * 1024 * 1024;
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
        "game:crock-*",
        "chiseltools:chiseledchest-*",
        "chiseltools:chiseledstoragevessel-*",
        "chiseltools:chiseledbarrel*",
        "chiseltools:chiseledshelf-*"
    };

    internal void Validate()
    {
        ClaimProviders ??= new();
        ClaimProviders.Vanilla ??= new();
        ClaimProviders.Claims ??= new();
        ClaimProviders.Order = NormalizeValues(ClaimProviders.Order, 32);
        if (ClaimProviders.Order.Length == 0) ClaimProviders.Order = ["claims", "vanilla"];
        ClaimProviders.Claims.ProtectionMode = ClaimProviders.Claims.ProtectionMode?.Trim().ToLowerInvariant() switch
        {
            "lastopener" => "LastOpener",
            "whenunattended" => "WhenUnattended",
            _ => "AuthorizedUsers"
        };
        PlayerInventorySpoilMultiplier = ClampMultiplier(PlayerInventorySpoilMultiplier);
        ContainerSpoilMultiplier = ClampMultiplier(ContainerSpoilMultiplier);
        MaxSpoilageHours = ValidateOptionalHours(MaxSpoilageHours);
        MaxPlayerPerishHours = ValidateOptionalHours(MaxPlayerPerishHours);
        MaxContainerPerishHours = ValidateOptionalHours(MaxContainerPerishHours);
        MaxContainerSkippedHours = ValidateOptionalHours(MaxContainerSkippedHours);
        FallbackContainerProtectionMode = string.Equals(FallbackContainerProtectionMode, "WhenUnattended", StringComparison.OrdinalIgnoreCase)
            ? "WhenUnattended"
            : "LastOpener";
        MaxPlayerSlotsPerTick = Math.Clamp(MaxPlayerSlotsPerTick, 1, 4096);
        MaxPlayerWorkPerTick = Math.Clamp(MaxPlayerWorkPerTick, 2, 65536);
        MaxPlayerSlotsPerSession = Math.Clamp(MaxPlayerSlotsPerSession, MaxPlayerSlotsPerTick, 16384);
        MaxContainerSlotsPerTick = Math.Clamp(MaxContainerSlotsPerTick, 1, 4096);
        MaxContainerWorkPerTick = Math.Clamp(MaxContainerWorkPerTick, 2, 65536);
        MaxSlotsPerContainer = Math.Clamp(MaxSlotsPerContainer, 1, 65536);
        MaxNestedDepth = Math.Clamp(MaxNestedDepth, 1, 16);
        MaxNestedStacksPerSlot = Math.Clamp(
            MaxNestedStacksPerSlot,
            1,
            Math.Min(2048, Math.Min(MaxPlayerWorkPerTick, MaxContainerWorkPerTick) - 1));
        MaxPendingContainerJobs = Math.Clamp(MaxPendingContainerJobs, 100, 100000);
        MaxDeferredContainerJobs = Math.Clamp(MaxDeferredContainerJobs, 100, 100000);
        MaxPendingPlayerJobs = Math.Clamp(MaxPendingPlayerJobs, 1, 100000);
        MaxDeferredPlayerJobs = Math.Clamp(MaxDeferredPlayerJobs, 1, 100000);
        MaxOwnerContainersScheduledPerEvent = Math.Clamp(MaxOwnerContainersScheduledPerEvent, 1, 8192);
        MaxAccessPoliciesPerEvent = Math.Clamp(MaxAccessPoliciesPerEvent, 1, 65536);
        MaxPendingAccessEvents = Math.Clamp(MaxPendingAccessEvents, 64, 100000);
        MaxClaimPolicyPrincipals = Math.Clamp(MaxClaimPolicyPrincipals, 1, 65536);
        MaxAccessPolicies = Math.Clamp(MaxAccessPolicies, 1, 100000);
        MaxAccessPoliciesPerPrincipal = Math.Clamp(MaxAccessPoliciesPerPrincipal, 1, 65536);
        MaxAccessPolicyPrincipalReferences = Math.Clamp(MaxAccessPolicyPrincipalReferences, 1, 200000);
        AccessPolicyIdleHours = double.IsFinite(AccessPolicyIdleHours)
            ? Math.Clamp(AccessPolicyIdleHours, 0.01, 876000)
            : 720;
        MaxTrackedPlayers = Math.Clamp(MaxTrackedPlayers, 1, 1000000);
        PlayerStateIdleHours = double.IsFinite(PlayerStateIdleHours)
            ? Math.Clamp(PlayerStateIdleHours, 0.01, 876000)
            : 8760;
        MaxStateBytes = Math.Clamp(MaxStateBytes, 64 * 1024, 128 * 1024 * 1024);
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

public sealed class ClaimProviderConfig
{
    [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
    public string[] Order { get; set; } = ["claims", "vanilla"];
    public VanillaClaimOptions Vanilla { get; set; } = new();
    public ClaimsOptions Claims { get; set; } = new();
}

public sealed class VanillaClaimOptions
{
    public bool Enabled { get; set; } = true;
}

public sealed class ClaimsOptions
{
    public bool Enabled { get; set; } = true;
    public string ProtectionMode { get; set; } = "AuthorizedUsers";
    public bool ProtectPublicPlots { get; set; }
    public bool ProtectSubPlots { get; set; } = true;
    public bool IncludeAllies { get; set; } = true;
}
