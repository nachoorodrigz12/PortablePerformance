// Lector central de List<T>._version (BP-07, documentacion/04_plan/PLAN_MAESTRO.md §4.3).
//
// _version no es contrato publico del BCL: todo lector de stamps debe pasar
// por aqui para que la sonda runtime decida una sola vez, por tipo cerrado y
// por proceso, si el stamp es confiable en este runtime. La sonda crea una
// lista nueva, la muta (Add/RemoveAt) y exige que la version cambie; si no
// cambia, el tipo queda marcado Unsafe y las features stamp-dependientes
// caen a vanilla (no parchean o no reconstruyen).
//
// L7.5b/4.1: ImmunityCacheOptimization (List<Hediff>),
// HaulablesFastPathOptimization (List<IHaulDestination>) y
// OverseerStateOptimization (List<DirectPawnRelation> + List<Pawn>) ya leen
// via Stamps.Version/IsUnsafe; no quedan lectores inline de _version fuera
// de este archivo. BP-17 suma el lector HashSet<T>._version (mismo patron
// de sonda) para WorldPawns.pawnsDead.

using System.Collections.Generic;
using System.Threading;
using HarmonyLib;

namespace PortablePerformance;

internal static class Stamps
{
    // Contadores de la sonda (una unidad por tipo cerrado probeado).
    private static int probedTypes;
    private static int unsafeTypes;

    internal static int ProbedTypes => Volatile.Read(ref probedTypes);
    internal static int UnsafeTypes => Volatile.Read(ref unsafeTypes);

    /// <summary>True si algun tipo cerrado probeado no confia en _version en este runtime.</summary>
    internal static bool Unsafe => Volatile.Read(ref unsafeTypes) > 0;

    /// <summary>
    /// Sonda por tipo cerrado: crea una lista, muta (Add/RemoveAt) y verifica
    /// que _version cambie. Resultado cacheado por proceso; true = INSEGURO,
    /// la feature llamante debe caer a vanilla y no parchear.
    /// </summary>
    internal static bool IsUnsafe<T>() => Reader<T>.ProbeIsUnsafe();

    /// <summary>
    /// Lee List&lt;T&gt;._version. Contrato: llamar solo tras un
    /// IsUnsafe&lt;T&gt; que devolvio false. Ante un uso sin sonda el FieldRef
    /// se crea en caliente (autocura); si el campo no existe, la excepcion se
    /// propaga igual que en el lector inline historico.
    /// </summary>
    internal static int Version<T>(List<T> list)
        => (Reader<T>.VersionField ??= AccessTools.FieldRefAccess<List<T>, int>("_version"))(list);

    // Contadores de la sonda HashSet (BP-17), separados de los de List<T>
    // para que Describe() no mezcle tipos de contenedores distintos.
    private static int hashSetProbedTypes;
    private static int hashSetUnsafeTypes;

    internal static int HashSetProbedTypes => Volatile.Read(ref hashSetProbedTypes);
    internal static int HashSetUnsafeTypes => Volatile.Read(ref hashSetUnsafeTypes);

    /// <summary>
    /// Sonda por tipo cerrado para HashSet&lt;T&gt;._version: crea un set, muta
    /// (Add/Remove) y verifica que la version cambie. Mismo contrato que
    /// IsUnsafe&lt;T&gt;: true = INSEGURO, la feature llamante cae a vanilla.
    /// </summary>
    internal static bool HashSetIsUnsafe<T>() => HashSetReader<T>.ProbeIsUnsafe();

    /// <summary>
    /// Lee HashSet&lt;T&gt;._version (campo privado del BCL, no contrato publico).
    /// Contrato: llamar solo tras un HashSetIsUnsafe&lt;T&gt; que devolvio false.
    /// </summary>
    internal static int HashSetVersion<T>(HashSet<T> set)
        => (HashSetReader<T>.VersionField ??= AccessTools.FieldRefAccess<HashSet<T>, int>("_version"))(set);

    /// <summary>Estado visible para la seccion Diagnostics de ajustes.</summary>
    internal static string Describe()
    {
        var probed = ProbedTypes;
        var hashSetProbed = HashSetProbedTypes;
        var hashSetSuffix = hashSetProbed == 0
            ? ""
            : " HashSet<T>: " + (HashSetUnsafeTypes > 0
                ? "UNSAFE on " + HashSetUnsafeTypes + " of " + hashSetProbed + " probed type(s)."
                : "verified on " + hashSetProbed + " probed type(s).");
        if (probed == 0)
            return "no List<T> type probed yet." + hashSetSuffix;
        return (Unsafe
            ? "UNSAFE: " + UnsafeTypes + " of " + probed
                + " probed List<T> type(s) did not change _version on mutation."
            : "verified on " + probed + " probed List<T> type(s); _version changed on Add/RemoveAt.")
            + hashSetSuffix;
    }

    // Cache por tipo cerrado: el FieldRef delegado y el estado de la sonda
    // viven dentro del tipo generico cerrado, uno por T.
    private static class Reader<T>
    {
        internal static AccessTools.FieldRef<List<T>, int> VersionField;

        private const int NotProbed = 0;
        private const int Safe = 1;
        private const int Unsafe = 2;

        private static int state;

        internal static bool ProbeIsUnsafe()
        {
            var current = Volatile.Read(ref state);
            if (current != NotProbed)
                return current == Unsafe;

            // Sonda: lista nueva, Add, RemoveAt; la version debe moverse en
            // cada paso. Cualquier falla (campo ausente, FieldRef roto) deja
            // el tipo en Unsafe: degradar a vanilla, nunca reconstruir.
            var result = Unsafe;
            try
            {
                var field = AccessTools.FieldRefAccess<List<T>, int>("_version");
                var list = new List<T>();
                var beforeAdd = field(list);
                list.Add(default);
                var afterAdd = field(list);
                list.RemoveAt(0);
                var afterRemove = field(list);

                if (afterAdd != beforeAdd && afterRemove != afterAdd)
                {
                    VersionField = field;
                    result = Safe;
                }
            }
            catch
            {
                result = Unsafe;
            }

            // Solo el hilo que gana la transicion NotProbed cuenta el tipo;
            // un perdedor concurrente devuelve el valor pesimista de result.
            if (Interlocked.Exchange(ref state, result) == NotProbed)
            {
                Interlocked.Increment(ref probedTypes);
                if (result == Unsafe)
                    Interlocked.Increment(ref unsafeTypes);
            }

            return result == Unsafe;
        }
    }

    // Cache por tipo cerrado para HashSet<T>._version: mismo patron que
    // Reader<T>, con sonda Add/Remove sobre un set nuevo.
    private static class HashSetReader<T>
    {
        internal static AccessTools.FieldRef<HashSet<T>, int> VersionField;

        private const int NotProbed = 0;
        private const int Safe = 1;
        private const int Unsafe = 2;

        private static int state;

        internal static bool ProbeIsUnsafe()
        {
            var current = Volatile.Read(ref state);
            if (current != NotProbed)
                return current == Unsafe;

            var result = Unsafe;
            try
            {
                var field = AccessTools.FieldRefAccess<HashSet<T>, int>("_version");
                var set = new HashSet<T>();
                var beforeAdd = field(set);
                set.Add(default);
                var afterAdd = field(set);
                set.Remove(default);
                var afterRemove = field(set);

                if (afterAdd != beforeAdd && afterRemove != afterAdd)
                {
                    VersionField = field;
                    result = Safe;
                }
            }
            catch
            {
                result = Unsafe;
            }

            if (Interlocked.Exchange(ref state, result) == NotProbed)
            {
                Interlocked.Increment(ref hashSetProbedTypes);
                if (result == Unsafe)
                    Interlocked.Increment(ref hashSetUnsafeTypes);
            }

            return result == Unsafe;
        }
    }
}
