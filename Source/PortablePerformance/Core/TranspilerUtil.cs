// Adapted from Free Performance (MIT, Brage Evjen) for RimWorld 1.7.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using Verse;

namespace PortablePerformance;

internal static class TranspilerUtil
{
    internal static List<CodeInstruction> Replace(
        IEnumerable<CodeInstruction> instructions, int expected, string what,
        Func<CodeInstruction, bool> match, Func<CodeInstruction, IEnumerable<CodeInstruction>> replace)
    {
        var list = instructions.ToList();
        var sites = list.Count(match);
        if (sites != expected)
        {
            Log.Message("[Portable Performance] " + what + ": found " + sites + " places instead of " + expected + "; left as is.");
            return list;
        }
        var result = new List<CodeInstruction>(list.Count + expected);
        foreach (var ins in list)
        {
            if (match(ins)) result.AddRange(replace(ins));
            else result.Add(ins);
        }
        return result;
    }
}
