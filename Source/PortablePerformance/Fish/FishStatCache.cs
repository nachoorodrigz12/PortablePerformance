// Copyright (c) 2023 bradson
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PortablePerformance;

internal static class FishStatCache
        {
            private const string Owner = "FishStatCache";

            private readonly struct StatKey : IEquatable<StatKey>
            {
                internal readonly StatDef Stat;
                internal readonly ThingDef Stuff;

                internal StatKey(StatDef stat, ThingDef stuff)
                {
                    Stat = stat;
                    Stuff = stuff;
                }

                public bool Equals(StatKey other)
                    => ReferenceEquals(Stat, other.Stat) && ReferenceEquals(Stuff, other.Stuff);

                public override bool Equals(object obj) => obj is StatKey other && Equals(other);

                public override int GetHashCode()
                    => HashCode.Combine(RuntimeHelpers.GetHashCode(Stat), Stuff == null ? 0 : RuntimeHelpers.GetHashCode(Stuff));
            }

            private sealed class DefCache
            {
                internal readonly Dictionary<StatKey, float> Values = new();
                internal readonly HashSet<StatKey> Evaluating = new();
                internal int Generation = -1;
            }

            private static readonly ConditionalWeakTable<BuildableDef, DefCache> caches = new();
            private static MethodBase getter;
            private static MethodBase setter;
            private static CompatibilityGuard compatibility;
            private static int generation;
            private static int statCacheSlot = -1;

            // P1-3 (L11): true solo cuando el postfix de invalidacion quedo
            // instalado en esta sesion. Todos los branch de skip (settings,
            // firma, dueño ajeno, TryClaim) lo dejan en false, de modo que
            // basemarketvalue y la masa de fishimmunitymass puedan exigirlo
            // antes de servir valores que dependen del epoch.
            internal static bool Installed { get; private set; }

            internal static void Install(Harmony harmony)
            {
                Installed = false;
                if (PortablePerformanceMod.Settings == null || !PortablePerformanceMod.Settings.EnableFishStatCache)
                {
                    Diagnostics.MarkFishStatsDisabled();
                    return;
                }

                getter = AccessTools.Method(
                    typeof(StatExtension),
                    nameof(StatExtension.GetStatValueAbstract),
                    new[] { typeof(BuildableDef), typeof(StatDef), typeof(ThingDef) });
                var setters = typeof(StatExtension)
                    .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                    .Where(method =>
                    {
                        var parameters = method.GetParameters();
                        return method.Name == nameof(StatExtension.SetStatBaseValue)
                            && method.ReturnType == typeof(void)
                            && parameters.Length >= 2
                            && parameters[0].ParameterType == typeof(BuildableDef)
                            && parameters[1].ParameterType == typeof(StatDef);
                    })
                    .ToArray();

                if (!(getter is MethodInfo getterInfo)
                    || getterInfo.ReturnType != typeof(float)
                    || setters.Length != 1)
                {
                    Diagnostics.MarkFishStatsSkipped("The exact StatExtension getter/setter methods were not found.");
                    return;
                }

                setter = setters[0];
                if (Compat.HasForeignOwners(getter, out var reason) || Compat.HasForeignOwners(setter, out reason))
                {
                    Diagnostics.MarkFishStatsSkipped("A stat method has another Harmony owner: " + reason);
                    return;
                }

                if (!PatchRegistry.TryClaim(getter, Owner, PatchCategory.Cache)
                    || !PatchRegistry.TryClaim(setter, Owner, PatchCategory.Cache))
                    return;

                statCacheSlot = Telemetry.Register("fish.statcache");
                compatibility = Compat.GetGuard(Owner, getter, setter);
                harmony.Patch(
                    getter,
                    prefix: new HarmonyMethod(typeof(FishStatCache), nameof(Prefix)));
                harmony.Patch(
                    setter,
                    postfix: new HarmonyMethod(typeof(FishStatCache), nameof(InvalidateAfterStatSet)));
                Diagnostics.MarkFishStatsAvailable();
                Installed = true;
            }

            private static bool Prefix(BuildableDef def, StatDef stat, ThingDef stuff, ref float __result)
            {
                if (PortablePerformanceMod.Settings == null
                    || !PortablePerformanceMod.Settings.EnableFishStatCache
                    || Current.Game == null
                    || !UnityData.IsInMainThread)
                {
                    Telemetry.Miss(statCacheSlot);
                    return true;
                }

                if (!compatibility.Allows(out var reason))
                {
                    Diagnostics.MarkFishStatsSkipped(reason ?? "The stat compatibility guard could not complete.");
                    Telemetry.Miss(statCacheSlot);
                    return true;
                }

                var cache = caches.GetValue(def, static _ => new DefCache());
                var version = Volatile.Read(ref generation);
                if (cache.Generation != version)
                {
                    if (cache.Evaluating.Count != 0)
                    {
                        Telemetry.Miss(statCacheSlot);
                        return true;
                    }
                    cache.Values.Clear();
                    cache.Generation = version;
                }

                var key = new StatKey(stat, stuff);
                if (cache.Values.TryGetValue(key, out var value))
                {
                    Telemetry.Hit(statCacheSlot);
                    __result = value;
                    return false;
                }
                if (!cache.Evaluating.Add(key))
                {
                    Telemetry.Miss(statCacheSlot);
                    return true;
                }

                try
                {
                    value = stat.Worker.GetValueAbstract(def, stuff);
                    if (version == Volatile.Read(ref generation))
                        cache.Values[key] = value;
                    Telemetry.Miss(statCacheSlot);
                    __result = value;
                    return false;
                }
                finally
                {
                    cache.Evaluating.Remove(key);
                }
            }

            private static void InvalidateAfterStatSet()
                => Interlocked.Increment(ref generation);

            // Epoch compartida con FishThingDefCache (BP-15): cada
            // SetStatBaseValue (postfix de arriba) e InvalidateAll lo avanzan.
            internal static int Generation => Volatile.Read(ref generation);

            internal static void InvalidateAll()
                => Interlocked.Increment(ref generation);
        }
