using System;
using Verse;

namespace PortablePerformance;

internal static class AdvancedFeatures
{
    internal static void RegisterAll()
    {
        foreach (var type in typeof(AdvancedFeatures).Assembly.GetTypes())
        {
            if (type.IsAbstract || !typeof(IAdvancedOptimization).IsAssignableFrom(type)) continue;
            try
            {
                var instance = (IAdvancedOptimization)Activator.CreateInstance(type, true);
                OptimizationCatalog.Register(instance.GetDef());
            }
            catch (Exception ex)
            {
                Log.Error("[Portable Performance] register " + type.Name + " failed: " + ex);
            }
        }
        Log.Message("[Portable Performance] advanced features registered: " + OptimizationCatalog.All.Count);
    }
}
