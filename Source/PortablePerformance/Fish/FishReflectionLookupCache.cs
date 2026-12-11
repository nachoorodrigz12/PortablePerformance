// Copyright (c) 2023 bradson
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Verse;

namespace PortablePerformance;

        internal static class FishReflectionLookupCache
        {
            private const string Owner = "FishReflectionLookupCache";
            private static readonly MethodBase[] targets = new MethodBase[3];
            private static CompatibilityGuard compatibility;

            static FishReflectionLookupCache()
            {
                AppDomain.CurrentDomain.AssemblyLoad += (_, _) => Invalidate();
            }

            private enum LookupKind : byte
            {
                Field,
                Method,
                Property
            }

            private readonly struct LookupKey : IEquatable<LookupKey>
            {
                internal readonly Type Type;
                internal readonly string Name;
                internal readonly BindingFlags Flags;
                internal readonly LookupKind Kind;

                internal LookupKey(Type type, string name, BindingFlags flags, LookupKind kind)
                {
                    Type = type;
                    Name = name;
                    Flags = flags;
                    Kind = kind;
                }

                public bool Equals(LookupKey other)
                    => ReferenceEquals(Type, other.Type)
                        && Name == other.Name
                        && Flags == other.Flags
                        && Kind == other.Kind;

                public override bool Equals(object obj) => obj is LookupKey other && Equals(other);

                public override int GetHashCode()
                    => HashCode.Combine(RuntimeHelpers.GetHashCode(Type), Name, Flags, Kind);
            }

            // MemberInfo values are reference types, so a ConcurrentDictionary
            // is safe without any read lock; keys are readonly structs (no
            // closure allocations on lookups).
            private static readonly ConcurrentDictionary<LookupKey, MemberInfo> values = new();

            [ThreadStatic]
            private static HashSet<LookupKey> active;

            internal static void Install(Harmony harmony)
            {
                if (PortablePerformanceMod.Settings == null || !PortablePerformanceMod.Settings.EnableFishReflectionCache)
                {
                    Diagnostics.MarkFishReflectionDisabled();
                    return;
                }

                var runtimeType = typeof(object).GetType();
                targets[0] = Resolve(runtimeType, "GetField", typeof(string), typeof(BindingFlags));
                targets[1] = Resolve(runtimeType, "GetMethod", typeof(string), typeof(BindingFlags));
                targets[2] = Resolve(runtimeType, "GetProperty", typeof(string), typeof(BindingFlags));
                var expectedReturns = new[] { typeof(FieldInfo), typeof(MethodInfo), typeof(PropertyInfo) };
                for (var index = 0; index < targets.Length; index++)
                {
                    if (!(targets[index] is MethodInfo method) || method.ReturnType != expectedReturns[index])
                    {
                        Diagnostics.MarkFishReflectionSkipped("A RuntimeType reflection lookup did not resolve with the expected signature.");
                        return;
                    }
                }

                foreach (var target in targets)
                {
                    if (Compat.HasForeignOwners(target, out var reason))
                    {
                        Diagnostics.MarkFishReflectionSkipped("A reflection lookup has another Harmony owner: " + reason);
                        return;
                    }
                    if (!PatchRegistry.TryClaim(target, Owner))
                        return;
                }

                compatibility = Compat.GetGuard(Owner, targets);
                harmony.Patch(targets[0],
                    prefix: new HarmonyMethod(typeof(FishReflectionLookupCache), nameof(GetFieldPrefix)),
                    postfix: new HarmonyMethod(typeof(FishReflectionLookupCache), nameof(GetFieldPostfix)),
                    finalizer: new HarmonyMethod(typeof(FishReflectionLookupCache), nameof(GetFieldFinalizer)));
                harmony.Patch(targets[1],
                    prefix: new HarmonyMethod(typeof(FishReflectionLookupCache), nameof(GetMethodPrefix)),
                    postfix: new HarmonyMethod(typeof(FishReflectionLookupCache), nameof(GetMethodPostfix)),
                    finalizer: new HarmonyMethod(typeof(FishReflectionLookupCache), nameof(GetMethodFinalizer)));
                harmony.Patch(targets[2],
                    prefix: new HarmonyMethod(typeof(FishReflectionLookupCache), nameof(GetPropertyPrefix)),
                    postfix: new HarmonyMethod(typeof(FishReflectionLookupCache), nameof(GetPropertyPostfix)),
                    finalizer: new HarmonyMethod(typeof(FishReflectionLookupCache), nameof(GetPropertyFinalizer)));
                Diagnostics.MarkFishReflectionAvailable();
            }

            private static MethodBase Resolve(Type type, string name, params Type[] parameters)
                => AccessTools.DeclaredMethod(type, name, parameters)
                    ?? AccessTools.Method(typeof(Type), name, parameters);

            private static bool Begin(Type type, string name, BindingFlags flags, LookupKind kind, out LookupKey key)
            {
                key = default;
                if (type.Assembly.IsDynamic || type.Assembly.IsCollectible || !UnityData.IsInMainThread)
                    return false;

                active ??= new HashSet<LookupKey>();
                var candidate = new LookupKey(type, name, flags, kind);
                if (!active.Add(candidate))
                    return false;
                key = candidate;
                return true;
            }

            private static void End(LookupKey key)
                => active?.Remove(key);

            private static bool TryGet(LookupKey key, out MemberInfo value)
                => values.TryGetValue(key, out value);

            private static void Store(LookupKey key, MemberInfo value)
            {
                if (value == null)
                    return;
                values[key] = value;
            }

            internal static void Invalidate()
                => values.Clear();

            private static bool GetFieldPrefix(
                Type __instance,
                string name,
                BindingFlags bindingAttr,
                ref FieldInfo __result,
                out LookupKey __state)
            {
                __state = default;
                if (string.IsNullOrEmpty(name) || !Begin(__instance, name, bindingAttr, LookupKind.Field, out __state))
                    return true;
                if (!compatibility.Allows(out var reason))
                {
                    End(__state);
                    __state = default;
                    Diagnostics.MarkFishReflectionSkipped(reason ?? "The reflection compatibility guard could not complete.");
                    return true;
                }
                if (TryGet(__state, out var value))
                {
                    __result = (FieldInfo)value;
                    End(__state);
                    __state = default;
                    return false;
                }
                return true;
            }

            private static void GetFieldPostfix(Type __instance, string name, BindingFlags bindingAttr, FieldInfo __result, LookupKey __state)
            {
                if (__state.Type != null)
                    Store(__state, __result);
            }

            private static Exception GetFieldFinalizer(Exception __exception, LookupKey __state)
            {
                if (__state.Type != null)
                    End(__state);
                return __exception;
            }

            private static bool GetMethodPrefix(
                Type __instance,
                string name,
                BindingFlags bindingAttr,
                ref MethodInfo __result,
                out LookupKey __state)
            {
                __state = default;
                if (string.IsNullOrEmpty(name) || !Begin(__instance, name, bindingAttr, LookupKind.Method, out __state))
                    return true;
                if (!compatibility.Allows(out var reason))
                {
                    End(__state);
                    __state = default;
                    Diagnostics.MarkFishReflectionSkipped(reason ?? "The reflection compatibility guard could not complete.");
                    return true;
                }
                if (TryGet(__state, out var value))
                {
                    __result = (MethodInfo)value;
                    End(__state);
                    __state = default;
                    return false;
                }
                return true;
            }

            private static void GetMethodPostfix(Type __instance, string name, BindingFlags bindingAttr, MethodInfo __result, LookupKey __state)
            {
                if (__state.Type != null)
                    Store(__state, __result);
            }

            private static Exception GetMethodFinalizer(Exception __exception, LookupKey __state)
            {
                if (__state.Type != null)
                    End(__state);
                return __exception;
            }

            private static bool GetPropertyPrefix(
                Type __instance,
                string name,
                BindingFlags bindingAttr,
                ref PropertyInfo __result,
                out LookupKey __state)
            {
                __state = default;
                if (string.IsNullOrEmpty(name) || !Begin(__instance, name, bindingAttr, LookupKind.Property, out __state))
                    return true;
                if (!compatibility.Allows(out var reason))
                {
                    End(__state);
                    __state = default;
                    Diagnostics.MarkFishReflectionSkipped(reason ?? "The reflection compatibility guard could not complete.");
                    return true;
                }
                if (TryGet(__state, out var value))
                {
                    __result = (PropertyInfo)value;
                    End(__state);
                    __state = default;
                    return false;
                }
                return true;
            }

            private static void GetPropertyPostfix(Type __instance, string name, BindingFlags bindingAttr, PropertyInfo __result, LookupKey __state)
            {
                if (__state.Type != null)
                    Store(__state, __result);
            }

            private static Exception GetPropertyFinalizer(Exception __exception, LookupKey __state)
            {
                if (__state.Type != null)
                    End(__state);
                return __exception;
            }
        }
