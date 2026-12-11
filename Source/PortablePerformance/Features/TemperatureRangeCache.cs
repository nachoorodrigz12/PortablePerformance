// Adapted from Free Performance (MIT, (c) 2026 Brage Evjen) for RimWorld 1.7.
// Portable Performance adaptation (BP-28, documentacion/04_plan/PLAN_MAESTRO.md L4).
//
// Evidencia verificada (1.7.5028, tmp\api-verified-game-dump-l4.txt +
// tmp\IlBodyScanTool, Assembly-CSharp.dll):
//   GenTemperature.ComfortableTemperatureRange(Pawn): static FloatRange;
//     12 instrucciones: GetStatValue(p, ComfyTemperatureMin, true, 1) y
//     GetStatValue(p, ComfyTemperatureMax, true, 1) -> new FloatRange(min, max).
//     Es decir, cada llamada recalcula ambos stats del pawn.
//   StatDef.workerClass / StatDef.parts son publicos (guard de partes ajenas
//     de FP, ForeignParts, verificado en 1.7: si el worker o alguna parte del
//     stat viene de otro assembly, ese stat no se cachea).
//
// Diseno (el de FP): prefijo que sirve la
// entrada si la version de PawnVersions no cambio y la edad es < 250 ticks
// (red de seguridad de FP ante cualquier cambio no cubierto por un hook);
// postfix que almacena el resultado vanilla en el miss. Guardas: solo hilo
// principal, solo en ProgramState.Playing, nunca pawns con genes animales de
// VEF (VefStatGuard). Entradas en CWT por pawn + purga FishCacheGc.

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using PurePatcher.Annotations;
using RimWorld;
using Verse;

namespace PortablePerformance;

/// <summary>
/// BP-28 (plan L4): caches <c>GenTemperature.ComfortableTemperatureRange(Pawn)</c>
/// per pawn until <see cref="PawnVersions"/> reports a change (age cap 250
/// ticks as FP's safety net). Installs the PawnVersions infra first; if that
/// fails, this feature stays off and vanilla runs untouched.
/// </summary>
// M2a (migracion PurePatcher, D2/D5/D8): clase publica y helpers publicos
// porque el cuerpo [ReplaceMethod] se transplanta a Assembly-CSharp y desde
// ahi llama al helper en este assembly. La ruta Harmony (prefijo/postfijo
// CWT) queda intacta como fallback sin fork; guards y computo son unicos y
// compartidos, solo difiere el backend de almacenamiento (campos en Pawn en
// la ruta PurePatcher, CWT en la Harmony).
public sealed class TemperatureRangeCacheOptimization : IAdvancedOptimization
{
    // Implementacion explicita: la clase es publica para el cuerpo
    // transplantado, pero la interfaz y OptimizationDef siguen internos.
    OptimizationDef IAdvancedOptimization.GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "tempcache",
        Label = "Cache comfortable temperature range per pawn  (exact)",
        Description = "GenTemperature.ComfortableTemperatureRange(pawn) recomputes the pawn's comfortable " +
                      "range from apparel, genes, traits and hediffs on nearly every heatstroke, hypothermia " +
                      "and danger check. This keeps the range per pawn until PawnVersions reports a change " +
                      "(or 250 ticks pass, as a safety net). Exact via the version counter; pawns whose " +
                      "temperature stats come from another mod's worker/parts, or registered in VEF's " +
                      "animal-gene table, are never cached. Default ON. " +
                      "PurePatcher (opcional, fork Vortex.PurePatcher): con el fork activo, el mismo " +
                      "calculo se hornea como cuerpo en Assembly-CSharp (sellos version/tick y min/max " +
                      "en campos nuevos del Pawn) tras el ciclo de reinicio gestionado del fork la " +
                      "primera vez; el toggle en vivo salta la cache sin reiniciar (el cuerpo computa " +
                      "el rango vanilla). Sin PurePatcher corre por Harmony como siempre.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "TemperatureRangeCache";
    private const int MaxAgeTicks = 250;

    private sealed class Entry
    {
        internal int Version;
        internal int Tick;
        internal FloatRange Range;
    }

    private sealed class EntryPurger : IPurgeable
    {
        public void Purge(Thing thing)
        {
            if (thing is Pawn pawn)
                caches.Remove(pawn);
        }
    }

    private static readonly ConditionalWeakTable<Pawn, Entry> caches = new();
    private static readonly EntryPurger purger = new();
    private static int telemetrySlot = -1;
    private static bool installed;

    // FP StatGuard.ForeignPartsEquivalent, resolved lazily: defs may not be
    // ready at Install time, and the resolution is once per process.
    private static bool statGuardChecked;
    private static bool statGuardBlocked;

    private static void Install(Harmony harmony)
    {
        var gate = PurePatcherGate.TempCacheGate;
        if (installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed; comfortable temperature range cached per pawn (already installed).");
            return;
        }

        // PawnVersions.EnsureInstalled corre en AMBOS caminos (Harmony y
        // cuerpo PurePatcher): sin infra de versiones no hay cache exacta.
        if (!PawnVersions.EnsureInstalled(harmony))
        {
            gate.Enabled = false;
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: PawnVersions infra could not install (" +
                (PawnVersions.FailReason ?? "unknown reason") + "); temperature range stays vanilla (BP-28).");
            return;
        }

        var range = StrictMethod();
        if (range == null)
        {
            gate.Enabled = false;
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: GenTemperature.ComfortableTemperatureRange(Pawn) did not match the exact 1.7 " +
                "signature (SKIP-DOCUMENTADO, BP-28).");
            Log.Warning("[Portable Performance] GenTemperature.ComfortableTemperatureRange(Pawn) did not " +
                "resolve to the exact 1.7 signature; temperature range stays vanilla (SKIP-DOCUMENTADO, BP-28).");
            return;
        }

        // Clasificacion L15: postfix-only ajeno tolerado; prefijo/transpiler/
        // finalizer ajeno bloqueante. Con cuerpo aplicado, lo bloqueante pone
        // el gate en compute-only (cede el beneficio, resultado correcto).
        var foreignBlocked = Compat.HasForeignOwners(range, out var owners);
        gate.ForeignBlocked = foreignBlocked;
        gate.ForeignReason = owners;
        // Llave maestra PurePatcher OFF = como si no estuviera aplicado:
        // la ruta Harmony instala normal (HarmonyOwnsCache=true abajo).
        var ppApplied = PurePatcherGate.BodyApplied && PurePatcherGate.MasterEnabled;

        if (foreignBlocked && !ppApplied)
        {
            // Conducta historica sin PurePatcher: auto-off antes del claim.
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: GenTemperature.ComfortableTemperatureRange(Pawn) is patched by another mod (" +
                owners + "); auto-off, vanilla runs untouched (BP-28).");
            return;
        }

        if (!PatchRegistry.TryClaim(range, Owner, PatchCategory.Cache))
        {
            gate.Enabled = false;
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: GenTemperature.ComfortableTemperatureRange(Pawn) is owned by another " +
                "Portable Performance patch (BP-28).");
            return;
        }

        telemetrySlot = Telemetry.Register("tempcache");
        installed = true;

        if (ppApplied)
        {
            // pathState PurePatcher: el cuerpo horneado sirve desde los
            // campos del Pawn; Harmony NO instala prefijo/postfijo y el
            // purger CWT no se registra (la vida de la entrada es la del
            // pawn). Si la deteccion fuera un falso positivo, el cuerpo lee
            // HarmonyOwnsCache=false pero CacheAllowed exige ademas
            // Enabled/!ForeignBlocked, y el calculo es vanilla-equivalente.
            gate.HarmonyOwnsCache = false;
            var detail = foreignBlocked
                ? "PurePatcher body active; foreign blocking owner (" + owners +
                  ") ceded: body computes vanilla-equivalent range without caching. "
                : "PurePatcher body active; Harmony prefix/postfix not installed (pathState PurePatcher). ";
            Diagnostics.SetAdvancedStatus(Def.Key,
                detail + "Per-pawn comfortable range served from Pawn fields until PawnVersions bumps " +
                "(age cap 250 ticks). " + PurePatcherGate.AppliedDiagnostic + "; " + gate.DescribeState() + ".");
            Log.Message("[Portable Performance] tempcache: " + detail.Trim() +
                        " " + PurePatcherGate.AppliedDiagnostic + "; " + gate.DescribeState() + ".");
            return;
        }

        gate.HarmonyOwnsCache = true;
        FishCacheGc.Register(purger);
        harmony.Patch(range,
            prefix: new HarmonyMethod(typeof(TemperatureRangeCacheOptimization), nameof(RangePrefix)),
            postfix: new HarmonyMethod(typeof(TemperatureRangeCacheOptimization), nameof(RangePostfix)));
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed (Harmony); per-pawn comfortable range served until PawnVersions bumps (age cap 250 ticks). " +
            PurePatcherGate.AppliedDiagnostic + "; " + gate.DescribeState() + ".");
    }

    private static void Reset()
    {
        // Entries self-invalidate against PawnVersions + age; only the latch
        // resets so the next InstallAll re-patches after UnpatchAll.
        installed = false;
    }

    // Guards unicos compartidos (D8), en el orden exacto historico del
    // prefijo: installed, pawn no nulo, hilo principal, Playing,
    // PawnVersions.Installed, StatGuardAllows, VefStatGuard. El
    // cortocircuito && preserva ademas que StatGuardAllows (resolucion
    // perezosa con log) solo se evalua si todo lo anterior pasa.
    private static bool CacheGuardsPass(Pawn p)
        => installed && p != null && UnityData.IsInMainThread
            && Current.ProgramState == ProgramState.Playing
            && PawnVersions.Installed
            && StatGuardAllows()
            && !VefStatGuard.HasAnimalGenes(p);

    // Computo vanilla-equivalente verificado por IL (12 instr): primero
    // ComfyTemperatureMin, despues ComfyTemperatureMax, ambos con
    // applyPostProcess=true y cacheStaleAfterTicks=1. Las referencias son
    // StatDefOf.ComfyTemperatureMin/Max (mismas instancias DefDatabase que
    // usa el cuerpo vanilla; confirmadas por compilacion en el spike M2a).
    private static FloatRange ComputeVanillaRange(Pawn p)
    {
        var min = StatExtension.GetStatValue(p, StatDefOf.ComfyTemperatureMin, true, 1);
        var max = StatExtension.GetStatValue(p, StatDefOf.ComfyTemperatureMax, true, 1);
        return new FloatRange(min, max);
    }

    public static bool RangePrefix(Pawn p, ref FloatRange __result, out bool __state)
    {
        __state = false;
        if (!CacheGuardsPass(p))
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        if (TryGetFresh(p, out var entry))
        {
            Telemetry.Hit(telemetrySlot);
            __result = entry.Range;
            return false;
        }

        __state = true;
        return true;
    }

    public static void RangePostfix(Pawn p, FloatRange __result, bool __state)
    {
        if (!__state || p == null)
            return;

        var entry = caches.GetValue(p, static _ => new Entry());
        // Sellos codificados +1 (D5), igual que en los campos de la ruta
        // PurePatcher: 0 = vacio jamas es un hit; en el CWT las entradas
        // solo nacen de este store, asi que la codificacion no cambia la
        // semantica observable de la ruta Harmony.
        entry.Version = PawnVersions.Get(p) + 1;
        entry.Tick = NowTicks() + 1;
        entry.Range = __result;
        Telemetry.Miss(telemetrySlot);
    }

    private static bool TryGetFresh(Pawn pawn, out Entry entry)
    {
        entry = null;
        if (!caches.TryGetValue(pawn, out entry))
            return false;

        return entry.Version != 0 && entry.Tick != 0
            && entry.Version - 1 == PawnVersions.Get(pawn) && IsFreshTick(entry.Tick);
    }

    private static bool IsFreshTick(int sealTick)
    {
        var age = NowTicks() - (sealTick - 1);
        return age >= 0 && age < MaxAgeTicks;
    }

    /// <summary>
    /// Cuerpo PurePatcher de <c>GenTemperature.ComfortableTemperatureRange(Pawn)</c>
    /// (firma estatica exacta). Gate: si la cache no esta permitida
    /// (toggle/master OFF, Harmony dueno o dueno ajeno bloqueante) o los
    /// guards no pasan, computa el rango vanilla sin servir ni almacenar
    /// (los campos ni se leen: el estado Harmony sigue solo en el CWT).
    /// En miss almacena sellos codificados +1 y min/max en los campos del
    /// Pawn; tras cargar un save los campos no serializados leen 0 = vacio.
    /// </summary>
    [ReplaceMethod(typeof(GenTemperature), nameof(GenTemperature.ComfortableTemperatureRange))]
    public static FloatRange ComfortableTemperatureRangeBody(Pawn p)
        => ServeOrComputePurePatcher(p);

    public static FloatRange ServeOrComputePurePatcher(Pawn p)
    {
        if (!PurePatcherGate.TempCacheGate.CacheAllowed || !CacheGuardsPass(p))
        {
            Telemetry.Miss(telemetrySlot);
            return ComputeVanillaRange(p);
        }

        var sealVersion = p.TempSealVersion();
        var sealTick = p.TempSealTick();
        if (sealVersion != 0 && sealTick != 0
            && sealVersion - 1 == PawnVersions.Get(p) && IsFreshTick(sealTick))
        {
            Telemetry.Hit(telemetrySlot);
            return new FloatRange(p.TempMin(), p.TempMax());
        }

        var range = ComputeVanillaRange(p);
        p.TempMin() = range.min;
        p.TempMax() = range.max;
        p.TempSealVersion() = PawnVersions.Get(p) + 1;
        p.TempSealTick() = NowTicks() + 1;
        Telemetry.Miss(telemetrySlot);
        return range;
    }

    private static int NowTicks()
        => Find.TickManager != null ? Find.TickManager.TicksGame : 0;

    // FP StatGuard: a stat whose worker class or any part comes from another
    // assembly can depend on inputs PawnVersions does not track; such stats
    // are never cached. Resolved once, lazily, on the main thread.
    private static bool StatGuardAllows()
    {
        if (!statGuardChecked)
        {
            statGuardChecked = true;
            var minForeign = ForeignParts("ComfyTemperatureMin");
            var maxForeign = ForeignParts("ComfyTemperatureMax");
            statGuardBlocked = minForeign != null || maxForeign != null;
            if (statGuardBlocked)
            {
                Log.Message("[Portable Performance] tempcache leaves comfortable temperature uncached: " +
                    (minForeign ?? maxForeign) + ".");
            }
        }

        return !statGuardBlocked;
    }

    private static string ForeignParts(string statDefName)
    {
        var stat = DefDatabase<StatDef>.GetNamedSilentFail(statDefName);
        if (stat == null)
            return statDefName + " did not resolve";

        var vanilla = typeof(StatWorker).Assembly;
        if (stat.workerClass != null && stat.workerClass.Assembly != vanilla)
            return statDefName + " uses " + stat.workerClass.FullName;

        if (stat.parts != null)
        {
            foreach (var part in stat.parts)
            {
                if (part != null && part.GetType().Assembly != vanilla)
                    return statDefName + " has part " + part.GetType().FullName;
            }
        }

        return null;
    }

    // Exact identity only: static FloatRange ComfortableTemperatureRange(Pawn)
    // declared on GenTemperature (the (Pawn, List) and (ThingDef, List)
    // overloads stay vanilla in this lote).
    private static MethodInfo StrictMethod()
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static;
        foreach (var method in typeof(GenTemperature).GetMethods(flags))
        {
            if (method.Name != nameof(GenTemperature.ComfortableTemperatureRange)
                || method.DeclaringType != typeof(GenTemperature)
                || !method.IsStatic
                || method.IsGenericMethodDefinition
                || method.ReturnType != typeof(FloatRange))
            {
                continue;
            }

            var parameters = method.GetParameters();
            if (parameters.Length == 1 && parameters[0].ParameterType == typeof(Pawn))
                return method;
        }

        return null;
    }
}

/// <summary>
/// Accesores [AddField] de los 4 campos primitivos en <c>Pawn</c> de la ruta
/// PurePatcher (M2a, D5): sellos codificados +1 (0 = vacio) y min/max.
/// Sin [DefaultValue]: ningun hit depende del default del ctor parcheado,
/// solo de los sellos. Los campos no se serializan (Pawn.ExposeData no los
/// conoce): tras cargar un save leen 0 y el primer acceso es miss. La ruta
/// Harmony nunca llama a estos accesores (su estado vive en el CWT); sin
/// fork el assembly cargado es el original y los extern jamas se ejecutan.
/// El fork exige clase estatica contenedora (sealed+abstract).
/// </summary>
internal static class TemperatureRangePawnFields
{
    [AddField]
    internal static extern ref int TempSealVersion(this Pawn p);

    [AddField]
    internal static extern ref int TempSealTick(this Pawn p);

    [AddField]
    internal static extern ref float TempMin(this Pawn p);

    [AddField]
    internal static extern ref float TempMax(this Pawn p);
}
