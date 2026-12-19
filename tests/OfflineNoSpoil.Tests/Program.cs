using HarmonyLib;
using Newtonsoft.Json.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;
using VSCNStudio.OfflineNoSpoil;

var tests = new (string Name, Action Run)[]
{
    ("glob matcher", TestGlobMatcher),
    ("offline tracker", TestOfflineTracker),
    ("offline tracker pending session", TestOfflineTrackerPendingSession),
    ("offline tracker capacity and ttl", TestOfflineTrackerCapacityAndTtl),
    ("offline tracker persistence", TestOfflineTrackerPersistence),
    ("land claim access policy", TestLandClaimAccessPolicy),
    ("claim provider priority and configuration", ClaimProviderTests.Routing),
    ("claim fallback and failure isolation", ClaimProviderTests.Fallback),
    ("claim permission changes and persistence", ClaimProviderTests.Permissions),
    ("fallback access policy", TestFallbackAccessPolicy),
    ("policy failure reasons", TestPolicyFailureReasons),
    ("access policy tracker", TestAccessPolicyTracker),
    ("access policy cursor", TestAccessPolicyCursor),
    ("access policy lifecycle", TestAccessPolicyLifecycle),
    ("access policy import lifecycle", TestAccessPolicyImportLifecycle),
    ("access policy deterministic capacity recovery", TestAccessPolicyDeterministicCapacityRecovery),
    ("access policy import limits", TestAccessPolicyImportLimits),
    ("access policy persistence", TestAccessPolicyPersistence),
    ("fallback access policy persistence", TestFallbackAccessPolicyPersistence),
    ("unattended fallback access policy", TestUnattendedFallbackAccessPolicy),
    ("crock first-use protection rules", TestCrockFirstUseProtectionRules),
    ("crock last-user access policy", TestCrockLastUserAccessPolicy),
    ("crock interaction validation", TestCrockInteractionValidation),
    ("crock state persistence", TestCrockStatePersistence),
    ("crock patch compatibility", TestCrockPatchCompatibility),
    ("FoodShelves compatibility discovery", TestFoodShelvesCompatibilityDiscovery),
    ("FoodShelves animation mesh cache recovery", FoodShelvesMeshTests.Run),
    ("FoodShelves external-open persistence", TestFoodShelvesExternalOpenPersistence),
    ("container tooltip last user", TestContainerTooltipLastUser),
    ("perish factor", TestPerishFactor),
    ("player spoilage cap", TestPlayerSpoilageCap),
    ("actual perish cap", TestActualPerishCap),
    ("configuration limits", TestConfigurationLimits)
};

if (Environment.GetEnvironmentVariable("CLAIMS_TEST_DLL") is { Length: > 0 } dll)
{
    ClaimProviderTests.InstalledClaims(dll);
    Console.WriteLine("PASS Claims installed DLL plot, city, allies and subplot permissions");
}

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

static void TestOfflineTrackerPendingSession()
{
    var tracker = new OfflinePlayerTracker();
    tracker.MarkOnline("player", 0);
    tracker.MarkOffline("player", 10);

    OnlineResult first = tracker.MarkOnline("player", 30);
    Assert(first.SessionNeedsReconciliation);
    AssertNear(20, first.OfflineSessionHours);
    int revision = first.Revision;

    // Duplicate login notifications must be idempotent while the inventory
    // queue is still draining.
    OnlineResult duplicate = tracker.MarkOnline("player", 31);
    Assert(duplicate.SessionNeedsReconciliation);
    Assert(duplicate.Revision == revision);
    AssertNear(20, duplicate.OfflineSessionHours);

    OfflineStateStore store = tracker.Export(31);
    var restored = new OfflinePlayerTracker();
    restored.Import(store, 31);
    OnlineResult afterRestart = restored.MarkOnline("player", 40);
    AssertNear(0, afterRestart.OfflineSessionHours);
    Assert(!afterRestart.SessionNeedsReconciliation);

    // An interrupted login clears its unfinished reconciliation interval;
    // only the following, real offline interval can be protected next time.
    var interrupted = new OfflinePlayerTracker();
    interrupted.MarkOnline("player", 0);
    interrupted.MarkOffline("player", 10);
    interrupted.MarkOnline("player", 30);
    interrupted.MarkOffline("player", 35);
    OnlineResult resumed = interrupted.MarkOnline("player", 50);
    AssertNear(15, resumed.OfflineSessionHours);
}

static void TestOfflineTrackerCapacityAndTtl()
{
    var config = new OfflineNoSpoilConfig
    {
        MaxTrackedPlayers = 1,
        PlayerStateIdleHours = 5
    };
    config.Validate();
    var tracker = new OfflinePlayerTracker(config);

    Assert(tracker.MarkOffline("a", 0) == 1);
    Assert(tracker.MarkOffline("b", 1) == 0);
    OnlineResult joined = tracker.MarkOnline("a", 2);
    AssertNear(2, joined.OfflineSessionHours);
    Assert(tracker.CompleteOnlineSession("a", joined.Revision));
    Assert(tracker.MarkOffline("b", 3) == 1);
    Assert(tracker.RemoveIdleStates(7) == 0);
    joined = tracker.MarkOnline("b", 8);
    AssertNear(5, joined.OfflineSessionHours);
    Assert(tracker.CompleteOnlineSession("b", joined.Revision));
    Assert(tracker.Count == 0);

    var restored = new OfflinePlayerTracker(config);
    restored.Import(new OfflineStateStore
    {
        Players = new Dictionary<string, PersistedPlayerState>(StringComparer.Ordinal)
        {
            ["stale"] = new PersistedPlayerState { IsOffline = false, LastReferencedHours = 0 }
        }
    }, 1);
    Assert(restored.Count == 0);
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

static void TestAccessPolicyCursor()
{
    var config = new OfflineNoSpoilConfig
    {
        MaxAccessPolicies = 16,
        MaxAccessPoliciesPerPrincipal = 16,
        MaxAccessPolicyPrincipalReferences = 64,
        MaxClaimPolicyPrincipals = 2,
        AccessPolicyIdleHours = 1000
    };
    config.Validate();
    var tracker = new AccessPolicyTracker(config);
    var expected = new HashSet<string>(StringComparer.Ordinal);
    for (int index = 1; index <= 5; index++)
    {
        var claim = new LandClaim { OwnedByPlayerUid = "owner", OwnedByPlayerGroupUid = (uint)index };
        Assert(ContainerAccessPolicy.TryCreate(claim, config.MaxClaimPolicyPrincipals, out ContainerAccessPolicy? policy, out _));
        Assert(tracker.EnsurePolicy(policy!, index, false));
        expected.Add(policy!.Key);
    }

    var actual = new HashSet<string>(StringComparer.Ordinal);
    string? afterKey = null;
    while (true)
    {
        IReadOnlyList<string> page = tracker.GetAffectedPolicyKeys("owner", Array.Empty<int>(), 2, afterKey, out bool hasMore);
        foreach (string key in page) Assert(actual.Add(key));
        if (!hasMore) break;
        Assert(page.Count > 0);
        afterKey = page[^1];
    }
    Assert(actual.SetEquals(expected));
}

static void TestPolicyFailureReasons()
{
    var claim = new LandClaim { OwnedByPlayerUid = "owner" };
    claim.PermittedPlayerUids = Enumerable.Range(0, 8)
        .ToDictionary(index => $"player-{index}", _ => EnumBlockAccessFlags.Use);

    Assert(!ContainerAccessPolicy.TryCreate(claim, 4, out _, out ContainerPolicyFailureReason reason));
    Assert(reason == ContainerPolicyFailureReason.TooManyPrincipals);
    Assert(ContainerAccessPolicy.TryCreate(claim, 16, out ContainerAccessPolicy? policy, out reason));
    Assert(reason == ContainerPolicyFailureReason.None);
    Assert(policy!.PlayerUids.Length == 9);
}

static void TestAccessPolicyLifecycle()
{
    var config = new OfflineNoSpoilConfig
    {
        MaxAccessPolicies = 1,
        MaxAccessPoliciesPerPrincipal = 1,
        MaxAccessPolicyPrincipalReferences = 2,
        MaxClaimPolicyPrincipals = 8,
        AccessPolicyIdleHours = 10
    };
    config.Validate();

    Assert(ContainerAccessPolicy.TryCreate(new LandClaim { OwnedByPlayerUid = "a" }, 8, out ContainerAccessPolicy? first, out _));
    Assert(ContainerAccessPolicy.TryCreate(new LandClaim { OwnedByPlayerUid = "b" }, 8, out ContainerAccessPolicy? second, out _));
    ContainerAccessPolicy firstPolicy = first!;
    ContainerAccessPolicy secondPolicy = second!;
    var tracker = new AccessPolicyTracker(config);
    Assert(tracker.EnsurePolicy(firstPolicy, 0, false, out AccessPolicyEnsureFailureReason firstFailure));
    Assert(firstFailure == AccessPolicyEnsureFailureReason.None);
    Assert(tracker.TryGetCurrentSnapshot(firstPolicy.Key, 0, out AccessPolicySnapshot firstEpoch));
    Assert(tracker.RegisterReference(firstPolicy.Key, 1));
    Assert(!tracker.EnsurePolicy(secondPolicy, 20, false, out AccessPolicyEnsureFailureReason limitFailure));
    Assert(limitFailure == AccessPolicyEnsureFailureReason.PolicyLimitReached);

    tracker.ReleaseReference(firstPolicy.Key, 20);
    Assert(tracker.RemoveIdlePolicies(29) == 0);
    Assert(tracker.RemoveIdlePolicies(30) == 1);
    Assert(tracker.Count == 0);
    Assert(tracker.EnsurePolicy(firstPolicy, 31, false, out _));
    Assert(tracker.TryGetCurrentSnapshot(firstPolicy.Key, 31, out AccessPolicySnapshot recreatedEpoch));
    Assert(recreatedEpoch.Epoch != firstEpoch.Epoch);

    Dictionary<string, PersistedAccessPolicyState> persisted = tracker.Export(33);
    Assert(persisted[firstPolicy.Key].LastReferencedHours == 31);
    var restored = new AccessPolicyTracker(config);
    restored.Import(persisted, 40);
    Assert(restored.TryGetCurrentSnapshot(firstPolicy.Key, 41, out AccessPolicySnapshot snapshot));
    Assert(snapshot.Epoch != 0);
}

static void TestAccessPolicyImportLifecycle()
{
    var config = new OfflineNoSpoilConfig
    {
        MaxAccessPolicies = 1,
        MaxAccessPoliciesPerPrincipal = 2,
        MaxAccessPolicyPrincipalReferences = 2,
        MaxClaimPolicyPrincipals = 2,
        AccessPolicyIdleHours = 10
    };
    config.Validate();

    Assert(ContainerAccessPolicy.TryCreate(new LandClaim { OwnedByPlayerUid = "a" }, 2, out ContainerAccessPolicy? first, out _));
    Assert(ContainerAccessPolicy.TryCreate(new LandClaim { OwnedByPlayerUid = "b" }, 2, out ContainerAccessPolicy? second, out _));
    var tracker = new AccessPolicyTracker(config);
    Assert(tracker.EnsurePolicy(first!, 100, false));
    Assert(tracker.TryGetCurrentSnapshot(first!.Key, 100, out AccessPolicySnapshot firstSnapshot));
    Dictionary<string, PersistedAccessPolicyState> store = tracker.Export(105);

    var restored = new AccessPolicyTracker(config);
    AccessPolicyImportResult imported = restored.Import(store, 106, tracker.NextEpochForPersistence, tracker.LifecycleHoursForPersistence);
    Assert(imported.Imported == 1);
    Assert(restored.TryGetCurrentSnapshot(first!.Key, 106, out AccessPolicySnapshot restoredSnapshot));
    Assert(restoredSnapshot.Epoch == firstSnapshot.Epoch);
    Assert(restored.RemoveIdlePolicies(116) == 1);
    Assert(restored.EnsurePolicy(second!, 116, false));
    Assert(restored.TryGetCurrentSnapshot(second!.Key, 116, out AccessPolicySnapshot recreated));
    Assert(recreated.Epoch != firstSnapshot.Epoch);

    var rollback = new AccessPolicyTracker(config);
    rollback.Import(store, 1, tracker.NextEpochForPersistence, tracker.LifecycleHoursForPersistence);
    Assert(rollback.RemoveIdlePolicies(2) == 0);
}

static void TestAccessPolicyDeterministicCapacityRecovery()
{
    var config = new OfflineNoSpoilConfig
    {
        MaxAccessPolicies = 2,
        MaxAccessPoliciesPerPrincipal = 2,
        MaxAccessPolicyPrincipalReferences = 2,
        MaxClaimPolicyPrincipals = 1,
        AccessPolicyIdleHours = 1000
    };
    config.Validate();

    Assert(ContainerAccessPolicy.TryCreate(new LandClaim { OwnedByPlayerUid = "a" }, 1, out ContainerAccessPolicy? first, out _));
    Assert(ContainerAccessPolicy.TryCreate(new LandClaim { OwnedByPlayerUid = "b" }, 1, out ContainerAccessPolicy? second, out _));
    Assert(ContainerAccessPolicy.TryCreate(new LandClaim { OwnedByPlayerUid = "c" }, 1, out ContainerAccessPolicy? third, out _));

    var tracker = new AccessPolicyTracker(config);
    Assert(tracker.EnsurePolicy(first!, 10, false));
    Assert(tracker.EnsurePolicy(second!, 20, false));
    Assert(tracker.EnsurePolicy(third!, 30, false));
    Assert(tracker.Count == 2);
    Assert(!tracker.TryGetPolicy(first!.Key, out _));
    Assert(tracker.TryGetPolicy(second!.Key, out _));
    Assert(tracker.TryGetPolicy(third!.Key, out _));

    Assert(tracker.RegisterReference(second!.Key, 31));
    Assert(ContainerAccessPolicy.TryCreate(new LandClaim { OwnedByPlayerUid = "d" }, 1, out ContainerAccessPolicy? fourth, out _));
    Assert(tracker.EnsurePolicy(fourth!, 40, false));
    Assert(tracker.TryGetPolicy(second!.Key, out _));
    Assert(!tracker.TryGetPolicy(third!.Key, out _));
    Assert(tracker.TryGetPolicy(fourth!.Key, out _));
}

static void TestAccessPolicyImportLimits()
{
    var config = new OfflineNoSpoilConfig
    {
        MaxAccessPolicies = 1,
        MaxAccessPoliciesPerPrincipal = 1,
        MaxAccessPolicyPrincipalReferences = 1,
        MaxClaimPolicyPrincipals = 1,
        AccessPolicyIdleHours = 10
    };
    config.Validate();

    Assert(ContainerAccessPolicy.TryCreate(new LandClaim { OwnedByPlayerUid = "a" }, 1, out ContainerAccessPolicy? first, out _));
    Assert(ContainerAccessPolicy.TryCreate(new LandClaim { OwnedByPlayerUid = "b" }, 1, out ContainerAccessPolicy? second, out _));
    var source = new AccessPolicyTracker();
    Assert(source.EnsurePolicy(first!, 100, false));
    Assert(source.EnsurePolicy(second!, 110, false));
    Dictionary<string, PersistedAccessPolicyState> ordered = source.Export(115);
    var limited = new AccessPolicyTracker(config);
    AccessPolicyImportResult result = limited.Import(ordered, 114, source.NextEpochForPersistence, source.LifecycleHoursForPersistence);
    Assert(result.Imported == 1);
    Assert(result.SkippedByPolicyLimit + result.SkippedByCapacity + result.Expired == 1);
    Assert(limited.TryGetPolicy(second!.Key, out _));
    Assert(!limited.TryGetPolicy(first!.Key, out _));

    var expired = new AccessPolicyTracker(config);
    AccessPolicyImportResult expiredResult = expired.Import(ordered, 130, source.NextEpochForPersistence, source.LifecycleHoursForPersistence);
    Assert(expiredResult.Expired == 2);
    Assert(expired.Count == 0);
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

static void TestUnattendedFallbackAccessPolicy()
{
    Assert(ContainerAccessPolicy.TryCreateUnattendedFallback("1, 2, 3 : 0", out ContainerAccessPolicy? policy));
    Assert(policy!.IsFallback);
    Assert(policy.IsUnattendedFallback);
    var tracker = new AccessPolicyTracker();
    Assert(tracker.EnsurePolicy(policy, 100, false));
    Assert(tracker.TryGetSnapshot(policy.Key, 120, false, out AccessPolicySnapshot snapshot, out _));
    Assert(snapshot.IsProtected);

    Dictionary<string, PersistedAccessPolicyState> store = tracker.Export(120);
    var restored = new AccessPolicyTracker();
    restored.Import(store, 130);
    Assert(restored.TryGetPolicy(policy.Key, out ContainerAccessPolicy? restoredPolicy));
    Assert(restoredPolicy!.IsUnattendedFallback);
}

static void TestCrockFirstUseProtectionRules()
{
    Assert(!CrockUseRules.ShouldHaveProtectionPolicy(false, false));
    Assert(CrockUseRules.ShouldHaveProtectionPolicy(false, true));
    Assert(CrockUseRules.ShouldHaveProtectionPolicy(true, false));
    Assert(CrockUseRules.ShouldHaveProtectionPolicy(true, true));

    var config = new OfflineNoSpoilConfig();
    config.Validate();
    Assert(config.ContainerBlockCodePatterns.Contains("game:crock-*", StringComparer.OrdinalIgnoreCase));
}

static void TestCrockLastUserAccessPolicy()
{
    const string scope = "10, 20, 30 : 0";
    var tracker = new AccessPolicyTracker();

    Assert(ContainerAccessPolicy.TryCreateUnattendedFallback(scope, out ContainerAccessPolicy? unusedSealed));
    Assert(tracker.EnsurePolicy(unusedSealed!, 100, false));
    Assert(tracker.TryGetSnapshot(unusedSealed!.Key, 110, false, out AccessPolicySnapshot protectedUnused, out _));
    Assert(protectedUnused.IsProtected);
    AssertNear(10, protectedUnused.TotalProtectedHours);

    Assert(ContainerAccessPolicy.TryCreateFallback(scope, "last-user", out ContainerAccessPolicy? used));
    Assert(tracker.EnsurePolicy(used!, 110, true));
    Assert(tracker.TryGetSnapshot(used!.Key, 120, true, out AccessPolicySnapshot online, out _));
    Assert(!online.IsProtected);
    AssertNear(0, online.TotalProtectedHours);

    Assert(tracker.SetAuthorizedPlayerOnline(used.Key, false, 120));
    Assert(tracker.TryGetSnapshot(used.Key, 140, false, out AccessPolicySnapshot offline, out _));
    Assert(offline.IsProtected);
    AssertNear(20, offline.TotalProtectedHours);

    var claim = new LandClaim
    {
        OwnedByPlayerUid = "owner",
        PermittedPlayerUids = new Dictionary<string, EnumBlockAccessFlags>
        {
            ["member"] = EnumBlockAccessFlags.Use
        }
    };
    Assert(ContainerAccessPolicy.TryCreate(claim, out ContainerAccessPolicy? claimPolicy));
    var claimTracker = new AccessPolicyTracker();
    Assert(claimTracker.EnsurePolicy(claimPolicy!, 200, true));
    Assert(claimTracker.TryGetSnapshot(claimPolicy!.Key, 210, true, out AccessPolicySnapshot claimOnline, out _));
    Assert(!claimOnline.IsProtected);
    Assert(claimPolicy.AllowsPlayer("owner", Array.Empty<int>()));
    Assert(claimPolicy.AllowsPlayer("member", Array.Empty<int>()));
    Assert(claimTracker.SetAuthorizedPlayerOnline(claimPolicy.Key, false, 210));
    Assert(claimTracker.TryGetSnapshot(claimPolicy.Key, 230, false, out AccessPolicySnapshot claimOffline, out _));
    Assert(claimOffline.IsProtected);
    AssertNear(20, claimOffline.TotalProtectedHours);
}

static void TestCrockInteractionValidation()
{
    var crock = new BlockEntityCrock
    {
        Block = new Block { Attributes = Json("{ servingCapacity: 4 }") }
    };
    var hand = new InventoryGeneric(1, "test-hand", null);

    Assert(!CrockUseRules.IsPotentialFoodTransfer(crock, hand[0]));

    hand[0].Itemstack = new ItemStack(new Item { Attributes = Json("{ mealContainer: false }") });
    Assert(!CrockUseRules.IsPotentialFoodTransfer(crock, hand[0]));

    hand[0].Itemstack = new ItemStack(new Item
    {
        Attributes = Json("{ mealContainer: true, servingCapacity: 1 }")
    });
    Assert(!CrockUseRules.IsPotentialFoodTransfer(crock, hand[0]));

    crock.QuantityServings = 2;
    crock.Inventory[0].Itemstack = new ItemStack(new Item());
    Assert(CrockUseRules.IsPotentialFoodTransfer(crock, hand[0]));

    crock.QuantityServings = 0;
    crock.Inventory[0].Itemstack = null;
    hand[0].Itemstack!.Attributes.SetFloat("quantityServings", 2);
    Assert(CrockUseRules.IsPotentialFoodTransfer(crock, hand[0]));

    crock.QuantityServings = 1;
    Assert(!CrockUseRules.IsPotentialFoodTransfer(crock, hand[0]));

    var heldCrock = new BlockCrock { Attributes = Json("{ mealContainer: true }") };
    hand[0].Itemstack = new ItemStack(heldCrock, 2);
    hand[0].Itemstack!.Attributes.SetFloat("quantityServings", 2);
    crock.QuantityServings = 0;
    Assert(!CrockUseRules.IsPotentialFoodTransfer(crock, hand[0]));
}

static void TestCrockStatePersistence()
{
    var source = new TreeAttribute();
    source.SetBool("offlineNoSpoilCrockUsed", true);
    source.SetString("offlineNoSpoilLastOpenerUid", "player-a");

    var behavior = new OfflineNoSpoilContainerBehavior(new BlockEntityCrock());
    behavior.FromTreeAttributes(source, null!);
    var restored = new TreeAttribute();
    behavior.ToTreeAttributes(restored);

    Assert(restored.GetBool("offlineNoSpoilCrockUsed", false));
    Assert(restored.GetString("offlineNoSpoilLastOpenerUid", null) == "player-a");
}

static void TestCrockPatchCompatibility()
{
    const string harmonyId = "vscnstudio.offlinenospoil.tests.crockpatch";
    var harmony = new Harmony(harmonyId);
    try
    {
        OfflineNoSpoilCrockPatch.Install(harmony);
        var interaction = AccessTools.Method(typeof(BlockCrock), nameof(BlockCrock.OnBlockInteractStart),
            new[] { typeof(IWorldAccessor), typeof(IPlayer), typeof(BlockSelection) });
        var initialize = AccessTools.Method(typeof(BlockEntityCrock), nameof(BlockEntityCrock.Initialize),
            new[] { typeof(ICoreAPI) });
        Assert(interaction is not null && Harmony.GetPatchInfo(interaction!)?.Owners.Contains(harmonyId) == true);
        Assert(initialize is not null && Harmony.GetPatchInfo(initialize!)?.Owners.Contains(harmonyId) == true);
    }
    finally
    {
        harmony.UnpatchAll(harmonyId);
    }
}

static void TestFoodShelvesCompatibilityDiscovery()
{
    Assert(!OfflineNoSpoilFoodShelvesCompatibility.IsFoodShelvesCode("foodshelves:breadshelf-normal-north"));
    Assert(OfflineNoSpoilFoodShelvesCompatibility.IsFoodShelvesCode("foodshelves:jar-normal"));
    Assert(OfflineNoSpoilFoodShelvesCompatibility.IsFoodShelvesCode("foodshelves:jarlarge-normal"));
    Assert(OfflineNoSpoilFoodShelvesCompatibility.IsFoodShelvesCode("foodshelves:fruitcooler-normal-north"));
    Assert(OfflineNoSpoilFoodShelvesCompatibility.IsFoodShelvesCode("foodshelves:meatfreezer-normal-east"));
    Assert(OfflineNoSpoilFoodShelvesCompatibility.IsFoodShelvesCode("foodshelves:wallcabinet-normal"));
    Assert(OfflineNoSpoilFoodShelvesCompatibility.IsFoodShelvesCode("foodshelves:fooddisplaycase-normal"));
    Assert(OfflineNoSpoilFoodShelvesCompatibility.IsFoodShelvesCode("foodshelves:coolingcabinet-normal-north"));
    Assert(!OfflineNoSpoilFoodShelvesCompatibility.IsFoodShelvesCode("foodshelves:jarstand-normal"));
    Assert(OfflineNoSpoilFoodShelvesCompatibility.IsFoodShelvesCode("FoodShelves:CoolingCabinet-normal-east"));
    Assert(!OfflineNoSpoilFoodShelvesCompatibility.IsFoodShelvesCode("game:shelf-oak-north"));

    Type fixture = typeof(FoodShelvesDiscoveryFixture);
    var methods = OfflineNoSpoilFoodShelvesCompatibility.FindInteractionMethods(fixture).ToArray();
    Assert(methods.Length == 3);
    Assert(methods.Any(method => method.DeclaringType == typeof(FoodShelvesDiscoveryFixture)));
    Assert(methods.Any(method => method.DeclaringType == typeof(FoodShelvesDiscoveryMiddleFixture)));
    Assert(methods.Any(method => method.DeclaringType == typeof(FoodShelvesDiscoveryLeafFixture)));

    const string harmonyId = "vscnstudio.offlinenospoil.tests.foodshelvespatch";
    var harmony = new Harmony(harmonyId);
    try
    {
        Assert(OfflineNoSpoilFoodShelvesCompatibility.Install(harmony, fixture) == 3);
        Assert(OfflineNoSpoilFoodShelvesCompatibility.Install(harmony, fixture) == 0);
        foreach (var method in methods)
            Assert(Harmony.GetPatchInfo(method)?.Owners.Contains(harmonyId) == true);
        var initialize = AccessTools.DeclaredMethod(fixture, nameof(BlockEntity.Initialize), new[] { typeof(ICoreAPI) });
        Assert(initialize is not null && Harmony.GetPatchInfo(initialize!)?.Owners.Contains(harmonyId) == true);
        var fromTreeAttributes = AccessTools.DeclaredMethod(fixture, nameof(BlockEntity.FromTreeAttributes),
            new[] { typeof(ITreeAttribute), typeof(IWorldAccessor) });
        Assert(fromTreeAttributes is not null && Harmony.GetPatchInfo(fromTreeAttributes!)?.Owners.Contains(harmonyId) == true);
    }
    finally
    {
        harmony.UnpatchAll(harmonyId);
    }
}

static void TestFoodShelvesExternalOpenPersistence()
{
    var source = new TreeAttribute();
    source.SetBool("offlineNoSpoilExternalOpen", true);
    var behavior = new OfflineNoSpoilContainerBehavior(new FoodShelvesDiscoveryLeafFixture());
    behavior.FromTreeAttributes(source, null!);

    var restored = new TreeAttribute();
    behavior.ToTreeAttributes(restored);
    Assert(restored.GetBool("offlineNoSpoilExternalOpen", false));

    var defaults = new OfflineNoSpoilConfig();
    Assert(defaults.EnableFoodShelvesCompatibility);
}

static void TestContainerTooltipLastUser()
{
    Assert(OfflineNoSpoilTooltipRuntime.SelectLastUserName("Alice", "not recorded") == "Alice");
    Assert(OfflineNoSpoilTooltipRuntime.SelectLastUserName("", "not recorded") == "not recorded");
    Assert(OfflineNoSpoilTooltipRuntime.SelectLastUserName(null, "not recorded") == "not recorded");

    var ordinary = new OfflineNoSpoilTooltipPacket { IsCrock = false, LastUserName = "Alice" };
    var crock = new OfflineNoSpoilTooltipPacket { IsCrock = true, LastUserName = "Bob" };
    Assert(ordinary.LastUserName == "Alice");
    Assert(crock.LastUserName == "Bob");
}

static JsonObject Json(string value) => new(JObject.Parse(value));

static void TestPerishFactor()
{
    AssertNear(0.5, PerishReconciler.ComputePerishFactor(100, 120, 10));
    AssertNear(0, PerishReconciler.ComputePerishFactor(100, 120, 30));
    AssertNear(1, PerishReconciler.ComputePerishFactor(100, 120, 0));
    AssertNear(1, PerishReconciler.ComputePerishFactor(120, 120, 10));
}

static void TestPlayerSpoilageCap()
{
    AssertNear(336, OfflineNoSpoilModSystem.CalculateSkippedHours(1000, 0, 336));
    AssertNear(100, OfflineNoSpoilModSystem.CalculateSkippedHours(100, 0, 336));
    AssertNear(336, OfflineNoSpoilModSystem.CalculateSkippedHours(1000, 0.5f, 336));
    AssertNear(500, OfflineNoSpoilModSystem.CalculateSkippedHours(1000, 0.5f, 600));
    AssertNear(0, OfflineNoSpoilModSystem.CalculateSkippedHours(1000, 1, 336));
}

static void TestActualPerishCap()
{
    AssertNear(832, OfflineNoSpoilModSystem.CalculateSkippedHoursFromPerishCap(1000, 0.2f, 168));
    AssertNear(800, OfflineNoSpoilModSystem.CalculateSkippedHoursFromPerishCap(1000, 0.2f, 300));
    AssertNear(500, OfflineNoSpoilModSystem.CalculateSkippedHoursFromPerishCap(1000, 0.5f, 600));
    AssertNear(832, OfflineNoSpoilModSystem.CalculateSkippedHoursFromPerishCap(1000, 1f, 168));
}

static void TestConfigurationLimits()
{
    var defaults = new OfflineNoSpoilConfig();
    Assert(defaults.ProtectUnclaimedContainers);
    Assert(defaults.ProtectPublicClaimContainers);
    Assert(defaults.ProtectOverlappingClaimContainers);
    Assert(defaults.ProtectUnknownClaimContainers);
    Assert(defaults.ShowOfflineNoSpoilInfo);

    var config = new OfflineNoSpoilConfig
    {
        PlayerInventorySpoilMultiplier = float.NaN,
        ContainerSpoilMultiplier = float.NaN,
        MaxSpoilageHours = -1,
        MaxPlayerPerishHours = -1,
        MaxContainerPerishHours = -1,
        FallbackContainerProtectionMode = "unexpected",
        MaxContainerSlotsPerTick = 8,
        MaxSlotsPerContainer = 1000,
        MaxNestedDepth = 100,
        MaxOwnerContainersScheduledPerEvent = 100000,
        MaxAccessPolicies = -5,
        MaxAccessPoliciesPerPrincipal = 100000,
        MaxAccessPolicyPrincipalReferences = -1,
        MaxDeferredPlayerJobs = 0,
        MaxClaimPolicyPrincipals = 100000,
        AccessPolicyIdleHours = double.NaN,
        MaxStateBytes = int.MaxValue
    };
    config.Validate();
    AssertNear(0, config.PlayerInventorySpoilMultiplier);
    AssertNear(0, config.ContainerSpoilMultiplier);
    Assert(config.MaxSpoilageHours is null);
    Assert(config.MaxPlayerPerishHours is null);
    Assert(config.MaxContainerPerishHours is null);
    Assert(config.FallbackContainerProtectionMode == "LastOpener");
    Assert(config.MaxSlotsPerContainer == 1000);
    Assert(config.MaxNestedDepth == 16);
    Assert(config.MaxOwnerContainersScheduledPerEvent == 8192);
    Assert(config.MaxAccessPolicies == 1);
    Assert(config.MaxAccessPoliciesPerPrincipal == 65536);
    Assert(config.MaxAccessPolicyPrincipalReferences == 1);
    Assert(config.MaxDeferredPlayerJobs == 1);
    Assert(config.MaxClaimPolicyPrincipals == 65536);
    AssertNear(720, config.AccessPolicyIdleHours);
    Assert(config.MaxStateBytes == 128 * 1024 * 1024);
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

internal abstract class FoodShelvesDiscoveryFixture : BlockEntityContainer
{
    private readonly InventoryGeneric inventory = new(1, "foodshelves-fixture-0", null);

    public override InventoryBase Inventory => inventory;
    public override string InventoryClassName => "foodshelves-fixture";

    public override void Initialize(ICoreAPI api)
    {
    }

    public override void FromTreeAttributes(ITreeAttribute tree, IWorldAccessor worldForResolving)
    {
    }

    public virtual bool OnInteract(IPlayer byPlayer, BlockSelection blockSel, string? overrideAttrCheck = null) => false;
}

internal abstract class FoodShelvesDiscoveryMiddleFixture : FoodShelvesDiscoveryFixture
{
    public override bool OnInteract(IPlayer byPlayer, BlockSelection blockSel, string? overrideAttrCheck = null) =>
        base.OnInteract(byPlayer, blockSel, overrideAttrCheck);
}

internal sealed class FoodShelvesDiscoveryLeafFixture : FoodShelvesDiscoveryMiddleFixture
{
    public override bool OnInteract(IPlayer byPlayer, BlockSelection blockSel, string? overrideAttrCheck = null) =>
        base.OnInteract(byPlayer, blockSel, overrideAttrCheck);
}

internal sealed class FoodShelvesDiscoveryInheritedFixture : FoodShelvesDiscoveryFixture
{
}
