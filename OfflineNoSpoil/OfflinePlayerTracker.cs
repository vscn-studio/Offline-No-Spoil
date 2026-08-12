using System;
using System.Collections.Generic;

namespace VSCNStudio.OfflineNoSpoil;

internal sealed class OfflinePlayerTracker
{
    private readonly Dictionary<string, PlayerState> states = new(StringComparer.Ordinal);

    internal int Count => states.Count;

    internal OnlineResult MarkOnline(string playerUid, double now)
    {
        if (!states.TryGetValue(playerUid, out PlayerState? state))
        {
            state = new PlayerState { IsOffline = false, Revision = 1 };
            states[playerUid] = state;
            return new OnlineResult(0, state.Revision);
        }

        double sessionHours = state.IsOffline ? Elapsed(state.OfflineSinceHours, now) : 0;
        if (state.IsOffline)
        {
            state.TotalCompletedOfflineHours = SafeAdd(state.TotalCompletedOfflineHours, sessionHours);
            state.IsOffline = false;
            state.OfflineSinceHours = 0;
            state.Revision++;
        }

        return new OnlineResult(sessionHours, state.Revision);
    }

    internal int MarkOffline(string playerUid, double now)
    {
        if (!states.TryGetValue(playerUid, out PlayerState? state))
        {
            state = new PlayerState
            {
                IsOffline = true,
                OfflineSinceHours = SanitizeNow(now),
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
        }

        return state.Revision;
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
        return states.TryGetValue(playerUid, out PlayerState? state) && !state.IsOffline;
    }

    internal OfflineStateStore Export()
    {
        var store = new OfflineStateStore();
        foreach ((string uid, PlayerState state) in states)
        {
            store.Players[uid] = new PersistedPlayerState
            {
                TotalCompletedOfflineHours = state.TotalCompletedOfflineHours,
                OfflineSinceHours = state.OfflineSinceHours,
                IsOffline = state.IsOffline
            };
        }

        return store;
    }

    internal void Import(OfflineStateStore? store, double now)
    {
        states.Clear();
        if (store?.Players is null) return;

        int imported = 0;
        foreach ((string uid, PersistedPlayerState persisted) in store.Players)
        {
            if (imported >= 100000) break;
            if (string.IsNullOrWhiteSpace(uid) || uid.Length > 256 || persisted is null) continue;

            var state = new PlayerState
            {
                TotalCompletedOfflineHours = SanitizeNonNegative(persisted.TotalCompletedOfflineHours),
                IsOffline = true,
                Revision = 1
            };

            state.OfflineSinceHours = persisted.IsOffline
                ? SanitizeOfflineSince(persisted.OfflineSinceHours, now)
                : SanitizeNow(now);

            states[uid] = state;
            imported++;
        }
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

    private sealed class PlayerState
    {
        internal double TotalCompletedOfflineHours;
        internal double OfflineSinceHours;
        internal bool IsOffline = true;
        internal int Revision;
    }
}

internal readonly record struct OnlineResult(double OfflineSessionHours, int Revision);
internal readonly record struct PlayerSnapshot(double TotalOfflineHours, bool IsOffline, int Revision);

internal sealed class OfflineStateStore
{
    public int Version { get; set; } = 3;
    public Dictionary<string, PersistedPlayerState> Players { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, PersistedAccessPolicyState> AccessPolicies { get; set; } = new(StringComparer.Ordinal);
}

internal sealed class PersistedPlayerState
{
    public double TotalCompletedOfflineHours { get; set; }
    public double OfflineSinceHours { get; set; }
    public bool IsOffline { get; set; }
}
