using VSCNStudio.OfflineNoSpoil;

var tests = new (string Name, Action Run)[]
{
    ("glob matcher", TestGlobMatcher),
    ("offline tracker", TestOfflineTracker),
    ("offline tracker persistence", TestOfflineTrackerPersistence),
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

static void TestPerishFactor()
{
    AssertNear(0.5, PerishReconciler.ComputePerishFactor(100, 120, 10));
    AssertNear(0, PerishReconciler.ComputePerishFactor(100, 120, 30));
    AssertNear(1, PerishReconciler.ComputePerishFactor(100, 120, 0));
    AssertNear(1, PerishReconciler.ComputePerishFactor(120, 120, 10));
}

static void TestConfigurationLimits()
{
    var config = new OfflineNoSpoilConfig
    {
        ContainerSpoilMultiplier = float.NaN,
        PlayerInventorySpoilMultiplier = 5,
        MaxContainerSlotsPerTick = 8,
        MaxSlotsPerContainer = 1000,
        MaxNestedDepth = 100
    };
    config.Validate();
    AssertNear(0, config.ContainerSpoilMultiplier);
    AssertNear(1, config.PlayerInventorySpoilMultiplier);
    Assert(config.MaxSlotsPerContainer == 8);
    Assert(config.MaxNestedDepth == 16);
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
