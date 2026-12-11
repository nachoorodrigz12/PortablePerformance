using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace PortablePerformance;

public sealed partial class PortablePerformanceMod : Mod
{
    private const string HarmonyId = "PortablePerformance.Main";

    internal static PerformanceSettings Settings { get; private set; }

    static PortablePerformanceMod()
    {
        AppDomain.CurrentDomain.AssemblyLoad += (_, _) => Compat.InvalidateAll();
    }

    public PortablePerformanceMod(ModContentPack content) : base(content)
    {
        Settings = GetSettings<PerformanceSettings>();
        var harmony = new Harmony(HarmonyId);
        try
        {
            harmony.PatchAll(Assembly.GetExecutingAssembly());
        }
        catch (Exception ex)
        {
            Log.Error("[Portable Performance] PatchAll failed: " + ex);
        }

        FishPatchBootstrap.Install(harmony);
        PatchRegistry.MarkBootstrapClaims();
        AdvancedFeatures.RegisterAll();
        OptimizationCatalog.InstallAll(harmony);
        appliedSnapshot = CaptureSnapshot(Settings);
    }

    /// <summary>
    /// Lo invoca el dialogo de ajustes al cerrar la ventana principal:
    /// si los settings difieren del snapshot de apertura (o del ultimo
    /// aplicado), el refresco de parches se encola diferido una sola vez.
    /// </summary>
    public override void WriteSettings()
    {
        base.WriteSettings();
        QueueRefreshIfSettingsChanged();
    }

    public override string SettingsCategory() => "Portable Performance";

    internal static void RefreshPatchesPublic() => RefreshPatches();

    /// <summary>
    /// Restablece la configuracion recomendada por defecto (37 ON / 11 OFF,
    /// incluida la llave maestra `purepatcher` en OFF) sin hardcodear
    /// listas de claves: limpia el diccionario de toggles avanzados para
    /// que cada feature vuelva a su `DefaultOn` del catalogo, y restaura
    /// los toggles legacy a los defaults declarados en `Settings.cs`
    /// (campos `Enable*` en true, master avanzado en true y
    /// `PenFoodRememberTicks` en 500). Persiste con `Settings.Write()`
    /// (el mismo camino que usa el resto de la UI) y reaplica en vivo con
    /// `RefreshPatches()`. Lo invocan la ventana principal de ajustes y
    /// la ventana avanzada (un solo metodo compartido).
    /// </summary>
    internal static void ResetToRecommended()
    {
        var settings = Settings;
        if (settings == null)
            return;

        settings.AdvancedToggles?.Clear();

        // Defaults legacy declarados en Settings.cs (inicializadores de campo).
        settings.EnableAdvancedOptimizations = true;
        settings.EnableReservationDedup = true;
        settings.EnableQuestReserveFilter = true;
        settings.EnableFishAccessToolsCache = true;
        settings.EnableFishDeepScannerCache = true;
        settings.EnableFishStatCache = true;
        settings.EnableFishReflectionCache = true;
        settings.EnableFishDefDatabaseLookups = true;
        settings.EnableFishCellItemCounts = true;
        settings.EnableFishStorageBlockerGrid = true;
        settings.PenFoodRememberTicks = 500;

        settings.Write();
        // Sin RefreshPatches aqui: el refresco va diferido al cierre de la
        // ventana (QueueRefreshIfSettingsChanged compara contra el
        // snapshot de apertura, que el reset deja distinto).
        Log.Message("[Portable Performance] Configuración restablecida a los valores recomendados.");
    }

    // Snapshot de settings para aplicar al cerrar (sin congelar por clic):
    // campos legacy (master avanzado + 9 Enable*) y copia de
    // AdvancedToggles. `appliedSnapshot` = ultimo estado ya aplicado por
    // RefreshPatches (o el ctor); `openSnapshot` = estado al abrir la
    // primera ventana de ajustes de la sesion.
    private sealed class SettingsSnapshot
    {
        internal bool EnableAdvancedOptimizations;
        internal bool EnableReservationDedup;
        internal bool EnableQuestReserveFilter;
        internal bool EnableFishAccessToolsCache;
        internal bool EnableFishDeepScannerCache;
        internal bool EnableFishStatCache;
        internal bool EnableFishReflectionCache;
        internal bool EnableFishDefDatabaseLookups;
        internal bool EnableFishCellItemCounts;
        internal bool EnableFishStorageBlockerGrid;
        internal Dictionary<string, bool> Advanced;

        internal bool LegacyEquals(SettingsSnapshot other)
            => other != null
                && EnableAdvancedOptimizations == other.EnableAdvancedOptimizations
                && EnableReservationDedup == other.EnableReservationDedup
                && EnableQuestReserveFilter == other.EnableQuestReserveFilter
                && EnableFishAccessToolsCache == other.EnableFishAccessToolsCache
                && EnableFishDeepScannerCache == other.EnableFishDeepScannerCache
                && EnableFishStatCache == other.EnableFishStatCache
                && EnableFishReflectionCache == other.EnableFishReflectionCache
                && EnableFishDefDatabaseLookups == other.EnableFishDefDatabaseLookups
                && EnableFishCellItemCounts == other.EnableFishCellItemCounts
                && EnableFishStorageBlockerGrid == other.EnableFishStorageBlockerGrid;

        internal bool EqualsSnapshot(SettingsSnapshot other)
        {
            if (!LegacyEquals(other))
                return false;

            var mine = Advanced ?? new Dictionary<string, bool>();
            var theirs = other.Advanced ?? new Dictionary<string, bool>();
            if (mine.Count != theirs.Count)
                return false;

            foreach (var pair in mine)
            {
                if (!theirs.TryGetValue(pair.Key, out var value) || value != pair.Value)
                    return false;
            }

            return true;
        }
    }

    private static SettingsSnapshot appliedSnapshot;
    private static SettingsSnapshot openSnapshot;
    private static bool refreshQueued;

    private static SettingsSnapshot CaptureSnapshot(PerformanceSettings settings)
    {
        if (settings == null)
            return null;

        return new SettingsSnapshot
        {
            EnableAdvancedOptimizations = settings.EnableAdvancedOptimizations,
            EnableReservationDedup = settings.EnableReservationDedup,
            EnableQuestReserveFilter = settings.EnableQuestReserveFilter,
            EnableFishAccessToolsCache = settings.EnableFishAccessToolsCache,
            EnableFishDeepScannerCache = settings.EnableFishDeepScannerCache,
            EnableFishStatCache = settings.EnableFishStatCache,
            EnableFishReflectionCache = settings.EnableFishReflectionCache,
            EnableFishDefDatabaseLookups = settings.EnableFishDefDatabaseLookups,
            EnableFishCellItemCounts = settings.EnableFishCellItemCounts,
            EnableFishStorageBlockerGrid = settings.EnableFishStorageBlockerGrid,
            Advanced = settings.AdvancedToggles == null
                ? new Dictionary<string, bool>()
                : new Dictionary<string, bool>(settings.AdvancedToggles),
        };
    }

    /// <summary>Captura el snapshot de apertura una sola vez por sesion de
    /// ajustes (lo llaman la ventana principal al dibujar y la avanzada al
    /// construirse). Si ya hay snapshot abierto, se conserva el primero.</summary>
    internal static void CaptureOpenSnapshotIfNeeded()
    {
        if (openSnapshot == null)
            openSnapshot = CaptureSnapshot(Settings);
    }

    /// <summary>
    /// Al cerrar una ventana de ajustes: compara el estado actual contra el
    /// snapshot de apertura (o el ultimo aplicado si no hay apertura
    /// registrada) y, si cambio, encola UNA sola aplicacion diferida.
    /// `LongEventHandler.ExecuteWhileLoading` no existe en 1.7 (verificado
    /// por metadata: solo `ExecuteWhenFinished(Action)`), asi que el
    /// refresco corre en la cola de fin de evento, nunca en el hilo de
    /// dibujo del toggle.
    /// </summary>
    internal static void QueueRefreshIfSettingsChanged()
    {
        var baseline = openSnapshot ?? appliedSnapshot;
        openSnapshot = null;
        if (baseline == null || refreshQueued || Settings == null)
            return;

        if (baseline.EqualsSnapshot(CaptureSnapshot(Settings)))
            return;

        refreshQueued = true;
        LongEventHandler.ExecuteWhenFinished(() =>
        {
            refreshQueued = false;
            RefreshPatches();
        });
    }

    // Ruta completa solo si cambio lo legacy (master avanzado + 9 Enable*):
    // UnpatchAll + PatchAll + bootstrap entero como hasta ahora. Si solo
    // cambiaron toggles avanzados, ruta rapida: se desinstalan solo los
    // parches de claims no-bootstrap (PatchRegistry.TakeAdvancedClaims) y
    // se reinstala el catalogo, SIN tocar FishPatchBootstrap (ni
    // InvalidateCaches: sus caches se autoinvalidan por eventos/epoch y
    // gobiernan los EnableFish* legacy, intactos en esta ruta) y SIN
    // Compat.InvalidateAll (la cache de veredictos se mantiene; solo la
    // invalida AssemblyLoad, como hasta ahora). Las duraciones quedan en
    // el log permanente para confirmar la mejora en la sesion del usuario.
    private static void RefreshPatches()
    {
        var total = Stopwatch.StartNew();
        var harmony = new Harmony(HarmonyId);
        var current = CaptureSnapshot(Settings);
        var legacyChanged = appliedSnapshot == null || current == null
            || !appliedSnapshot.LegacyEquals(current);
        long unpatchMs = 0;
        long bootstrapMs = 0;

        if (legacyChanged)
        {
            var phase = Stopwatch.StartNew();
            harmony.UnpatchAll(HarmonyId);
            // L11 (P2-6): con UnpatchAll los claims locales quedan huerfanos; se
            // limpian aqui para que la reinstalacion reclame contra el estado
            // real de Harmony y una feature apagada no bloquee a otra local.
            PatchRegistry.Reset();
            Compat.InvalidateAll();
            FishPatchBootstrap.InvalidateCaches();
            OptimizationCatalog.ResetAll();
            unpatchMs = phase.ElapsedMilliseconds;

            phase.Restart();
            if (Settings.EnableReservationDedup
                || Settings.EnableQuestReserveFilter
                || Settings.EnableFishAccessToolsCache
                || Settings.EnableFishDeepScannerCache
                || Settings.EnableFishStatCache
                || Settings.EnableFishReflectionCache
                || Settings.EnableFishDefDatabaseLookups
                || Settings.EnableFishCellItemCounts
                || Settings.EnableFishStorageBlockerGrid)
            {
                try
                {
                    harmony.PatchAll(Assembly.GetExecutingAssembly());
                }
                catch (Exception ex)
                {
                    Log.Error("[Portable Performance] PatchAll failed: " + ex);
                }
            }
            else
            {
                Diagnostics.MarkDisabled();
                Diagnostics.MarkQuestDisabled();
                Diagnostics.MarkAllFishDisabled();
            }

            // Always reinstalled on this path, even with every toggle off: the
            // thing-event bus and FishCacheGc are infrastructure for the
            // advanced features, and OptimizationCatalog.InstallAll below
            // runs regardless of these toggles. Without this, UnpatchAll
            // would leave the bus dead and the per-thing purge would silently
            // stop after a settings refresh.
            try
            {
                FishPatchBootstrap.Install(harmony);
                PatchRegistry.MarkBootstrapClaims();
            }
            catch (Exception ex)
            {
                Log.Error("[Portable Performance] FishPatchBootstrap.Install failed: " + ex);
            }

            bootstrapMs = phase.ElapsedMilliseconds;
        }
        else
        {
            var phase = Stopwatch.StartNew();
            foreach (var method in PatchRegistry.TakeAdvancedClaims())
            {
                harmony.Unpatch(method, HarmonyPatchType.Prefix, HarmonyId);
                harmony.Unpatch(method, HarmonyPatchType.Postfix, HarmonyId);
                harmony.Unpatch(method, HarmonyPatchType.Transpiler, HarmonyId);
                harmony.Unpatch(method, HarmonyPatchType.Finalizer, HarmonyId);
            }

            OptimizationCatalog.ResetAll();
            unpatchMs = phase.ElapsedMilliseconds;
        }

        var installPhase = Stopwatch.StartNew();
        OptimizationCatalog.InstallAll(harmony);
        var installMs = installPhase.ElapsedMilliseconds;

        appliedSnapshot = CaptureSnapshot(Settings);
        Log.Message("[Portable Performance] RefreshPatches applied in " + total.ElapsedMilliseconds +
                    " ms (unpatch " + unpatchMs + " ms, bootstrap " + bootstrapMs +
                    " ms, installAll " + installMs + " ms; legacyChanged=" + legacyChanged + ").");
    }
}
