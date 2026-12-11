using System.Collections.Generic;
using Verse;

namespace PortablePerformance;

internal static class Diagnostics
{
    internal static string ReservationStatus { get; private set; } = "Patch has not been evaluated.";
    internal static string QuestStatus { get; private set; } = "Patch has not been evaluated.";
    internal static string FishAccessToolsStatus { get; private set; } = "Patch has not been evaluated.";
    internal static string FishDeepStatus { get; private set; } = "Patch has not been evaluated.";
    internal static string FishStatsStatus { get; private set; } = "Patch has not been evaluated.";
    internal static string FishReflectionStatus { get; private set; } = "Patch has not been evaluated.";
    internal static string FishDefDatabaseStatus { get; private set; } = "Patch has not been evaluated.";
    internal static string FishCellItemCountsStatus { get; private set; } = "Patch has not been evaluated.";
    internal static string FishStorageBlockersStatus { get; private set; } = "Patch has not been evaluated.";
    internal static string FishBedStatus { get; private set; } = "Approximate optimization; disabled by default.";
    internal static readonly Dictionary<string,string> AdvancedStatus = new();

    internal static void SetAdvancedStatus(string key, string value) => AdvancedStatus[key] = value;

    // L15: un skip por firma exacta, dueño ajeno bloqueante o guarda de
    // compatibilidad es un auto-off esperado, no un error: se registra a
    // nivel Message (con el mismo dedupe por estado) y el motivo completo
    // queda en la propiedad de estado que muestra ajustes. Warning/Error
    // quedan para excepciones y fallos inesperados en los call sites.
    internal static void MarkSkipped(string reason)
    {
        var status = "Off: " + reason;
        if (ReservationStatus != status)
            Log.Message("[Portable Performance] Reservation shortcut is off: " + reason);
        ReservationStatus = status;
    }

    internal static void MarkAvailable()
    {
        ReservationStatus = "Installed; expected 1.7 call pattern matched.";
    }

    internal static void MarkDisabled()
    {
        ReservationStatus = "Disabled in settings.";
    }

    internal static void MarkQuestSkipped(string reason)
    {
        var status = "Off: " + reason;
        if (QuestStatus != status)
            Log.Message("[Portable Performance] Quest reservation filter is off: " + reason);
        QuestStatus = status;
    }

    internal static void MarkQuestAvailable()
    {
        QuestStatus = "Installed; quest part index is ready.";
    }

    internal static void MarkQuestDisabled()
    {
        QuestStatus = "Disabled in settings.";
    }

    internal static void MarkFishAccessToolsSkipped(string reason)
    {
        var status = "Off: " + reason;
        if (FishAccessToolsStatus != status)
            Log.Message("[Portable Performance] Fish AccessTools cache is off: " + reason);
        FishAccessToolsStatus = status;
    }

    internal static void MarkFishAccessToolsAvailable()
    {
        FishAccessToolsStatus = "Installed; invalidates when loaded assembly count changes.";
        Log.Message("[Portable Performance] Fish AccessTools cache installed.");
    }

    internal static void MarkFishAccessToolsDisabled()
        => FishAccessToolsStatus = "Disabled in settings.";

    internal static void MarkFishDeepSkipped(string reason)
    {
        var status = "Off: " + reason;
        if (FishDeepStatus != status)
            Log.Message("[Portable Performance] Fish deep-scanner cache is off: " + reason);
        FishDeepStatus = status;
    }

    internal static void MarkFishDeepAvailable()
    {
        FishDeepStatus = "Installed; invalidates on building add/remove.";
        Log.Message("[Portable Performance] Fish deep-scanner cache installed.");
    }

    internal static void MarkFishDeepDisabled()
        => FishDeepStatus = "Disabled in settings.";

    internal static void MarkFishStatsSkipped(string reason)
    {
        var status = "Off: " + reason;
        if (FishStatsStatus != status)
            Log.Message("[Portable Performance] Fish stat cache is off: " + reason);
        FishStatsStatus = status;
    }

    internal static void MarkFishStatsAvailable()
    {
        FishStatsStatus = "Installed; invalidates on SetStatBaseValue.";
        Log.Message("[Portable Performance] Fish abstract-stat cache installed.");
    }

    internal static void MarkFishStatsDisabled()
        => FishStatsStatus = "Disabled in settings.";

    internal static void MarkFishReflectionSkipped(string reason)
    {
        var status = "Off: " + reason;
        if (FishReflectionStatus != status)
            Log.Message("[Portable Performance] Fish reflection cache is off: " + reason);
        FishReflectionStatus = status;
    }

    internal static void MarkFishReflectionAvailable()
    {
        FishReflectionStatus = "Installed; successful runtime-type lookups cached.";
        Log.Message("[Portable Performance] Fish reflection cache installed.");
    }

    internal static void MarkFishReflectionDisabled()
        => FishReflectionStatus = "Disabled in settings.";

    internal static void MarkFishDefDatabaseSkipped(string reason)
    {
        var status = "Off: " + reason;
        if (FishDefDatabaseStatus != status)
            Log.Message("[Portable Performance] Fish DefDatabase lookup patch is off: " + reason);
        FishDefDatabaseStatus = status;
    }

    internal static void MarkFishDefDatabaseAvailable(int namedCount, int hashCount, int skippedCount)
    {
        FishDefDatabaseStatus = $"Installed for {namedCount} GetNamed and {hashCount} GetByShortHash methods; {skippedCount} targets skipped for method/field mismatch or another owner; live dictionaries, no result cache.";
        Log.Message($"[Portable Performance] Fish DefDatabase cache installed for {namedCount} GetNamed and {hashCount} GetByShortHash methods; {skippedCount} skipped.");
    }

    internal static void MarkFishDefDatabaseDisabled()
        => FishDefDatabaseStatus = "Disabled in settings.";

    internal static void MarkFishCellItemCountsSkipped(string reason)
    {
        var status = "Off: " + reason;
        if (FishCellItemCountsStatus != status)
            Log.Message("[Portable Performance] Fish cell item-count cache is off: " + reason);
        FishCellItemCountsStatus = status;
    }

    internal static void MarkFishCellItemCountsAvailable()
    {
        FishCellItemCountsStatus =
            "Installed; per-cell lazy cache, guarded re-entry, invalidated on ThingGrid registration/removal.";
        Log.Message("[Portable Performance] Fish cell item-count cache installed.");
    }

    internal static void MarkFishCellItemCountsDisabled()
        => FishCellItemCountsStatus = "Disabled in settings.";

    internal static void MarkFishStorageBlockersSkipped(string reason)
    {
        var status = "Off: " + reason;
        if (FishStorageBlockersStatus != status)
            Log.Message("[Portable Performance] Fish storage-blocker cache is off: " + reason);
        FishStorageBlockersStatus = status;
    }

    internal static void MarkFishStorageBlockersAvailable()
    {
        FishStorageBlockersStatus =
            "Installed; per-cell lazy cache, guarded re-entry, invalidated on ThingGrid registration/removal.";
        Log.Message("[Portable Performance] Fish storage-blocker cache installed.");
    }

    internal static void MarkFishStorageBlockersDisabled()
        => FishStorageBlockersStatus = "Disabled in settings.";

    internal static void MarkFishBedSkipped(string reason)
    {
        var status = "Off: " + reason;
        if (FishBedStatus != status)
            Log.Message("[Portable Performance] Fish bed throttle is off: " + reason);
        FishBedStatus = status;
    }

    internal static void MarkBedDisabled()
        => FishBedStatus = "Disabled: the 64-tick throttle is approximate and can delay job invalidation.";

    internal static void MarkAllFishDisabled()
    {
        MarkFishAccessToolsDisabled();
        MarkFishDeepDisabled();
        MarkFishStatsDisabled();
        MarkFishReflectionDisabled();
        MarkFishDefDatabaseDisabled();
        MarkFishCellItemCountsDisabled();
        MarkFishStorageBlockersDisabled();
        MarkBedDisabled();
    }

    internal static void Draw(Listing_Standard listing)
    {
        listing.Label("Reservation shortcut: " + ReservationStatus);
        listing.Label("Quest reservation filter: " + QuestStatus);
        listing.Label("Fish AccessTools cache: " + FishAccessToolsStatus);
        listing.Label("Fish deep-scanner cache: " + FishDeepStatus);
        listing.Label("Fish abstract-stat cache: " + FishStatsStatus);
        listing.Label("Fish reflection cache: " + FishReflectionStatus);
        listing.Label("Fish DefDatabase lookups: " + FishDefDatabaseStatus);
        listing.Label("Fish cell item-count cache: " + FishCellItemCountsStatus);
        listing.Label("Fish storage-blocker cache: " + FishStorageBlockersStatus);
        listing.Label("Fish bed-check throttle: " + FishBedStatus);
        listing.Label("List version stamps: " + Stamps.Describe());
        Telemetry.Draw(listing);
        foreach (var def in OptimizationCatalog.All)
        {
            if (AdvancedStatus.TryGetValue(def.Key, out var status))
                listing.Label(def.Label + ": " + status);
        }
    }
}
