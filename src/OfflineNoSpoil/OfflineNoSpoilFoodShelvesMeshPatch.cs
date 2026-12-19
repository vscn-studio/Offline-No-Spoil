using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace VSCNStudio.OfflineNoSpoil;

internal static class OfflineNoSpoilFoodShelvesMeshPatch
{
    internal static void Install(Harmony harmony, Assembly assembly)
    {
        Type? type = assembly.GetType("FoodShelves.BEBaseFSAnimatable");
        if (type is null) return;
        MethodInfo method = AccessTools.DeclaredMethod(type, "GenMesh", Type.EmptyTypes)
            ?? throw new MissingMethodException(type.FullName, "GenMesh()");
        MethodInfo tesselation = AccessTools.DeclaredMethod(type, "OnTesselation",
            new[] { typeof(ITerrainMeshPool), typeof(ITesselatorAPI) })
            ?? throw new MissingMethodException(type.FullName, "OnTesselation");
        harmony.Patch(method, transpiler: new HarmonyMethod(typeof(OfflineNoSpoilFoodShelvesMeshPatch), nameof(Transpiler)));
        harmony.Patch(tesselation, transpiler: new HarmonyMethod(typeof(OfflineNoSpoilFoodShelvesMeshPatch), nameof(TesselationTranspiler)));
    }

    internal static IEnumerable<CodeInstruction> TesselationTranspiler(
        IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var code = instructions.ToList();
        MethodInfo[] meshGenerators = code.Where(i => i.operand is MethodInfo { Name: "GenMesh" })
            .Select(i => (MethodInfo)i.operand).ToArray();
        FieldInfo[] meshes = code.Where(i => i.opcode == OpCodes.Stfld && i.operand is FieldInfo { Name: "ownMesh" })
            .Select(i => (FieldInfo)i.operand).ToArray();
        if (meshGenerators.Length != 1 || meshes.Length != 1 || meshes[0].FieldType != typeof(MeshData) ||
            meshGenerators[0].ReturnType != typeof(MeshData))
            throw new InvalidOperationException("Unsupported FoodShelves OnTesselation layout.");

        // BaseRenderContents includes BEBehaviorAnimatable.OnTesselation. An
        // animation restored from disk can make it return true before GenMesh
        // has ever created a renderer. Build the mesh before that early return.
        Label ready = generator.DefineLabel();
        code[0].labels.Add(ready);
        return new[]
        {
            new CodeInstruction(OpCodes.Ldarg_0),
            new CodeInstruction(OpCodes.Ldfld, meshes[0]),
            new CodeInstruction(OpCodes.Brtrue, ready),
            new CodeInstruction(OpCodes.Ldarg_0),
            new CodeInstruction(OpCodes.Ldarg_0),
            new CodeInstruction(OpCodes.Call, meshGenerators[0]),
            new CodeInstruction(OpCodes.Stfld, meshes[0])
        }.Concat(code);
    }

    internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        MethodInfo lookup = AccessTools.Method(typeof(Dictionary<string, MeshData>), "TryGetValue");
        FieldInfo renderer = AccessTools.Field(typeof(AnimationUtil), nameof(AnimationUtil.renderer));
        MethodInfo initialize = AccessTools.Method(typeof(BlockEntityAnimationUtil), nameof(BlockEntityAnimationUtil.InitializeAnimator),
            new[] { typeof(string), typeof(Shape), typeof(ITexPositionSource), typeof(Vec3f) });
        int[] lookups = Enumerable.Range(0, code.Count).Where(i => code[i].Calls(lookup)).ToArray();
        int[] guards = Enumerable.Range(0, code.Count).Where(i => code[i].LoadsField(renderer)).ToArray();
        int[] generators = Enumerable.Range(0, code.Count).Where(i => code[i].Calls(initialize)).ToArray();
        // Only rewrite the known FoodShelves 3.x layout. Keep the cache-hit
        // renderer check; the second check incorrectly skips mesh generation.
        if (lookups.Length != 1 || guards.Length != 2 || generators.Length != 1 ||
            !(lookups[0] < guards[0] && guards[0] < guards[1] && guards[1] < generators[0]))
            throw new InvalidOperationException("Unsupported FoodShelves GenMesh layout.");

        ReplaceCall(code[lookups[0]], nameof(TryGetMesh));
        ReplaceCall(code[guards[1]], nameof(GenerateEvenWithRenderer));
        ReplaceCall(code[generators[0]], nameof(GenerateMesh));
        return code;
    }

    private static void ReplaceCall(CodeInstruction instruction, string name)
    {
        instruction.opcode = OpCodes.Call;
        instruction.operand = AccessTools.Method(typeof(OfflineNoSpoilFoodShelvesMeshPatch), name);
    }

    private static bool TryGetMesh(Dictionary<string, MeshData> cache, string key, out MeshData? mesh)
        => cache.TryGetValue(key, out mesh) && mesh is not null;

    private static AnimatableRenderer? GenerateEvenWithRenderer(AnimationUtil util) => null;

    private static MeshData GenerateMesh(BlockEntityAnimationUtil util, string key, Shape shape,
        ITexPositionSource textures, Vec3f rotation)
    {
        // First sync can clear ownMesh after an animator already exists. Rebuild
        // the missing mesh without replacing/disposal of that renderer from the
        // tessellation thread (InitializeAnimator explicitly forbids this).
        return util.renderer is null
            ? util.InitializeAnimator(key, shape, textures, rotation)
            : util.CreateMesh(key, shape, out _, textures);
    }
}
