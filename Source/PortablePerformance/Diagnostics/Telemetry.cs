// Telemetria por feature (BP-09, documentacion/04_plan/PLAN_MAESTRO.md §4.8).
//
// Hit/Miss sobre long[] por clave registrada: la ruta caliente es una lectura
// volatil del array + Interlocked.Increment, sin allocs por llamada y sin
// cerrojos. El registro es de arranque (Install de cada feature, idempotente
// por clave para sobrevivir a RefreshPatches); el dump bajo demanda se dibuja
// desde Diagnostics.Draw y Telemetry.Dump queda como bloque para el log.
// Telemetria de coste (ms): opt-in y fuera de alcance hoy.

using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using Verse;

namespace PortablePerformance;

internal static class Telemetry
{
    private static readonly object gate = new();
    private static readonly List<string> keyNames = new();
    private static readonly Dictionary<string, int> keyIndices = new();
    private static long[] hits = Array.Empty<long>();
    private static long[] misses = Array.Empty<long>();

    /// <summary>
    /// Registra una clave y devuelve su slot estable. Idempotente por clave:
    /// tras un RefreshPatches el mismo string devuelve el mismo slot, y los
    /// contadores siguen acumulando la sesion.
    /// </summary>
    internal static int Register(string key)
    {
        if (string.IsNullOrEmpty(key))
            return -1;

        lock (gate)
        {
            if (keyIndices.TryGetValue(key, out var existing))
                return existing;

            var slot = keyNames.Count;
            keyNames.Add(key);
            keyIndices[key] = slot;
            Array.Resize(ref hits, slot + 1);
            Array.Resize(ref misses, slot + 1);
            return slot;
        }
    }

    /// <summary>La feature respondio desde su cache/indice sin reconstruir.</summary>
    internal static void Hit(int slot) => Count(ref hits, slot);

    /// <summary>Cayo a vanilla, no pudo servir o reconstruyo la entrada.</summary>
    internal static void Miss(int slot) => Count(ref misses, slot);

    private static void Count(ref long[] counters, int slot)
    {
        // Slot -1 (clave no registrada) o array en resize: se descarta el
        // conteo; esto es telemetria y jamas toca la logica de la feature.
        var array = Volatile.Read(ref counters);
        if ((uint)slot < (uint)array.Length)
            Interlocked.Increment(ref array[slot]);
    }

    /// <summary>Dump bajo demanda en bloque para el log (dump manual).</summary>
    internal static string Dump()
    {
        lock (gate)
        {
            if (keyNames.Count == 0)
                return "[Portable Performance] telemetry: no counters registered.";

            var builder = new StringBuilder("[Portable Performance] telemetry:");
            for (var i = 0; i < keyNames.Count; i++)
            {
                builder.AppendLine();
                builder.Append("  ").Append(keyNames[i])
                    .Append(" hits=").Append(Volatile.Read(ref hits[i]))
                    .Append(" misses=").Append(Volatile.Read(ref misses[i]));
            }

            return builder.ToString();
        }
    }

    /// <summary>Muestra los contadores en la seccion Diagnostics de ajustes.</summary>
    internal static void Draw(Listing_Standard listing)
    {
        lock (gate)
        {
            for (var i = 0; i < keyNames.Count; i++)
                listing.Label("Telemetry " + keyNames[i]
                    + ": hits=" + Volatile.Read(ref hits[i])
                    + ", misses=" + Volatile.Read(ref misses[i]));
        }
    }
}
