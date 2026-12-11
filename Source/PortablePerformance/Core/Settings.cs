using System.Collections.Generic;
using Verse;

namespace PortablePerformance;

public sealed class PerformanceSettings : ModSettings
{
    public bool EnableAdvancedOptimizations = true;
    public bool EnableReservationDedup = true;
    public bool EnableQuestReserveFilter = true;
    public bool EnableFishAccessToolsCache = true;
    public bool EnableFishDeepScannerCache = true;
    public bool EnableFishStatCache = true;
    public bool EnableFishReflectionCache = true;
    public bool EnableFishDefDatabaseLookups = true;
    public bool EnableFishCellItemCounts = true;
    public bool EnableFishStorageBlockerGrid = true;
    // BP-53 (L8c): PenFoodCache negative-result TTL in ticks. Edited via the
    // settings XML key penFoodRememberTicks; clamped at use to [60, 2500].
    // Default 500.
    public int PenFoodRememberTicks = 500;
    public Dictionary<string,bool> AdvancedToggles = new();

    public bool GetAdvanced(string key, bool defaultOn)
    {
        if (AdvancedToggles == null) AdvancedToggles = new();
        return AdvancedToggles.TryGetValue(key, out var value) ? value : defaultOn;
    }

    public void SetAdvanced(string key, bool value)
    {
        if (AdvancedToggles == null) AdvancedToggles = new();
        AdvancedToggles[key] = value;
    }

    public override void ExposeData()
    {
        Scribe_Values.Look(ref EnableAdvancedOptimizations, "enableAdvancedOptimizations", true);
        Scribe_Values.Look(ref EnableReservationDedup, "enableReservationDedup", true);
        Scribe_Values.Look(ref EnableQuestReserveFilter, "enableQuestReserveFilter", true);
        Scribe_Values.Look(ref EnableFishAccessToolsCache, "enableFishAccessToolsCache", true);
        Scribe_Values.Look(ref EnableFishDeepScannerCache, "enableFishDeepScannerCache", true);
        Scribe_Values.Look(ref EnableFishStatCache, "enableFishStatCache", true);
        Scribe_Values.Look(ref EnableFishReflectionCache, "enableFishReflectionCache", true);
        Scribe_Values.Look(ref EnableFishDefDatabaseLookups, "enableFishDefDatabaseLookups", true);
        Scribe_Values.Look(ref EnableFishCellItemCounts, "enableFishCellItemCounts", true);
        Scribe_Values.Look(ref EnableFishStorageBlockerGrid, "enableFishStorageBlockerGrid", true);
        Scribe_Values.Look(ref PenFoodRememberTicks, "penFoodRememberTicks", 500);
        if (PenFoodRememberTicks < 60) PenFoodRememberTicks = 60;
        if (PenFoodRememberTicks > 2500) PenFoodRememberTicks = 2500;
        base.ExposeData();
        Scribe_Collections.Look(ref AdvancedToggles, "advancedToggles", LookMode.Value, LookMode.Value);
        if (AdvancedToggles == null) AdvancedToggles = new();
    }
}
