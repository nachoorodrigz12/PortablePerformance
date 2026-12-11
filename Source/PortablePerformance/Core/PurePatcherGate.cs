// Copyright (c) 2026 Portable Performance contributors
// Licensed under the MIT License.
//
// PurePatcherGate (codigo propio, MIT): deteccion de "cuerpo aplicado" por
// hashes (decision D4 del plan de migracion selectiva a PurePatcher,
// documentacion/07_auditoria/PLAN_MIGRACION_PUREPATCHER.md) y flags volatiles
// por feature para el doble camino Harmony/PurePatcher (D1/D3/D8).
//
// Deteccion (D4): el Assembly-CSharp.dll instalado se considera parcheado por
// PurePatcher solo si su SHA-256 coincide con alguna copia en
// <savedata>\PurePatcher\patched\Assembly-CSharp.<fp>.dll Y difiere de la
// baseline vanilla (hash conocido de 1.7.5028 rev893 y, si existe, la copia en
// <savedata>\PurePatcher\vanilla\). La ruta de savedata es la del fork:
// GenFilePaths.SaveDataFolderPath + "PurePatcher" (PatchState del fork:
// Path.Combine(GenFilePaths.SaveDataFolderPath, "PurePatcher"), subcarpetas
// "patched"/"vanilla"). Incierto => no aplicado: Harmony es dueno y el cuerpo
// (si pudiera correr) actua solo-computo; la correccion nunca depende de la
// deteccion porque HarmonyOwnsCache forza ese modo cuando Harmony instalo.
//
// Flags volatiles por feature (D3): Enabled se sincroniza desde settings en
// cada InstallAll (toggle vivo: OFF = el cuerpo computa vanilla-equivalente
// sin reiniciar, sin deshornear); HarmonyOwnsCache lo fija Install cuando la
// ruta Harmony instalo prefijo/postfijo; ForeignBlocked lo fija Install
// cuando un dueno ajeno bloqueante (clasificacion L15 de Compat) obliga a
// ceder el beneficio. CacheAllowed = Enabled && !HarmonyOwnsCache &&
// !ForeignBlocked: solo en ese estado un cuerpo PurePatcher puede servir o
// almacenar cache (para features sin cache, como inbounds, el computo es
// vanilla-equivalente en todos los estados).

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using HarmonyLib;
using Verse;

namespace PortablePerformance;

/// <summary>
/// Gate volatil por feature migrada a doble camino. Los bool se leen/escriben
/// con Volatile para que la ruta caliente del cuerpo reemplazado (que ya vive
/// en Assembly-CSharp) observe toggles en vivo sin locks ni asignaciones.
/// </summary>
internal sealed class PurePatcherFeatureGate
{
    private int enabled;
    private int harmonyOwnsCache;
    private int foreignBlocked;

    internal PurePatcherFeatureGate(string key, bool defaultOn)
    {
        Key = key;
        DefaultOn = defaultOn;
    }

    internal string Key { get; }

    internal bool DefaultOn { get; }

    /// <summary>Feature activa en settings (master + toggle). Lo escribe
    /// <see cref="PurePatcherGate.SyncFromSettings"/> en cada InstallAll.</summary>
    internal bool Enabled
    {
        get => Volatile.Read(ref enabled) != 0;
        set => Volatile.Write(ref enabled, value ? 1 : 0);
    }

    /// <summary>True cuando la ruta Harmony instalo prefijo/postfijo (el
    /// cuerpo PurePatcher, si existiera, debe ser solo-computo).</summary>
    internal bool HarmonyOwnsCache
    {
        get => Volatile.Read(ref harmonyOwnsCache) != 0;
        set => Volatile.Write(ref harmonyOwnsCache, value ? 1 : 0);
    }

    /// <summary>True cuando un dueno ajeno bloqueante (L15) obliga a ceder:
    /// el cuerpo computa el resultado vanilla-equivalente sin servir cache.</summary>
    internal bool ForeignBlocked
    {
        get => Volatile.Read(ref foreignBlocked) != 0;
        set => Volatile.Write(ref foreignBlocked, value ? 1 : 0);
    }

    internal string ForeignReason { get; set; }

    /// <summary>Unico estado en el que un cuerpo puede servir/almacenar
    /// cache: feature activa, llave maestra PurePatcher ON, Harmony no es
    /// dueno y sin dueno ajeno bloqueante.</summary>
    internal bool CacheAllowed => Enabled && PurePatcherGate.MasterEnabled
        && !HarmonyOwnsCache && !ForeignBlocked;

    internal string DescribeState()
    {
        if (!Enabled)
            return "gate=off(settings)";
        if (!PurePatcherGate.MasterEnabled)
            return "gate=purepatcher-master-off(compute-only; Harmony owns)";
        if (ForeignBlocked)
            return "gate=foreign-blocked" + (string.IsNullOrEmpty(ForeignReason) ? "" : "(" + ForeignReason + ")");
        if (HarmonyOwnsCache)
            return "gate=harmony-owns-cache";
        return "gate=purepatcher-cache";
    }
}

/// <summary>
/// Deteccion de cuerpo aplicado por hashes (D4) + registro de gates por
/// feature. La deteccion se calcula una sola vez por proceso (el archivo en
/// disco no cambia durante la sesion) y solo en tiempo de Install, nunca en
/// ruta caliente.
/// </summary>
internal static class PurePatcherGate
{
    // SHA-256 del Assembly-CSharp.dll vanilla 1.7.5028 rev893 (verificado en
    // GAME_TEST2/M0: 15.654.400 B). Un hash igual a este nunca es "aplicado".
    internal const string KnownVanillaHash =
        "2C7329071431F108378CC1D2C2B0D2A3DCEBD5D3053D7BD4F60684FD00966919";

    private static readonly object detectGate = new();
    private static int appliedState; // 0 = sin evaluar, 1 = aplicado, 2 = no aplicado
    private static string appliedDiagnostic = "not evaluated";

    // Llave maestra PurePatcher (clave de settings "purepatcher", OFF por
    // defecto): con ella OFF, los cuerpos horneados actuan compute-only y
    // la ruta Harmony instala normal, como si PurePatcher no estuviera
    // aplicado. La escribe SyncFromSettings en cada InstallAll.
    private static int masterEnabled;

    /// <summary>Llave maestra PurePatcher leida de settings
    /// (`GetAdvanced("purepatcher", false)` en cada InstallAll).</summary>
    internal static bool MasterEnabled
    {
        get => Volatile.Read(ref masterEnabled) != 0;
        private set => Volatile.Write(ref masterEnabled, value ? 1 : 0);
    }

    // Un gate por feature migrada. M1: inbounds. M2a: tempcache. M2b:
    // statpawncache (cada uno en su commit de lote).
    internal static PurePatcherFeatureGate InboundsGate { get; } = new("inbounds", defaultOn: true);

    internal static PurePatcherFeatureGate TempCacheGate { get; } = new("tempcache", defaultOn: true);

    internal static PurePatcherFeatureGate StatPawnGate { get; } = new("statpawncache", defaultOn: true);

    internal static IReadOnlyList<PurePatcherFeatureGate> AllGates => new[] { InboundsGate, TempCacheGate, StatPawnGate };

    /// <summary>Diagnostico legible de la deteccion (ruta activa para Diagnostics).</summary>
    internal static string AppliedDiagnostic
    {
        get { EnsureDetected(); return appliedDiagnostic; }
    }

    /// <summary>True solo si el assembly instalado es una copia parcheada conocida.</summary>
    internal static bool BodyApplied
    {
        get { EnsureDetected(); return Volatile.Read(ref appliedState) == 1; }
    }

    /// <summary>
    /// Sincroniza el flag Enabled de cada gate desde settings (master +
    /// toggle por feature). Se llama al inicio de cada InstallAll, que es el
    /// camino de RefreshPatches (toggle en vivo) y del ctor del mod.
    /// </summary>
    internal static void SyncFromSettings()
    {
        var settings = PortablePerformanceMod.Settings;
        if (settings == null)
            return;

        var master = settings.EnableAdvancedOptimizations;
        // Llave maestra PurePatcher (OFF por defecto): sin ella ningun
        // cuerpo sirve cache, aunque la feature este ON (ruta Harmony).
        MasterEnabled = settings.GetAdvanced("purepatcher", false);
        foreach (var gate in AllGates)
            gate.Enabled = master && settings.GetAdvanced(gate.Key, gate.DefaultOn);
    }

    private static void EnsureDetected()
    {
        if (Volatile.Read(ref appliedState) != 0)
            return;

        lock (detectGate)
        {
            if (appliedState != 0)
                return;

            appliedState = Detect() ? 1 : 2;
        }
    }

    private static bool Detect()
    {
        try
        {
            var installedPath = InstalledAssemblyPath();
            if (installedPath == null || !File.Exists(installedPath))
            {
                appliedDiagnostic = "PurePatcher: not applied (installed Assembly-CSharp.dll not found: " +
                                    (installedPath ?? "<none>") + ")";
                return false;
            }

            var installedHash = Sha256File(installedPath);
            var shortHash = installedHash.Length > 16 ? installedHash.Substring(0, 16) : installedHash;

            if (string.Equals(installedHash, KnownVanillaHash, StringComparison.OrdinalIgnoreCase))
            {
                appliedDiagnostic = "PurePatcher: not applied (installed hash " + shortHash +
                                    "... == known vanilla 1.7.5028)";
                return false;
            }

            string saveData;
            try
            {
                saveData = GenFilePaths.SaveDataFolderPath;
            }
            catch (Exception ex)
            {
                appliedDiagnostic = "PurePatcher: not applied (savedata path unresolved: " + ex.Message +
                                    "; installed hash " + shortHash + "...)";
                return false;
            }

            if (string.IsNullOrEmpty(saveData))
            {
                appliedDiagnostic = "PurePatcher: not applied (savedata path empty; installed hash " +
                                    shortHash + "...)";
                return false;
            }

            var root = Path.Combine(saveData, "PurePatcher");
            var vanillaPath = Path.Combine(root, "vanilla", "Assembly-CSharp.dll");
            if (File.Exists(vanillaPath)
                && string.Equals(Sha256File(vanillaPath), installedHash, StringComparison.OrdinalIgnoreCase))
            {
                appliedDiagnostic = "PurePatcher: not applied (installed hash " + shortHash +
                                    "... == savedata vanilla baseline)";
                return false;
            }

            var patchedDir = Path.Combine(root, "patched");
            if (!Directory.Exists(patchedDir))
            {
                appliedDiagnostic = "PurePatcher: not applied (no savedata\\PurePatcher\\patched copies; installed hash " +
                                    shortHash + "... != vanilla)";
                return false;
            }

            foreach (var copy in Directory.EnumerateFiles(patchedDir, "*.dll"))
            {
                if (!string.Equals(Sha256File(copy), installedHash, StringComparison.OrdinalIgnoreCase))
                    continue;

                appliedDiagnostic = "PurePatcher body applied (installed hash " + shortHash +
                                    "... == savedata\\PurePatcher\\patched\\" + Path.GetFileName(copy) +
                                    ", != vanilla)";
                return true;
            }

            appliedDiagnostic = "PurePatcher: not applied (installed hash " + shortHash +
                                "... != vanilla but matches no savedata\\PurePatcher\\patched copy)";
            return false;
        }
        catch (Exception ex)
        {
            // Deteccion incierta => no aplicado (D4). Harmony manda.
            appliedDiagnostic = "PurePatcher: not applied (detection failed: " + ex.Message + ")";
            return false;
        }
    }

    private static string InstalledAssemblyPath()
    {
        // El fork usa AppContext.BaseDirectory (raiz del juego); la Location
        // del assembly cargado es la misma ruta en este motor. Se prefiere
        // BaseDirectory por espejo exacto con PatchState del fork.
        var fromBase = Path.Combine(AppContext.BaseDirectory, "Assembly-CSharp.dll");
        if (File.Exists(fromBase))
            return fromBase;

        var location = typeof(GenGrid).Assembly.Location;
        if (!string.IsNullOrEmpty(location) && File.Exists(location))
            return location;

        var entry = Assembly.GetEntryAssembly()?.Location;
        if (!string.IsNullOrEmpty(entry))
        {
            var candidate = Path.Combine(Path.GetDirectoryName(entry) ?? "", "Assembly-CSharp.dll");
            if (File.Exists(candidate))
                return candidate;
        }

        return fromBase;
    }

    private static string Sha256File(string path)
    {
        using var stream = File.OpenRead(path);
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(stream));
    }
}

/// <summary>
/// Llave maestra PurePatcher como feature del catalogo (clave
/// `purepatcher`, OFF por defecto). No parchea nada por si misma: su
/// Install solo resincroniza el gate (InstallAll ya lo hizo antes del
/// bucle). Con ella OFF las tres features migradas instalan su ruta
/// Harmony y sus cuerpos (si el fork los horneo) quedan compute-only;
/// con ella ON y el cuerpo aplicado por hashes, rige la ruta PurePatcher
/// de cada lote (M1/M2a/M2b). El registro es por reflexion
/// (`AdvancedFeatures.RegisterAll` escanea `IAdvancedOptimization`).
/// </summary>
internal sealed class PurePatcherMasterOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "purepatcher",
        Label = "PurePatcher bodies (inbounds/tempcache/statpawncache)  (opt-in)",
        Description = "Opt-in: usa los cuerpos PurePatcher donde existen (requiere el mod PurePatcher). " +
                      "Apagado por defecto: sin esto, todo sigue por Harmony. Encenderla puede pedir el " +
                      "ciclo de reinicio del fork la primera vez.",
        DefaultOn = false,
        Install = Install,
    };

    private static void Install(Harmony harmony)
    {
        PurePatcherGate.SyncFromSettings();
        Diagnostics.SetAdvancedStatus(Def.Key,
            PurePatcherGate.MasterEnabled
                ? "Enabled; PurePatcher bodies may serve cache where applied by hash detection. " +
                  PurePatcherGate.AppliedDiagnostic + "."
                : "Off: master switch is off; migrated features run via Harmony (compute-only bodies). " +
                  PurePatcherGate.AppliedDiagnostic + ".");
    }
}
