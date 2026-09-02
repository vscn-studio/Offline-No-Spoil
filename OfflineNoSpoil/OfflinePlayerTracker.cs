using System;
using System.Collections.Generic;
using System.Linq;

namespace VSCNStudio.OfflineNoSpoil;

internal sealed class OfflinePlayerTracker
{
    private readonly Dictionary<string, PlayerState> states = new(StringComparer.Ordinal);
    private readonly HashSet<string> onlinePlayers = new(StringComparer.Ordinal);
    private int maxTrackedPlayers;
    private double idleHours;

    internal OfflinePlayerTracker()
        : this(100000, 8760)
    {
    }

    internal OfflinePlayerTracker(OfflineNoSpoilConfig config)
        : this(config.MaxTrackedPlayers, config.PlayerStateIdleHours)
    {
    }

    private OfflinePlayerTracker(int maxTrackedPlayers, double idleHours)
    {
        this.maxTrackedPlayers = Math.Clamp(maxTrackedPlayers, 1, 1000000);
        this.idleHours = double.IsFinite(idleHours) && idleHours > 0 ? idleHours : 8760;
    }

    internal void Reconfigure(OfflineNoSpoilConfig config)
    {
        maxTrackedPlayers = Math.Clamp(config.MaxTrackedPlayers, 1, 1000000);
        idleHours = double.IsFinite(config.PlayerStateIdleHours) && config.PlayerStateIdleHours > 0
            ? config.PlayerStateIdleHours
            : 8760;
    }

    internal int Count => states.Count;

    internal OnlineResult MarkOnline(string playerUid, double now)
    {
        if (!states.TryGetValue(playerUid, out PlayerState? state))
        {
            // A player without a prior disconnect has no offline interval to reconcile.
            // It does not need a stored state until it later disconnects.
            onlinePlayers.Add(playerUid);
            return new OnlineResult(0, 0, false);
        }

        // A second PlayerNowPlaying event can arrive while the first login's
        // inventory job is still queued.  Keep returning the same pending
        // session instead of allowing the caller to complete/remove it.
        if (!state.IsOffline && state.PendingOfflineSessionHours > 0.000001)
        {
            state.LastReferencedHours = SanitizeNow(now);
            onlinePlayers.Add(playerUid);
            return new OnlineResult(
                state.PendingOfflineSessionHours,
                state.Revision,
                true);
        }

        if (!state.IsOffline)
        {
            state.LastReferencedHours = SanitizeNow(now);
            onlinePlayers.Add(playerUid);
            return new OnlineResult(0, state.Revision, false);
        }

        bool wasOffline = state.IsOffline;
        double sessionHours = wasOffline ? Elapsed(state.OfflineSinceHours, now) : 0;
        if (wasOffline)
        {
            state.TotalCompletedOfflineHours = SafeAdd(state.TotalCompletedOfflineHours, sessionHours);
            state.PendingOfflineSessionHours = sessionHours;
            state.IsOffline = false;
            state.OfflineSinceHours = 0;
            state.Revision++;
            state.CompletionEligible = true;
        }

        state.LastReferencedHours = SanitizeNow(now);
        onlinePlayers.Add(playerUid);
        return new OnlineResult(
            sessionHours,
            state.Revision,
            wasOffline && sessionHours > 0.000001);
    }

    internal int MarkOffline(string playerUid, double now)
    {
        onlinePlayers.Remove(playerUid);
        if (!states.TryGetValue(playerUid, out PlayerState? state))
        {
            if (!EnsureCapacity(now)) return 0;
            state = new PlayerState
            {
                IsOffline = true,
                OfflineSinceHours = SanitizeNow(now),
                LastReferencedHours = SanitizeNow(now),
                Revision = 1
            };
            states[playerUid] = state;
            return state.Revision;
        }

        if (!state.IsOffline)
        {
            state.IsOffline = true;
            state.OfflineSinceHours = SanitizeNow(now);
            state.Revision++;
            state.CompletionEligible = false;
        }

        // The previous online reconciliation was interrupted. Its interval
        // must not be added to the next offline session.
        state.PendingOfflineSessionHours = 0;

        state.LastReferencedHours = SanitizeNow(now);

        return state.Revision;
    }

    private bool EnsureCapacity(double now)
    {
        if (states.Count < maxTrackedPlayers) return true;
        RemoveIdleStates(now);
        return states.Count < maxTrackedPlayers;
    }

    internal PlayerSnapshot GetSnapshot(string playerUid, double now)
    {
        if (!states.TryGetValue(playerUid, out PlayerState? state))
        {
            return new PlayerSnapshot(0, true, 0);
        }

        return new PlayerSnapshot(GetTotal(state, now), state.IsOffline, state.Revision);
    }

    internal bool IsOnline(string playerUid)
    {
        return onlinePlayers.Contains(playerUid);
    }

    internal OfflineStateStore Export(double now = double.NaN)
    {
        if (double.IsFinite(now) && now >= 0) RemoveIdleStates(now);
        var store = new OfflineStateStore();
        foreach ((string uid, PlayerState state) in states)
        {
            // An online reconciliation owns in-memory ItemStack references.
            // It cannot safely survive a restart, so only genuine offline
            // baselines are persisted.
            if (!state.IsOffline) continue;
            store.Players[uid] = new PersistedPlayerState
            {
                TotalCompletedOfflineHours = state.TotalCompletedOfflineHours,
                OfflineSinceHours = state.OfflineSinceHours,
                IsOffline = state.IsOffline,
                LastReferencedHours = state.LastReferencedHours
            };
        }

        return store;
    }

    internal int RemoveIdleStates(double now)
    {
        double currentHours = SanitizeNow(now);
        string[] expired = states
            .Where(pair => pair.Value.CompletionEligible && pair.Value.PendingOfflineSessionHours <= 0.000001 &&
                           !onlinePlayers.Contains(pair.Key) && currentHours >= pair.Value.LastReferencedHours &&
                           currentHours - pair.Value.LastReferencedHours >= idleHours)
            .Select(pair => pair.Key)
            .ToArray();
        foreach (string uid in expired) states.Remove(uid);
        return expired.Length;
    }

    internal void Import(OfflineStateStore? store, double now)
    {
        states.Clear();
        onlinePlayers.Clear();
        if (store?.Players is null) return;

        foreach ((string uid, PersistedPlayerState persisted) in store.Players
                     .OrderByDescending(pair => SanitizePersistedReference(pair.Value?.LastReferencedHours, now))
                     .ThenBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (states.Count >= maxTrackedPlayers) break;
            if (string.IsNullOrWhiteSpace(uid) || uid.Length > 256 || persisted is null) continue;
            if (!persisted.IsOffline) continue;
            var state = new PlayerState
            {
                TotalCompletedOfflineHours = SanitizeNonNegative(persisted.TotalCompletedOfflineHours),
                // Older saves can contain online records. They are skipped
                // above because their queued item-reference snapshot cannot
                // be validated after restart.
                IsOffline = true,
                LastReferencedHours = SanitizePersistedReference(persisted.LastReferencedHours, now),
                CompletionEligible = false,
                Revision = 1
            };

            state.OfflineSinceHours = SanitizeOfflineSince(persisted.OfflineSinceHours, now);

            states[uid] = state;
        }
        RemoveIdleStates(now);
    }

    internal bool CompleteOnlineSession(string playerUid, int revision)
    {
        if (!states.TryGetValue(playerUid, out PlayerState? state) ||
            state.IsOffline || !state.CompletionEligible || state.Revision != revision)
            return false;
        state.PendingOfflineSessionHours = 0;
        states.Remove(playerUid);
        return true;
    }

    private static double GetTotal(PlayerState state, double now)
    {
        return state.IsOffline
            ? SafeAdd(state.TotalCompletedOfflineHours, Elapsed(state.OfflineSinceHours, now))
            : state.TotalCompletedOfflineHours;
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

    private static double SanitizeOfflineSince(double value, double now)
    {
        if (!double.IsFinite(value) || value < 0 || value > now) return SanitizeNow(now);
        return value;
    }

    private static double SanitizeNow(double value) => double.IsFinite(value) && value >= 0 ? value : 0;
    private static double SanitizeNonNegative(double value) => double.IsFinite(value) && value >= 0 ? value : 0;
    private static double SanitizePersistedReference(double? value, double now)
    {
        if (value is null || !double.IsFinite(value.Value) || value.Value < 0 || value.Value > now)
            return SanitizeNow(now);
        return value.Value;
    }

    private sealed class PlayerState
    {
        internal double TotalCompletedOfflineHours;
        internal double OfflineSinceHours;
        internal bool IsOffline = true;
        internal double PendingOfflineSessionHours;
        internal double LastReferencedHours;
        internal int Revision;
        internal bool CompletionEligible;
    }
}

internal readonly record struct OnlineResult(
    double OfflineSessionHours,
    int Revision,
    bool SessionNeedsReconciliation);

internal readonly record struct PlayerSnapshot(double TotalOfflineHours, bool IsOffline, int Revision);

internal sealed class OfflineStateStore
{
    public int Version { get; set; } = 5;
    public Dictionary<string, PersistedPlayerState> Players { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, PersistedAccessPolicyState> AccessPolicies { get; set; } = new(StringComparer.Ordinal);
    public long? NextAccessPolicyEpoch { get; set; }
    public double? AccessPolicyLifecycleHours { get; set; }
}

internal sealed class PersistedPlayerState
{
    public double TotalCompletedOfflineHours { get; set; }
    public double OfflineSinceHours { get; set; }
    public bool IsOffline { get; set; }
    public double? LastReferencedHours { get; set; }
}
