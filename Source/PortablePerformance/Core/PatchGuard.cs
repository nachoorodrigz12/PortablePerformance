using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;

namespace PortablePerformance;

internal static class Compat
{
    private static readonly object gate = new();
    private static readonly Dictionary<string, CompatibilityGuard> guards = new();

    internal static bool HasForeignOwners(MethodBase method, out string reason)
    {
        if (method == null)
        {
            reason = null;
            return false;
        }

        var info = Harmony.GetPatchInfo(method);
        var owners = info?.Owners
            ?.Where(owner => owner != "PortablePerformance.Main")
            .ToArray();
        if (owners == null || owners.Length == 0)
        {
            reason = null;
            return false;
        }

        // L7.5b/4.2: whitelist declarativa central (PatchRegistry). Solo se
        // declara conflicto por los owners ajenos NO tolerados para este
        // metodo; si todos los ajenos estan tolerados, no se bloquea.
        // Whitelists locales pendientes de centralizar en L10 (no mover
        // todavia): VefStatGuard (PawnVersions.cs), SameDefCanStackWith
        // (MergeIndexOptimization.cs) y HasBlockingForeignOwners
        // (OverseerStateOptimization.cs).
        //
        // L15: tolerancia postfix-only. Antes de declarar conflicto se
        // agrupan los parches ajenos por tipo con Harmony 3:
        // GetPatchInfo separa Prefixes/Postfixes/Transpilers/Finalizers y
        // cada Patch trae su `owner` (la misma API que ya usa
        // OverseerStateOptimization.HasBlockingForeignOwners), asi que el
        // tipo se lee de la lista, sin adivinar por el nombre del metodo.
        // Si TODOS los parches ajenos no tolerados son Postfix, no se
        // bloquea: corren despues del original y conviven con el nuestro
        // (p.ej. contadores de notificacion de CE/VEF/TD sobre los hooks
        // de PawnVersions, el bus de eventos o los writers de storage
        // district). Si hay algun Prefix, Transpiler o Finalizer ajeno,
        // se bloquea como hasta L14. Un owner con postfix Y prefix queda
        // del lado bloqueante por el prefix. La whitelist de arriba se
        // respeta primero: un owner tolerado se ignora entero.
        var blocking = new HashSet<string>();
        var postfixOnly = new HashSet<string>();

        void Classify(IEnumerable<Patch> patches, bool isPostfix)
        {
            if (patches == null)
                return;

            foreach (var patch in patches)
            {
                if (patch == null || patch.owner == null
                    || patch.owner == "PortablePerformance.Main"
                    || PatchRegistry.IsForeignOwnerTolerated(method, patch.owner))
                {
                    continue;
                }

                if (isPostfix)
                    postfixOnly.Add(patch.owner);
                else
                    blocking.Add(patch.owner);
            }
        }

        Classify(info.Prefixes, isPostfix: false);
        Classify(info.Transpilers, isPostfix: false);
        Classify(info.Finalizers, isPostfix: false);
        Classify(info.Postfixes, isPostfix: true);

        // Fallback conservador: un owner ajeno presente en Owners pero sin
        // parche clasificado en ninguna de las cuatro listas (tipo de
        // parche futuro/desconocido) bloquea, como hasta L14.
        foreach (var owner in owners)
        {
            if (!PatchRegistry.IsForeignOwnerTolerated(method, owner)
                && !blocking.Contains(owner)
                && !postfixOnly.Contains(owner))
            {
                blocking.Add(owner);
            }
        }

        // El motivo conserva el orden de Owners, como hasta L14. El
        // fast-path de CompatibilityGuard.Allows no cambia: sigue
        // cacheando allowed/blocked y su invalidacion re-evalua esto.
        var blockingOwners = owners.Where(blocking.Contains).ToArray();
        if (blockingOwners.Length == 0)
        {
            reason = null;
            return false;
        }

        reason = string.Join(", ", blockingOwners);
        return true;
    }

    internal static CompatibilityGuard GetGuard(string key, params MethodBase[] methods)
    {
        lock (gate)
        {
            if (!guards.TryGetValue(key, out var guard))
                guards.Add(key, guard = new CompatibilityGuard(methods));
            return guard;
        }
    }

    internal static void InvalidateAll()
    {
        CompatibilityGuard[] snapshot;
        lock (gate)
            snapshot = guards.Values.ToArray();

        foreach (var guard in snapshot)
            guard.Invalidate();
    }
}

internal sealed class CompatibilityGuard
{
    private readonly MethodBase[] methods;
    private readonly object gate = new();
    private bool checkedOwners;
    private bool checkingOwners;
    private bool ownersAllowed;
    private string ownerFailure;
    // L7.5a/A5 fast-path cache: 0 = unchecked, 1 = allowed, 2 = blocked.
    // Allows() reads it with Volatile.Read and only takes the lock while 0;
    // Invalidate() resets it to 0. ownerFailure is written before the volatile
    // state publish, so blocked fast-path readers observe a consistent reason.
    private int state;

    internal CompatibilityGuard(MethodBase[] methods)
    {
        this.methods = methods;
    }

    internal bool Allows(out string reason)
    {
        var cached = Volatile.Read(ref state);
        if (cached == 1)
        {
            reason = null;
            return true;
        }
        if (cached == 2)
        {
            reason = ownerFailure;
            return false;
        }

        lock (gate)
        {
            // Another thread may have completed the check while we waited.
            var rechecked = Volatile.Read(ref state);
            if (rechecked == 1)
            {
                reason = null;
                return true;
            }
            if (rechecked == 2)
            {
                reason = ownerFailure;
                return false;
            }

            if (checkingOwners)
            {
                reason = "Compatibility check re-entered.";
                return false;
            }

            if (!checkedOwners)
            {
                checkingOwners = true;
                try
                {
                    foreach (var method in methods)
                    {
                        if (Compat.HasForeignOwners(method, out var owners))
                        {
                            ownerFailure = $"{method.DeclaringType?.Name}.{method.Name} is patched by {owners}";
                            break;
                        }
                    }

                    ownersAllowed = ownerFailure == null;
                    checkedOwners = true;
                }
                finally
                {
                    checkingOwners = false;
                }
            }

            Volatile.Write(ref state, ownersAllowed ? 1 : 2);
            reason = ownerFailure;
            return ownersAllowed;
        }
    }

    internal void Invalidate()
    {
        lock (gate)
        {
            checkedOwners = false;
            checkingOwners = false;
            ownersAllowed = false;
            ownerFailure = null;
            Volatile.Write(ref state, 0);
        }
    }
}
