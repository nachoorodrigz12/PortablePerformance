// Portable Performance — own implementation (MIT, see LICENSE). Concept and
// target selection come from Performance-Fish Hauling/StorageSettingsPatches
// (MPL-2.0, (c) 2023 bradson); no Performance-Fish source line is copied —
// the reimplementation below is written from the verified vanilla 1.7 IL
// (BP-34, documentacion/04_plan/PLAN_MAESTRO.md section 2.2, lote L5c).
//
// Evidencia verificada (1.7.5028 rev893; tmp\api-verified-game-dump-l5a.txt
// + desensamblado completo tmp\IlBodyScanTool, Assembly-CSharp.dll):
//   public bool StorageSettings.AllowedToAccept(Thing t) (IL 24 instr/52 B,
//     identica en forma a la sobrecarga (ThingDef)): primero
//     filter.Allows(t); si false retorna false; si owner != null y
//     owner.GetParentStoreSettings() != null, exige recursivamente
//     parent.AllowedToAccept(t) (la cadena sube por el grupo de storage).
//   public void StorageSettings.TryNotifyChanged() (IL 8 instr/17 B):
//     owner?.Notify_SettingsChanged() — es la senal vanilla de "cambiaron
//     los ajustes" de ESTA instancia.
//   Campos publicos: filter (ThingFilter), owner (IStoreSettingsParent),
//     priorityInt. Sin _version ni evento de cambio en StorageSettings.
//   Consumidor caliente verificado: el Worker de L5b llama
//     slotGroup.Settings.AllowedToAccept(t) una vez por distrito en cada
//     busqueda de celda de almacenamiento.
//
// Semantica (la de Fish, reimplementada; APROXIMADA por diseno):
//   Cache por instancia de StorageSettings (CWT) y por thingIDNumber de la
//   cosa: el prefijo sirve el valor cacheado mientras la edad sea menor que
//   la ventana (2048 ticks + escalonado de hasta 512 por id, como el
//   TickHelper.Add(2048, id, 512) de Fish); el postfix guarda el resultado
//   vanilla en el miss. TryNotifyChanged borra al instante la cache de esa
//   instancia (exacto para cambios notificados por la propia instancia).
//   Todo cambio que NO pasa por TryNotifyChanged de la misma instancia
//   puede quedar stale hasta que expire la ventana: estado de la cosa que
//   ThingFilter.Allows(Thing) observe (p. ej. cambios de calidad — Fish los
//   cubria con su bus QualityChanging, sin equivalente en nuestro bus
//   FishThingEvents), mutaciones directas del filtro, y cambios en los
//   ajustes del padre/grupo (la cache de los miembros no se propaga; Fish
//   propagaba por grupo, aqui lo cubre solo la ventana). Por eso esta
//   feature es OFF por defecto y nunca se promueve sola: en L13 queda como
//   opt-in aproximada (plan §2.1-5/D-02). La sobrecarga
//   AllowedToAccept(ThingDef) queda vanilla a proposito: fuera del camino
//   caliente de hauling y con su propio espacio de claves.
//
// Guardas: solo hilo principal; nunca se cachean cosas con def null o
// thingIDNumber < 0 (incluye el -1 de Fish); reentrada (la cadena al padre
// reentra en el prefijo de OTRA instancia) cae a vanilla sin tocar la
// medicion exterior, que sigue guardando su resultado al salir. Sin
// registro en FishCacheGc: la clave es StorageSettings (CWT; muere con la
// instancia) y las entradas por cosa expiran por ventana — mismo criterio
// que BP-15 (FishStatCache, clave Def, no registrada).

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PortablePerformance;

/// <summary>
/// BP-34: 2048-tick window cache for
/// <c>StorageSettings.AllowedToAccept(Thing)</c>. Approximate by design:
/// <c>TryNotifyChanged</c> clears the instance cache instantly, but any
/// change that does not pass through it (thing state observed by the
/// filter, direct filter mutation, parent/group settings changes) can be
/// served stale for up to the window. Default OFF with the reason visible
/// in the toggle tooltip and in Diagnostics; it stays an opt-in
/// approximate (L13) and is never promoted automatically.
/// </summary>
internal sealed class AllowedToAcceptCacheOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "allowedtoaccept",
        Label = "Storage AllowedToAccept cache  (approximate, OFF)",
        Description = "OFF by default - APPROXIMATE by design, do not enable expecting exactness: caches " +
                      "StorageSettings.AllowedToAccept(Thing) results per storage settings for a 2048-tick " +
                      "window (+ up to 512 ticks stagger per thing). TryNotifyChanged clears that instance " +
                      "instantly, but changes that bypass it (thing state the filter observes such as quality, " +
                      "direct filter edits, parent storage-group settings changes) can serve stale answers " +
                      "for up to the window and delay or misroute hauling decisions. Fish shipped the same " +
                      "window (2048 ticks); it stays an opt-in approximate (L13). Default OFF; " +
                      "the reason is repeated in Diagnostics.",
        DefaultOn = false,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "AllowedToAcceptCache";
    private const string HarmonyId = "PortablePerformance.Main";
    private const int WindowTicks = 2048;
    private const int StaggerTicks = 512;

    private const string OffByDefaultReason =
        "Off by default: approximate 2048-tick window cache of AllowedToAccept(Thing); can serve stale " +
        "answers after changes not covered by TryNotifyChanged (thing-state/filter edits, parent " +
        "storage-group changes) until the window expires. Enable only if stale hauling decisions for up " +
        "to ~2048-2560 ticks are acceptable (BP-34).";

    private sealed class CacheValue
    {
        internal bool Value;
        internal int Tick;
        internal int Window;
    }

    private sealed class SettingsCache
    {
        internal readonly Dictionary<int, CacheValue> Entries = new();
    }

    private static ConditionalWeakTable<StorageSettings, SettingsCache> caches = new();
    private static CompatibilityGuard compatibility;
    private static int telemetrySlot = -1;
    private static bool installed;

    [ThreadStatic]
    private static int evaluateDepth;

    private static void Install(Harmony harmony)
    {
        if (installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed (approximate by design, ~2048-tick window; already installed).");
            return;
        }

        // String literal on purpose: AllowedToAccept is overloaded
        // ((Thing) / (ThingDef)); the strict resolver must tell them apart
        // by exact parameter type, so no nameof shortcut.
        var accept = StrictInstanceMethod(
            typeof(StorageSettings), "AllowedToAccept",
            typeof(bool), typeof(Thing));
        // String literal on purpose: TryNotifyChanged is not declared in
        // the reference metadata this project compiles against (same
        // situation as the L5b Worker); strict reflection resolves it.
        var notify = StrictInstanceMethod(
            typeof(StorageSettings), "TryNotifyChanged",
            typeof(void));

        if (accept == null || notify == null)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: StorageSettings.AllowedToAccept(Thing) or TryNotifyChanged() did not match the exact " +
                "expected 1.7 signature (SKIP-DOCUMENTADO, BP-34). Nothing was patched; vanilla runs untouched.");
            Log.Warning("[Portable Performance] AllowedToAccept cache skipped: a target did not match the " +
                "exact 1.7 signature (SKIP-DOCUMENTADO, BP-34).");
            return;
        }

        var targets = new MethodBase[] { accept, notify };
        foreach (var target in targets)
        {
            if (Compat.HasForeignOwners(target, out var reason))
            {
                Diagnostics.SetAdvancedStatus(Def.Key,
                    "Off: a StorageSettings target is patched by another mod: " + reason);
                Log.Warning("[Portable Performance] AllowedToAccept cache is off: " +
                    target.DeclaringType?.Name + "." + target.Name + " is patched by " + reason + " (BP-34).");
                return;
            }
        }

        foreach (var target in targets)
        {
            if (!PatchRegistry.TryClaim(target, Owner, PatchCategory.Cache))
            {
                Diagnostics.SetAdvancedStatus(Def.Key,
                    "Off: a StorageSettings target is already owned by another local patch (BP-34).");
                return;
            }
        }

        compatibility = Compat.GetGuard(Owner, targets);
        telemetrySlot = Telemetry.Register("allowedtoaccept");

        var patched = new List<MethodBase>();
        try
        {
            harmony.Patch(accept,
                prefix: new HarmonyMethod(typeof(AllowedToAcceptCacheOptimization), nameof(AcceptPrefix)),
                postfix: new HarmonyMethod(typeof(AllowedToAcceptCacheOptimization), nameof(AcceptPostfix)));
            patched.Add(accept);
            harmony.Patch(notify,
                postfix: new HarmonyMethod(typeof(AllowedToAcceptCacheOptimization), nameof(NotifyPostfix)));
            patched.Add(notify);
        }
        catch (Exception ex)
        {
            foreach (var target in patched)
            {
                harmony.Unpatch(target, HarmonyPatchType.Prefix, HarmonyId);
                harmony.Unpatch(target, HarmonyPatchType.Postfix, HarmonyId);
            }
            compatibility = null;
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: Harmony refused a StorageSettings hook: " + ex.Message);
            Log.Warning("[Portable Performance] AllowedToAccept cache is off: Harmony refused a hook: " + ex.Message);
            return;
        }

        installed = true;
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed (approximate by design): AllowedToAccept(Thing) served from a ~2048-2560 tick " +
            "per-settings cache; TryNotifyChanged clears instantly, other changes rely on window expiry. " +
            "Default stays OFF (opt-in approximate, L13; BP-34).");
        Log.Warning("[Portable Performance] AllowedToAccept cache installed (approximate, 2048-tick " +
            "window; stale answers possible until expiry) (BP-34).");
    }

    private static void Reset()
    {
        installed = false;
        compatibility = null;
        evaluateDepth = 0;
        caches = new ConditionalWeakTable<StorageSettings, SettingsCache>();

        var settings = PortablePerformanceMod.Settings;
        var enabled = settings != null && settings.GetAdvanced(Def.Key, Def.DefaultOn);
        Diagnostics.SetAdvancedStatus(Def.Key,
            enabled ? "Off: not installed." : OffByDefaultReason);
    }

    // StorageSettings.AllowedToAccept(Thing) prefix. Serves only a fresh
    // (within-window) entry; every doubt runs vanilla once, untouched, and
    // the postfix stores that result. Nested calls (the vanilla parent
    // chain re-enters this prefix for the parent settings) fall through to
    // vanilla so the outermost call remains the only one measured/stored.
    public static bool AcceptPrefix(StorageSettings __instance, Thing t, ref bool __result, out bool __state)
    {
        __state = false;
        if (!installed || __instance == null || t == null || t.def == null
            || t.thingIDNumber < 0 || !UnityData.IsInMainThread
            || evaluateDepth > 0 || !GuardAllows())
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var now = NowTicks();
        if (now < 0)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        if (caches.TryGetValue(__instance, out var cache)
            && cache.Entries.TryGetValue(t.thingIDNumber, out var entry))
        {
            var age = now - entry.Tick;
            if (age >= 0 && age < entry.Window)
            {
                Telemetry.Hit(telemetrySlot);
                __result = entry.Value;
                return false;
            }
        }

        __state = true;
        evaluateDepth++;
        return true;
    }

    // Stores the vanilla result only for calls the prefix let through under
    // measurement (__state). Harmony still dispatches postfixes after a
    // serving prefix; __state=false makes those a no-op (Fish pattern).
    public static void AcceptPostfix(StorageSettings __instance, Thing t, bool __result, bool __state)
    {
        if (!__state)
            return;

        if (evaluateDepth > 0)
            evaluateDepth--;

        if (!installed || __instance == null || t == null || t.def == null
            || t.thingIDNumber < 0 || !UnityData.IsInMainThread)
        {
            Telemetry.Miss(telemetrySlot);
            return;
        }

        var now = NowTicks();
        if (now < 0)
        {
            Telemetry.Miss(telemetrySlot);
            return;
        }

        var cache = caches.GetValue(__instance, static _ => new SettingsCache());
        if (!cache.Entries.TryGetValue(t.thingIDNumber, out var entry))
        {
            entry = new CacheValue();
            cache.Entries[t.thingIDNumber] = entry;
        }

        entry.Value = __result;
        entry.Tick = now;
        entry.Window = WindowTicks + (int)((uint)t.thingIDNumber % StaggerTicks);
        Telemetry.Miss(telemetrySlot);
    }

    // StorageSettings.TryNotifyChanged() postfix: instant clear of this
    // instance only. Parent/group propagation is NOT done (documented
    // approximation): member caches expire by window instead.
    public static void NotifyPostfix(StorageSettings __instance)
    {
        if (!installed || __instance == null || !UnityData.IsInMainThread)
            return;

        if (caches.TryGetValue(__instance, out var cache))
            cache.Entries.Clear();
    }

    private static bool GuardAllows()
    {
        string reason = null;
        if (compatibility != null && compatibility.Allows(out reason))
            return true;

        var status = "Off (runtime): " + (reason ?? "the AllowedToAccept compatibility guard could not complete.");
        if (!Diagnostics.AdvancedStatus.TryGetValue(Def.Key, out var current) || current != status)
            Diagnostics.SetAdvancedStatus(Def.Key, status);
        return false;
    }

    private static int NowTicks()
    {
        var tickManager = Find.TickManager;
        return tickManager != null ? tickManager.TicksGame : -1;
    }

    // Exact identity only: instance method declared on StorageSettings
    // itself, reference-equal parameter types, exact return type. No
    // binder leniency, no assignable-type fallback (the (ThingDef)
    // overload must not satisfy a (Thing) request or vice versa).
    private static MethodInfo StrictInstanceMethod(
        Type declaringType, string name, Type returnType, params Type[] parameterTypes)
    {
        foreach (var method in declaringType.GetMethods(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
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
