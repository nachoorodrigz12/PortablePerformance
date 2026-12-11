// Adapted from Free Performance (MIT, Brage Evjen) for RimWorld 1.7.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace PortablePerformance;

[HarmonyPatch]
internal static class ReservationDedup
{
    private const string Owner = "ReservationDedup";

    private static Func<ReservationManager, Pawn, LocalTargetInfo, ReservationLayerDef, int, bool> originalCheck;
    private static MethodBase targetMethod;
    private static MethodInfo originalMethod;
    private static CompatibilityGuard compatibility;

    private static MethodBase TargetMethod()
    {
        var candidates = typeof(ReservationManager)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Where(method => method.Name == nameof(ReservationManager.CanReserve))
            .ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    private static bool Prepare()
    {
        if (PortablePerformanceMod.Settings == null || !PortablePerformanceMod.Settings.EnableReservationDedup)
        {
            Diagnostics.MarkDisabled();
            return false;
        }

        targetMethod = TargetMethod();
        if (targetMethod == null)
        {
            Diagnostics.MarkSkipped("ReservationManager.CanReserve did not resolve to exactly one loaded game method.");
            return false;
        }

        if (Compat.HasForeignOwners(targetMethod, out var reason))
        {
            Diagnostics.MarkSkipped($"ReservationManager.CanReserve has another Harmony owner: {reason}");
            return false;
        }

        var expectedParameters = new[]
        {
            typeof(Pawn),
            typeof(LocalTargetInfo),
            typeof(ReservationLayerDef),
            typeof(int)
        };
        var candidates = typeof(ReservationManager)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Where(method =>
                method.Name == "IsAlreadyReserved"
                && method.ReturnType == typeof(bool)
                && method.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(expectedParameters))
            .ToArray();
        if (candidates.Length != 1)
        {
            Diagnostics.MarkSkipped(
                $"Expected one IsAlreadyReserved(Pawn, LocalTargetInfo, ReservationLayerDef, int), found {candidates.Length}.");
            return false;
        }

        originalMethod = candidates[0];
        if (Compat.HasForeignOwners(originalMethod, out reason))
        {
            Diagnostics.MarkSkipped($"ReservationManager.IsAlreadyReserved has another Harmony owner: {reason}");
            return false;
        }

        originalCheck = AccessTools.MethodDelegate<
            Func<ReservationManager, Pawn, LocalTargetInfo, ReservationLayerDef, int, bool>>(originalMethod);
        compatibility = Compat.GetGuard(Owner, targetMethod, originalMethod);
        return PatchRegistry.TryClaim(targetMethod, Owner);
    }

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var target = typeof(ReservationManager)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Single(method =>
                method.Name == "IsAlreadyReserved"
                && method.ReturnType == typeof(bool)
                && method.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(new[]
                {
                    typeof(Pawn),
                    typeof(LocalTargetInfo),
                    typeof(ReservationLayerDef),
                    typeof(int)
                }));
        var code = new List<CodeInstruction>(instructions);
        var sites = new List<int>();
        for (var index = 0; index < code.Count; index++)
        {
            if (code[index].Calls(target))
                sites.Add(index);
        }

        if (sites.Count != 2)
        {
            Diagnostics.MarkSkipped($"Expected 2 IsAlreadyReserved calls, found {sites.Count}.");
            return code;
        }

        var replacement = AccessTools.Method(typeof(ReservationDedup), nameof(SecondCheck));
        if (replacement == null)
        {
            Diagnostics.MarkSkipped("The typed fallback method did not resolve.");
            return code;
        }

        var dominates = FalseResultDominatesSecondCall(code, sites[0], sites[1]);
        var sameInputs = SameCallInputs(code, sites[0], sites[1]);
        if (!dominates || !sameInputs)
        {
            Diagnostics.MarkSkipped(
                $"ReservationDedup: validation failed before substitution (FalseResultDominatesSecondCall: {dominates}, SameCallInputs: {sameInputs}).");
            return code;
        }

        code[sites[1]].opcode = OpCodes.Call;
        code[sites[1]].operand = replacement;
        Diagnostics.MarkAvailable();
        return code;
    }

    private static bool FalseResultDominatesSecondCall(List<CodeInstruction> code, int first, int second)
    {
        var labels = new Dictionary<Label, int>();
        for (var index = 0; index < code.Count; index++)
        {
            foreach (var label in code[index].labels)
                labels[label] = index;
        }

        if (CanReach(code, labels, 0, second, first))
            return false;

        if (first + 1 >= code.Count)
            return false;

        var branch = code[first + 1];
        var branchesOnFalse = branch.opcode == OpCodes.Brfalse || branch.opcode == OpCodes.Brfalse_S;
        var branchesOnTrue = branch.opcode == OpCodes.Brtrue || branch.opcode == OpCodes.Brtrue_S;
        if ((!branchesOnFalse && !branchesOnTrue)
            || !(branch.operand is Label branchTarget)
            || !labels.TryGetValue(branchTarget, out var targetIndex))
            return false;

        var targetReachesSecond = CanReach(code, labels, targetIndex, second, -1);
        var fallthroughReachesSecond = CanReach(code, labels, first + 2, second, -1);
        if (targetReachesSecond == fallthroughReachesSecond)
            return false;

        return targetReachesSecond ? branchesOnFalse : branchesOnTrue;
    }

    private static bool SameCallInputs(List<CodeInstruction> code, int first, int second)
    {
        const int stackInputs = 5;
        if (first < stackInputs || second < stackInputs)
            return false;

        for (var offset = 1; offset <= stackInputs; offset++)
        {
            var firstInput = code[first - offset];
            var secondInput = code[second - offset];
            if (!IsStableInput(firstInput.opcode)
                || firstInput.opcode != secondInput.opcode
                || !Equals(firstInput.operand, secondInput.operand))
                return false;
        }

        return true;
    }

    private static bool IsStableInput(OpCode opcode)
    {
        var name = opcode.Name;
        return name.StartsWith("ldarg.", StringComparison.Ordinal)
            || name == "ldarg.s"
            || name.StartsWith("ldc.", StringComparison.Ordinal)
            || name == "ldnull"
            || name == "ldstr";
    }

    private static bool CanReach(
        List<CodeInstruction> code,
        Dictionary<Label, int> labels,
        int start,
        int destination,
        int blocked)
    {
        var pending = new Queue<int>();
        var visited = new HashSet<int>();
        pending.Enqueue(start);
        while (pending.Count > 0)
        {
            var index = pending.Dequeue();
            if (index == destination)
                return true;
            if (index < 0 || index >= code.Count || index == blocked || !visited.Add(index))
                continue;

            var instruction = code[index];
            var flow = instruction.opcode.FlowControl;
            if (flow == FlowControl.Return || flow == FlowControl.Throw)
                continue;

            if (flow == FlowControl.Branch)
            {
                if (!TryBranchTarget(instruction.operand, labels, out var target))
                    return false;
                pending.Enqueue(target);
                continue;
            }

            if (flow == FlowControl.Cond_Branch)
            {
                if (instruction.opcode == OpCodes.Switch)
                {
                    if (!(instruction.operand is Label[] targets))
                        return false;
                    foreach (var label in targets)
                    {
                        if (!labels.TryGetValue(label, out var target))
                            return false;
                        pending.Enqueue(target);
                    }
                }
                else
                {
                    if (!TryBranchTarget(instruction.operand, labels, out var target))
                        return false;
                    pending.Enqueue(target);
                }
            }

            pending.Enqueue(index + 1);
        }

        return false;
    }

    private static bool TryBranchTarget(object operand, Dictionary<Label, int> labels, out int target)
    {
        if (operand is Label label && labels.TryGetValue(label, out target))
            return true;
        target = -1;
        return false;
    }

    private static bool SecondCheck(
        ReservationManager manager,
        Pawn claimant,
        LocalTargetInfo target,
        ReservationLayerDef layer,
        int count)
    {
        if (PortablePerformanceMod.Settings.EnableReservationDedup && UnityData.IsInMainThread)
        {
            if (compatibility.Allows(out var reason))
                return false;

            Diagnostics.MarkSkipped(reason ?? "A Harmony compatibility check could not complete.");
        }

        return originalCheck(manager, claimant, target, layer, count);
    }
}
