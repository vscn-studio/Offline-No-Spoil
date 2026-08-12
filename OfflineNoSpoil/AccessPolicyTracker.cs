using System;
using System.Collections.Generic;
using System.Linq;

namespace VSCNStudio.OfflineNoSpoil;

internal sealed class AccessPolicyTracker
{
    private const int MaxPolicies = 10000;
    private const int MaxPoliciesPerPrincipal = 8192;
    private const int MaxPrincipalReferences = 20000;
    private readonly Dictionary<string, AccessPolicyState> states = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> policiesByPlayer = new(StringComparer.Ordinal);
    private readonly Dictionary<int, HashSet<string>> policiesByGroup = new();
    private int principalReferenceCount;

    internal bool EnsurePolicy(ContainerAccessPolicy policy, double now, bool hasAuthorizedPlayerOnline)
    {
        if (states.TryGetValue(policy.Key, out AccessPolicyState? existing))
        {
            if (existing.Policy.HasSameDefinition(policy))
            {
                SetProtectionState(existing, !hasAuthorizedPlayerOnline, now, true);
                return true;
            }

            if (!CanReplacePolicy(existing.Policy, policy)) return false;

            bool stateChanged = SetProtectionState(existing, !hasAuthorizedPlayerOnline, now, true);
            Unindex(existing.Policy);
            Index(policy);
            existing.Policy = policy;
            if (!stateChanged) existing.Revision++;
            return true;
        }

        if (states.Count >= MaxPolicies || !CanIndex(policy)) return false;
        states[policy.Key] = new AccessPolicyState
        {
            Policy = policy,
            IsProtected = !hasAuthorizedPlayerOnline,
            ProtectedSinceHours = SanitizeNow(now),
            Revision = 1
        };
        Index(policy);
        return true;
    }

    internal bool TryGetPolicy(string key, out ContainerAccessPolicy? policy)
    {
        if (states.TryGetValue(key, out AccessPolicyState? state))
        {
            policy = state.Policy;
            return true;
        }

        policy = null;
        return false;
    }

    internal bool TryGetSnapshot(
        string key,
        double now,
        bool hasAuthorizedPlayerOnline,
        out AccessPolicySnapshot snapshot,
        out bool stateChanged)
    {
        if (!states.TryGetValue(key, out AccessPolicyState? state))
        {
            snapshot = default;
            stateChanged = false;
            return false;
        }

        stateChanged = SetProtectionState(state, !hasAuthorizedPlayerOnline, now, false);
        snapshot = new AccessPolicySnapshot(GetTotal(state, now), state.IsProtected, state.Revision);
        return true;
    }

    internal bool TryGetCurrentSnapshot(string key, double now, out AccessPolicySnapshot snapshot)
    {
        if (!states.TryGetValue(key, out AccessPolicyState? state))
        {
            snapshot = default;
            return false;
        }

        snapshot = new AccessPolicySnapshot(GetTotal(state, now), state.IsProtected, state.Revision);
        return true;
    }

    internal bool SetAuthorizedPlayerOnline(string key, bool online, double now)
    {
        return states.TryGetValue(key, out AccessPolicyState? state) &&
               SetProtectionState(state, !online, now, true);
    }

    internal HashSet<string> GetAffectedPolicyKeys(string playerUid, IEnumerable<int> groupIds)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        if (policiesByPlayer.TryGetValue(playerUid, out HashSet<string>? playerPolicies))
            keys.UnionWith(playerPolicies);
        foreach (int groupId in groupIds)
        {
            if (policiesByGroup.TryGetValue(groupId, out HashSet<string>? groupPolicies))
                keys.UnionWith(groupPolicies);
        }
        return keys;
    }

    internal Dictionary<string, PersistedAccessPolicyState> Export(double now)
    {
        var store = new Dictionary<string, PersistedAccessPolicyState>(StringComparer.Ordinal);
        foreach ((string key, AccessPolicyState state) in states)
        {
            store[key] = new PersistedAccessPolicyState
            {
                TotalProtectedHours = GetTotal(state, now),
                PlayerUids = state.Policy.PlayerUids,
                GroupIds = state.Policy.GroupIds,
                ScopeKey = state.Policy.ScopeKey
            };
        }
        return store;
    }

    internal void Import(Dictionary<string, PersistedAccessPolicyState>? store, double now)
    {
        states.Clear();
        policiesByPlayer.Clear();
        policiesByGroup.Clear();
        principalReferenceCount = 0;
        if (store is null) return;

        foreach ((string key, PersistedAccessPolicyState persisted) in store)
        {
            if (states.Count >= MaxPolicies) break;
            if (persisted is null || key.Length != 64) continue;
            if (!ContainerAccessPolicy.TryRestore(
                    persisted.PlayerUids,
                    persisted.GroupIds,
                    persisted.ScopeKey,
                    key,
                    out ContainerAccessPolicy? policy))
                continue;
            if (!CanIndex(policy!)) continue;

            states[key] = new AccessPolicyState
            {
                Policy = policy!,
                TotalCompletedProtectedHours = SanitizeNonNegative(persisted.TotalProtectedHours),
                ProtectedSinceHours = SanitizeNow(now),
                IsProtected = true,
                Revision = 1
            };
            Index(policy!);
        }
    }

    private bool CanReplacePolicy(ContainerAccessPolicy previous, ContainerAccessPolicy next)
    {
        int projectedReferences = principalReferenceCount
                                  - previous.PlayerUids.Length
                                  - previous.GroupIds.Length
                                  + next.PlayerUids.Length
                                  + next.GroupIds.Length;
        if (projectedReferences > MaxPrincipalReferences) return false;

        foreach (string playerUid in next.PlayerUids)
        {
            int count = policiesByPlayer.TryGetValue(playerUid, out HashSet<string>? keys) ? keys.Count : 0;
            bool alreadyIndexed = previous.PlayerUids.Contains(playerUid, StringComparer.Ordinal);
            if (!alreadyIndexed && count >= MaxPoliciesPerPrincipal) return false;
        }

        foreach (int groupId in next.GroupIds)
        {
            int count = policiesByGroup.TryGetValue(groupId, out HashSet<string>? keys) ? keys.Count : 0;
            bool alreadyIndexed = Array.BinarySearch(previous.GroupIds, groupId) >= 0;
            if (!alreadyIndexed && count >= MaxPoliciesPerPrincipal) return false;
        }

        return true;
    }

    private bool CanIndex(ContainerAccessPolicy policy)
    {
        return principalReferenceCount + policy.PlayerUids.Length + policy.GroupIds.Length <= MaxPrincipalReferences &&
               policy.PlayerUids.All(uid => !policiesByPlayer.TryGetValue(uid, out HashSet<string>? keys) || keys.Count < MaxPoliciesPerPrincipal) &&
               policy.GroupIds.All(groupId => !policiesByGroup.TryGetValue(groupId, out HashSet<string>? keys) || keys.Count < MaxPoliciesPerPrincipal);
    }

    private void Index(ContainerAccessPolicy policy)
    {
        principalReferenceCount += policy.PlayerUids.Length + policy.GroupIds.Length;
        foreach (string playerUid in policy.PlayerUids)
        {
            if (!policiesByPlayer.TryGetValue(playerUid, out HashSet<string>? keys))
                policiesByPlayer[playerUid] = keys = new HashSet<string>(StringComparer.Ordinal);
            keys.Add(policy.Key);
        }
        foreach (int groupId in policy.GroupIds)
        {
            if (!policiesByGroup.TryGetValue(groupId, out HashSet<string>? keys))
                policiesByGroup[groupId] = keys = new HashSet<string>(StringComparer.Ordinal);
            keys.Add(policy.Key);
        }
    }

    private void Unindex(ContainerAccessPolicy policy)
    {
        principalReferenceCount -= policy.PlayerUids.Length + policy.GroupIds.Length;
        foreach (string playerUid in policy.PlayerUids)
        {
            if (!policiesByPlayer.TryGetValue(playerUid, out HashSet<string>? keys)) continue;
            keys.Remove(policy.Key);
            if (keys.Count == 0) policiesByPlayer.Remove(playerUid);
        }

        foreach (int groupId in policy.GroupIds)
        {
            if (!policiesByGroup.TryGetValue(groupId, out HashSet<string>? keys)) continue;
            keys.Remove(policy.Key);
            if (keys.Count == 0) policiesByGroup.Remove(groupId);
        }
    }

    private static bool SetProtectionState(
        AccessPolicyState state,
        bool isProtected,
        double now,
        bool preserveCompletedProtection)
    {
        if (state.IsProtected == isProtected) return false;
        if (state.IsProtected && preserveCompletedProtection)
            state.TotalCompletedProtectedHours = SafeAdd(
                state.TotalCompletedProtectedHours,
                Elapsed(state.ProtectedSinceHours, now));
        state.IsProtected = isProtected;
        state.ProtectedSinceHours = isProtected ? SanitizeNow(now) : 0;
        state.Revision++;
        return true;
    }

    private static double GetTotal(AccessPolicyState state, double now)
    {
        return state.IsProtected
            ? SafeAdd(state.TotalCompletedProtectedHours, Elapsed(state.ProtectedSinceHours, now))
            : state.TotalCompletedProtectedHours;
    }

    private static double Elapsed(double start, double now)
    {
        if (!double.IsFinite(start) || !double.IsFinite(now)) return 0;
        return Math.Max(0, now - start);
    }

    private static double SafeAdd(double left, double right)
    {
        double result = left + right;
        return double.IsFinite(result) && result >= 0 ? result : left;
    }

    private static double SanitizeNow(double value) => double.IsFinite(value) && value >= 0 ? value : 0;
    private static double SanitizeNonNegative(double value) => double.IsFinite(value) && value >= 0 ? value : 0;

    private sealed class AccessPolicyState
    {
        internal required ContainerAccessPolicy Policy;
        internal double TotalCompletedProtectedHours;
        internal double ProtectedSinceHours;
        internal bool IsProtected;
        internal int Revision;
    }
}

internal readonly record struct AccessPolicySnapshot(double TotalProtectedHours, bool IsProtected, int Revision);

internal sealed class PersistedAccessPolicyState
{
    public double TotalProtectedHours { get; set; }
    public string[] PlayerUids { get; set; } = Array.Empty<string>();
    public int[] GroupIds { get; set; } = Array.Empty<int>();
    public string? ScopeKey { get; set; }
}
