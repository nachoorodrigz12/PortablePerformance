// Copyright (c) 2023 bradson
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using HarmonyLib;
using Verse;

namespace PortablePerformance;

internal static class FishPatchBootstrap
{
    internal static void Install(Harmony harmony)
    {
        // The thing-event bus must install first: FishCacheGc subscribes to it
        // and the caches/advanced features below consume its events.
        TryInstall(() => FishThingEvents.Install(harmony), nameof(FishThingEvents));
        TryInstall(() => FishCacheGc.Install(), nameof(FishCacheGc));
        TryInstall(() => FishCellGridOptimizations.Install(harmony), nameof(FishCellGridOptimizations));
        TryInstall(() => FishAccessToolsCache.Install(harmony), nameof(FishAccessToolsCache));
        TryInstall(() => FishDeepScannerCache.Install(harmony), nameof(FishDeepScannerCache));
        TryInstall(() => FishStatCache.Install(harmony), nameof(FishStatCache));
        TryInstall(() => FishReflectionLookupCache.Install(harmony), nameof(FishReflectionLookupCache));
        TryInstall(() => FishDefDatabaseCache.Install(harmony), nameof(FishDefDatabaseCache));
        Diagnostics.MarkBedDisabled();
    }

    private static void TryInstall(Action action, string subsystem)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Log.Error("[Portable Performance] " + subsystem + " install failed; that subsystem is disabled for this session: " + ex);
        }
    }

    internal static void InvalidateCaches()
    {
        FishCacheEngine.ClearAll();
        FishAccessToolsCache.Invalidate();
        FishDeepScannerCache.InvalidateAll();
        FishStatCache.InvalidateAll();
        FishReflectionLookupCache.Invalidate();
    }
}
