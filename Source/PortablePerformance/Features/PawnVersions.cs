// Adapted from Free Performance (MIT, (c) 2026 Brage Evjen) for RimWorld 1.7.
// Portable Performance adaptation (BP-27, documentacion/04_plan/PLAN_MAESTRO.md L4): per-pawn
// version counter in a ConditionalWeakTable, bumped by postfixes on every
// notification vanilla sends when something feeding pawn stats changes.
// FP kept the counter in a Dictionary<Pawn,int> with a manual Prune(); the 1.7
// port uses a CWT (entries die with the pawn) plus a FishCacheGc purge on
// destroy, and adds the equipment hooks the task lists beside apparel.
//
// Evidencia verificada (1.7.5028, tmp\api-verified-game-dump-l4.txt +
// tmp\IlBodyScanTool, Assembly-CSharp.dll): los campos `pawn` de los seis
// trackers existen (Pawn_ApparelTracker.pawn, Pawn_EquipmentTracker.pawn,
// HediffSet.pawn, Pawn_GeneTracker.pawn directos; Pawn_AgeTracker.pawn y
// TraitSet.pawn son privados en 1.7 y se leen con FieldRef perezoso, como en
// FP). El volcado rotula todo como publico, asi que la accesibilidad real se
// confirmo compilando contra Assembly-CSharp.dll. Hooks exactos:
//   Pawn_ApparelTracker.Notify_ApparelAdded(Apparel) / Notify_ApparelRemoved(Apparel)
//     / Notify_ApparelChanged()
//   Pawn_EquipmentTracker.Notify_EquipmentAdded(ThingWithComps)
//     / Notify_EquipmentRemoved(ThingWithComps)
//   HediffSet.DirtyCache()          (recache de needs/pain/hediffs: unica puerta
//                                    de cambio de hediffs, severidad incluida)
//   Pawn_GeneTracker.Notify_GenesChanged(GeneDef)
//   Pawn_AgeTracker.PostResolveLifeStageChange()
//   TraitSet.GainTrait(Trait, bool) / RemoveTrait(Trait, bool)
//
// Exactitud: el contador solo sube; las caches consumidoras (BP-28/BP-31)
// guardan la version junto a su entrada y tratan version distinta como
// entrada stale (miss -> vanilla). Un hook de mas nunca sirve stale; uno de
// menos lo cubre ademas el tope de edad de 250 ticks de FP en los consumidores.

using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PortablePerformance;

/// <summary>
/// Infra (BP-27): per-pawn version counter. <see cref="Get"/> is the hot-path
/// read (CWT lookup, 0 for never-bumped pawns); <see cref="Bump"/> runs only
/// from the change-notification postfixes. <see cref="EnsureInstalled"/> is
/// idempotent and shared: BP-28/BP-31 call it from their own Install, exactly
/// like FP's PawnVersions.EnsurePatched, so the counters work even if this
/// feature's own toggle is off while a consumer is on.
/// </summary>
internal static class PawnVersions
{
    private sealed class Box
    {
        internal int Value;
    }

    private sealed class DestroyPurger : IPurgeable
    {
        public void Purge(Thing thing)
        {
            if (thing is Pawn pawn && pawn.Destroyed)
                versions.Remove(pawn);
        }
    }

    private static readonly ConditionalWeakTable<Pawn, Box> versions = new();
    private static readonly DestroyPurger purger = new();
    private static int telemetrySlot = -1;
    private static bool installed;
    private static bool failed;
    private static string failReason;

    internal static bool Installed => Volatile.Read(ref installed);

    internal static string FailReason => failReason;

    internal static int Get(Pawn pawn)
    {
        if (pawn == null)
            return 0;

        return versions.TryGetValue(pawn, out var box) ? Volatile.Read(ref box.Value) : 0;
    }

    internal static void Bump(Pawn pawn)
    {
        if (pawn == null)
            return;

        var box = versions.GetValue(pawn, static _ => new Box());
        Interlocked.Increment(ref box.Value);
        Telemetry.Hit(telemetrySlot);
    }

    internal static bool EnsureInstalled(Harmony harmony)
    {
        if (Volatile.Read(ref installed))
            return true;

        if (Volatile.Read(ref failed))
            return false;

        var hooks = new (MethodInfo Method, string Postfix)[]
        {
            (StrictMethod(typeof(Pawn_ApparelTracker), nameof(Pawn_ApparelTracker.Notify_ApparelAdded),
                typeof(void), typeof(Apparel)), nameof(ApparelChanged)),
            (StrictMethod(typeof(Pawn_ApparelTracker), nameof(Pawn_ApparelTracker.Notify_ApparelRemoved),
                typeof(void), typeof(Apparel)), nameof(ApparelChanged)),
            (StrictMethod(typeof(Pawn_ApparelTracker), nameof(Pawn_ApparelTracker.Notify_ApparelChanged),
                typeof(void)), nameof(ApparelChanged)),
            (StrictMethod(typeof(Pawn_EquipmentTracker), nameof(Pawn_EquipmentTracker.Notify_EquipmentAdded),
                typeof(void), typeof(ThingWithComps)), nameof(EquipmentChanged)),
            (StrictMethod(typeof(Pawn_EquipmentTracker), nameof(Pawn_EquipmentTracker.Notify_EquipmentRemoved),
                typeof(void), typeof(ThingWithComps)), nameof(EquipmentChanged)),
            (StrictMethod(typeof(HediffSet), nameof(HediffSet.DirtyCache),
                typeof(void)), nameof(HediffsChanged)),
            (StrictMethod(typeof(Pawn_GeneTracker), "Notify_GenesChanged",
                typeof(void), typeof(GeneDef)), nameof(GenesChanged)),
            (StrictMethod(typeof(Pawn_AgeTracker), nameof(Pawn_AgeTracker.PostResolveLifeStageChange),
                typeof(void)), nameof(LifeStageChanged)),
            (StrictMethod(typeof(TraitSet), nameof(TraitSet.GainTrait),
                typeof(void), typeof(Trait), typeof(bool)), nameof(TraitsChanged)),
            (StrictMethod(typeof(TraitSet), nameof(TraitSet.RemoveTrait),
                typeof(void), typeof(Trait), typeof(bool)), nameof(TraitsChanged)),
        };

        foreach (var hook in hooks)
        {
            if (hook.Method == null)
            {
                failReason = hook.Postfix + " target did not match the exact 1.7 signature";
                Volatile.Write(ref failed, true);
                Log.Warning("[Portable Performance] PawnVersions: " + failReason +
                    "; version counters stay off and dependent caches stay vanilla (SKIP-DOCUMENTADO, BP-27).");
                return false;
            }
        }

        foreach (var hook in hooks)
        {
            if (Compat.HasForeignOwners(hook.Method, out var owners))
            {
                failReason = hook.Method.DeclaringType?.Name + "." + hook.Method.Name +
                    " is patched by another mod (" + owners + ")";
                Volatile.Write(ref failed, true);
                Log.Message("[Portable Performance] PawnVersions: " + failReason +
                    "; version counters stay off and dependent caches stay vanilla (BP-27).");
                return false;
            }
        }

        foreach (var hook in hooks)
        {
            if (!PatchRegistry.TryClaim(hook.Method, PawnVersionsOptimization.Owner, PatchCategory.Cache))
            {
                failReason = hook.Method.DeclaringType?.Name + "." + hook.Method.Name +
                    " is owned by another Portable Performance patch";
                Volatile.Write(ref failed, true);
                return false;
            }
        }

        telemetrySlot = Telemetry.Register("pawnversions");
        FishCacheGc.Register(purger);
        foreach (var hook in hooks)
        {
            harmony.Patch(hook.Method,
                postfix: new HarmonyMethod(typeof(PawnVersions), hook.Postfix));
        }

        Volatile.Write(ref installed, true);
        return true;
    }

    /// <summary>Latch reset for RefreshPatches (UnpatchAll already ran).</summary>
    internal static void ResetState()
    {
        Volatile.Write(ref installed, false);
        Volatile.Write(ref failed, false);
        failReason = null;
    }

    public static void ApparelChanged(Pawn_ApparelTracker __instance) => Bump(__instance.pawn);

    public static void EquipmentChanged(Pawn_EquipmentTracker __instance) => Bump(__instance.pawn);

    public static void HediffsChanged(HediffSet __instance) => Bump(__instance.pawn);

    public static void GenesChanged(Pawn_GeneTracker __instance) => Bump(__instance.pawn);

    // Pawn_AgeTracker.pawn and TraitSet.pawn are private in 1.7 (verified by
    // compiling against Assembly-CSharp.dll); lazy FieldRefs, FP-style.
    private static AccessTools.FieldRef<Pawn_AgeTracker, Pawn> agePawnField;
    private static AccessTools.FieldRef<TraitSet, Pawn> traitPawnField;

    public static void LifeStageChanged(Pawn_AgeTracker __instance)
        => Bump((agePawnField ??= AccessTools.FieldRefAccess<Pawn_AgeTracker, Pawn>("pawn"))(__instance));

    public static void TraitsChanged(TraitSet __instance)
        => Bump((traitPawnField ??= AccessTools.FieldRefAccess<TraitSet, Pawn>("pawn"))(__instance));

    // Exact identity only: declared on the tracker type itself, exact return
    // and parameter types (overloads with other shapes stay vanilla).
    private static MethodInfo StrictMethod(
        Type declaringType, string name, Type returnType, params Type[] parameterTypes)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static;
        foreach (var method in declaringType.GetMethods(flags))
        {
            if (method.Name != name
                || method.DeclaringType != declaringType
                || method.IsStatic
                || method.IsGenericMethodDefinition
                || method.ReturnType != returnType)
            {
                continue;
            }

            var parameters = method.GetParameters();
            if (parameters.Length != parameterTypes.Length)
                continue;

            var exact = true;
            for (var i = 0; i < parameters.Length; i++)
            {
                if (parameters[i].ParameterType != parameterTypes[i])
                {
                    exact = false;
                    break;
                }
            }

            if (exact)
                return method;
        }

        return null;
    }
}

/// <summary>
/// VEF guard ported from FP (MIT): Vanilla Expanded Framework adjusts pawn
/// stats from its animal-gene table (WorldComponent_AnimalGenes), which
/// PawnVersions cannot watch. Pawns present in that table must never be
/// served from the BP-28/BP-31 caches. Reflection is resolved once per
/// process; with VEF absent both fields stay null and every call is false.
/// </summary>
internal static class VefStatGuard
{
    private static bool resolved;
    private static FieldInfo instanceField;
    private static MethodInfo instanceGetter;
    private static FieldInfo tableField;

    internal static bool HasAnimalGenes(object thing)
    {
        if (!resolved)
        {
            resolved = true;
            var type = AccessTools.TypeByName("VEF.AnimalGenes.WorldComponent_AnimalGenes");
            instanceField = type == null ? null : AccessTools.Field(type, "Instance");
            // VEF may expose Instance as a property instead of a field.
            instanceGetter = instanceField == null && type != null
                ? AccessTools.PropertyGetter(type, "Instance")
                : null;
            tableField = type == null ? null : AccessTools.Field(type, "pawnToCompAnimalGenes");
        }

        if ((instanceField == null && instanceGetter == null) || tableField == null)
            return false;

        var instance = instanceField != null
            ? instanceField.GetValue(null)
            : instanceGetter.Invoke(null, null);
        return instance != null
            && tableField.GetValue(instance) is System.Collections.IDictionary table
            && table.Contains(thing);
    }
}

/// <summary>
/// BP-27 (plan L4): the PawnVersions infra as a toggleable feature. Default
/// ON. Consumers BP-28/BP-31 force-install the infra via
/// <see cref="PawnVersions.EnsureInstalled"/> when they are on, so turning
/// this toggle off only matters when no consumer is active.
/// </summary>
internal sealed class PawnVersionsOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal const string Owner = "PawnVersions";

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "pawnversions",
        Label = "Pawn change versions (infra for stat/temp caches)  (exact)",
        Description = "Keeps a per-pawn counter that rises whenever the inputs pawn stats read from change: " +
                      "apparel worn or removed, equipment added or removed, hediffs (DirtyCache), genes, traits " +
                      "and life stage. The temperature-range and pawn-stat caches validate their entries " +
                      "against this counter instead of recomputing on every call. Infrastructure; the " +
                      "dependent caches install it even if this toggle is off. Default ON.",
        DefaultOn = true,
        Install = Install,
        Reset = PawnVersions.ResetState,
    };

    private static void Install(Harmony harmony)
    {
        if (PawnVersions.Installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed; per-pawn version counters active (installed by a dependent cache).");
            return;
        }

        if (!PawnVersions.EnsureInstalled(harmony))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: " + (PawnVersions.FailReason ?? "PawnVersions hooks did not install") + " (BP-27).");
            return;
        }

        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed; counters bump on apparel/equipment/hediff/gene/trait/life-stage changes.");
    }
}
