using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;
using VSCNStudio.OfflineNoSpoil;

internal static class FoodShelvesMeshTests
{
    internal static void Run()
    {
        const string id = "vscnstudio.offlinenospoil.tests.mesh";
        var harmony = new Harmony(id);
        try
        {
            harmony.Patch(AccessTools.Method(typeof(Fixture), nameof(Fixture.GenMesh)),
                transpiler: new HarmonyMethod(typeof(OfflineNoSpoilFoodShelvesMeshPatch),
                    nameof(OfflineNoSpoilFoodShelvesMeshPatch.Transpiler)));
            var cache = new Dictionary<string, MeshData>();
            var util = (FakeAnimationUtil)RuntimeHelpers.GetUninitializedObject(typeof(FakeAnimationUtil));
            var first = new Fixture(cache, util);
            MeshData mesh = first.GenMesh();
            Require(mesh is not null && util.Initializations == 1 && util.Generations == 0);

            // First-sync reset with a renderer but no corresponding cached mesh.
            cache.Clear();
            var renderer = util.renderer;
            mesh = first.GenMesh();
            Require(mesh is not null && util.Initializations == 1 && util.Generations == 1);
            Require(ReferenceEquals(renderer, util.renderer));

            // A second block of the same variant must reuse a valid shared mesh.
            var nextUtil = (FakeAnimationUtil)RuntimeHelpers.GetUninitializedObject(typeof(FakeAnimationUtil));
            var next = new Fixture(cache, nextUtil);
            Require(ReferenceEquals(mesh, next.GenMesh()) && nextUtil.CachedInitializations == 1);

            // Recover a cache already poisoned by the original implementation.
            cache["variant"] = null!;
            nextUtil.renderer = null;
            Require(next.GenMesh() is not null && nextUtil.Initializations == 1);
            cache["variant"] = null!;
            Require(next.GenMesh() is not null && nextUtil.Generations == 1);

            // Exercise the full tessellation path with the game's real
            // BEBehaviorAnimatable, including its early return for saved state.
            var restored = NewFixture(new Dictionary<string, MeshData>(), "dooropen");
            restored.OnTesselation(null!, null!);
            Require(restored.Animation.renderer is null && restored.ownMesh is null);

            harmony.Patch(AccessTools.Method(typeof(Fixture), nameof(Fixture.OnTesselation)),
                transpiler: new HarmonyMethod(typeof(OfflineNoSpoilFoodShelvesMeshPatch),
                    nameof(OfflineNoSpoilFoodShelvesMeshPatch.TesselationTranspiler)));
            foreach (string animation in new[] { "dooropen", "draweropen", "iceheight", "waterheight" })
            {
                var shared = new Dictionary<string, MeshData>();
                var loaded = NewFixture(shared, animation);
                loaded.OnTesselation(null!, null!);
                Require(loaded.ownMesh is not null && loaded.Animation.renderer is not null);
                Require(loaded.Animation.activeAnimationsByAnimCode.ContainsKey(animation));
                Require(loaded.StaticDraws == 0);

                // Another cabinet takes the shared-cache initialization path.
                var second = NewFixture(shared, animation);
                second.OnTesselation(null!, null!);
                Require(ReferenceEquals(loaded.ownMesh, second.ownMesh));
                Require(second.Animation.renderer is not null && second.Animation.CachedInitializations == 1);

                // Initial sync may clear the mesh after a renderer exists.
                var existingRenderer = loaded.Animation.renderer;
                loaded.ownMesh = null;
                shared.Clear();
                loaded.OnTesselation(null!, null!);
                Require(loaded.ownMesh is not null && ReferenceEquals(existingRenderer, loaded.Animation.renderer));
                Require(loaded.Animation.Initializations == 1 && loaded.Animation.Generations == 1);

                // Closing the cabinet must restore static terrain rendering.
                loaded.Animation.activeAnimationsByAnimCode.Clear();
                loaded.OnTesselation(null!, null!);
                Require(loaded.StaticDraws == 1);
            }
            var closed = NewFixture(new Dictionary<string, MeshData>());
            closed.OnTesselation(null!, null!);
            Require(closed.ownMesh is not null && closed.StaticDraws == 1);
        }
        finally
        {
            harmony.UnpatchAll(id);
        }

        string? dll = Environment.GetEnvironmentVariable("FOODSHELVES_TEST_DLL");
        if (string.IsNullOrEmpty(dll)) return;
        var actualHarmony = new Harmony(id);
        try
        {
            Assembly assembly = Assembly.LoadFrom(dll);
            MethodInfo method = AccessTools.DeclaredMethod(assembly.GetType("FoodShelves.BEBaseFSAnimatable"), "GenMesh");
            MethodInfo tesselation = AccessTools.DeclaredMethod(assembly.GetType("FoodShelves.BEBaseFSAnimatable"), "OnTesselation");
            // Run the installed DLL's own tessellation and the game's behavior.
            // Only mesh generation is substituted, since it needs a live GPU.
            actualHarmony.Patch(method, prefix: new HarmonyMethod(typeof(FoodShelvesMeshTests), nameof(HeadlessMeshPrefix)));
            var cabinet = (BlockEntity)Activator.CreateInstance(assembly.GetType("FoodShelves.BEWallCabinet")!)!;
            FakeAnimationUtil util = NewFixture(new Dictionary<string, MeshData>(), "dooropen").Animation;
            cabinet.Behaviors.Add(new BEBehaviorAnimatable(cabinet) { animUtil = util });
            Require(cabinet.OnTesselation(null!, null!) && util.renderer is null);

            OfflineNoSpoilFoodShelvesMeshPatch.Install(actualHarmony, assembly);
            Require(Harmony.GetPatchInfo(method)?.Owners.Contains(id) == true);
            Require(Harmony.GetPatchInfo(tesselation)?.Owners.Contains(id) == true);
            Require(cabinet.OnTesselation(null!, null!) && util.renderer is not null && util.Initializations == 1);
            Require(util.activeAnimationsByAnimCode.ContainsKey("dooropen"));
            Console.WriteLine("PASS FoodShelves installed DLL restored-animation tessellation");
        }
        finally
        {
            actualHarmony.UnpatchAll(id);
        }
    }

    private static void Require(bool value)
    {
        if (!value) throw new Exception("FoodShelves mesh regression failed.");
    }

    private static bool HeadlessMeshPrefix(BlockEntity __instance, ref MeshData __result)
    {
        __result = __instance.GetBehavior<BEBehaviorAnimatable>().animUtil
            .InitializeAnimator("headless", (Shape)null!, null!, null!);
        return false;
    }

    private static Fixture NewFixture(Dictionary<string, MeshData> cache, string? animation = null)
    {
        var util = (FakeAnimationUtil)RuntimeHelpers.GetUninitializedObject(typeof(FakeAnimationUtil));
        util.activeAnimationsByAnimCode = new Dictionary<string, AnimationMetaData>();
        if (animation is not null)
            util.activeAnimationsByAnimCode[animation] = new AnimationMetaData { Code = animation };
        return new Fixture(cache, util);
    }

    private sealed class Fixture(Dictionary<string, MeshData> cache, BlockEntityAnimationUtil util)
    {
        public MeshData? ownMesh;
        public int StaticDraws;
        public FakeAnimationUtil Animation => (FakeAnimationUtil)util;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public bool OnTesselation(ITerrainMeshPool mesher, ITesselatorAPI tesselator)
        {
            if (new BEBehaviorAnimatable(null!) { animUtil = util }.OnTesselation(mesher, tesselator))
                return true;
            if (ownMesh is null)
            {
                ownMesh = GenMesh();
                if (ownMesh is null) return false;
            }
            StaticDraws++;
            return true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public MeshData GenMesh()
        {
            if (cache.TryGetValue("variant", out MeshData? mesh))
            {
                if (util.renderer == null)
                    util.InitializeAnimator("fixture", mesh, null!, null!);
                return mesh;
            }
            if (util.renderer == null)
                mesh = util.InitializeAnimator("fixture", (Shape)null!, null!, null!);
            return cache["variant"] = mesh!;
        }
    }

    private sealed class FakeAnimationUtil : BlockEntityAnimationUtil
    {
        public int Initializations;
        public int CachedInitializations;
        public int Generations;

        private FakeAnimationUtil() : base(null!, null!) { }

        public override MeshData InitializeAnimator(string key, Shape shape, ITexPositionSource textures, Vec3f rotation)
        {
            Require(renderer is null);
            Initializations++;
            renderer = (AnimatableRenderer)RuntimeHelpers.GetUninitializedObject(typeof(AnimatableRenderer));
            return new MeshData();
        }

        public override void InitializeAnimator(string key, MeshData mesh, Shape shape, Vec3f rotation,
            EnumRenderStage stage = EnumRenderStage.Opaque)
        {
            Require(mesh is not null);
            CachedInitializations++;
            renderer = (AnimatableRenderer)RuntimeHelpers.GetUninitializedObject(typeof(AnimatableRenderer));
        }

        public override MeshData CreateMesh(string key, Shape shape, out Shape resultingShape,
            ITexPositionSource textures, TesselationMetaData? meta = null)
        {
            Generations++;
            resultingShape = shape;
            return new MeshData();
        }
    }
}
