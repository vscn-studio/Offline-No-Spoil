using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace VSCNStudio.OfflineNoSpoil;

/// <summary>Server-side lookup. Only Unclaimed delegates to the next provider.</summary>
public interface IClaimProvider
{
    ClaimAccess GetClaim(BlockPos position, int maxPrincipals);
}

/// <summary>Private lists all authorized players, including offline users, and Vintage Story group IDs.</summary>
public readonly record struct ClaimAccess(
    ClaimKind Kind, IReadOnlyCollection<string>? PlayerUids = null, IReadOnlyCollection<int>? GroupIds = null);

public enum ClaimKind
{
    Unclaimed, Private, Public, Overlapping, Unknown, Unprotected, LastOpener, WhenUnattended, TooManyPrincipals
}

internal sealed class VanillaClaimProvider(System.Func<BlockPos, LandClaim[]?> lookup) : IClaimProvider
{
    public ClaimAccess GetClaim(BlockPos position, int maxPrincipals) => lookup(position) switch
    {
        null or [] => new(ClaimKind.Unclaimed),
        [var claim] => Describe(claim, maxPrincipals),
        _ => new(ClaimKind.Overlapping)
    };

    internal static ClaimAccess Describe(LandClaim? claim, int maxPrincipals)
    {
        if (claim is null) return new(ClaimKind.Unknown);
        if (claim.AllowUseEveryone) return new(ClaimKind.Public);
        var players = new HashSet<string>(StringComparer.Ordinal);
        var groups = new HashSet<int>();
        if (ValidUid(claim.OwnedByPlayerUid)) players.Add(claim.OwnedByPlayerUid);
        if (claim.OwnedByPlayerGroupUid is > 0 and <= int.MaxValue)
            groups.Add((int)claim.OwnedByPlayerGroupUid);
        if (players.Count == 0 && groups.Count == 0) return new(ClaimKind.Unknown);
        if (players.Count + groups.Count > maxPrincipals) return new(ClaimKind.TooManyPrincipals);

        if (claim.PermittedPlayerUids is not null)
            foreach (var (uid, flags) in claim.PermittedPlayerUids)
            {
                if (ValidUid(uid) && (flags & EnumBlockAccessFlags.Use) != 0) players.Add(uid);
                if (players.Count + groups.Count > maxPrincipals) return new(ClaimKind.TooManyPrincipals);
            }
        if (claim.PermittedPlayerGroupIds is not null)
            foreach (var (id, flags) in claim.PermittedPlayerGroupIds)
            {
                if (id > 0 && (flags & EnumBlockAccessFlags.Use) != 0) groups.Add(id);
                if (players.Count + groups.Count > maxPrincipals) return new(ClaimKind.TooManyPrincipals);
            }

        return new(ClaimKind.Private, players, groups);
    }

    private static bool ValidUid(string? uid) => !string.IsNullOrWhiteSpace(uid) && uid.Length <= 256;
}

internal sealed class ClaimPolicyResolver
{
    private readonly Dictionary<string, IClaimProvider> providers = new(StringComparer.OrdinalIgnoreCase);

    internal void Register(string id, IClaimProvider provider)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(provider);
        providers.Add(id.Trim(), provider);
    }

    internal void Clear() => providers.Clear();

    internal bool TryResolve(
        OfflineNoSpoilConfig config, BlockPos position, string? lastUser, bool? crockUsed,
        System.Func<BlockPos, bool> isFoodShelves, Action<string, string> warnOnce, out ContainerAccessPolicy? policy)
    {
        policy = null;
        ClaimAccess access = new(ClaimKind.Unclaimed);
        string? providerId = null;
        foreach (string id in config.ClaimProviders.Order)
        {
            if (!providers.TryGetValue(id, out var provider)) continue;
            bool vanilla = id.Equals("vanilla", StringComparison.OrdinalIgnoreCase);
            if (vanilla && !config.ClaimProviders.Vanilla.Enabled) continue;
            if (id.Equals("claims", StringComparison.OrdinalIgnoreCase) && !config.ClaimProviders.Claims.Enabled) continue;
            try
            {
                access = provider.GetClaim(position, config.MaxClaimPolicyPrincipals);
                if (access.Kind == ClaimKind.Unclaimed) continue;
                if (access.Kind == ClaimKind.Private)
                {
                    if (ContainerAccessPolicy.TryCreate(access.PlayerUids, access.GroupIds,
                            config.MaxClaimPolicyPrincipals, out policy, out var reason)) return true;
                    warnOnce($"claim:{id}:{reason}", $"Invalid access policy from {id} at {position} ({reason}). Using normal spoilage.");
                    return false;
                }
                if (access.Kind == ClaimKind.TooManyPrincipals)
                    warnOnce($"claim:{id}:limit", $"Claim provider {id} exceeded MaxClaimPolicyPrincipals at {position}. Using normal spoilage.");
                if (!vanilla) providerId = id;
                break;
            }
            catch (Exception ex)
            {
                warnOnce($"claim:{id}:error", $"Claim provider {id} failed at {position}. Using normal spoilage. {ex.GetBaseException().Message}");
                return false;
            }
        }

        bool protect = access.Kind switch
        {
            ClaimKind.Unclaimed => config.ProtectUnclaimedContainers,
            ClaimKind.Public => config.ProtectPublicClaimContainers,
            ClaimKind.Overlapping => config.ProtectOverlappingClaimContainers,
            ClaimKind.Unknown => config.ProtectUnknownClaimContainers,
            ClaimKind.LastOpener or ClaimKind.WhenUnattended => true,
            _ => false
        };
        if (!protect) return false;

        // A sealed, untouched crock and an unused FoodShelves container have no opener yet.
        bool unattended = crockUsed.HasValue ? !crockUsed.Value :
            access.Kind == ClaimKind.WhenUnattended ||
            (access.Kind != ClaimKind.LastOpener && config.FallbackContainerProtectionMode == "WhenUnattended") ||
            (lastUser is null && isFoodShelves(position));
        string scope = providerId is null ? position.ToString() : $"{providerId.ToLowerInvariant()}:{position}";
        return unattended
            ? ContainerAccessPolicy.TryCreateUnattendedFallback(scope, out policy)
            : ContainerAccessPolicy.TryCreateFallback(scope, lastUser, out policy);
    }
}
