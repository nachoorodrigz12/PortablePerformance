using System;
using System.Collections.Generic;
using System.Reflection;
using Verse;

namespace PortablePerformance;

/// <summary>Categoria declarativa del parche que reclama un metodo (BP-08).</summary>
internal enum PatchCategory
{
    /// <summary>Instala o mantiene una cache/indice con hooks de invalidacion.</summary>
    Cache,

    /// <summary>Filtra o acorta un recorrido sin introducir estado nuevo.</summary>
    Filter,

    /// <summary>Early-out con guard/latch sobre el cuerpo original intacto.</summary>
    Gate,

    /// <summary>Transpiler con validacion exacta del IL esperado.</summary>
    Transpile,
}

internal static class PatchRegistry
{
    private sealed class Claim
    {
        internal string Owner;
        internal PatchCategory? Category;
    }

    private static readonly Dictionary<MethodBase, Claim> owners = new();

    // Metodos reclamados durante FishPatchBootstrap.Install (snapshot tras
    // instalar el bootstrap): la ruta rapida de RefreshPatches (solo
    // toggles avanzados) desinstala solo los claims NO bootstrap y deja el
    // bootstrap (incl. DefDatabase 256+256) intacto. Limitacion conocida:
    // el par compartido ListerBuildings.Add/Remove queda del lado bootstrap
    // (su claim nace en el bootstrap), asi que el postfix de mantenimiento
    // de buildingsindex solo se retira en un refresh completo.
    private static readonly HashSet<MethodBase> bootstrapMethods = new();

    /// <summary>Marca como bootstrap todos los claims presentes (llamar tras
    /// `FishPatchBootstrap.Install`, antes de `InstallAll`).</summary>
    internal static void MarkBootstrapClaims()
    {
        bootstrapMethods.Clear();
        foreach (var method in owners.Keys)
            bootstrapMethods.Add(method);
    }

    /// <summary>Devuelve los metodos reclamados que NO son del bootstrap y
    /// retira sus claims (la ruta rapida los desinstala y el catalogo los
    /// reinstala segun toggles). Los claims bootstrap quedan registrados.</summary>
    internal static List<MethodBase> TakeAdvancedClaims()
    {
        var taken = new List<MethodBase>();
        foreach (var method in owners.Keys)
        {
            if (bootstrapMethods.Contains(method))
                continue;
            taken.Add(method);
        }

        foreach (var method in taken)
            owners.Remove(method);

        return taken;
    }

    // Whitelist declarativa (packageId, metodo) de dueños externos tolerados,
    // vacia por defecto: hoy no se tolera ningun dueño ajeno. El metodo se
    // declara como "Namespace.Tipo.Metodo" del target. Su consumo real
    // (Compat.HasForeignOwners / ConflictMatrix de L3) consulta
    // IsForeignOwnerTolerated antes de declarar un conflicto.
    private static readonly (string PackageId, string Method)[] ToleratedForeignOwners =
        Array.Empty<(string, string)>();

    /// <summary>
    /// Semantica historica intacta: un dueño por metodo, idempotente para el
    /// mismo owner. Los claims heredados quedan sin categoria hasta migrar.
    /// </summary>
    internal static bool TryClaim(MethodBase method, string owner)
        => TryClaimCore(method, owner, null);

    /// <summary>Claim con categoria (BP-08); misma semantica de un dueño por metodo.</summary>
    internal static bool TryClaim(MethodBase method, string owner, PatchCategory category)
        => TryClaimCore(method, owner, category);

    // Nucleo unico con nombre distinto: un overload publico que delegase con
    // el mismo nombre y un tercer argumento no-nulo resolveria contra si
    // mismo (match exacto PatchCategory > conversion a PatchCategory?) y
    // desbordaria la pila; el loadcheck de L2c lo atrapo exactamente asi.
    private static bool TryClaimCore(MethodBase method, string owner, PatchCategory? category)
    {
        if (method == null)
        {
            Log.Error($"[Portable Performance] {owner} did not resolve its target method.");
            return false;
        }

        if (owners.TryGetValue(method, out var existing))
        {
            if (existing.Owner == owner)
            {
                if (category.HasValue)
                    existing.Category = category;
                return true;
            }

            Log.Warning($"[Portable Performance] Skipping {owner}; {method.DeclaringType?.FullName}.{method.Name} is owned by {existing.Owner}.");
            return false;
        }

        owners.Add(method, new Claim { Owner = owner, Category = category });
        return true;
    }

    /// <summary>
    /// L11 (P2-6): los claims deben reflejar parches vivos. RefreshPatches
    /// hace UnpatchAll y reinstala; sin esta limpieza, un claim de una
    /// feature apagada bloquearia a otra local sobre el mismo metodo (el par
    /// compartido ListerBuildings.Add/Remove es el caso real). Solo se invoca
    /// en RefreshPatches tras UnpatchAll, mismo hilo main (TryClaim tampoco
    /// lockea: toda la vida de claims es main-thread); el constructor
    /// (primera carga) no lo llama porque ahi no hay UnpatchAll previo.
    /// </summary>
    internal static void Reset()
    {
        owners.Clear();
        bootstrapMethods.Clear();
    }

    /// <summary>True si un dueño externo esta declarativamente tolerado sobre ese metodo.</summary>
    internal static bool IsForeignOwnerTolerated(MethodBase method, string foreignOwner)
    {
        if (method == null || string.IsNullOrEmpty(foreignOwner) || ToleratedForeignOwners.Length == 0)
            return false;

        var name = method.DeclaringType?.FullName + "." + method.Name;
        foreach (var entry in ToleratedForeignOwners)
        {
            if (entry.Method == name && entry.PackageId == foreignOwner)
                return true;
        }

        return false;
    }
}
