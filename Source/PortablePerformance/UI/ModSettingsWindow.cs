using UnityEngine;
using Verse;

namespace PortablePerformance;

public sealed partial class PortablePerformanceMod
{
    public override void DoSettingsWindowContents(Rect inRect)
    {
        // Snapshot de apertura para comparar al cerrar (WriteSettings):
        // los toggles ya no refrescan parches al instante.
        CaptureOpenSnapshotIfNeeded();
        var listing = new Listing_Standard();
        listing.Begin(inRect);
        var reservationDedup = Settings.EnableReservationDedup;
        listing.CheckboxLabeled(
            "Skip the exact repeated reservation check",
            ref reservationDedup,
            "Skips the second identical reservation-list scan in ReservationManager.CanReserve when the 1.7 method shape is verified.");
        var questFilter = Settings.EnableQuestReserveFilter;
        listing.CheckboxLabeled(
            "Filter quest parts that cannot reserve pawns",
            ref questFilter,
            "Caches only QuestPart types that override QuestPartReserves, rebuilding when the quest parts list changes.");
        var accessTools = Settings.EnableFishAccessToolsCache;
        listing.CheckboxLabeled(
            "Cache AccessTools.AllTypes",
            ref accessTools,
            "Reuses the loaded type list until the number of loaded assemblies changes.");
        var deepScanners = Settings.EnableFishDeepScannerCache;
        listing.CheckboxLabeled(
            "Cache deep-resource scanner candidates",
            ref deepScanners,
            "Rebuilds on ListerBuildings add/remove; checks current scanner overlay state on every call.");
        var statCache = Settings.EnableFishStatCache;
        listing.CheckboxLabeled(
            "Cache abstract buildable stats",
            ref statCache,
            "Caches stat worker results and invalidates on SetStatBaseValue.");
        var reflectionCache = Settings.EnableFishReflectionCache;
        listing.CheckboxLabeled(
            "Cache reflection field/method/property lookups",
            ref reflectionCache,
            "Caches successful lookups for non-dynamic runtime types; dynamic assemblies always use vanilla reflection.");
        var defDatabaseLookups = Settings.EnableFishDefDatabaseLookups;
        listing.CheckboxLabeled(
            "Optimize modded DefDatabase lookups",
            ref defDatabaseLookups,
            "Uses each loaded Def subtype's live name/hash dictionaries; no definition results are cached.");
        var cellItemCounts = Settings.EnableFishCellItemCounts;
        listing.CheckboxLabeled(
            "Cache item counts per cell",
            ref cellItemCounts,
            "Builds each queried cell on demand and updates it only when ThingGrid registration changes.");
        var storageBlockers = Settings.EnableFishStorageBlockerGrid;
        listing.CheckboxLabeled(
            "Cache storage blockers per cell",
            ref storageBlockers,
            "Uses exact blocker counts and item counts; invalidates cells when things enter or leave the map grid.");
        if (reservationDedup != Settings.EnableReservationDedup
            || questFilter != Settings.EnableQuestReserveFilter
            || accessTools != Settings.EnableFishAccessToolsCache
            || deepScanners != Settings.EnableFishDeepScannerCache
            || statCache != Settings.EnableFishStatCache
            || reflectionCache != Settings.EnableFishReflectionCache
            || defDatabaseLookups != Settings.EnableFishDefDatabaseLookups
            || cellItemCounts != Settings.EnableFishCellItemCounts
            || storageBlockers != Settings.EnableFishStorageBlockerGrid)
        {
            Settings.EnableReservationDedup = reservationDedup;
            Settings.EnableQuestReserveFilter = questFilter;
            Settings.EnableFishAccessToolsCache = accessTools;
            Settings.EnableFishDeepScannerCache = deepScanners;
            Settings.EnableFishStatCache = statCache;
            Settings.EnableFishReflectionCache = reflectionCache;
            Settings.EnableFishDefDatabaseLookups = defDatabaseLookups;
            Settings.EnableFishCellItemCounts = cellItemCounts;
            Settings.EnableFishStorageBlockerGrid = storageBlockers;
            // Sin RefreshPatches por clic (congelaba la UI): se persiste y
            // la aplicacion va diferida al cerrar la ventana
            // (WriteSettings -> QueueRefreshIfSettingsChanged).
            Settings.Write();
        }
        listing.Gap();
        if (listing.ButtonText("Restablecer configuración recomendada"))
            ResetToRecommended();
        listing.Gap();
        AdvancedSettingsUI.DrawButton(listing);
        Diagnostics.Draw(listing);
        listing.End();
    }
}
