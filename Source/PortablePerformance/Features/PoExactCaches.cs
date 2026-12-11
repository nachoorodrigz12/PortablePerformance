// Adaptacion propia (MIT) del patron de PerformanceOptimizer 1.6
// (MIT, Taranchuk; commit cbea30c) para RimWorld 1.7: solo se reutiliza la
// idea de memo por clave exacta de esas tres optimizaciones; el codigo y la
// validacion por stamps/snapshot son propios y estan escritos contra el IL
// 1.7 verificado (sin copiar lineas del mod de referencia, y sin su
// transpiler global de GetComp ni sus refrescos por timer).
//
// Evidencia verificada (1.7.5028, tmp\api-verified-game-dump-l9.txt +
// tmp\IlBodyScanTool, Assembly-CSharp.dll):
//   BP-54: RimWorld.PlantFallColors.GetFallColorFactor(float latitude,
//     int dayOfYear): static float; 20 instrucciones. Llama dos veces a
//     GenCelestial.AverageGlow(lat, day[, +1]) (media de 24 muestras de
//     CelestialSunGlowPercent: trigonometria pura de (lat, day, hora), sin
//     lecturas de estaticos en AverageGlow ni en CelestialSunGlowPercent) y
//     despues lee los tres estaticos mutables FallSlopeComponent,
//     FallColorBegin y FallColorEnd. El memo clavea por (bits de latitude,
//     dayOfYear) Y valida la snapshot de esos tres estaticos en cada hit:
//     si un mod los toca, el hit no sirve y se recomputa vanilla.
//   BP-55: Verse.HediffDef.PossibleToDevelopImmunityNaturally(): bool de
//     instancia; 17 instrucciones: lee CompProps<
//     HediffCompProperties_Immunizable>() y compara sus campos
//     immunityPerDayNotSick / immunityPerDaySick contra 0. La respuesta es
//     funcion pura de la lista comps del def: el diccionario por shortHash
//     valida ademas la referencia del def dueño y el stamp (Stamps) de esa
//     lista. Coordinacion con immunitycache (ImmunityCacheOptimization):
//     aquel cachea ImmunityHandler.NeededImmunitiesNow por HediffSet y
//     stamp de la lista de hediffs del pawn; este cachea una consulta por
//     def con stamp de la lista comps del def. Metodos y claves distintos,
//     sin invalidacion compartida ni duplicada: cada feature reclama solo
//     su metodo en PatchRegistry y limpia solo su diccionario en Reset.
//   BP-56: RimWorld.StatWorker_MarketValue.CalculableRecipe(
//     Verse.BuildableDef): static Verse.RecipeDef; 64 instrucciones: si
//     def.CostList esta vacio (GenList.NullOrEmpty) o def.CostStuffCount>0
//     devuelve null; si no, recorre TODOS los RecipeDef buscando el
//     primero con un unico producto == def y todos los ingredientes fijos.
//     El memo por BuildableDef valida: referencia + stamp de
//     DefDatabase<RecipeDef>.AllDefsListForReading, referencia + stamp de
//     def.CostList (getter sin alloc: devuelve el campo o el de
//     costListForDifficulty segun Applies, asi que un cambio de dificultad
//     que cambie la lista invalida solo) y def.CostStuffCount. Guard de
//     solape: wealthmemo (WealthRecountOptimization) reclama
//     WealthWatcher.ForceRecount y CalculatedBaseMarketValue, NO este
//     metodo; son complementarios (BP-56 memoiza la llamada interna
//     permanente, wealthmemo memoiza el valor por recount). Si YaOpt u
//     otro mod ya parchea CalculableRecipe, HasForeignOwners apaga esta
//     feature (auto-off visible) y si otro parche propio lo reclama,
//     PatchRegistry.TryClaim la apaga igual.
//
// BP-57 (Precept_Role*/RecacheActivity con throttle de 30 ticks) NO se
// implementa en L9: es aproximada (ventana por ticks) y queda para L8 con
// default OFF y motivo visible. Firmas verificadas en el dump L9
// (RimWorld.Precept_Role.RecacheActivity(): void, y las de RoleSingle y
// RoleMulti); sin parche en este lote.
//
// BP-58: el helper interno de GetComp sin consumidores se elimino por
// completo en L13 (sin feature registrada); vanilla
// ThingWithComps.GetComp<T> corre intacta.

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PortablePerformance;

/// <summary>Identidad exacta compartida por las features PO de este archivo.</summary>
internal static class PoExactStrict
{
    // Exact identity only: method declared on the given type itself, exact
    // static/instance shape, exact return type and parameter types.
    internal static MethodInfo Method(
        Type declaringType, string name, bool isStatic, Type returnType, params Type[] parameterTypes)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static;
        foreach (var method in declaringType.GetMethods(flags))
        {
            if (method.Name != name
                || method.DeclaringType != declaringType
                || method.IsStatic != isStatic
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
/// BP-54: memoiza <c>PlantFallColors.GetFallColorFactor(latitude, dayOfYear)</c>
/// por (bits de latitude, dayOfYear), validando en cada hit la snapshot de
/// los tres estaticos que el cuerpo vanilla lee (FallSlopeComponent,
/// FallColorBegin, FallColorEnd). Ver cabecera del archivo.
/// </summary>
internal sealed class PlantFallColorCacheOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "plantfallcolors",
        Label = "Cache plant fall-color factor per (latitude, day)  (exact)",
        Description = "The fall-color factor for plants was recomputed from the celestial glow curve on every " +
                      "call. Now it is memoized per (latitude, day of year), revalidated against the three static " +
                      "fall parameters the vanilla body reads. Same factor, Default ON (BP-54).",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "PlantFallColorCache";
    private const int MaxEntries = 8192;

    internal sealed class Entry
    {
        internal float Result;
        internal int SlopeBits;
        internal int BeginBits;
        internal int EndBits;
    }

    internal sealed class Pending
    {
        internal (int LatitudeBits, int DayOfYear) Key;
        internal int SlopeBits;
        internal int BeginBits;
        internal int EndBits;
    }

    private static readonly Dictionary<(int LatitudeBits, int DayOfYear), Entry> cache = new();
    private static int telemetrySlot = -1;
    private static bool installed;
    private static CompatibilityGuard compatibility;

    [ThreadStatic]
    private static bool filling;

    // Los tres estaticos que el cuerpo vanilla lee (resueltos en Install).
    private static AccessTools.FieldRef<float> fallSlopeComponent;
    private static AccessTools.FieldRef<float> fallColorBegin;
    private static AccessTools.FieldRef<float> fallColorEnd;

    private static void Install(Harmony harmony)
    {
        if (installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed; fall-color factor memoized per (latitude, day) (already installed).");
            return;
        }

        var target = PoExactStrict.Method(
            typeof(PlantFallColors), nameof(PlantFallColors.GetFallColorFactor), true,
            typeof(float), typeof(float), typeof(int));
        if (target == null)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: PlantFallColors.GetFallColorFactor(float, int) did not match the exact 1.7 " +
                "signature (SKIP-DOCUMENTADO, BP-54).");
            Log.Warning("[Portable Performance] PlantFallColors.GetFallColorFactor did not resolve to the " +
                "exact 1.7 signature; fall colors stay vanilla (SKIP-DOCUMENTADO, BP-54).");
            return;
        }

        var slope = AccessTools.Field(typeof(PlantFallColors), "FallSlopeComponent");
        var begin = AccessTools.Field(typeof(PlantFallColors), "FallColorBegin");
        var end = AccessTools.Field(typeof(PlantFallColors), "FallColorEnd");
        if (!IsExactStaticFloat(slope) || !IsExactStaticFloat(begin) || !IsExactStaticFloat(end))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: a PlantFallColors fall static did not resolve as static float; memo not installed (BP-54).");
            Log.Warning("[Portable Performance] a PlantFallColors fall static did not resolve; fall colors " +
                "stay vanilla (SKIP-DOCUMENTADO, BP-54).");
            return;
        }

        if (Compat.HasForeignOwners(target, out var owners))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                $"Off: PlantFallColors.GetFallColorFactor is patched by {owners} (BP-54).");
            return;
        }

        if (!PatchRegistry.TryClaim(target, Owner, PatchCategory.Cache))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: PlantFallColors.GetFallColorFactor is owned by another Portable Performance patch (BP-54).");
            return;
        }

        fallSlopeComponent = AccessTools.StaticFieldRefAccess<float>(slope);
        fallColorBegin = AccessTools.StaticFieldRefAccess<float>(begin);
        fallColorEnd = AccessTools.StaticFieldRefAccess<float>(end);
        telemetrySlot = Telemetry.Register("po.plantfallcolors");
        compatibility = Compat.GetGuard(Owner, target);
        filling = false;

        harmony.Patch(target,
            prefix: new HarmonyMethod(typeof(PlantFallColorCacheOptimization), nameof(Prefix)),
            postfix: new HarmonyMethod(typeof(PlantFallColorCacheOptimization), nameof(Postfix)),
            finalizer: new HarmonyMethod(typeof(PlantFallColorCacheOptimization), nameof(Finalizer)));

        installed = true;
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed; fall-color factor memoized per (latitude, day), validated by the fall statics snapshot.");
    }

    private static bool IsExactStaticFloat(FieldInfo field)
        => field != null && field.IsStatic && field.FieldType == typeof(float);

    private static void Reset()
    {
        installed = false;
        filling = false;
        cache.Clear();
        fallSlopeComponent = null;
        fallColorBegin = null;
        fallColorEnd = null;
        compatibility = null;
    }

    private static bool GuardAllows()
    {
        string reason = null;
        if (compatibility == null || !compatibility.Allows(out reason))
        {
            var status = "Off: " + (reason ?? "Plant fall-color compatibility check could not complete.");
            if (!Diagnostics.AdvancedStatus.TryGetValue(Def.Key, out var current) || current != status)
                Diagnostics.SetAdvancedStatus(Def.Key, status);
            return false;
        }
        return true;
    }

    public static bool Prefix(
        float latitude, int dayOfYear, ref float __result, out Pending __state)
    {
        __state = null;
        if (!installed || !UnityData.IsInMainThread || filling
            || fallSlopeComponent == null || fallColorBegin == null || fallColorEnd == null
            || !GuardAllows())
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var key = (BitConverter.SingleToInt32Bits(latitude), dayOfYear);
        var slopeBits = BitConverter.SingleToInt32Bits(fallSlopeComponent());
        var beginBits = BitConverter.SingleToInt32Bits(fallColorBegin());
        var endBits = BitConverter.SingleToInt32Bits(fallColorEnd());

        if (cache.TryGetValue(key, out var entry)
            && entry.SlopeBits == slopeBits && entry.BeginBits == beginBits && entry.EndBits == endBits)
        {
            Telemetry.Hit(telemetrySlot);
            __result = entry.Result;
            return false;
        }

        __state = new Pending
        {
            Key = key,
            SlopeBits = slopeBits,
            BeginBits = beginBits,
            EndBits = endBits,
        };
        Telemetry.Miss(telemetrySlot);
        filling = true;
        return true;
    }

    public static void Postfix(float __result, Pending __state)
    {
        if (__state == null || fallSlopeComponent == null || fallColorBegin == null || fallColorEnd == null)
            return;

        // Un estatico se movio mientras corria vanilla: no guardar.
        if (BitConverter.SingleToInt32Bits(fallSlopeComponent()) != __state.SlopeBits
            || BitConverter.SingleToInt32Bits(fallColorBegin()) != __state.BeginBits
            || BitConverter.SingleToInt32Bits(fallColorEnd()) != __state.EndBits)
        {
            return;
        }

        if (cache.Count >= MaxEntries)
            cache.Clear();
        cache[__state.Key] = new Entry
        {
            Result = __result,
            SlopeBits = __state.SlopeBits,
            BeginBits = __state.BeginBits,
            EndBits = __state.EndBits,
        };
    }

    public static void Finalizer(Pending __state)
    {
        if (__state != null)
            filling = false;
    }
}

/// <summary>
/// BP-55: diccionario por <c>shortHash</c> para
/// <c>HediffDef.PossibleToDevelopImmunityNaturally()</c>, validado por la
/// referencia del def dueño y el stamp de su lista comps. Coordinado con
/// immunitycache sin invalidacion duplicada (ver cabecera).
/// </summary>
internal sealed class PossibleImmunityCacheOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "possibleimmunity",
        Label = "Cache HediffDef.PossibleToDevelopImmunityNaturally per def  (exact)",
        Description = "Whether a hediff can develop immunity naturally was re-derived from its immunizable " +
                      "comp on every call. Now it is memoized per def (shortHash dictionary) and revalidated " +
                      "by the def's comps list version. Coordinates with the needed-immunities cache without " +
                      "sharing invalidation: different method, different key. Default ON (BP-55).",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "PossibleImmunityCache";

    internal sealed class Entry
    {
        internal HediffDef OwnerDef;
        internal bool Result;
        internal List<HediffCompProperties> Comps;
        internal int Version;
    }

    internal sealed class Pending
    {
        internal ushort ShortHash;
        internal List<HediffCompProperties> Comps;
        internal int Version;
    }

    private static readonly Dictionary<ushort, Entry> cache = new();
    private static int telemetrySlot = -1;
    private static bool installed;
    private static CompatibilityGuard compatibility;

    [ThreadStatic]
    private static bool filling;

    private static void Install(Harmony harmony)
    {
        if (installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed; PossibleToDevelopImmunityNaturally memoized per def (already installed).");
            return;
        }

        var target = PoExactStrict.Method(
            typeof(HediffDef), nameof(HediffDef.PossibleToDevelopImmunityNaturally), false,
            typeof(bool));
        if (target == null)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: HediffDef.PossibleToDevelopImmunityNaturally() did not match the exact 1.7 " +
                "signature (SKIP-DOCUMENTADO, BP-55).");
            Log.Warning("[Portable Performance] HediffDef.PossibleToDevelopImmunityNaturally did not resolve " +
                "to the exact 1.7 signature; immunity check stays vanilla (SKIP-DOCUMENTADO, BP-55).");
            return;
        }

        if (Stamps.IsUnsafe<HediffCompProperties>())
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: the List<HediffCompProperties> stamp did not change on mutation in the Stamps probe; " +
                "vanilla fallback (SKIP-DOCUMENTADO, BP-55).");
            Log.Warning("[Portable Performance] List<HediffCompProperties> stamp unsafe; " +
                "PossibleToDevelopImmunityNaturally stays vanilla (SKIP-DOCUMENTADO, BP-55).");
            return;
        }

        if (Compat.HasForeignOwners(target, out var owners))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                $"Off: HediffDef.PossibleToDevelopImmunityNaturally is patched by {owners} (BP-55).");
            return;
        }

        if (!PatchRegistry.TryClaim(target, Owner, PatchCategory.Cache))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: HediffDef.PossibleToDevelopImmunityNaturally is owned by another Portable Performance patch (BP-55).");
            return;
        }

        telemetrySlot = Telemetry.Register("po.possibleimmunity");
        compatibility = Compat.GetGuard(Owner, target);
        filling = false;

        harmony.Patch(target,
            prefix: new HarmonyMethod(typeof(PossibleImmunityCacheOptimization), nameof(Prefix)),
            postfix: new HarmonyMethod(typeof(PossibleImmunityCacheOptimization), nameof(Postfix)),
            finalizer: new HarmonyMethod(typeof(PossibleImmunityCacheOptimization), nameof(Finalizer)));

        installed = true;
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed; per-def memo by shortHash validated by owner reference and comps list version.");
    }

    private static void Reset()
    {
        installed = false;
        filling = false;
        cache.Clear();
        compatibility = null;
    }

    private static bool GuardAllows()
    {
        string reason = null;
        if (compatibility == null || !compatibility.Allows(out reason))
        {
            var status = "Off: " + (reason ?? "Possible-immunity compatibility check could not complete.");
            if (!Diagnostics.AdvancedStatus.TryGetValue(Def.Key, out var current) || current != status)
                Diagnostics.SetAdvancedStatus(Def.Key, status);
            return false;
        }
        return true;
    }

    public static bool Prefix(
        HediffDef __instance, ref bool __result, out Pending __state)
    {
        __state = null;
        if (!installed || __instance == null || !UnityData.IsInMainThread || filling || !GuardAllows())
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var comps = __instance.comps;
        if (comps == null)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var version = Stamps.Version(comps);
        if (cache.TryGetValue(__instance.shortHash, out var entry)
            && ReferenceEquals(entry.OwnerDef, __instance)
            && ReferenceEquals(entry.Comps, comps)
            && entry.Version == version)
        {
            Telemetry.Hit(telemetrySlot);
            __result = entry.Result;
            return false;
        }

        __state = new Pending { ShortHash = __instance.shortHash, Comps = comps, Version = version };
        Telemetry.Miss(telemetrySlot);
        filling = true;
        return true;
    }

    public static void Postfix(HediffDef __instance, bool __result, Pending __state)
    {
        if (__state == null || __instance == null)
            return;

        if (!ReferenceEquals(__state.Comps, __instance.comps)
            || Stamps.Version(__state.Comps) != __state.Version)
        {
            return;
        }

        cache[__state.ShortHash] = new Entry
        {
            OwnerDef = __instance,
            Result = __result,
            Comps = __state.Comps,
            Version = __state.Version,
        };
    }

    public static void Finalizer(Pending __state)
    {
        if (__state != null)
            filling = false;
    }
}

/// <summary>
/// BP-56: diccionario por <c>BuildableDef</c> para
/// <c>StatWorker_MarketValue.CalculableRecipe(def)</c>, validado por los
/// stamps de la base de RecipeDef y de la CostList del def mas
/// CostStuffCount. Ver cabecera para el guard frente a wealthmemo/YaOpt.
/// </summary>
internal sealed class CalculableRecipeCacheOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "calculablerecipe",
        Label = "Cache StatWorker_MarketValue.CalculableRecipe per def  (exact)",
        Description = "Finding the recipe that produces a buildable (or confirming there is none) rescanned " +
                      "every recipe in the database on every call. Now it is memoized per def, revalidated by " +
                      "the recipe-database and cost-list versions. Complements the wealth recount memo (which " +
                      "owns a different method) and auto-disables if another mod already owns this one. " +
                      "Default ON (BP-56).",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "CalculableRecipeCache";

    internal sealed class Snapshot
    {
        internal List<RecipeDef> AllRecipes;
        internal int AllRecipesVersion;
        internal List<ThingDefCountClass> CostList;
        internal int CostListVersion;
        internal int CostStuffCount;
    }

    internal sealed class Entry
    {
        internal RecipeDef Result;
        internal Snapshot Snapshot;
    }

    private static readonly Dictionary<BuildableDef, Entry> cache = new();
    private static int telemetrySlot = -1;
    private static bool installed;
    private static CompatibilityGuard compatibility;

    [ThreadStatic]
    private static bool filling;

    private static void Install(Harmony harmony)
    {
        if (installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed; CalculableRecipe memoized per def (already installed).");
            return;
        }

        var target = PoExactStrict.Method(
            typeof(StatWorker_MarketValue), nameof(StatWorker_MarketValue.CalculableRecipe), true,
            typeof(RecipeDef), typeof(BuildableDef));
        if (target == null)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: StatWorker_MarketValue.CalculableRecipe(BuildableDef) did not match the exact 1.7 " +
                "signature (SKIP-DOCUMENTADO, BP-56).");
            Log.Warning("[Portable Performance] StatWorker_MarketValue.CalculableRecipe did not resolve to " +
                "the exact 1.7 signature; recipe lookup stays vanilla (SKIP-DOCUMENTADO, BP-56).");
            return;
        }

        if (Stamps.IsUnsafe<RecipeDef>() || Stamps.IsUnsafe<ThingDefCountClass>())
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: a recipe/cost list stamp did not change on mutation in the Stamps probe; " +
                "vanilla fallback (SKIP-DOCUMENTADO, BP-56).");
            Log.Warning("[Portable Performance] a recipe/cost list stamp was unsafe; " +
                "CalculableRecipe stays vanilla (SKIP-DOCUMENTADO, BP-56).");
            return;
        }

        if (Compat.HasForeignOwners(target, out var owners))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                $"Off: StatWorker_MarketValue.CalculableRecipe is patched by {owners}; auto-off (BP-56).");
            return;
        }

        if (!PatchRegistry.TryClaim(target, Owner, PatchCategory.Cache))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: StatWorker_MarketValue.CalculableRecipe is owned by another Portable Performance patch (BP-56).");
            return;
        }

        telemetrySlot = Telemetry.Register("po.calculablerecipe");
        compatibility = Compat.GetGuard(Owner, target);
        filling = false;

        harmony.Patch(target,
            prefix: new HarmonyMethod(typeof(CalculableRecipeCacheOptimization), nameof(Prefix)),
            postfix: new HarmonyMethod(typeof(CalculableRecipeCacheOptimization), nameof(Postfix)),
            finalizer: new HarmonyMethod(typeof(CalculableRecipeCacheOptimization), nameof(Finalizer)));

        installed = true;
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed; per-def memo validated by recipe-database and cost-list stamps. " +
            "Auto-off with a foreign owner (YaOpt); complements wealthmemo on a different method.");
    }

    private static void Reset()
    {
        installed = false;
        filling = false;
        cache.Clear();
        compatibility = null;
    }

    private static bool GuardAllows()
    {
        string reason = null;
        if (compatibility == null || !compatibility.Allows(out reason))
        {
            var status = "Off: " + (reason ?? "CalculableRecipe compatibility check could not complete.");
            if (!Diagnostics.AdvancedStatus.TryGetValue(Def.Key, out var current) || current != status)
                Diagnostics.SetAdvancedStatus(Def.Key, status);
            return false;
        }
        return true;
    }

    // Snapshot de las entradas que el cuerpo vanilla lee (CostList,
    // CostStuffCount y la lista completa de RecipeDef). False si la base
    // de recetas aun no existe (carga temprana): vanilla directo.
    private static bool TrySnapshot(BuildableDef def, out Snapshot snapshot)
    {
        snapshot = null;
        var allRecipes = DefDatabase<RecipeDef>.AllDefsListForReading;
        if (def == null || allRecipes == null)
            return false;

        var costList = def.CostList;
        snapshot = new Snapshot
        {
            AllRecipes = allRecipes,
            AllRecipesVersion = Stamps.Version(allRecipes),
            CostList = costList,
            CostListVersion = costList != null ? Stamps.Version(costList) : -1,
            CostStuffCount = def.CostStuffCount,
        };
        return true;
    }

    private static bool SnapshotMatches(Snapshot snapshot, BuildableDef def)
    {
        var allRecipes = DefDatabase<RecipeDef>.AllDefsListForReading;
        if (allRecipes == null || !ReferenceEquals(snapshot.AllRecipes, allRecipes)
            || Stamps.Version(allRecipes) != snapshot.AllRecipesVersion)
        {
            return false;
        }

        var costList = def.CostList;
        if (!ReferenceEquals(snapshot.CostList, costList))
            return false;
        if (costList != null && Stamps.Version(costList) != snapshot.CostListVersion)
            return false;
        return snapshot.CostStuffCount == def.CostStuffCount;
    }

    public static bool Prefix(
        BuildableDef def, ref RecipeDef __result, out Snapshot __state)
    {
        __state = null;
        if (!installed || def == null || !UnityData.IsInMainThread || filling || !GuardAllows())
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        if (!TrySnapshot(def, out var snapshot))
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        if (cache.TryGetValue(def, out var entry) && SnapshotMatches(entry.Snapshot, def))
        {
            Telemetry.Hit(telemetrySlot);
            __result = entry.Result;
            return false;
        }

        __state = snapshot;
        Telemetry.Miss(telemetrySlot);
        filling = true;
        return true;
    }

    public static void Postfix(BuildableDef def, RecipeDef __result, Snapshot __state)
    {
        if (__state == null || def == null)
            return;

        if (!SnapshotMatches(__state, def))
            return;

        cache[def] = new Entry { Result = __result, Snapshot = __state };
    }

    public static void Finalizer(Snapshot __state)
    {
        if (__state != null)
            filling = false;
    }
}

