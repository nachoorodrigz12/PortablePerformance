// Adapted from Free Performance (MIT, (c) 2026 Brage Evjen) for RimWorld 1.7.
// Portable Performance adaptation (BP-31, documentacion/04_plan/PLAN_MAESTRO.md L4).
//
// Evidencia verificada (1.7.5028, tmp\api-verified-game-dump-l4.txt +
// tmp\IlBodyScanTool, Assembly-CSharp.dll):
//   RimWorld.StatExtension.GetStatValue(Thing, StatDef, bool applyPostProcess
//     = true, int cacheStaleAfterTicks = -1): static float; cuerpo de 7
//     instrucciones, un reenvio puro a stat.Worker.GetValue(thing,
//     applyPostProcess, cacheStaleAfterTicks). Es un call-site DISTINTO del
//     StatWorker.GetValue que parchea MissileGirl (matriz de conflictos del
//     plan, §5): este parche intercepta a los llamadores de StatExtension y
//     deja intacto el pipeline del worker; si otro mod parchea GetStatValue
//     en si, HasForeignOwners apaga esta feature.
//   StatDef.index es UInt16; StatDef.workerClass y StatDef.parts publicos
//     (guard de partes ajenas de FP verificado en 1.7).
//
// Whitelist empirica de FP (verificada en 1.6; MoveSpeed
// y VacuumResistance fueron retirados por FP tras mismatches y NO vuelven):
// stats de pawn cuyos inputs cubren los hooks de PawnVersions. Los stats de
// cosas (DoorOpenSpeed/BedRestEffectiveness/Comfort de FP) NO se incluyen en
// este lote: sin version de pawn, su unica validacion seria la edad, y el
// nombre de la feature es StatPawnCache. El tope de edad de 250 ticks de FP
// acota cualquier divergencia no cubierta por PawnVersions.
//
// Diseno: prefijo/postfijo como en FP. En miss se ejecuta vanilla (prefix
// devuelve true con __state) y el postfix almacena; en hit se sirve sin
// tocar el worker. Sin GameComponent, sin hilos; entradas en CWT por pawn.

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
/// BP-31 (plan L4): caches a whitelist of pawn stats at the
/// <c>StatExtension.GetStatValue</c> call-site, validated by
/// <see cref="PawnVersions"/> (plus FP's 250-tick age cap). Distinct from the
/// <c>StatWorker.GetValue</c> pipeline MissileGirl patches. Installs the
/// PawnVersions infra first; if that fails, vanilla runs untouched.
/// </summary>
// M2b (migracion PurePatcher, D2/D6/D8): clase publica y tipos del holder
// publicos porque el cuerpo [ReplaceMethod] se transplanta a
// Assembly-CSharp y el campo holder en Pawn es de un tipo definido en este
// assembly. La ruta Harmony (prefijo/postfijo CWT) queda intacta como
// fallback sin fork; guards, whitelist y computo son unicos y compartidos,
// solo difiere el backend (holder en campo del Pawn en la ruta
// PurePatcher, CWT en la Harmony, sin mezclar estados).
public sealed class StatPawnCacheOptimization : IAdvancedOptimization
{
    // Implementacion explicita: la clase es publica para el cuerpo
    // transplantado, pero la interfaz y OptimizationDef siguen internos.
    OptimizationDef IAdvancedOptimization.GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "statpawncache",
        Label = "Cache whitelisted pawn stats (MaxNutrition, MentalBreakThreshold, ...)  (exact)",
        Description = "Stats like MaxNutrition and MentalBreakThreshold are read through " +
                      "StatExtension.GetStatValue many times a second and recomputed each time. This keeps " +
                      "a short empirical whitelist (FP's, verified in 1.6) per pawn until " +
                      "PawnVersions reports a change, with a 250-tick safety cap. It patches the " +
                      "StatExtension call-site, not StatWorker.GetValue. Stats from another mod's worker or " +
                      "parts, and pawns in VEF's animal-gene table, are never cached. Default ON. " +
                      "PurePatcher (opcional, fork Vortex.PurePatcher): con el fork activo, el mismo " +
                      "servicio se hornea como cuerpo en Assembly-CSharp (holder por pawn en un campo " +
                      "nuevo del Pawn) tras el ciclo de reinicio gestionado del fork la primera vez; " +
                      "el toggle en vivo salta la cache sin reiniciar (el cuerpo delega al worker " +
                      "vanilla). Sin PurePatcher corre por Harmony como siempre.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "StatPawnCache";
    private const int MaxAgeTicks = 250;

    // FP whitelist (pawn stats only, see header). MoveSpeed and
    // VacuumResistance were removed by FP after mismatches.
    private static readonly string[] PawnStatNames =
    {
        "MaxNutrition", "MentalBreakThreshold", "PsychicSensitivity",
        "GlobalLearningFactor", "WastepacksPerRecharge", "MeleeDamageFactor", "MeleeCooldownFactor",
    };

    // cacheStaleAfterTicks is part of the key: the worker may legitimately
    // return different values for different stale windows, so an entry
    // computed under one window is only served to calls with the same one.
    // Publicos (M2b): el holder en Pawn es un tipo de este assembly y su
    // Dictionary<StatKey, Entry> se instancia desde el holder; mismos tipos
    // exactos que ya usaba el CWT de la ruta Harmony.
    public readonly struct StatKey : IEquatable<StatKey>
    {
        public readonly StatDef Stat;
        public readonly bool ApplyPostProcess;
        public readonly int CacheStaleAfterTicks;

        public StatKey(StatDef stat, bool applyPostProcess, int cacheStaleAfterTicks)
        {
            Stat = stat;
            ApplyPostProcess = applyPostProcess;
            CacheStaleAfterTicks = cacheStaleAfterTicks;
        }

        public bool Equals(StatKey other)
            => ReferenceEquals(Stat, other.Stat) && ApplyPostProcess == other.ApplyPostProcess
                && CacheStaleAfterTicks == other.CacheStaleAfterTicks;

        public override bool Equals(object obj) => obj is StatKey other && Equals(other);

        public override int GetHashCode()
            => HashCode.Combine(RuntimeHelpers.GetHashCode(Stat), ApplyPostProcess, CacheStaleAfterTicks);
    }

    public sealed class Entry
    {
        // Sellos codificados +1 (D5): 0 = vacio nunca es fresh.
        public int Version;
        public int Tick;
        public float Value;
    }

    private sealed class PawnEntries
    {
        internal readonly Dictionary<StatKey, Entry> ByStat = new();
    }

    private sealed class EntryPurger : IPurgeable
    {
        public void Purge(Thing thing)
        {
            if (thing is Pawn pawn)
                caches.Remove(pawn);
        }
    }

    private static readonly ConditionalWeakTable<Pawn, PawnEntries> caches = new();
    private static readonly EntryPurger purger = new();
    private static int telemetrySlot = -1;

    // bool[] indexed by StatDef.index (UInt16 in 1.7), built lazily on the
    // main thread: DefDatabase may not be populated at Install time.
    private static bool[] cachedStat;
    private static bool installed;

    private static void Install(Harmony harmony)
    {
        var gate = PurePatcherGate.StatPawnGate;
        if (installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed; whitelisted pawn stats cached per pawn (already installed).");
            return;
        }

        // PawnVersions.EnsureInstalled corre en AMBOS caminos (Harmony y
        // cuerpo PurePatcher): sin infra de versiones no hay cache exacta.
        if (!PawnVersions.EnsureInstalled(harmony))
        {
            gate.Enabled = false;
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: PawnVersions infra could not install (" +
                (PawnVersions.FailReason ?? "unknown reason") + "); pawn stats stay vanilla (BP-31).");
            return;
        }

        var getStatValue = StrictMethod();
        if (getStatValue == null)
        {
            gate.Enabled = false;
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: StatExtension.GetStatValue(Thing, StatDef, bool, int) did not match the exact " +
                "1.7 signature (SKIP-DOCUMENTADO, BP-31).");
            Log.Warning("[Portable Performance] StatExtension.GetStatValue did not resolve to the exact " +
                "1.7 signature; pawn stats stay vanilla (SKIP-DOCUMENTADO, BP-31).");
            return;
        }

        // Clasificacion L15: postfix-only ajeno tolerado; prefijo/transpiler/
        // finalizer ajeno bloqueante. Con cuerpo aplicado, lo bloqueante pone
        // el gate en compute-only (cede el beneficio, resultado correcto).
        var foreignBlocked = Compat.HasForeignOwners(getStatValue, out var owners);
        gate.ForeignBlocked = foreignBlocked;
        gate.ForeignReason = owners;
        // Llave maestra PurePatcher OFF = como si no estuviera aplicado:
        // la ruta Harmony instala normal (HarmonyOwnsCache=true abajo).
        var ppApplied = PurePatcherGate.BodyApplied && PurePatcherGate.MasterEnabled;

        if (foreignBlocked && !ppApplied)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: StatExtension.GetStatValue is patched by another mod (" + owners +
                "); auto-off, vanilla runs untouched (BP-31).");
            return;
        }

        if (!PatchRegistry.TryClaim(getStatValue, Owner, PatchCategory.Cache))
        {
            gate.Enabled = false;
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: StatExtension.GetStatValue is owned by another Portable Performance patch (BP-31).");
            return;
        }

        telemetrySlot = Telemetry.Register("statpawncache");
        installed = true;

        if (ppApplied)
        {
            // pathState PurePatcher: el cuerpo horneado sirve desde el
            // holder en el campo del Pawn; Harmony NO instala prefijo/
            // postfix y el purger CWT no se registra (solo ruta Harmony).
            gate.HarmonyOwnsCache = false;
            var detail = foreignBlocked
                ? "PurePatcher body active; foreign blocking owner (" + owners +
                  ") ceded: body computes via the vanilla worker without caching. "
                : "PurePatcher body active; Harmony prefix/postfix not installed (pathState PurePatcher). ";
            Diagnostics.SetAdvancedStatus(Def.Key,
                detail + "FP pawn-stat whitelist served per pawn from the Pawn holder until " +
                "PawnVersions bumps (age cap 250 ticks). " + PurePatcherGate.AppliedDiagnostic +
                "; " + gate.DescribeState() + ".");
            Log.Message("[Portable Performance] statpawncache: " + detail.Trim() +
                        " " + PurePatcherGate.AppliedDiagnostic + "; " + gate.DescribeState() + ".");
            return;
        }

        gate.HarmonyOwnsCache = true;
        FishCacheGc.Register(purger);
        harmony.Patch(getStatValue,
            prefix: new HarmonyMethod(typeof(StatPawnCacheOptimization), nameof(GetStatValuePrefix)),
            postfix: new HarmonyMethod(typeof(StatPawnCacheOptimization), nameof(GetStatValuePostfix)));
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed (Harmony); FP pawn-stat whitelist served per pawn until PawnVersions bumps (age cap 250 ticks). " +
            PurePatcherGate.AppliedDiagnostic + "; " + gate.DescribeState() + ".");
    }

    private static void Reset()
    {
        // Entries self-invalidate against PawnVersions + age; the whitelist
        // array is rebuilt lazily after a refresh.
        installed = false;
        cachedStat = null;
    }

    public static bool GetStatValuePrefix(
        Thing thing, StatDef stat, bool applyPostProcess, int cacheStaleAfterTicks,
        ref float __result, out bool __state)
    {
        __state = false;
        if (!installed || thing == null || stat == null)
            return true;

        // Eligibility first: the whitelist is built lazily only once the game
        // is playing with a complete DefDatabase (never during def loading).
        if (!UnityData.IsInMainThread || Current.ProgramState != ProgramState.Playing
            || !PawnVersions.Installed || thing is not Pawn pawn
            || VefStatGuard.HasAnimalGenes(thing))
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        if (!EnsureWhitelist() || (int)stat.index >= cachedStat.Length
            || !cachedStat[(int)stat.index])
        {
            return true;
        }

        if (TryGetFresh(pawn, stat, applyPostProcess, cacheStaleAfterTicks, out var entry))
        {
            Telemetry.Hit(telemetrySlot);
            __result = entry.Value;
            return false;
        }

        __state = true;
        return true;
    }

    public static void GetStatValuePostfix(
        Thing thing, StatDef stat, bool applyPostProcess, int cacheStaleAfterTicks,
        float __result, bool __state)
    {
        if (!__state || thing is not Pawn pawn || stat == null)
            return;

        var entries = caches.GetValue(pawn, static _ => new PawnEntries());
        entries.ByStat[new StatKey(stat, applyPostProcess, cacheStaleAfterTicks)] = new Entry
        {
            // Sellos codificados +1 (D5), identicos en CWT y holder.
            Version = PawnVersions.Get(pawn) + 1,
            Tick = NowTicks() + 1,
            Value = __result,
        };
        Telemetry.Miss(telemetrySlot);
    }

    private static bool IsFresh(Entry entry, Pawn pawn)
    {
        if (entry.Version == 0 || entry.Tick == 0 || entry.Version - 1 != PawnVersions.Get(pawn))
            return false;

        var age = NowTicks() - (entry.Tick - 1);
        return age >= 0 && age < MaxAgeTicks;
    }

    private static bool TryGetFresh(Pawn pawn, StatDef stat, bool applyPostProcess,
        int cacheStaleAfterTicks, out Entry entry)
    {
        entry = null;
        if (!caches.TryGetValue(pawn, out var entries))
            return false;

        if (!entries.ByStat.TryGetValue(
                new StatKey(stat, applyPostProcess, cacheStaleAfterTicks), out entry))
            return false;

        return IsFresh(entry, pawn);
    }

    // Computo vanilla verificado por IL (forwarder de 7 instr): SOLO via
    // stat.Worker.GetValue, nunca nuestro propio GetStatValue (seriamos
    // nosotros mismos). Con stat null lanza NRE en stat.Worker, como vanilla.
    private static float ComputeViaWorker(Thing thing, StatDef stat,
        bool applyPostProcess, int cacheStaleAfterTicks)
        => stat.Worker.GetValue(thing, applyPostProcess, cacheStaleAfterTicks);

    /// <summary>
    /// Cuerpo PurePatcher de <c>StatExtension.GetStatValue(Thing, StatDef,
    /// bool, int)</c> (firma estatica exacta). Mismas ramas, guardas y
    /// conteos de telemetria que el prefijo historico: gate OFF/HarmonyOwns/
    /// bloqueado, sin instalar, nulos o fuera de whitelist = computa vía
    /// worker sin tocar el holder (con HarmonyOwnsCache ni lee ni escribe
    /// el holder: el estado sigue solo en el CWT). Solo con cache permitida
    /// + guards + whitelist lee/escribe el holder en el campo del Pawn
    /// (nulo ⇒ crear; vida = vida del pawn, sin purger).
    /// </summary>
    [ReplaceMethod(typeof(StatExtension), nameof(StatExtension.GetStatValue))]
    public static float GetStatValueBody(
        Thing thing, StatDef stat, bool applyPostProcess, int cacheStaleAfterTicks)
        => ServeOrComputePurePatcher(thing, stat, applyPostProcess, cacheStaleAfterTicks);

    public static float ServeOrComputePurePatcher(
        Thing thing, StatDef stat, bool applyPostProcess, int cacheStaleAfterTicks)
    {
        if (!PurePatcherGate.StatPawnGate.CacheAllowed
            || !installed || thing == null || stat == null)
        {
            return ComputeViaWorker(thing, stat, applyPostProcess, cacheStaleAfterTicks);
        }

        if (!UnityData.IsInMainThread || Current.ProgramState != ProgramState.Playing
            || !PawnVersions.Installed || thing is not Pawn pawn
            || VefStatGuard.HasAnimalGenes(thing))
        {
            Telemetry.Miss(telemetrySlot);
            return ComputeViaWorker(thing, stat, applyPostProcess, cacheStaleAfterTicks);
        }

        if (!EnsureWhitelist() || (int)stat.index >= cachedStat.Length
            || !cachedStat[(int)stat.index])
        {
            return ComputeViaWorker(thing, stat, applyPostProcess, cacheStaleAfterTicks);
        }

        if (TryGetFreshHolder(pawn, stat, applyPostProcess, cacheStaleAfterTicks, out var entry))
        {
            Telemetry.Hit(telemetrySlot);
            return entry.Value;
        }

        var value = ComputeViaWorker(thing, stat, applyPostProcess, cacheStaleAfterTicks);
        StoreHolder(pawn, stat, applyPostProcess, cacheStaleAfterTicks, value);
        Telemetry.Miss(telemetrySlot);
        return value;
    }

    private static bool TryGetFreshHolder(Pawn pawn, StatDef stat, bool applyPostProcess,
        int cacheStaleAfterTicks, out Entry entry)
    {
        entry = null;
        var holder = pawn.StatPawnHolderField();
        if (holder == null)
            return false;

        if (!holder.ByStat.TryGetValue(
                new StatKey(stat, applyPostProcess, cacheStaleAfterTicks), out entry))
            return false;

        return IsFresh(entry, pawn);
    }

    private static void StoreHolder(Pawn pawn, StatDef stat, bool applyPostProcess,
        int cacheStaleAfterTicks, float value)
    {
        ref var holder = ref pawn.StatPawnHolderField();
        holder ??= new StatPawnHolder();
        holder.ByStat[new StatKey(stat, applyPostProcess, cacheStaleAfterTicks)] = new Entry
        {
            Version = PawnVersions.Get(pawn) + 1,
            Tick = NowTicks() + 1,
            Value = value,
        };
    }

    private static int NowTicks()
        => Find.TickManager != null ? Find.TickManager.TicksGame : 0;

    // Builds the FP whitelist once defs are available; stats whose worker or
    // parts come from another assembly are excluded (FP StatGuard). The
    // array only latches once every whitelist name resolves (all seven exist
    // in 1.7 core/Biotech), so a build attempted while DefDatabase is still
    // filling retries on the next call instead of freezing a partial set.
    // Returns false until then, so unready calls stay vanilla.
    private static bool EnsureWhitelist()
    {
        if (cachedStat != null)
            return true;

        var defCount = DefDatabase<StatDef>.DefCount;
        if (defCount == 0)
            return false;

        var built = new bool[defCount];
        var anyIncluded = false;
        var resolved = 0;
        foreach (var name in PawnStatNames)
        {
            var stat = DefDatabase<StatDef>.GetNamedSilentFail(name);
            if (stat == null)
                continue;

            resolved++;
            var foreign = ForeignParts(stat);
            if (foreign != null)
            {
                Log.Message("[Portable Performance] statpawncache leaves " + stat.defName + " alone: " + foreign + ".");
                continue;
            }

            if ((int)stat.index < built.Length)
            {
                built[(int)stat.index] = true;
                anyIncluded = true;
            }
        }

        if (resolved < PawnStatNames.Length)
            return false;

        cachedStat = built;
        return anyIncluded;
    }

    private static string ForeignParts(StatDef stat)
    {
        if (stat == null)
            return null;

        var vanilla = typeof(StatWorker).Assembly;
        if (stat.workerClass != null && stat.workerClass.Assembly != vanilla)
            return stat.defName + " uses " + stat.workerClass.FullName;

        if (stat.parts != null)
        {
            foreach (var part in stat.parts)
            {
                if (part != null && part.GetType().Assembly != vanilla)
                    return stat.defName + " has part " + part.GetType().FullName;
            }
        }

        return null;
    }

    // Exact identity only: static float GetStatValue(Thing, StatDef, bool, int)
    // declared on StatExtension. The (Thing, StatDef, Pawn, bool)
    // GetStatValueForPawn overload and the abstract getters stay vanilla.
    private static MethodInfo StrictMethod()
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static;
        foreach (var method in typeof(StatExtension).GetMethods(flags))
        {
            if (method.Name != nameof(StatExtension.GetStatValue)
                || method.DeclaringType != typeof(StatExtension)
                || !method.IsStatic
                || method.IsGenericMethodDefinition
                || method.ReturnType != typeof(float))
            {
                continue;
            }

            var parameters = method.GetParameters();
            if (parameters.Length != 4
                || parameters[0].ParameterType != typeof(Thing)
                || parameters[1].ParameterType != typeof(StatDef)
                || parameters[2].ParameterType != typeof(bool)
                || parameters[3].ParameterType != typeof(int))
            {
                continue;
            }

            return method;
        }

        return null;
    }
}

/// <summary>
/// Holder por referencia de la ruta PurePatcher (M2b, D6): vive en un campo
/// nuevo de <c>Pawn</c> y contiene el mismo diccionario por StatKey que el
/// CWT de la ruta Harmony. Tipo público de este assembly (el campo en
/// Assembly-CSharp lo referencia); nulo = pawn sin entradas (tras cargar
/// save el holder no se serializa y nace de nuevo en el primer store).
/// </summary>
public sealed class StatPawnHolder
{
    public readonly Dictionary<StatPawnCacheOptimization.StatKey, StatPawnCacheOptimization.Entry> ByStat = new();
}

/// <summary>
/// Accesor [AddField] del holder en <c>Pawn</c>. El fork exige clase
/// estatica contenedora (sealed+abstract). Sin [DefaultValue]: nulo es el
/// estado vacio valido y ningun hit depende del ctor parcheado. La ruta
/// Harmony nunca llama a este accesor (su estado vive en el CWT).
/// </summary>
internal static class StatPawnPawnFields
{
    [AddField]
    internal static extern ref StatPawnHolder StatPawnHolderField(this Pawn p);
}
