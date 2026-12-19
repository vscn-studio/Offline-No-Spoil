using System;
using System.Collections.Generic;
using System.Linq;

namespace VSCNStudio.OfflineNoSpoil;

internal sealed class AccessPolicyTracker
{
    internal const int DefaultMaxPolicies = 10000;
    internal const int DefaultMaxPoliciesPerPrincipal = 8192;
    internal const int DefaultMaxPrincipalReferences = 20000;
    internal const double DefaultIdleHours = 720;
    private const long LegacyEpochSeed = 1_000_000_000_000_000_000;

    private int maxPolicies;
    private int maxPoliciesPerPrincipal;
    private int maxPrincipalReferences;
    private int maxClaimPolicyPrincipals;
    private double idleHours;
    private readonly Dictionary<string, AccessPolicyState> states = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SortedSet<string>> policiesByPlayer = new(StringComparer.Ordinal);
    private readonly Dictionary<int, SortedSet<string>> policiesByGroup = new();
    private int principalReferenceCount;
    private double lifecycleHours;
    private long nextEpoch = 1;

    internal AccessPolicyTracker()
        : this(DefaultMaxPolicies, DefaultMaxPoliciesPerPrincipal, DefaultMaxPrincipalReferences, ContainerAccessPolicy.DefaultMaxPrincipals, DefaultIdleHours)
    {
    }

    internal AccessPolicyTracker(OfflineNoSpoilConfig config)
        : this(
            config.MaxAccessPolicies,
            config.MaxAccessPoliciesPerPrincipal,
            config.MaxAccessPolicyPrincipalReferences,
            config.MaxClaimPolicyPrincipals,
            config.AccessPolicyIdleHours)
    {
    }

    private AccessPolicyTracker(
        int maxPolicies,
        int maxPoliciesPerPrincipal,
        int maxPrincipalReferences,
        int maxClaimPolicyPrincipals,
        double idleHours)
    {
        this.maxPolicies = Math.Clamp(maxPolicies, 1, 100000);
        this.maxPoliciesPerPrincipal = Math.Clamp(maxPoliciesPerPrincipal, 1, 100000);
        this.maxPrincipalReferences = Math.Clamp(maxPrincipalReferences, 1, 1000000);
        this.maxClaimPolicyPrincipals = Math.Clamp(maxClaimPolicyPrincipals, 1, 65536);
        this.idleHours = double.IsFinite(idleHours) && idleHours > 0 ? idleHours : DefaultIdleHours;
    }

    internal void Reconfigure(OfflineNoSpoilConfig config)
    {
        maxPolicies = Math.Clamp(config.MaxAccessPolicies, 1, 100000);
        maxPoliciesPerPrincipal = Math.Clamp(config.MaxAccessPoliciesPerPrincipal, 1, 100000);
        maxPrincipalReferences = Math.Clamp(config.MaxAccessPolicyPrincipalReferences, 1, 1000000);
        maxClaimPolicyPrincipals = Math.Clamp(config.MaxClaimPolicyPrincipals, 1, 65536);
        idleHours = double.IsFinite(config.AccessPolicyIdleHours) && config.AccessPolicyIdleHours > 0
            ? config.AccessPolicyIdleHours
            : DefaultIdleHours;
    }

    internal int Count => states.Count;
    internal int PrincipalReferenceCount => principalReferenceCount;
    internal int ActiveBindingCount => states.Values.Sum(state => state.BindingCount);
    internal long NextEpochForPersistence => nextEpoch;
    internal double LifecycleHoursForPersistence => lifecycleHours;

    internal bool EnsurePolicy(ContainerAccessPolicy policy, double now, bool hasAuthorizedPlayerOnline)
    {
        return EnsurePolicy(policy, now, hasAuthorizedPlayerOnline, out _);
    }

    internal bool EnsurePolicy(
        ContainerAccessPolicy policy,
        double now,
        bool hasAuthorizedPlayerOnline,
        out AccessPolicyEnsureFailureReason failureReason)
    {
        failureReason = AccessPolicyEnsureFailureReason.None;
        if (policy is null)
        {
            failureReason = AccessPolicyEnsureFailureReason.InvalidPolicy;
            return false;
        }

        double currentHours = SanitizeNow(now);
        double currentLifecycleHours = AdvanceLifecycle(now);
        if (states.TryGetValue(policy.Key, out AccessPolicyState? existing))
        {
            existing.LastReferencedHours = currentLifecycleHours;
            if (existing.Policy.HasSameDefinition(policy))
            {
                SetProtectionState(existing, !hasAuthorizedPlayerOnline, currentHours, true);
                return true;
            }

            if (!CanReplacePolicy(existing.Policy, policy))
            {
                EvictOldestUnboundPolicies(
                    () => CanReplacePolicy(existing.Policy, policy),
                    policy.Key);
                if (!CanReplacePolicy(existing.Policy, policy))
                {
                    failureReason = AccessPolicyEnsureFailureReason.CapacityExceeded;
                    return false;
                }
            }

            bool stateChanged = SetProtectionState(existing, !hasAuthorizedPlayerOnline, currentHours, true);
            Unindex(existing.Policy);
            Index(policy);
            existing.Policy = policy;
            existing.LastReferencedHours = currentLifecycleHours;
            if (!stateChanged) existing.Revision++;
            return true;
        }

        if (states.Count >= maxPolicies)
        {
            RemoveIdlePolicies(currentLifecycleHours);
            EvictOldestUnboundPolicies(() => states.Count < maxPolicies);
        }
        if (states.Count >= maxPolicies)
        {
            failureReason = AccessPolicyEnsureFailureReason.PolicyLimitReached;
            return false;
        }
        if (!CanIndex(policy))
        {
            RemoveIdlePolicies(currentLifecycleHours);
            EvictOldestUnboundPolicies(() => CanIndex(policy));
            if (!CanIndex(policy))
            {
                failureReason = AccessPolicyEnsureFailureReason.CapacityExceeded;
                return false;
            }
        }

        states[policy.Key] = new AccessPolicyState
        {
            Policy = policy,
            IsProtected = !hasAuthorizedPlayerOnline,
            ProtectedSinceHours = currentHours,
            LastReferencedHours = currentLifecycleHours,
            Epoch = AllocateEpoch(),
            Revision = 1
        };
        Index(policy);
        return true;
    }

    internal bool RegisterReference(string key, double now)
    {
        if (!states.TryGetValue(key, out AccessPolicyState? state)) return false;
        state.BindingCount++;
        state.LastReferencedHours = AdvanceLifecycle(now);
        return true;
    }

    internal void ReleaseReference(string key, double now)
    {
        if (!states.TryGetValue(key, out AccessPolicyState? state)) return;
        if (state.BindingCount > 0) state.BindingCount--;
        state.LastReferencedHours = AdvanceLifecycle(now);
    }

    internal int RemoveIdlePolicies(double now)
    {
        double currentHours = AdvanceLifecycle(now);
        var expired = states
            .Where(pair => pair.Value.BindingCount == 0 && currentHours - pair.Value.LastReferencedHours >= idleHours)
            .Select(pair => pair.Key)
            .ToArray();
        return RemoveUnboundPolicies(expired);
    }

    /// <summary>
    /// Removes explicitly selected, unloaded policy records.  This is used after
    /// save-time compaction so the in-memory indexes do not retain records that
    /// were intentionally omitted from persistent state.
    /// </summary>
    internal int RemoveUnboundPolicies(IEnumerable<string>? keys)
    {
        if (keys is null) return 0;

        int removed = 0;
        foreach (string key in keys
                     .Where(key => !string.IsNullOrEmpty(key))
                     .Distinct(StringComparer.Ordinal)
                     .ToArray())
        {
            if (!states.TryGetValue(key, out AccessPolicyState? state) || state.BindingCount != 0) continue;
            RemoveState(key, state);
            removed++;
        }
        return removed;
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

        state.LastReferencedHours = AdvanceLifecycle(now);
        stateChanged = SetProtectionState(state, !hasAuthorizedPlayerOnline, now, false);
        snapshot = new AccessPolicySnapshot(GetTotal(state, now), state.IsProtected, state.Revision, state.Epoch);
        return true;
    }

    internal bool TryGetCurrentSnapshot(string key, double now, out AccessPolicySnapshot snapshot)
    {
        if (!states.TryGetValue(key, out AccessPolicyState? state))
        {
            snapshot = default;
            return false;
        }

        state.LastReferencedHours = AdvanceLifecycle(now);
        snapshot = new AccessPolicySnapshot(GetTotal(state, now), state.IsProtected, state.Revision, state.Epoch);
        return true;
    }

    internal bool SetAuthorizedPlayerOnline(string key, bool online, double now)
    {
        if (!states.TryGetValue(key, out AccessPolicyState? state)) return false;
        state.LastReferencedHours = AdvanceLifecycle(now);
        return SetProtectionState(state, !online, SanitizeNow(now), true);
    }

    internal IReadOnlyList<string> GetAffectedPolicyKeys(
        string playerUid,
        IEnumerable<int> groupIds,
        int maximum,
        string? afterKey,
        out bool hasMore)
    {
        maximum = Math.Max(1, maximum);
        hasMore = false;

        var cursors = new List<PolicyKeyCursor>();
        try
        {
            AddPolicyCursor(playerUid, policiesByPlayer, afterKey, cursors);
            foreach (int groupId in (groupIds ?? Array.Empty<int>()).Distinct())
                AddPolicyCursor(groupId, policiesByGroup, afterKey, cursors);

            var queue = new PriorityQueue<PolicyKeyCursor, string>(StringComparer.Ordinal);
            foreach (PolicyKeyCursor cursor in cursors)
            {
                if (cursor.MoveNext()) queue.Enqueue(cursor, cursor.Current!);
            }

            var page = new List<string>(Math.Min(maximum, 256));
            while (queue.Count > 0 && page.Count < maximum)
            {
                queue.TryDequeue(out PolicyKeyCursor? cursor, out string? key);
                if (cursor is null || key is null) break;
                page.Add(key);
                AdvanceCursor(queue, cursor);

                // Consume duplicate keys from other principals.  The next call
                // starts strictly after the last emitted key, so duplicate
                // cursors do not cause a policy to be emitted twice.
                while (queue.TryPeek(out _, out string? duplicateKey) &&
                       string.Equals(duplicateKey, key, StringComparison.Ordinal))
                {
                    queue.TryDequeue(out PolicyKeyCursor? duplicate, out _);
                    if (duplicate is not null) AdvanceCursor(queue, duplicate);
                }
            }

            hasMore = queue.Count > 0;
            return page;
        }
        finally
        {
            foreach (PolicyKeyCursor cursor in cursors) cursor.Dispose();
        }
    }

    internal IReadOnlyList<string> GetAffectedPolicyKeys(string playerUid, IEnumerable<int> groupIds, int maximum)
    {
        return GetAffectedPolicyKeys(playerUid, groupIds, maximum, null, out _);
    }

    /// <summary>
    /// Returns the complete affected-policy set in stable order.  Event handlers
    /// should use the cursor overload above to process this list in bounded
    /// batches without dropping a state transition.
    /// </summary>
    internal HashSet<string> GetAffectedPolicyKeys(string playerUid, IEnumerable<int> groupIds)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        string? afterKey = null;
        do
        {
            IReadOnlyList<string> page = GetAffectedPolicyKeys(playerUid, groupIds, 1024, afterKey, out bool hasMore);
            foreach (string key in page) result.Add(key);
            if (page.Count == 0 || !hasMore) break;
            afterKey = page[^1];
        }
        while (true);
        return result;
    }

    internal IReadOnlyList<string> GetAffectedPolicyKeysForGroup(int groupId)
    {
        return policiesByGroup.TryGetValue(groupId, out SortedSet<string>? values)
            ? values.ToArray()
            : Array.Empty<string>();
    }

    private static void AddPolicyCursor<TPrincipal>(
        TPrincipal principal,
        Dictionary<TPrincipal, SortedSet<string>> index,
        string? afterKey,
        List<PolicyKeyCursor> cursors)
        where TPrincipal : notnull
    {
        if (!index.TryGetValue(principal, out SortedSet<string>? values)) return;
        IEnumerator<string> enumerator;
        if (string.IsNullOrEmpty(afterKey))
        {
            enumerator = values.GetEnumerator();
        }
        else
        {
            try
            {
                enumerator = values.GetViewBetween(afterKey, new string(char.MaxValue, 64)).GetEnumerator();
            }
            catch (ArgumentException)
            {
                return;
            }
        }

        var cursor = new PolicyKeyCursor(enumerator, afterKey);
        cursors.Add(cursor);
    }

    private static void AdvanceCursor(PriorityQueue<PolicyKeyCursor, string> queue, PolicyKeyCursor cursor)
    {
        if (cursor.MoveNext()) queue.Enqueue(cursor, cursor.Current!);
    }

    private sealed class PolicyKeyCursor : IDisposable
    {
        private readonly IEnumerator<string> enumerator;
        private readonly string? afterKey;

        internal PolicyKeyCursor(IEnumerator<string> enumerator, string? afterKey)
        {
            this.enumerator = enumerator;
            this.afterKey = afterKey;
        }

        internal string? Current => enumerator.Current;

        internal bool MoveNext()
        {
            while (enumerator.MoveNext())
            {
                if (afterKey is null || string.CompareOrdinal(enumerator.Current, afterKey) > 0)
                    return true;
            }
            return false;
        }

        public void Dispose() => enumerator.Dispose();
    }

    internal Dictionary<string, PersistedAccessPolicyState> Export(double now)
    {
        RemoveIdlePolicies(now);
        var store = new Dictionary<string, PersistedAccessPolicyState>(StringComparer.Ordinal);
        foreach ((string key, AccessPolicyState state) in states)
        {
            store[key] = new PersistedAccessPolicyState
            {
                TotalProtectedHours = GetTotal(state, now),
                PlayerUids = state.Policy.PlayerUids.ToArray(),
                GroupIds = state.Policy.GroupIds.ToArray(),
                ScopeKey = state.Policy.ScopeKey,
                LastReferencedHours = state.LastReferencedHours,
                Epoch = state.Epoch
            };
        }
        return store;
    }

    internal AccessPolicyImportResult Import(Dictionary<string, PersistedAccessPolicyState>? store, double now)
    {
        return Import(store, now, null, null);
    }

    internal AccessPolicyImportResult Import(
        Dictionary<string, PersistedAccessPolicyState>? store,
        double now,
        long? persistedNextEpoch,
        double? persistedLifecycleHours = null)
    {
        states.Clear();
        policiesByPlayer.Clear();
        policiesByGroup.Clear();
        principalReferenceCount = 0;
        lifecycleHours = SanitizeLifecycleHours(persistedLifecycleHours) ?? 0;
        AdvanceLifecycle(now);

        bool hasPersistedEpochSeed = NormalizePersistedEpoch(persistedNextEpoch) != 0;
        nextEpoch = hasPersistedEpochSeed
            ? NormalizePersistedEpoch(persistedNextEpoch)
            : store is null ? 1 : LegacyEpochSeed;
        if (store is null) return default;

        int invalid = 0;
        int expired = 0;
        int policyLimit = 0;
        int capacity = 0;
        int reassignedEpochs = 0;
        int imported = 0;
        var usedEpochs = new HashSet<long>();

        // Import order must not depend on the JSON object's member order.  Recent
        // records win when an administrator lowers a configured capacity.
        IEnumerable<(string Key, PersistedAccessPolicyState State, double ReferenceHours)> candidates = store
            .Where(pair => pair.Value is not null)
            .Select(pair => (Key: pair.Key, State: pair.Value, ReferenceHours: SanitizePersistedReference(pair.Value.LastReferencedHours, lifecycleHours)))
            .OrderByDescending(candidate => candidate.ReferenceHours)
            .ThenBy(candidate => candidate.Key, StringComparer.Ordinal);

        foreach ((string key, PersistedAccessPolicyState persisted, double referenceHours) in candidates)
        {
            if (key.Length != 64)
            {
                invalid++;
                continue;
            }
            if (HasExpired(referenceHours, lifecycleHours))
            {
                expired++;
                continue;
            }
            if (states.Count >= maxPolicies)
            {
                policyLimit++;
                continue;
            }
            if (!ContainerAccessPolicy.TryRestore(
                    persisted.PlayerUids,
                    persisted.GroupIds,
                    persisted.ScopeKey,
                    key,
                    maxClaimPolicyPrincipals,
                    out ContainerAccessPolicy? policy,
                    out _))
            {
                invalid++;
                continue;
            }
            if (!CanIndex(policy!))
            {
                capacity++;
                continue;
            }

            long epoch = NormalizePersistedEpoch(persisted.Epoch);
            if (epoch == 0 || !usedEpochs.Add(epoch))
            {
                epoch = AllocateUnusedEpoch(usedEpochs);
                usedEpochs.Add(epoch);
                reassignedEpochs++;
            }
            states[key] = new AccessPolicyState
            {
                Policy = policy!,
                TotalCompletedProtectedHours = SanitizeNonNegative(persisted.TotalProtectedHours),
                ProtectedSinceHours = SanitizeNow(now),
                LastReferencedHours = referenceHours,
                IsProtected = true,
                Epoch = epoch,
                Revision = 1
            };
            Index(policy!);
            imported++;
        }

        EnsureNextEpochUnused(usedEpochs);
        return new AccessPolicyImportResult(imported, invalid, expired, policyLimit, capacity, reassignedEpochs);
    }

    private bool CanReplacePolicy(ContainerAccessPolicy previous, ContainerAccessPolicy next)
    {
        if (next.PrincipalCount > maxClaimPolicyPrincipals) return false;
        int projectedReferences = principalReferenceCount
                                  - previous.PrincipalCount
                                  + next.PrincipalCount;
        if (projectedReferences > maxPrincipalReferences) return false;

        foreach (string playerUid in next.IndexedPlayerUids)
        {
            int count = policiesByPlayer.TryGetValue(playerUid, out SortedSet<string>? keys) ? keys.Count : 0;
            bool alreadyIndexed = previous.IndexedPlayerUids.Contains(playerUid, StringComparer.Ordinal);
            if (!alreadyIndexed && count >= maxPoliciesPerPrincipal) return false;
        }

        foreach (int groupId in next.GroupIds)
        {
            int count = policiesByGroup.TryGetValue(groupId, out SortedSet<string>? keys) ? keys.Count : 0;
            bool alreadyIndexed = Array.BinarySearch(previous.GroupIds, groupId) >= 0;
            if (!alreadyIndexed && count >= maxPoliciesPerPrincipal) return false;
        }

        return true;
    }

    private bool CanIndex(ContainerAccessPolicy policy)
    {
        return policy.PrincipalCount <= maxClaimPolicyPrincipals &&
               principalReferenceCount + policy.PrincipalCount <= maxPrincipalReferences &&
               policy.IndexedPlayerUids.All(uid => !policiesByPlayer.TryGetValue(uid, out SortedSet<string>? keys) || keys.Count < maxPoliciesPerPrincipal) &&
               policy.GroupIds.All(groupId => !policiesByGroup.TryGetValue(groupId, out SortedSet<string>? keys) || keys.Count < maxPoliciesPerPrincipal);
    }

    private void EvictOldestUnboundPolicies(Func<bool> capacityAvailable, string? excludedKey = null)
    {
        if (capacityAvailable()) return;

        string[] candidates = states
            .Where(pair => pair.Value.BindingCount == 0 && !string.Equals(pair.Key, excludedKey, StringComparison.Ordinal))
            .OrderBy(pair => pair.Value.LastReferencedHours)
            .ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => pair.Key)
            .ToArray();

        foreach (string key in candidates)
        {
            if (!states.TryGetValue(key, out AccessPolicyState? state) || state.BindingCount != 0) continue;
            RemoveState(key, state);
            if (capacityAvailable()) return;
        }
    }

    private void RemoveState(string key, AccessPolicyState state)
    {
        Unindex(state.Policy);
        states.Remove(key);
    }

    private void Index(ContainerAccessPolicy policy)
    {
        principalReferenceCount += policy.PrincipalCount;
        foreach (string playerUid in policy.IndexedPlayerUids)
        {
            if (!policiesByPlayer.TryGetValue(playerUid, out SortedSet<string>? keys))
                policiesByPlayer[playerUid] = keys = new SortedSet<string>(StringComparer.Ordinal);
            keys.Add(policy.Key);
        }
        foreach (int groupId in policy.GroupIds)
        {
            if (!policiesByGroup.TryGetValue(groupId, out SortedSet<string>? keys))
                policiesByGroup[groupId] = keys = new SortedSet<string>(StringComparer.Ordinal);
            keys.Add(policy.Key);
        }
    }

    private void Unindex(ContainerAccessPolicy policy)
    {
        principalReferenceCount = Math.Max(0, principalReferenceCount - policy.PrincipalCount);
        foreach (string playerUid in policy.IndexedPlayerUids)
        {
            if (!policiesByPlayer.TryGetValue(playerUid, out SortedSet<string>? keys)) continue;
            keys.Remove(policy.Key);
            if (keys.Count == 0) policiesByPlayer.Remove(playerUid);
        }

        foreach (int groupId in policy.GroupIds)
        {
            if (!policiesByGroup.TryGetValue(groupId, out SortedSet<string>? keys)) continue;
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
    private static double SanitizePersistedReference(double? value, double now)
    {
        if (value is null || !double.IsFinite(value.Value) || value.Value < 0 || value.Value > now)
            return SanitizeNow(now);
        return value.Value;
    }

    private static double? SanitizeLifecycleHours(double? value)
    {
        return value is >= 0 && double.IsFinite(value.Value) ? value.Value : null;
    }

    private double AdvanceLifecycle(double gameHours)
    {
        double candidate = SanitizeNow(gameHours);
        if (candidate > lifecycleHours) lifecycleHours = candidate;
        return lifecycleHours;
    }

    private bool HasExpired(double referenceHours, double now)
    {
        return now >= referenceHours && now - referenceHours >= idleHours;
    }

    private long AllocateEpoch()
    {
        long epoch = nextEpoch;
        nextEpoch = IncrementEpoch(nextEpoch);
        return epoch;
    }

    private long AllocateUnusedEpoch(HashSet<long> usedEpochs)
    {
        for (int attempts = 0; attempts < usedEpochs.Count + 2; attempts++)
        {
            long epoch = AllocateEpoch();
            if (!usedEpochs.Contains(epoch)) return epoch;
        }

        // The policy limit is bounded far below the positive Int64 domain.  This
        // fallback is defensive for malformed persisted data with repeated epochs.
        long fallback = 1;
        while (usedEpochs.Contains(fallback)) fallback = IncrementEpoch(fallback);
        nextEpoch = IncrementEpoch(fallback);
        return fallback;
    }

    private void EnsureNextEpochUnused(HashSet<long> usedEpochs)
    {
        while (usedEpochs.Contains(nextEpoch)) nextEpoch = IncrementEpoch(nextEpoch);
    }

    private static long IncrementEpoch(long epoch)
    {
        return epoch >= long.MaxValue ? 1 : epoch + 1;
    }

    private static long NormalizePersistedEpoch(long? value)
    {
        return value is > 0 ? value.Value : 0;
    }

    private sealed class AccessPolicyState
    {
        internal required ContainerAccessPolicy Policy;
        internal double TotalCompletedProtectedHours;
        internal double ProtectedSinceHours;
        internal double LastReferencedHours;
        internal int BindingCount;
        internal long Epoch;
        internal bool IsProtected;
        internal int Revision;
    }
}

internal readonly record struct AccessPolicyImportResult(
    int Imported,
    int Invalid,
    int Expired,
    int SkippedByPolicyLimit,
    int SkippedByCapacity,
    int ReassignedEpochs)
{
    internal int Skipped => Invalid + Expired + SkippedByPolicyLimit + SkippedByCapacity;
}

internal enum AccessPolicyEnsureFailureReason
{
    None,
    InvalidPolicy,
    PolicyLimitReached,
    CapacityExceeded
}

internal readonly record struct AccessPolicySnapshot(double TotalProtectedHours, bool IsProtected, int Revision, long Epoch = 0);

internal sealed class PersistedAccessPolicyState
{
    public double TotalProtectedHours { get; set; }
    public string[] PlayerUids { get; set; } = Array.Empty<string>();
    public int[] GroupIds { get; set; } = Array.Empty<int>();
    public string? ScopeKey { get; set; }
    public double? LastReferencedHours { get; set; }
    public long? Epoch { get; set; }
}
