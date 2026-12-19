using System.Reflection;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using VSCNStudio.OfflineNoSpoil;

internal static class ClaimProviderTests
{
    private static readonly BlockPos Position = new(2, 4, 6, 0);

    private static void Check(bool ok, [CallerArgumentExpression(nameof(ok))] string? expression = null)
    {
        if (!ok) throw new Exception("Claim assertion failed: " + expression);
    }

    private sealed class TestProvider : IClaimProvider
    {
        public ClaimAccess Result { get; set; } = new(ClaimKind.Private, ["external"]);
        public bool Fail { get; set; }
        public ClaimAccess GetClaim(BlockPos position, int limit) =>
            Fail ? throw new InvalidOperationException("Unavailable") : Result;
    }

    private sealed class World
    {
        public readonly ClaimPolicyResolver Providers = new();
        public readonly OfflineNoSpoilConfig Config = new();
        public LandClaim[] Vanilla = [new() { OwnedByPlayerUid = "vanilla" }];
        public int Warnings;

        public World() => Providers.Register("vanilla", new VanillaClaimProvider(_ => Vanilla));

        public ContainerAccessPolicy? Resolve(string? uid = "opener", bool? crockUsed = null, bool shelves = false) =>
            Providers.TryResolve(Config, Position, uid, crockUsed, _ => shelves, (_, _) => Warnings++, out var policy)
                ? policy : null;
    }

    internal static void Routing()
    {
        var world = new World();
        Check(world.Resolve()!.PlayerUids.Single() == "vanilla");
        var provider = new TestProvider();
        world.Providers.Register("claims", provider);
        Check(world.Resolve()!.PlayerUids.Single() == "external");
        Check(world.Resolve(null, false)!.PlayerUids.Single() == "external");
        world.Config.ClaimProviders.Claims.Enabled = false;
        Check(world.Resolve()!.PlayerUids.Single() == "vanilla");
        world.Config.ClaimProviders.Claims.Enabled = true;
        world.Config.ClaimProviders.Order = [" Vanilla ", "VANILLA", "claims"];
        world.Config.Validate();
        Check(world.Config.ClaimProviders.Order.Length == 2);
        Check(world.Resolve()!.PlayerUids.Single() == "vanilla");
        world.Config.ClaimProviders.Vanilla.Enabled = false;
        Check(world.Resolve()!.PlayerUids.Single() == "external");
        world.Providers.Register("another", new TestProvider { Result = new(ClaimKind.Private, null, [17]) });
        world.Config.ClaimProviders.Order = ["another", "vanilla"];
        Check(world.Resolve()!.AllowsPlayer("member", [17]));

        var config = JsonConvert.DeserializeObject<OfflineNoSpoilConfig>(
            """{"ClaimProviders":{"Order":["claims"],"Vanilla":null,"Claims":{"ProtectionMode":"invalid"}}}""")!;
        config.Validate();
        Check(config.ClaimProviders.Vanilla.Enabled && config.ClaimProviders.Order.SequenceEqual(["claims"]));
        Check(config.ClaimProviders.Claims.ProtectionMode == "AuthorizedUsers");
        config.ClaimProviders = null!;
        config.Validate();
        Check(config.ClaimProviders.Order.SequenceEqual(["claims", "vanilla"]));
        Check(!config.ClaimProviders.Claims.ProtectPublicPlots);
        config.ClaimProviders.Order = ["CLAIMS", "vanilla"];
        config.ClaimProviders.Claims.ProtectionMode = "whenunattended";
        config.ClaimProviders.Claims.IncludeAllies = false;
        var saved = JsonConvert.DeserializeObject<OfflineNoSpoilConfig>(JsonConvert.SerializeObject(config))!;
        saved.Validate();
        Check(saved.ClaimProviders.Claims.ProtectionMode == "WhenUnattended");
        Check(!saved.ClaimProviders.Claims.IncludeAllies && saved.ClaimProviders.Order.Length == 2);
    }

    internal static void Fallback()
    {
        var world = new World();
        var provider = new TestProvider { Fail = true };
        world.Providers.Register("claims", provider);
        Check(world.Resolve() is null && world.Warnings == 1);
        provider.Fail = false;
        provider.Result = new(ClaimKind.Unprotected);
        Check(world.Resolve() is null);
        provider.Result = new(ClaimKind.Unclaimed);
        Check(world.Resolve()!.PlayerUids.Single() == "vanilla");
        world.Vanilla = [];
        Check(world.Resolve(null) is null);
        Check(world.Resolve(null, false)!.IsUnattendedFallback);
        Check(world.Resolve(null, shelves: true)!.IsUnattendedFallback);
        world.Config.FallbackContainerProtectionMode = "WhenUnattended";
        Check(world.Resolve(null)!.IsUnattendedFallback);
        Check(world.Resolve("user", true)!.PlayerUids.Single() == "user");
        world.Config.ProtectUnclaimedContainers = false;
        Check(world.Resolve() is null);
        world.Vanilla = [new() { AllowUseEveryone = true }];
        Check(world.Resolve()!.IsUnattendedFallback);
        world.Config.ProtectPublicClaimContainers = false;
        Check(world.Resolve() is null);
        world.Vanilla = [new(), new()];
        world.Config.ProtectOverlappingClaimContainers = false;
        Check(world.Resolve() is null);
        world.Vanilla = [new()];
        world.Config.ProtectUnknownClaimContainers = false;
        Check(world.Resolve() is null);
        provider.Result = new(ClaimKind.LastOpener);
        Check(world.Resolve()!.PlayerUids.Single() == "opener");
        provider.Result = new(ClaimKind.WhenUnattended);
        Check(world.Resolve(null)!.IsUnattendedFallback);
        provider.Result = new(ClaimKind.Private, ["a", "b"]);
        world.Config.MaxClaimPolicyPrincipals = 1;
        Check(world.Resolve() is null && world.Warnings == 2);
        provider.Result = new(ClaimKind.Unclaimed);
        world.Vanilla = [new() { OwnedByPlayerUid = "owner", OwnedByPlayerGroupUid = 33 }];
        Check(world.Resolve() is null && world.Warnings == 3);

        var unavailable = new World();
        unavailable.Providers.Register("claims", new ClaimsModProvider(() => null, () => new()));
        Check(unavailable.Resolve() is null && unavailable.Warnings == 1);
        unavailable.Config.ClaimProviders.Claims.Enabled = false;
        Check(unavailable.Resolve()!.PlayerUids.Single() == "vanilla");
    }

    internal static void Permissions()
    {
        var world = new World();
        var provider = new TestProvider { Result = new(ClaimKind.Private, ["member", "mayor"]) };
        world.Providers.Register("claims", provider);
        var policy = world.Resolve()!;
        var tracker = new AccessPolicyTracker();
        Check(tracker.EnsurePolicy(policy, 1, false));
        Check(tracker.GetAffectedPolicyKeys("member", [], 1, null, out _).Single() == policy.Key);
        tracker.SetAuthorizedPlayerOnline(policy.Key, true, 4);
        Check(tracker.TryGetCurrentSnapshot(policy.Key, 8, out var snapshot));
        Check(!snapshot.IsProtected && snapshot.TotalProtectedHours == 3);
        var restored = new AccessPolicyTracker();
        restored.Import(tracker.Export(8), 8);
        Check(restored.TryGetPolicy(policy.Key, out var saved) && policy.HasSameDefinition(saved!));
        provider.Result = new(ClaimKind.Private, ["mayor"]);
        Check(world.Resolve()!.Key != policy.Key);
    }

    // Optional integration fixture. Exercise the actual mod's plot lookup and
    // permission functions without connecting to a live world or database.
    internal static void InstalledClaims(string path)
    {
        var assembly = Assembly.LoadFrom(path);
        Type TypeOf(string name) => assembly.GetType("claims.src." + name, true)!;
        dynamic Create(string name, params object[] args) => Activator.CreateInstance(TypeOf(name), args)!;
        dynamic Player(string uid) => Create("part.PlayerInfo", uid, uid);
        void Join(dynamic city, dynamic player)
        {
            city.getCityCitizens().Add(player);
            TypeOf("part.PlayerInfo").GetProperty("City")!.SetValue(player, city);
        }

        var config = TypeOf("claims").GetField("config")!;
        var storage = TypeOf("claims").GetProperty("dataStorage")!;
        var previousConfig = config.GetValue(null);
        var previousStorage = storage.GetValue(null);
        try
        {
            config.SetValue(null, Create("Config"));
            dynamic data = Create("DataStorage", false);
            storage.SetValue(null, data);
            object api = Create("ClaimsModApi");
            var settings = new ClaimsOptions();
            var provider = new ClaimsModProvider(() => api, () => settings);
            ClaimAccess Read(int limit = 64)
            {
                provider.ClearCache();
                return provider.GetClaim(Position, limit);
            }
            void Expect(params string[] users)
            {
                var access = Read();
                Check(access.Kind == ClaimKind.Private && users.ToHashSet().SetEquals(access.PlayerUids!));
            }

            Check(Read().Kind == ClaimKind.Unclaimed);
            dynamic pos = Create("auxialiry.PlotPosition", 0, 0);
            dynamic plot = Create("part.structure.Plot", (object)pos);
            data.getClaimedPlots().TryAdd(pos, plot);
            dynamic city = Create("part.City", "city", "city", false);
            dynamic mayor = Player("mayor"), owner = Player("owner");
            Join(city, mayor);
            dynamic citizen = Player("citizen");
            Join(city, citizen);
            city.setMayor(mayor);
            plot.setCity(city);
            plot.setPlotOwner(owner);
            owner.Friends.Add(Player("friend"));
            Expect("mayor", "owner");
            Check(Read(1).Kind == ClaimKind.TooManyPrincipals);
            plot.getPermsHandler().CitizenPerms[0] = true;
            plot.getPermsHandler().ComradePerms[0] = true;
            Expect("mayor", "owner", "citizen", "friend");

            dynamic group = Create("CityPlotsGroup", "warehouse", "warehouse");
            group.PlayersList.Add(citizen);
            group.PlayersList.Add(Player("worker"));
            plot.setPlotGroup(group);
            Expect("mayor", "owner", "friend");
            group.PermsHandler.CitizenPerms[0] = true;
            Expect("mayor", "owner", "citizen", "friend", "worker");
            plot.setPlotGroup(null);

            dynamic alliance = Create("part.structure.Alliance", "alliance", "alliance");
            dynamic alliedCity = Create("part.City", "ally", "ally", false);
            data.addAlliance(alliance);
            city.Alliance = alliedCity.Alliance = alliance;
            alliance.Cities.Add(city);
            alliance.Cities.Add(alliedCity);
            Join(alliedCity, Player("ally"));
            plot.getPermsHandler().AlliancePerms[0] = true;
            Expect("mayor", "owner", "citizen", "friend", "ally");
            dynamic other = Create("part.structure.Alliance", "other", "other");
            data.addAlliance(other);
            alliedCity.Alliance = other;
            alliance.Cities.Remove(alliedCity);
            other.Cities.Add(alliedCity);
            Expect("mayor", "owner", "citizen", "friend");
            other.ComradAlliancies.Add(alliance);
            Expect("mayor", "owner", "citizen", "friend", "ally");
            settings.IncludeAllies = false;
            Expect("mayor", "owner", "citizen", "friend");

            plot.getPermsHandler().StrangerPerms[0] = true;
            Check(Read().Kind == ClaimKind.Unprotected);
            settings.ProtectPublicPlots = true;
            Check(Read().Kind == ClaimKind.Public);
            dynamic sub = Create("subplots.SubPlot", "room", "room");
            sub.City = city;
            sub.Owner = Player("tenant");
            sub.Members.Add(Player("guest"));
            sub.Shape = Create("subplots.geometry.BoxShape", (object)Create("subplots.geometry.BlockBox", 1, 1, 1, 8, 8, 8));
            TypeOf("DataStorage").GetMethod("Index", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke((object)data, [sub]);
            Expect("mayor", "tenant", "guest");
            Check(provider.GetClaim(new BlockPos(2, 20, 6, 0), 64).Kind == ClaimKind.Public);
            settings.ProtectSubPlots = false;
            Check(Read().Kind == ClaimKind.Unprotected);
            settings.ProtectSubPlots = true;
            settings.ProtectionMode = "WhenUnattended";
            Check(Read().Kind == ClaimKind.WhenUnattended);
            settings.ProtectionMode = "LastOpener";
            Check(Read().Kind == ClaimKind.LastOpener);
        }
        finally
        {
            config.SetValue(null, previousConfig);
            storage.SetValue(null, previousStorage);
        }
    }
}
