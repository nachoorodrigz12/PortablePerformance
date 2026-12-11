using System;
using HarmonyLib;

namespace PortablePerformance;

internal sealed class OptimizationDef
{
    public string Key;
    public string Label;
    public string Description;
    public bool DefaultOn = true;
    public Action<Harmony> Install;
    public Action Reset;
}

internal interface IAdvancedOptimization
{
    OptimizationDef GetDef();
}
