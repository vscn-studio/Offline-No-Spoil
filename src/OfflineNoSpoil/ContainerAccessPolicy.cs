using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Vintagestory.API.Common;

namespace VSCNStudio.OfflineNoSpoil;

internal sealed class ContainerAccessPolicy
{
    private const string UnattendedFallbackUid = "__offlineNoSpoil_unattended__";
    internal const int MaxPrincipals = 256;
    internal const int DefaultMaxPrincipals = MaxPrincipals;
    private const int MaxScopeKeyLength = 256;

    private ContainerAccessPolicy(string key, string[] playerUids, int[] groupIds, string? scopeKey = null)
    {
        Key = key;
        ScopeKey = scopeKey;
        PlayerUids = playerUids;
        GroupIds = groupIds;
    }

    internal string Key { get; }
    internal string? ScopeKey { get; }
    internal bool IsFallback => !string.IsNullOrEmpty(ScopeKey);
    internal bool IsUnattendedFallback => IsFallback && PlayerUids.Length == 1 && PlayerUids[0] == UnattendedFallbackUid;
    internal string[] PlayerUids { get; }
    internal int[] GroupIds { get; }
    internal int PrincipalCount => IsUnattendedFallback ? 0 : PlayerUids.Length + GroupIds.Length;
    internal IEnumerable<string> IndexedPlayerUids => IsUnattendedFallback ? Array.Empty<string>() : PlayerUids;

    internal static bool TryCreate(LandClaim? claim, out ContainerAccessPolicy? policy)
    {
        return TryCreate(claim, DefaultMaxPrincipals, out policy, out _);
    }

    internal static bool TryCreate(
        LandClaim? claim,
        int maxPrincipals,
        out ContainerAccessPolicy? policy,
        out ContainerPolicyFailureReason failureReason)
    {
        policy = null;
        failureReason = ContainerPolicyFailureReason.None;
        if (claim is null)
        {
            failureReason = ContainerPolicyFailureReason.MissingClaim;
            return false;
        }
        if (claim.AllowUseEveryone)
        {
            failureReason = ContainerPolicyFailureReason.PublicClaim;
            return false;
        }
        bool hasPlayerOwner = !string.IsNullOrWhiteSpace(claim.OwnedByPlayerUid) && claim.OwnedByPlayerUid.Length <= 256;
        bool hasGroupOwner = claim.OwnedByPlayerGroupUid is > 0 and <= int.MaxValue;
        if (!hasPlayerOwner && !hasGroupOwner)
        {
            failureReason = ContainerPolicyFailureReason.MissingOwner;
            return false;
        }

        var playerUids = new HashSet<string>(StringComparer.Ordinal);
        var groupIds = new HashSet<int>();
        AddPlayer(playerUids, claim.OwnedByPlayerUid);
        if (hasGroupOwner)
            groupIds.Add((int)claim.OwnedByPlayerGroupUid);

        if (claim.PermittedPlayerUids is not null)
        {
            foreach ((string playerUid, EnumBlockAccessFlags flags) in claim.PermittedPlayerUids)
            {
                if ((flags & EnumBlockAccessFlags.Use) != 0) AddPlayer(playerUids, playerUid);
            }
        }

        if (claim.PermittedPlayerGroupIds is not null)
        {
            foreach ((int groupId, EnumBlockAccessFlags flags) in claim.PermittedPlayerGroupIds)
            {
                if (groupId > 0 && (flags & EnumBlockAccessFlags.Use) != 0) groupIds.Add(groupId);
            }
        }

        return TryCreate(playerUids, groupIds, maxPrincipals, out policy, out failureReason);
    }

    internal static bool TryRestore(
        IEnumerable<string>? playerUids,
        IEnumerable<int>? groupIds,
        string? scopeKey,
        string expectedKey,
        out ContainerAccessPolicy? policy)
    {
        return TryRestore(playerUids, groupIds, scopeKey, expectedKey, DefaultMaxPrincipals, out policy, out _);
    }

    internal static bool TryRestore(
        IEnumerable<string>? playerUids,
        IEnumerable<int>? groupIds,
        string? scopeKey,
        string expectedKey,
        int maxPrincipals,
        out ContainerAccessPolicy? policy,
        out ContainerPolicyFailureReason failureReason)
    {
        failureReason = ContainerPolicyFailureReason.None;
        if (!string.IsNullOrEmpty(scopeKey))
        {
            string[] players = (playerUids ?? Array.Empty<string>()).ToArray();
            if (players.Length != 1 || (groupIds ?? Array.Empty<int>()).Any())
            {
                policy = null;
                failureReason = ContainerPolicyFailureReason.InvalidFallback;
                return false;
            }

            bool restored = string.Equals(players[0], UnattendedFallbackUid, StringComparison.Ordinal)
                ? TryCreateUnattendedFallback(scopeKey, out policy)
                : TryCreateFallback(scopeKey, players[0], out policy);
            if (!restored)
            {
                failureReason = ContainerPolicyFailureReason.InvalidFallback;
                return false;
            }
        }
        else if (!TryCreate(playerUids, groupIds, maxPrincipals, out policy, out failureReason))
        {
            return false;
        }

        if (string.Equals(policy!.Key, expectedKey, StringComparison.Ordinal)) return true;
        policy = null;
        failureReason = ContainerPolicyFailureReason.KeyMismatch;
        return false;
    }

    internal static bool TryCreateFallback(string scopeKey, string? lastOpenerUid, out ContainerAccessPolicy? policy)
    {
        string? playerUid = NormalizePlayerUid(lastOpenerUid);
        if (string.IsNullOrWhiteSpace(scopeKey) || scopeKey.Length > MaxScopeKeyLength || playerUid is null)
        {
            policy = null;
            return false;
        }

        policy = new ContainerAccessPolicy(
            ComputeFallbackKey(scopeKey),
            new[] { playerUid },
            Array.Empty<int>(),
            scopeKey);
        return true;
    }

    internal static bool TryCreateUnattendedFallback(string scopeKey, out ContainerAccessPolicy? policy)
    {
        if (string.IsNullOrWhiteSpace(scopeKey) || scopeKey.Length > MaxScopeKeyLength)
        {
            policy = null;
            return false;
        }

        policy = new ContainerAccessPolicy(
            ComputeFallbackKey($"U:{scopeKey}"),
            new[] { UnattendedFallbackUid },
            Array.Empty<int>(),
            scopeKey);
        return true;
    }

    internal bool AllowsPlayer(IPlayer player)
    {
        return AllowsPlayer(
            player.PlayerUID,
            (player.Groups ?? Array.Empty<PlayerGroupMembership>()).Select(membership => membership.GroupUid));
    }

    internal bool AllowsPlayer(string? playerUid, IEnumerable<int>? groupIds)
    {
        if (!string.IsNullOrEmpty(playerUid) &&
            Array.BinarySearch(PlayerUids, playerUid, StringComparer.Ordinal) >= 0)
            return true;
        return (groupIds ?? Array.Empty<int>()).Any(groupId => Array.BinarySearch(GroupIds, groupId) >= 0);
    }

    internal bool HasSameDefinition(ContainerAccessPolicy other)
    {
        return string.Equals(ScopeKey, other.ScopeKey, StringComparison.Ordinal) &&
               PlayerUids.SequenceEqual(other.PlayerUids, StringComparer.Ordinal) &&
               GroupIds.SequenceEqual(other.GroupIds);
    }

    private static bool TryCreate(
        IEnumerable<string>? playerUids,
        IEnumerable<int>? groupIds,
        int maxPrincipals,
        out ContainerAccessPolicy? policy,
        out ContainerPolicyFailureReason failureReason)
    {
        policy = null;
        failureReason = ContainerPolicyFailureReason.None;
        maxPrincipals = Math.Clamp(maxPrincipals, 1, 65536);
        string[] players = (playerUids ?? Array.Empty<string>())
            .Where(uid => !string.IsNullOrWhiteSpace(uid) && uid.Length <= 256)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(uid => uid, StringComparer.Ordinal)
            .Take(maxPrincipals + 1)
            .ToArray();
        int[] groups = (groupIds ?? Array.Empty<int>())
            .Where(groupId => groupId > 0)
            .Distinct()
            .OrderBy(groupId => groupId)
            .Take(maxPrincipals + 1)
            .ToArray();

        if (players.Length + groups.Length == 0)
        {
            failureReason = ContainerPolicyFailureReason.EmptyPolicy;
            return false;
        }
        if (players.Length > maxPrincipals || groups.Length > maxPrincipals || players.Length + groups.Length > maxPrincipals)
        {
            failureReason = ContainerPolicyFailureReason.TooManyPrincipals;
            return false;
        }

        policy = new ContainerAccessPolicy(ComputeLandClaimKey(players, groups), players, groups);
        return true;
    }

    private static bool TryCreate(
        IEnumerable<string>? playerUids,
        IEnumerable<int>? groupIds,
        out ContainerAccessPolicy? policy)
    {
        return TryCreate(playerUids, groupIds, DefaultMaxPrincipals, out policy, out _);
    }

    private static string ComputeLandClaimKey(IEnumerable<string> playerUids, IEnumerable<int> groupIds)
    {
        var value = new StringBuilder();
        foreach (string playerUid in playerUids)
            value.Append('P').Append(playerUid.Length).Append(':').Append(playerUid).Append(';');
        foreach (int groupId in groupIds)
            value.Append('G').Append(groupId).Append(';');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value.ToString())));
    }

    private static string ComputeFallbackKey(string scopeKey)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"F:{scopeKey}")));
    }

    private static void AddPlayer(HashSet<string> playerUids, string? playerUid)
    {
        if (!string.IsNullOrWhiteSpace(playerUid) && playerUid.Length <= 256) playerUids.Add(playerUid);
    }

    private static string? NormalizePlayerUid(string? playerUid)
    {
        return !string.IsNullOrWhiteSpace(playerUid) && playerUid.Length <= 256 ? playerUid : null;
    }
}

internal enum ContainerPolicyFailureReason
{
    None,
    MissingClaim,
    PublicClaim,
    MissingOwner,
    EmptyPolicy,
    TooManyPrincipals,
    InvalidFallback,
    KeyMismatch
}
