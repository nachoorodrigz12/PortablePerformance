using System;
using System.Collections.Generic;
using HarmonyLib;
using Verse;

namespace PortablePerformance;

internal static class OptimizationCatalog
{
    internal static readonly List<OptimizationDef> All = new();

    internal static void Register(OptimizationDef def)
    {
        if (def == null || string.IsNullOrEmpty(def.Key)) return;
        foreach (var existing in All)
            if (existing.Key == def.Key) return;
        All.Add(def);
    }

    internal static void InstallAll(Harmony harmony)
    {
        var settings = PortablePerformanceMod.Settings;
        if (settings == null) return;
        // M1 (PurePatcher): flags volatiles por feature desde settings
        // (master + toggle) antes de cualquier Install. Es el camino de
        // RefreshPatches (toggle en vivo) y del ctor: un cuerpo PurePatcher
        // ya horneado lee Enabled=false y computa vanilla-equivalente.
        PurePatcherGate.SyncFromSettings();
        bool master = settings.EnableAdvancedOptimizations;
        if (!master) { Diagnostics.SetAdvancedStatus("__master", "Disabled in settings."); }
        foreach (var def in All)
        {
            // P2-5 (L11): verdad centralizada por clave tras cada RefreshPatches.
            // Master OFF marca cada def; toggle OFF (master ON)
            // marca "Disabled in settings." antes de saltarlo. Ningun camino
            // deja un estado "Installed" stale de una instalacion previa.
            if (!master)
            {
                Diagnostics.SetAdvancedStatus(def.Key,
                    "Off: advanced master switch is disabled in settings.");
                continue;
            }

            if (!settings.GetAdvanced(def.Key, def.DefaultOn))
            {
                Diagnostics.SetAdvancedStatus(def.Key, "Disabled in settings.");
                continue;
            }

            if (def.Install == null)
            {
                Diagnostics.SetAdvancedStatus(def.Key, "Off: no install step defined.");
                continue;
            }

            try { def.Install(harmony); }
            catch (Exception ex)
            {
                Diagnostics.SetAdvancedStatus(def.Key, "Off: install failed: " + ex.Message);
                Log.Error("[Portable Performance] " + def.Key + " install failed: " + ex);
            }
        }
    }

    internal static void ResetAll()
    {
        foreach (var def in All)
        {
            try { def.Reset?.Invoke(); } catch (Exception ex) { Log.Warning("[Portable Performance] " + def.Key + " reset failed: " + ex.Message); }
        }
    }
}
