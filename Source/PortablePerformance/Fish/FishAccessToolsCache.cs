// Copyright (c) 2023 bradson
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace PortablePerformance;

internal static class FishAccessToolsCache
{
    private const string Owner = "FishAccessToolsCache";
    private static readonly object gate = new();
    private static MethodBase target;
    private static IEnumerable<Type> cachedTypes;
    private static CompatibilityGuard compatibility;
    private static int cachedAssemblyCount = -1;
    private static bool building;

    internal static void Invalidate()
    {
        lock (gate)
        {
            cachedTypes = null;
            cachedAssemblyCount = -1;
        }
    }

    internal static void Install(Harmony harmony)
    {
        if (PortablePerformanceMod.Settings == null || !PortablePerformanceMod.Settings.EnableFishAccessToolsCache)
        {
            Diagnostics.MarkFishAccessToolsDisabled();
            return;
        }

        target = AccessTools.Method(typeof(AccessTools), "AllTypes", Type.EmptyTypes);
        if (!(target is MethodInfo method) || method.ReturnType != typeof(IEnumerable<Type>))
        {
            Diagnostics.MarkFishAccessToolsSkipped("AccessTools.AllTypes() did not resolve with the expected return type.");
            return;
        }

        if (Compat.HasForeignOwners(target, out var reason))
        {
            Diagnostics.MarkFishAccessToolsSkipped("AccessTools.AllTypes has another Harmony owner: " + reason);
            return;
        }
        if (!PatchRegistry.TryClaim(target, Owner))
            return;

        compatibility = Compat.GetGuard(Owner, target);
        harmony.Patch(
            target,
            prefix: new HarmonyMethod(typeof(FishAccessToolsCache), nameof(Prefix)),
            postfix: new HarmonyMethod(typeof(FishAccessToolsCache), nameof(Postfix)),
            finalizer: new HarmonyMethod(typeof(FishAccessToolsCache), nameof(Finalizer)));
        Diagnostics.MarkFishAccessToolsAvailable();
    }

    private static bool Prefix(ref IEnumerable<Type> __result, out bool __state)
    {
        __state = false;
        if (PortablePerformanceMod.Settings == null || !PortablePerformanceMod.Settings.EnableFishAccessToolsCache)
            return true;

        if (!compatibility.Allows(out var reason))
        {
            Diagnostics.MarkFishAccessToolsSkipped(reason ?? "The AccessTools compatibility guard could not complete.");
            return true;
        }

        lock (gate)
        {
            if (building)
                return true;

            var assemblyCount = AppDomain.CurrentDomain.GetAssemblies().Length;
            if (cachedTypes != null && assemblyCount == cachedAssemblyCount)
            {
                __result = cachedTypes;
                return false;
            }

            building = true;
            __state = true;
            return true;
        }
    }

    private static void Postfix(ref IEnumerable<Type> __result, bool __state)
    {
        if (!__state || __result == null)
            return;

        var types = __result.ToArray();
        lock (gate)
        {
            cachedTypes = types;
            cachedAssemblyCount = AppDomain.CurrentDomain.GetAssemblies().Length;
            __result = types;
        }
    }

    private static Exception Finalizer(Exception __exception, bool __state)
    {
        if (__state)
        {
            lock (gate)
                building = false;
        }
        return __exception;
    }
}
