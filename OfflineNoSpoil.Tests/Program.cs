using Vintagestory.API.Common;
using VSCNStudio.OfflineNoSpoil;

var tests = new (string Name, Action Run)[]
{
    ("glob matcher", TestGlobMatcher),
    ("offline tracker", TestOfflineTracker),
    ("offline tracker persistence", TestOfflineTrackerPersistence),
    ("land claim access policy", TestLandClaimAccessPolicy),
    ("fallback access policy", TestFallbackAccessPolicy),
    ("access policy tracker", TestAccessPolicyTracker),
    ("access policy persistence", TestAccessPolicyPersistence),
    ("fallback access policy persistence", TestFallbackAccessPolicyPersistence),
    ("perish factor", TestPerishFactor),
    ("configuration limits", TestConfigurationLimits)
};

foreach ((string name, Action run) in tests)
{
    run();
    Console.WriteLine($"PASS {name}");
}

return;

static void TestGlobMatcher()
{
    Assert(GlobMatcher.Matches("game:chest-east", "game:chest-*"));
    Assert(GlobMatcher.Matches("ChiselTools:ChiseledChest-East", "chiseltools:chiseledchest-*"));
    Assert(!GlobMatcher.Matches("game:forge", "game:chest-*"));
    Assert(GlobMatcher.Matches("game:crate", "game:cr?te"));
}

static void TestOfflineTracker()
{
    var tracker = new OfflinePlayerTracker();
    OnlineResult first = tracker.MarkOnline("player", 100);
    AssertNear(0, first.OfflineSessionHours);
    tracker.MarkOffline("player", 110);
    PlayerSnapshot offline = tracker.GetSnapshot("player", 130);
    Assert(offline.IsOffline);
    AssertNear(20, offline.TotalOfflineHours);
    OnlineResult joined = tracker.MarkOnline("player", 130);
    AssertNear(20, joined.OfflineSessionHours);
    Assert(!tracker.GetSnapshot("player", 140).IsOffline);
}

static void TestOfflineTrackerPersistence()
{
    var tracker = new OfflinePlayerTracker();
    tracker.MarkOnline("player", 100);
    tracker.MarkOffline("player", 140);
    OfflineStateStore store = tracker.Export();

    var restored = new OfflinePlayerTracker();
    restored.Import(store, 150);
    OnlineResult joined = restored.MarkOnline("player", 160);
    AssertNear(20, joined.OfflineSessionHours);
    AssertNear(20, restored.GetSnapshot("player", 160).TotalOfflineHours);
}

static void TestLandClaimAccessPolicy()
{
    var publicClaim = new LandClaim
    {
        OwnedByPlayerUid = "owner",
        AllowUseEveryone = true
    };
    Assert(!ContainerAccessPolicy.TryCreate(publicClaim, out _));
    Assert(!ContainerAccessPolicy.TryCreate(new LandClaim(), out _));

    var claim = new LandClaim
    {
        OwnedByPlayerUid = "owner",
        OwnedByPlayerGroupUid = 10,
        PermittedPlayerUids = new Dictionary<string, EnumBlockAccessFlags>
        {
            ["builder"] = EnumBlockAccessFlags.BuildOrBreak,
            ["friend"] = EnumBlockAccessFlags.Use
        },
        PermittedPlayerGroupIds = new Dictionary<int, EnumBlockAccessFlags>
        {
            [20] = EnumBlockAccessFlags.Use | EnumBlockAccessFlags.Traverse,
            [30] = EnumBlockAccessFlags.Traverse
        }
    };

    Assert(ContainerAccessPolicy.TryCreate(claim, out ContainerAccessPolicy? policy));
    Assert(policy!.AllowsPlayer("owner", Array.Empty<int>()));
    Assert(policy.AllowsPlayer("member", new[] { 10 }));
    Assert(policy.AllowsPlayer("friend", Array.Empty<int>()));
    Assert(policy.AllowsPlayer("member", new[] { 20 }));
    Assert(!policy.AllowsPlayer("builder", Array.Empty<int>()));
    Assert(!policy.AllowsPlayer("visitor", new[] { 30 }));

    var excessiveClaim = new LandClaim { OwnedByPlayerUid = "owner" };
    excessiveClaim.PermittedPlayerUids = Enumerable.Range(0, ContainerAccessPolicy.MaxPrincipals)
        .ToDictionary(index => $"player-{index}", _ => EnumBlockAccessFlags.Use);
    Assert(!ContainerAccessPolicy.TryCreate(excessiveClaim, out _));
}

static void TestAccessPolicyTracker()
{
    Assert(ContainerAccessPolicy.TryCreate(new LandClaim { OwnedByPlayerUid = "owner" }, out ContainerAccessPolicy? policy));
    var tracker = new AccessPolicyTracker();
    Assert(tracker.EnsurePolicy(policy!, 100, true));
    Assert(tracker.TryGetSnapshot(policy!.Key, 110, true, out AccessPolicySnapshot online, out _));
    Assert(!online.IsProtected);
    AssertNear(0, online.TotalProtectedHours);

    Assert(tracker.SetAuthorizedPlayerOnline(policy.Key, false, 110));
    Assert(tracker.TryGetSnapshot(policy.Key, 110, false, out AccessPolicySnapshot offline, out bool stateChanged));
    Assert(!stateChanged && offline.IsProtected);
    Assert(tracker.TryGetSnapshot(policy.Key, 130, false, out offline, out _));
    AssertNear(20, offline.TotalProtectedHours);
    Assert(tracker.SetAuthorizedPlayerOnline(policy.Key, true, 140));
    Assert(tracker.TryGetSnapshot(policy.Key, 140, true, out online, out stateChanged));
    Assert(!stateChanged && !online.IsProtected);
    AssertNear(30, online.TotalProtectedHours);

    Assert(tracker.SetAuthorizedPlayerOnline(policy.Key, false, 150));
    Assert(tracker.TryGetSnapshot(policy.Key, 170, true, out online, out stateChanged));
    Assert(stateChanged && !online.IsProtected);
    AssertNear(30, online.TotalProtectedHours);
}

static void TestFallbackAccessPolicy()
{
    Assert(ContainerAccessPolicy.TryCreateFallback("10, 20, 30 : 0", "player-a", out ContainerAccessPolicy? policy));
    Assert(policy!.IsFallback);
    Assert(policy.ScopeKey == "10, 20, 30 : 0");
    Assert(policy.AllowsPlayer("player-a", Array.Empty<int>()));
    Assert(!policy.AllowsPlayer("player-b", Array.Empty<int>()));

    var tracker = new AccessPolicyTracker();
    Assert(tracker.EnsurePolicy(policy, 100, false));
    Assert(tracker.TryGetSnapshot(policy.Key, 110, false, out AccessPolicySnapshot offline, out _));
    AssertNear(10, offline.TotalProtectedHours);

    Assert(ContainerAccessPolicy.TryCreateFallback(policy.ScopeKey!, "player-b", out ContainerAccessPolicy? switched));
    Assert(tracker.EnsurePolicy(switched!, 120, true));
    Assert(tracker.TryGetPolicy(policy.Key, out ContainerAccessPolicy? current));
    Assert(current!.AllowsPlayer("player-b", Array.Empty<int>()));
    Assert(!current.AllowsPlayer("player-a", Array.Empty<int>()));
    Assert(tracker.TryGetSnapshot(policy.Key, 130, true, out AccessPolicySnapshot online, out _));
    Assert(!online.IsProtected);
    AssertNear(20, online.TotalProtectedHours);
}

static void TestAccessPolicyPersistence()
{
    Assert(ContainerAccessPolicy.TryCreate(new LandClaim
    {
        OwnedByPlayerUid = "owner",
        PermittedPlayerGroupIds = new Dictionary<int, EnumBlockAccessFlags>
        {
            [20] = EnumBlockAccessFlags.Use
        }
    }, out ContainerAccessPolicy? policy));

    var tracker = new AccessPolicyTracker();
    Assert(tracker.EnsurePolicy(policy!, 100, false));
    Dictionary<string, PersistedAccessPolicyState> store = tracker.Export(120);

    var restored = new AccessPolicyTracker();
    restored.Import(store, 130);
    Assert(restored.TryGetSnapshot(policy!.Key, 140, false, out AccessPolicySnapshot snapshot, out _));
    AssertNear(30, snapshot.TotalProtectedHours);
    Assert(restored.GetAffectedPolicyKeys("owner", Array.Empty<int>()).Contains(policy.Key));
    Assert(restored.GetAffectedPolicyKeys("member", new[] { 20 }).Contains(policy.Key));
}

static void TestFallbackAccessPolicyPersistence()
{
    Assert(ContainerAccessPolicy.TryCreateFallback("1, 2, 3 : 0", "player-b", out ContainerAccessPolicy? policy));
    var tracker = new AccessPolicyTracker();
    Assert(tracker.EnsurePolicy(policy!, 100, false));
    Dictionary<string, PersistedAccessPolicyState> store = tracker.Export(120);

    var restored = new AccessPolicyTracker();
    restored.Import(store, 130);
    Assert(restored.TryGetPolicy(policy!.Key, out ContainerAccessPolicy? restoredPolicy));
    Assert(restoredPolicy!.IsFallback);
    Assert(restoredPolicy.AllowsPlayer("player-b", Array.Empty<int>()));
    Assert(restored.TryGetSnapshot(policy!.Key, 140, false, out AccessPolicySnapshot snapshot, out _));
    AssertNear(30, snapshot.TotalProtectedHours);
}

static void TestPerishFactor()
{
    AssertNear(0.5, PerishReconciler.ComputePerishFactor(100, 120, 10));
    AssertNear(0, PerishReconciler.ComputePerishFactor(100, 120, 30));
    AssertNear(1, PerishReconciler.ComputePerishFactor(100, 120, 0));
    AssertNear(1, PerishReconciler.ComputePerishFactor(120, 120, 10));
}

static void TestConfigurationLimits()
{
    var defaults = new OfflineNoSpoilConfig();
    Assert(defaults.ProtectUnclaimedContainers);
    Assert(defaults.ProtectPublicClaimContainers);
    Assert(defaults.ProtectOverlappingClaimContainers);
    Assert(defaults.ProtectUnknownClaimContainers);

    var config = new OfflineNoSpoilConfig
    {
        ContainerSpoilMultiplier = float.NaN,
        MaxContainerSlotsPerTick = 8,
        MaxSlotsPerContainer = 1000,
        MaxNestedDepth = 100,
        MaxOwnerContainersScheduledPerEvent = 100000
    };
    config.Validate();
    AssertNear(0, config.ContainerSpoilMultiplier);
    Assert(config.MaxSlotsPerContainer == 8);
    Assert(config.MaxNestedDepth == 16);
    Assert(config.MaxOwnerContainersScheduledPerEvent == 8192);
}

static void Assert(bool condition)
{
    if (!condition) throw new InvalidOperationException("Assertion failed.");
}

static void AssertNear(double expected, double actual)
{
    if (Math.Abs(expected - actual) > 0.00001)
        throw new InvalidOperationException($"Expected {expected}, got {actual}.");
}
