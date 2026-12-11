// Portable Performance — own implementation (MIT, see LICENSE). Concept from
// PerformanceOptimizer 1.6 (MIT, Taranchuk, commit
// cbea30c94a9076e0ceb8e2b2bebdf9f663e8bd57): the 30-tick throttle on
// RecacheActivity. No PerformanceOptimizer code is copied; this body is
// written against the verified RimWorld 1.7.5028 signatures/IL
// (documentacion/04_plan/PLAN_MAESTRO.md BP-57, lote L8c).
//
// Evidencia verificada (tmp\api-verified-game-dump-l9.txt y
// tmp\api-verified-game-dump-l8c.txt, ApiVerifiedMetadataTool sobre
// Assembly-CSharp.dll 1.7.5028 rev893; IL con tmp\IlBodyScanTool):
//   - RimWorld.Precept_RoleSingle.RecacheActivity(): void de instancia,
//     203 instrucciones/694 B: lee Ideo.ColonistBelieverCountCached, puede
//     desactivar el rol (active = false), enviar cartas
//     (LetterLabelRoleInactive / LetterLabelRoleLost) y desasignar el pawn
//     elegido, o reactivarlo con carta (LetterLabelRoleActive), y valida el
//     pawn elegido. Es decir: saltarlo retrasa tanto los cambios de estado
//     como sus cartas hasta la ventana de throttle.
//   - RimWorld.Precept_RoleMulti.RecacheActivity(): void de instancia
//     (misma familia; cuerpo análogo sobre chosenPawns).
//   - RimWorld.Precept_Role.RecacheActivity(): void de instancia (base; no
//     se reclama: el encargo limita BP-57 a Single/Multi).
//
// APROXIMADA por diseno: throttle de 30 ticks por instancia de precepto.
// La primera llamada tras instalar siempre corre; las repetidas dentro de
// la ventana se saltan. OFF por defecto (plan §2.1-2/D-02) con el motivo
// repetido en Description y en Diagnostics; nunca se promueve sola.

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PortablePerformance;

/// <summary>
/// BP-57: throttles <c>Precept_RoleSingle.RecacheActivity</c> and
/// <c>Precept_RoleMulti.RecacheActivity</c> to at most once every 30 ticks
/// per precept instance. Approximate: role activation/deactivation (and
/// its letters and pawn unassignments) can be delayed by up to 30 ticks.
/// Disabled by default (approximate, OFF); identity is exact
/// (<see cref="PoExactStrict"/>), one owner per method, foreign owners
/// auto-off, idempotent install.
/// </summary>
internal sealed class PreceptRoleRecacheThrottleOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "preceptrolethrottle",
        Label = "Precept role RecacheActivity throttle, 30t  (approximate, OFF)",
        Description = "OFF by default - APPROXIMATE (aproximada, OFF por defecto): Precept_RoleSingle/Multi." +
                      "RecacheActivity runs at most once every 30 ticks per role. Role activation/deactivation, " +
                      "its letters and any pawn unassignment the vanilla body would perform can therefore be " +
                      "delayed by up to 30 ticks after believer counts change. The first call for each role " +
                      "always runs vanilla. Default OFF (BP-57).",
        DefaultOn = false,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "PreceptRoleRecacheThrottle";
    private const string HarmonyId = "PortablePerformance.Main";
    private const int ThrottleTicks = 30;

    private const string OffByDefaultReason =
        "Off by default: approximate 30-tick throttle on Precept_RoleSingle/Multi.RecacheActivity; role " +
        "activation/deactivation and its letters can be delayed up to 30 ticks (BP-57).";

    private sealed class TickBox
    {
        internal int LastTick = -1000000;
    }

    private static ConditionalWeakTable<Precept_Role, TickBox> lastRun = new();
    private static CompatibilityGuard compatibility;
    private static int telemetrySlot = -1;
    private static bool installed;

    [ThreadStatic]
    private static int depth;

    private static void Install(Harmony harmony)
    {
        if (installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed (approximate by design, 30t throttle; already installed).");
            return;
        }

        var single = PoExactStrict.Method(
            typeof(Precept_RoleSingle), "RecacheActivity", false, typeof(void));
        var multi = PoExactStrict.Method(
            typeof(Precept_RoleMulti), "RecacheActivity", false, typeof(void));
        if (single == null || multi == null)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: Precept_RoleSingle/Multi.RecacheActivity() did not match the exact 1.7 signature " +
                "(SKIP-DOCUMENTADO, BP-57). Nothing was patched; vanilla runs untouched.");
            Log.Warning("[Portable Performance] PreceptRoleRecacheThrottle skipped: a RecacheActivity target " +
                "did not match the exact 1.7 signature (SKIP-DOCUMENTADO, BP-57).");
            return;
        }

        var targets = new MethodBase[] { single, multi };
        foreach (var target in targets)
        {
            if (Compat.HasForeignOwners(target, out var owners))
            {
                Diagnostics.SetAdvancedStatus(Def.Key,
                    "Off: a RecacheActivity target is patched by another mod: " + owners + " (BP-57).");
                Log.Warning("[Portable Performance] PreceptRoleRecacheThrottle is off: a target is patched " +
                    "by " + owners + " (BP-57).");
                return;
            }
        }

        foreach (var target in targets)
        {
            if (!PatchRegistry.TryClaim(target, Owner, PatchCategory.Gate))
            {
                Diagnostics.SetAdvancedStatus(Def.Key,
                    "Off: a RecacheActivity target is already owned by another local patch (BP-57).");
                return;
            }
        }

        compatibility = Compat.GetGuard(Owner, targets);
        telemetrySlot = Telemetry.Register("throttle.preceptrecache");
        depth = 0;

        var patched = new List<MethodBase>();
        try
        {
            harmony.Patch(single,
                prefix: new HarmonyMethod(typeof(PreceptRoleRecacheThrottleOptimization), nameof(SinglePrefix)),
                postfix: new HarmonyMethod(typeof(PreceptRoleRecacheThrottleOptimization), nameof(SinglePostfix)));
            patched.Add(single);
            harmony.Patch(multi,
                prefix: new HarmonyMethod(typeof(PreceptRoleRecacheThrottleOptimization), nameof(MultiPrefix)),
                postfix: new HarmonyMethod(typeof(PreceptRoleRecacheThrottleOptimization), nameof(MultiPostfix)));
            patched.Add(multi);
        }
        catch (Exception ex)
        {
            foreach (var t in patched)
            {
                harmony.Unpatch(t, HarmonyPatchType.Prefix, HarmonyId);
                harmony.Unpatch(t, HarmonyPatchType.Postfix, HarmonyId);
            }
            compatibility = null;
            Diagnostics.SetAdvancedStatus(Def.Key, "Off: Harmony refused a RecacheActivity hook: " + ex.Message);
            Log.Warning("[Portable Performance] PreceptRoleRecacheThrottle is off: Harmony refused a hook: " + ex.Message);
            return;
        }

        installed = true;
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed (approximate by design): RecacheActivity throttled to once per 30 ticks per role; " +
            "first call per role always runs vanilla. Default stays OFF (BP-57).");
        Log.Warning("[Portable Performance] PreceptRoleRecacheThrottle installed (approximate, 30t) (BP-57).");
    }

    private static void Reset()
    {
        installed = false;
        compatibility = null;
        depth = 0;
        lastRun = new ConditionalWeakTable<Precept_Role, TickBox>();

        var settings = PortablePerformanceMod.Settings;
        var enabled = settings != null && settings.GetAdvanced(Def.Key, Def.DefaultOn);
        Diagnostics.SetAdvancedStatus(Def.Key,
            enabled ? "Off: not installed." : OffByDefaultReason);
    }

    // True when this call may run vanilla: guards pass and the 30-tick
    // window for this instance has elapsed (or never ran). Records the run.
    private static bool MayRun(Precept_Role instance)
    {
        if (!installed || instance == null || depth > 0
            || !UnityData.IsInMainThread || !GuardAllows())
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var now = Find.TickManager != null ? Find.TickManager.TicksGame : -1;
        if (now < 0)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var box = lastRun.GetValue(instance, static _ => new TickBox());
        var age = now - box.LastTick;
        if (age >= 0 && age < ThrottleTicks)
        {
            Telemetry.Hit(telemetrySlot);
            return false;
        }

        box.LastTick = now;
        Telemetry.Miss(telemetrySlot);
        return true;
    }

    public static bool SinglePrefix(Precept_RoleSingle __instance, out bool __state)
    {
        __state = false;
        try
        {
            if (!MayRun(__instance))
                return false;
            __state = true;
            depth++;
            return true;
        }
        catch (Exception)
        {
            return true;
        }
    }

    public static void SinglePostfix(bool __state)
    {
        if (__state && depth > 0)
            depth--;
    }

    public static bool MultiPrefix(Precept_RoleMulti __instance, out bool __state)
    {
        __state = false;
        try
        {
            if (!MayRun(__instance))
                return false;
            __state = true;
            depth++;
            return true;
        }
        catch (Exception)
        {
            return true;
        }
    }

    public static void MultiPostfix(bool __state)
    {
        if (__state && depth > 0)
            depth--;
    }

    private static bool GuardAllows()
    {
        string reason = null;
        if (compatibility != null && compatibility.Allows(out reason))
            return true;

        var status = "Off (runtime): " + (reason ?? "the PreceptRoleRecacheThrottle compatibility guard could not complete.");
        if (!Diagnostics.AdvancedStatus.TryGetValue(Def.Key, out var current) || current != status)
            Diagnostics.SetAdvancedStatus(Def.Key, status);
        return false;
    }
}
