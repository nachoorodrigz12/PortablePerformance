// Copyright (c) 2023 bradson
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace PortablePerformance;

internal static class FishDefDatabaseCache
{
    private const string Owner = "FishDefDatabaseCache";

    internal static void Install(Harmony harmony)
    {
        if (PortablePerformanceMod.Settings == null || !PortablePerformanceMod.Settings.EnableFishDefDatabaseLookups)
        {
            Diagnostics.MarkFishDefDatabaseDisabled();
            return;
        }

        var namedCount = 0;
        var hashCount = 0;
        var skippedCount = 0;
        var types = AccessTools.AllTypes()
            .Where(type => type.IsClass
                && !type.IsAbstract
                && !type.ContainsGenericParameters
                && !type.Assembly.IsDynamic
                && typeof(Def).IsAssignableFrom(type))
            .Distinct()
            .ToArray();

        foreach (var defType in types)
        {
            var databaseType = typeof(DefDatabase<>).MakeGenericType(defType);
            var named = AccessTools.Method(databaseType, nameof(DefDatabase<Def>.GetNamed), new[] { typeof(string), typeof(bool) });
            var shortHash = AccessTools.Method(databaseType, nameof(DefDatabase<Def>.GetByShortHash), new[] { typeof(ushort) });
            var fields = databaseType.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            var namedFields = fields.Where(field => field.Name == "defsByName"
                && field.FieldType == typeof(Dictionary<,>).MakeGenericType(typeof(string), defType)).ToArray();
            var hashFields = fields.Where(field => field.Name == "defsByShortHash"
                && field.FieldType == typeof(Dictionary<,>).MakeGenericType(typeof(ushort), defType)).ToArray();
            var installNamed = typeof(FishDefDatabasePatch)
                .GetMethod("InstallNamed", BindingFlags.Static | BindingFlags.NonPublic)
                .MakeGenericMethod(defType);
            var installByShortHash = typeof(FishDefDatabasePatch)
                .GetMethod("InstallByShortHash", BindingFlags.Static | BindingFlags.NonPublic)
                .MakeGenericMethod(defType);

            if (named is MethodInfo namedMethod
                && namedMethod.IsStatic
                && namedMethod.ReturnType == defType
                && namedFields.Length == 1
                && (bool)installNamed.Invoke(null, new object[] { named, namedFields[0], harmony }))
                namedCount++;
            else
                skippedCount++;

            if (shortHash is MethodInfo hashMethod
                && hashMethod.IsStatic
                && hashMethod.ReturnType == defType
                && hashFields.Length == 1
                && (bool)installByShortHash.Invoke(null, new object[] { shortHash, hashFields[0], harmony }))
                hashCount++;
            else
                skippedCount++;
        }

        if (namedCount == 0 && hashCount == 0)
            Diagnostics.MarkFishDefDatabaseSkipped("No exact DefDatabase<T> lookup methods could be installed.");
        else
            Diagnostics.MarkFishDefDatabaseAvailable(namedCount, hashCount, skippedCount);
    }

    internal static string PatchOwner => Owner;
}

internal static class FishDefDatabasePatch
{
    [ThreadStatic]
    private static bool inNamedLookup;

    [ThreadStatic]
    private static bool inShortHashLookup;

    private static class State<T> where T : Def
    {
        internal static AccessTools.FieldRef<Dictionary<string, T>> Named;
        internal static AccessTools.FieldRef<Dictionary<ushort, T>> ShortHash;
        internal static CompatibilityGuard NamedGuard;
        internal static CompatibilityGuard ShortHashGuard;
    }

    private static bool InstallNamed<T>(MethodBase target, FieldInfo definitionsField, Harmony harmony) where T : Def
    {
        if (Compat.HasForeignOwners(target, out var reason))
        {
            Diagnostics.MarkFishDefDatabaseSkipped($"{target.DeclaringType?.FullName}.GetNamed already has Harmony owners: {reason}");
            return false;
        }
        if (!PatchRegistry.TryClaim(target, FishDefDatabaseCache.PatchOwner))
            return false;

        State<T>.Named = AccessTools.StaticFieldRefAccess<Dictionary<string, T>>(definitionsField);
        State<T>.NamedGuard = Compat.GetGuard(
            FishDefDatabaseCache.PatchOwner + ".GetNamed." + typeof(T).FullName,
            target);
        var prefix = typeof(FishDefDatabasePatch).GetMethod(nameof(GetNamedPrefix), BindingFlags.Static | BindingFlags.NonPublic);
        harmony.Patch(target, prefix: new HarmonyMethod(prefix));
        return true;
    }

    private static bool InstallByShortHash<T>(MethodBase target, FieldInfo definitionsField, Harmony harmony) where T : Def
    {
        if (Compat.HasForeignOwners(target, out var reason))
        {
            Diagnostics.MarkFishDefDatabaseSkipped($"{target.DeclaringType?.FullName}.GetByShortHash already has Harmony owners: {reason}");
            return false;
        }
        if (!PatchRegistry.TryClaim(target, FishDefDatabaseCache.PatchOwner))
            return false;

        State<T>.ShortHash = AccessTools.StaticFieldRefAccess<Dictionary<ushort, T>>(definitionsField);
        State<T>.ShortHashGuard = Compat.GetGuard(
            FishDefDatabaseCache.PatchOwner + ".GetByShortHash." + typeof(T).FullName,
            target);
        var prefix = typeof(FishDefDatabasePatch).GetMethod(nameof(GetByShortHashPrefix), BindingFlags.Static | BindingFlags.NonPublic);
        harmony.Patch(target, prefix: new HarmonyMethod(prefix));
        return true;
    }

    private static bool GetNamedPrefix<T>(string __0, bool __1, ref T __result) where T : Def
    {
        if (PortablePerformanceMod.Settings == null
            || !PortablePerformanceMod.Settings.EnableFishDefDatabaseLookups
            || !UnityData.IsInMainThread
            || inNamedLookup)
            return true;

        var guard = State<T>.NamedGuard;
        string reason = null;
        if (guard == null || !guard.Allows(out reason))
        {
            Diagnostics.MarkFishDefDatabaseSkipped(reason ?? "The GetNamed compatibility guard could not complete.");
            return true;
        }

        var read = State<T>.Named;
        if (read == null)
            return true;
        var definitions = read();
        if (definitions == null)
            return true;

        inNamedLookup = true;
        try
        {
            if (definitions.TryGetValue(__0, out var definition))
            {
                __result = definition;
                return false;
            }

            if (__1)
                Log.Error($"Failed to find {typeof(T)} named '{__0}'. DefDatabase<{typeof(T)}> contains a total of {DefDatabase<T>.AllDefsListForReading.Count} loaded defs.");

            __result = null;
            return false;
        }
        finally
        {
            inNamedLookup = false;
        }
    }

    private static bool GetByShortHashPrefix<T>(ushort __0, ref T __result) where T : Def
    {
        if (PortablePerformanceMod.Settings == null
            || !PortablePerformanceMod.Settings.EnableFishDefDatabaseLookups
            || !UnityData.IsInMainThread
            || inShortHashLookup)
            return true;

        var guard = State<T>.ShortHashGuard;
        string reason = null;
        if (guard == null || !guard.Allows(out reason))
        {
            Diagnostics.MarkFishDefDatabaseSkipped(reason ?? "The GetByShortHash compatibility guard could not complete.");
            return true;
        }

        var read = State<T>.ShortHash;
        if (read == null)
            return true;
        var definitions = read();
        if (definitions == null)
            return true;

        inShortHashLookup = true;
        try
        {
            __result = definitions.TryGetValue(__0, out var definition) ? definition : null;
            return false;
        }
        finally
        {
            inShortHashLookup = false;
        }
    }
}
