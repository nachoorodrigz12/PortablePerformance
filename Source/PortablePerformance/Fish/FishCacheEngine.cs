// Copyright (c) 2023 bradson
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using Verse;

namespace PortablePerformance;

public static class FishCacheEngine
{
    public interface IClearable
    {
        void Clear();
    }

    public interface IDirtyable
    {
        bool Dirty { get; }
    }

    public interface ICacheable<TKey> : IDirtyable
    {
        void Update(TKey key);
    }

    public interface ICacheable<TKey, in TSecond> : IDirtyable
    {
        void Update(TKey key, TSecond second);
    }

    public interface ICacheable<TKey, in TSecond, in TThird> : IDirtyable
    {
        void Update(TKey key, TSecond second, TThird third);
    }

    public interface IInitializable<TKey>
    {
        void Initialize(TKey key);
    }

    public interface IInitializable<TKey, TSecond>
    {
        void Initialize(TKey key, TSecond second);
    }

    public interface IInitializable<TKey, TSecond, TThird>
    {
        void Initialize(TKey key, TSecond second, TThird third);
    }

    public interface IInitializable<TKey, TSecond, TThird, TFourth>
    {
        void Initialize(TKey key, TSecond second, TThird third, TFourth fourth);
    }

    private sealed class Slot<T>
    {
        internal T Value;
    }

    private sealed class ReferenceOrValueComparer<T> : IEqualityComparer<T>
    {
        private static readonly EqualityComparer<T> values = EqualityComparer<T>.Default;

        public bool Equals(T left, T right)
        {
            if (typeof(T).IsValueType)
                return values.Equals(left, right);
            return ReferenceEquals(left, right);
        }

        public int GetHashCode(T value)
        {
            if (value is null)
                return 0;
            return typeof(T).IsValueType ? values.GetHashCode(value) : RuntimeHelpers.GetHashCode(value);
        }
    }

    private sealed class PairComparer<T1, T2> : IEqualityComparer<(T1, T2)>
    {
        private readonly ReferenceOrValueComparer<T1> first = new();
        private readonly ReferenceOrValueComparer<T2> second = new();
        public bool Equals((T1, T2) left, (T1, T2) right)
            => first.Equals(left.Item1, right.Item1) && second.Equals(left.Item2, right.Item2);
        public int GetHashCode((T1, T2) pair)
            => HashCode.Combine(first.GetHashCode(pair.Item1), second.GetHashCode(pair.Item2));
    }

    private sealed class TripleComparer<T1, T2, T3> : IEqualityComparer<(T1, T2, T3)>
    {
        private readonly ReferenceOrValueComparer<T1> first = new();
        private readonly ReferenceOrValueComparer<T2> second = new();
        private readonly ReferenceOrValueComparer<T3> third = new();
        public bool Equals((T1, T2, T3) left, (T1, T2, T3) right)
            => first.Equals(left.Item1, right.Item1)
                && second.Equals(left.Item2, right.Item2)
                && third.Equals(left.Item3, right.Item3);
        public int GetHashCode((T1, T2, T3) tuple)
            => HashCode.Combine(first.GetHashCode(tuple.Item1), second.GetHashCode(tuple.Item2),
                third.GetHashCode(tuple.Item3));
    }

    private sealed class QuadComparer<T1, T2, T3, T4> : IEqualityComparer<(T1, T2, T3, T4)>
    {
        private readonly ReferenceOrValueComparer<T1> first = new();
        private readonly ReferenceOrValueComparer<T2> second = new();
        private readonly ReferenceOrValueComparer<T3> third = new();
        private readonly ReferenceOrValueComparer<T4> fourth = new();
        public bool Equals((T1, T2, T3, T4) left, (T1, T2, T3, T4) right)
            => first.Equals(left.Item1, right.Item1)
                && second.Equals(left.Item2, right.Item2)
                && third.Equals(left.Item3, right.Item3)
                && fourth.Equals(left.Item4, right.Item4);
        public int GetHashCode((T1, T2, T3, T4) tuple)
            => HashCode.Combine(first.GetHashCode(tuple.Item1), second.GetHashCode(tuple.Item2),
                third.GetHashCode(tuple.Item3), fourth.GetHashCode(tuple.Item4));
    }

    // Weak registrations: the bag must not keep per-map/per-thing cache
    // instances alive after their owners are gone. Owners keep their caches
    // strongly referenced while in use; ClearAll drops dead entries.
    // (System.WeakReference: Verse also declares a WeakReference<T>.)
    private static readonly ConcurrentBag<System.WeakReference<IClearable>> caches = new();
    private static int clearing;

    private static void Register(IClearable cache) => caches.Add(new System.WeakReference<IClearable>(cache));

    public static void ClearAll()
    {
        if (Interlocked.Exchange(ref clearing, 1) != 0)
            return;

        try
        {
            var live = new List<System.WeakReference<IClearable>>();
            while (caches.TryTake(out var reference))
            {
                if (reference.TryGetTarget(out _))
                    live.Add(reference);
            }

            try
            {
                foreach (var reference in live)
                {
                    if (reference.TryGetTarget(out var cache))
                        cache.Clear();
                }
            }
            finally
            {
                foreach (var reference in live)
                    caches.Add(reference);
            }
        }
        finally
        {
            Volatile.Write(ref clearing, 0);
        }
    }

    public static class Utility
    {
        public static event Action Cleared;

        public static void Clear()
        {
            ClearAll();
            Cleared?.Invoke();
        }

        public static T AddNew<T>() where T : IClearable, new()
            => new T();
    }

    public sealed class ByReference<TKey, TValue> : IClearable where TKey : notnull
    {
        private readonly object gate = new();
        private readonly ConcurrentDictionary<TKey, Slot<TValue>> entries
            = new(new ReferenceOrValueComparer<TKey>());

        public ByReference() => Register(this);

        // Lock-free read fast path; slot creation/publication stays under the
        // instance gate. Writes through the returned ref were never covered by
        // the old lookup lock either, so struct atomicity is not promised here.
        public ref TValue GetOrAddReference(TKey key)
        {
            if (entries.TryGetValue(key, out var slot))
                return ref slot.Value;

            lock (gate)
            {
                if (!entries.TryGetValue(key, out slot))
                    entries.TryAdd(key, slot = new Slot<TValue>());
                return ref slot.Value;
            }
        }

        public bool TryGetValue(TKey key, out TValue value)
        {
            if (entries.TryGetValue(key, out var slot))
            {
                value = slot.Value;
                return true;
            }

            value = default;
            return false;
        }

        public void Clear() => entries.Clear();
    }

    public sealed class ByReference<TKey1, TKey2, TValue> : IClearable
        where TKey1 : notnull where TKey2 : notnull
    {
        private readonly object gate = new();
        private readonly ConcurrentDictionary<(TKey1, TKey2), Slot<TValue>> entries
            = new(new PairComparer<TKey1, TKey2>());

        public ByReference() => Register(this);

        // Same shape as ByReference<TKey,TValue>: lock-free read, gated create.
        public ref TValue GetOrAddReference(TKey1 first, TKey2 second)
        {
            var key = (first, second);
            if (entries.TryGetValue(key, out var slot))
                return ref slot.Value;

            lock (gate)
            {
                if (!entries.TryGetValue(key, out slot))
                    entries.TryAdd(key, slot = new Slot<TValue>());
                return ref slot.Value;
            }
        }

        public void Clear() => entries.Clear();
    }

    public sealed class ByReference<TKey1, TKey2, TKey3, TValue> : IClearable
        where TKey1 : notnull where TKey2 : notnull where TKey3 : notnull
    {
        private readonly object gate = new();
        private readonly ConcurrentDictionary<(TKey1, TKey2, TKey3), Slot<TValue>> entries
            = new(new TripleComparer<TKey1, TKey2, TKey3>());

        public ByReference() => Register(this);

        // Same shape as ByReference<TKey,TValue>: lock-free read, gated create.
        public ref TValue GetOrAddReference(TKey1 first, TKey2 second, TKey3 third)
        {
            var key = (first, second, third);
            if (entries.TryGetValue(key, out var slot))
                return ref slot.Value;

            lock (gate)
            {
                if (!entries.TryGetValue(key, out slot))
                    entries.TryAdd(key, slot = new Slot<TValue>());
                return ref slot.Value;
            }
        }

        public void Clear() => entries.Clear();
    }

    public sealed class ByReference<TKey1, TKey2, TKey3, TKey4, TValue> : IClearable
        where TKey1 : notnull where TKey2 : notnull where TKey3 : notnull where TKey4 : notnull
    {
        private readonly object gate = new();
        private readonly ConcurrentDictionary<(TKey1, TKey2, TKey3, TKey4), Slot<TValue>> entries
            = new(new QuadComparer<TKey1, TKey2, TKey3, TKey4>());

        public ByReference() => Register(this);

        // Same shape as ByReference<TKey,TValue>: lock-free read, gated create.
        public ref TValue GetOrAddReference(TKey1 first, TKey2 second, TKey3 third, TKey4 fourth)
        {
            var key = (first, second, third, fourth);
            if (entries.TryGetValue(key, out var slot))
                return ref slot.Value;

            lock (gate)
            {
                if (!entries.TryGetValue(key, out slot))
                    entries.TryAdd(key, slot = new Slot<TValue>());
                return ref slot.Value;
            }
        }

        public void Clear() => entries.Clear();
    }

    public sealed class ByReferenceClassic<TKey1, TKey2, TKey3, TValue> : IClearable
        where TKey1 : notnull where TKey2 : notnull where TKey3 : notnull
    {
        private readonly ByReference<TKey1, TKey2, TKey3, TValue> cache = new();
        public ref TValue GetOrAddReference(TKey1 first, TKey2 second, TKey3 third)
            => ref cache.GetOrAddReference(first, second, third);
        public void Clear() => cache.Clear();
    }

    public sealed class ByReferenceUnclearable<TKey, TValue> where TKey : notnull
    {
        private readonly object gate = new();
        private readonly ConcurrentDictionary<TKey, Slot<TValue>> entries
            = new(new ReferenceOrValueComparer<TKey>());

        // Same shape as ByReference<TKey,TValue>: lock-free read, gated create.
        public ref TValue GetOrAddReference(TKey key)
        {
            if (entries.TryGetValue(key, out var slot))
                return ref slot.Value;

            lock (gate)
            {
                if (!entries.TryGetValue(key, out slot))
                    entries.TryAdd(key, slot = new Slot<TValue>());
                return ref slot.Value;
            }
        }
    }

    public sealed class ByInt<TValue> : IClearable
    {
        private readonly object gate = new();
        private readonly ConcurrentDictionary<int, Slot<TValue>> entries = new();

        public ByInt() => Register(this);

        // Same shape as ByReference<TKey,TValue>: lock-free read, gated create.
        public ref TValue GetOrAddReference(int key)
        {
            if (entries.TryGetValue(key, out var slot))
                return ref slot.Value;

            lock (gate)
            {
                if (!entries.TryGetValue(key, out slot))
                    entries.TryAdd(key, slot = new Slot<TValue>());
                return ref slot.Value;
            }
        }

        public void Clear() => entries.Clear();
    }

    // Indexed array storage: the instance gate stays because Array.Resize must
    // be exclusive with reads that hand out ref slots (not a dictionary cache;
    // left as-is per the L2b mandate).

    public sealed class ByIndex<TValue> : IClearable
    {
        private readonly object gate = new();
        private TValue[] items = Array.Empty<TValue>();

        public ByIndex() => Register(this);

        public ref TValue GetReference(int index)
        {
            if (index < 0)
                throw new ArgumentOutOfRangeException(nameof(index));

            lock (gate)
            {
                if (index >= items.Length)
                {
                    var size = 1;
                    while (size <= index)
                        size = checked(size * 2);
                    Array.Resize(ref items, size);
                }
                return ref items[index];
            }
        }

        public void Clear()
        {
            lock (gate)
                Array.Clear(items);
        }
    }

    public sealed class ByMap<TValue>
    {
        private sealed class Entry
        {
            internal readonly object Gate = new();
            internal TValue Value;
            internal bool Ready;
            internal bool Building;
        }

        // Swapped atomically by Clear(); readers use Volatile.Read. The table
        // itself (ConditionalWeakTable) is thread-safe; per-entry construction
        // stays under Entry.Gate. No global read lock.
        private static ConditionalWeakTable<Map, Entry> table = new();

        private sealed class CacheClearer : IClearable
        {
            public void Clear() => ByMap<TValue>.Clear();
        }

        // Strong root so the weak registration in the caches bag cannot lose
        // the per-type clearer (the bag holds no other reference to it).
        private static readonly CacheClearer clearable = new();

        static ByMap() => Register(clearable);

        public static bool TryGetOrCreate(Map map, Func<Map, TValue> factory, out TValue value)
        {
            var current = Volatile.Read(ref table);
            var entry = current.GetValue(map, static _ => new Entry());
            return BuildEntry(map, current, entry, factory, static (m, f) => f(m), out value);
        }

        public static bool TryGetOrCreate<TState>(Map map, TState state, Func<Map, TState, TValue> factory, out TValue value)
        {
            var current = Volatile.Read(ref table);
            var entry = current.GetValue(map, static _ => new Entry());
            return BuildEntry(map, current, entry, state, factory, out value);
        }

        private static bool BuildEntry<TState>(
            Map map,
            ConditionalWeakTable<Map, Entry> current,
            Entry entry,
            TState state,
            Func<Map, TState, TValue> factory,
            out TValue value)
        {
            lock (entry.Gate)
            {
                if (entry.Ready)
                {
                    value = entry.Value;
                    return true;
                }

                if (entry.Building)
                {
                    value = default;
                    return false;
                }

                entry.Building = true;
                try
                {
                    entry.Value = factory(map, state);
                    var latest = Volatile.Read(ref table);
                    if (!ReferenceEquals(latest, current)
                        || !latest.TryGetValue(map, out var registered)
                        || !ReferenceEquals(registered, entry))
                    {
                        value = default;
                        return false;
                    }

                    entry.Ready = true;
                    value = entry.Value;
                    return true;
                }
                finally
                {
                    entry.Building = false;
                }
            }
        }

        public static bool TryGetExisting(Map map, out TValue value)
        {
            if (!Volatile.Read(ref table).TryGetValue(map, out var entry))
            {
                value = default;
                return false;
            }

            lock (entry.Gate)
            {
                if (entry.Building || !entry.Ready)
                {
                    value = default;
                    return false;
                }

                value = entry.Value;
                return true;
            }
        }

        public static void Invalidate(Map map) => Volatile.Read(ref table).Remove(map);

        public static void Clear() => Interlocked.Exchange(ref table, new ConditionalWeakTable<Map, Entry>());
    }

    public sealed class CellGrid<TValue> : IClearable
    {
        private TValue[] values = Array.Empty<TValue>();
        private CellIndices indices;
        private bool initializing;

        public CellGrid(Map map)
        {
            Initialize(map);
            Register(this);
        }

        private void Initialize(Map map)
        {
            if (initializing)
                return;
            initializing = true;
            try
            {
                indices = map.cellIndices;
                values = new TValue[indices.NumGridCells];
            }
            finally
            {
                initializing = false;
            }
        }

        public ref TValue this[int index] => ref values[index];
        public ref TValue this[IntVec3 cell] => ref values[indices.CellToIndex(cell)];
        public ref TValue this[CellIndex cell] => ref values[cell.Value];

        public void Clear() => Array.Clear(values);
    }

    public sealed class BitCellGrid : IClearable
    {
        private long[] values = Array.Empty<long>();
        private CellIndices indices;
        private bool initializing;

        public BitCellGrid(Map map)
        {
            Initialize(map);
            Register(this);
        }

        private void Initialize(Map map)
        {
            if (initializing)
                return;
            initializing = true;
            try
            {
                indices = map.cellIndices;
                values = new long[(Math.Max(0, indices.NumGridCells - 1) >> 6) + 1];
            }
            finally
            {
                initializing = false;
            }
        }

        public bool this[int index]
        {
            get => (values[index >> 6] & (1L << (index & 63))) != 0;
            set
            {
                ref var bucket = ref values[index >> 6];
                var mask = 1L << (index & 63);
                // Atomic RMW: each bucket packs 64 cells, and L2b marks
                // individual cells from non-main-thread bail-outs while the
                // main thread keeps initializing other cells.
                if (value)
                    Interlocked.Or(ref bucket, mask);
                else
                    Interlocked.And(ref bucket, ~mask);
            }
        }

        public bool this[IntVec3 cell]
        {
            get => this[indices.CellToIndex(cell)];
            set => this[indices.CellToIndex(cell)] = value;
        }

        public void Clear() => Array.Clear(values);
    }

    // Left on Dictionary + instance lock per the L2b mandate (not part of the
    // ByReference* family); it has no live call sites today.
    public sealed class Database<TKey, TValue> : IClearable where TKey : notnull where TValue : new()
    {
        private readonly object gate = new();
        private readonly Dictionary<TKey, Slot<TValue>> entries = new();

        public Database() => Register(this);

        public ref TValue GetOrAddReference(TKey key)
        {
            lock (gate)
            {
                if (!entries.TryGetValue(key, out var slot))
                    entries.Add(key, slot = new Slot<TValue>());
                return ref slot.Value;
            }
        }

        public void Clear()
        {
            lock (gate)
                entries.Clear();
        }
    }

    public static class Extensions
    {
        public static int CellToIndex(IntVec3 cell, Map map) => map.cellIndices.CellToIndex(cell);
        public static int CellToIndex(IntVec3 cell, int mapSizeX) => cell.z * mapSizeX + cell.x;
        public static List<Thing> ThingsListAtFast(Map map, CellIndex cell)
            => map.thingGrid.ThingsListAt(cell.ToCell(map));
        public static bool IsFogged(Map map, CellIndex cell) => map.fogGrid.IsFogged(cell.ToCell(map));
        public static float SnowDepth(Map map, CellIndex cell) => map.snowGrid.GetDepth(cell.ToCell(map));
    }

    public readonly record struct CellIndex(int Value)
    {
        public CellIndex(IntVec3 cell, Map map) : this(map.cellIndices.CellToIndex(cell))
        {
        }

        public IntVec3 ToCell(Map map) => CellIndicesUtility.IndexToCell(Value, map.Size.x);
    }
}
