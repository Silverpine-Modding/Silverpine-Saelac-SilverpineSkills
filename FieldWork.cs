using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace SilverpineSkills;

// Wrap the timed work scheduled by these four native player interactions. NPC work,
// explosions and cancellation take other paths. The original completion still owns the work.
[HarmonyPatch]
internal static class FieldWork
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (var type in new[] { typeof(Tree), typeof(ResourceNode), typeof(QuarryResourceNode), typeof(ConstructionSite) })
            yield return AccessTools.Method(type, "OnInteract", new[] { typeof(GameObject) });
    }

    // Change the arguments in place so later patches (including Free Build) can
    // still find and dispatch the original StartLongInteraction call.
    [HarmonyBefore("salt.silverpine.extradebug")]
    [HarmonyPriority(Priority.First)]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator generator, MethodBase original)
    {
        var start = AccessTools.Method(typeof(Player), nameof(Player.StartLongInteraction));
        var code = instructions.ToList();
        int index = code.FindIndex(i => i.Calls(start));
        if (index < 0 || code.FindIndex(index + 1, i => i.Calls(start)) >= 0)
        {
            Plugin.Log.LogWarning($"Skipping skills for {original.DeclaringType.Name}.{original.Name}: expected one timed interaction.");
            return code;
        }
        var complete = generator.DeclareLocal(typeof(Action));
        var turns = generator.DeclareLocal(typeof(int));
        var cancel = generator.DeclareLocal(typeof(Action));
        var finish = generator.DeclareLocal(typeof(Action));
        code.InsertRange(index, new[] {
            new CodeInstruction(OpCodes.Stloc, finish).MoveLabelsFrom(code[index]).MoveBlocksFrom(code[index]),
            new CodeInstruction(OpCodes.Stloc, cancel),
            new CodeInstruction(OpCodes.Stloc, turns),
            new CodeInstruction(OpCodes.Stloc, complete),
            new CodeInstruction(OpCodes.Dup), // Keep the original player as the receiver.
            new CodeInstruction(OpCodes.Ldarg_0),
            new CodeInstruction(OpCodes.Ldloca, complete),
            new CodeInstruction(OpCodes.Ldloca, turns),
            new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(FieldWork), nameof(PrepareWork))),
            new CodeInstruction(OpCodes.Ldloc, complete),
            new CodeInstruction(OpCodes.Ldloc, turns),
            new CodeInstruction(OpCodes.Ldloc, cancel),
            new CodeInstruction(OpCodes.Ldloc, finish)
        });
        return code;
    }

    private static void PrepareWork(Player player, MonoBehaviour source, ref Action complete, ref int turns)
    {
        SkillTree tree = source switch {
            Tree => SkillTree.Woodcutting,
            QuarryResourceNode quarry => quarry.InteractionName == "Saw" ? SkillTree.Woodcutting : SkillTree.Mining,
            ResourceNode node when node.resourceNodeType == ResourceNodeType.Ore => SkillTree.Mining,
            ConstructionSite => SkillTree.Construction,
            _ => null
        };
        if (tree == null) return;
        var progress = SkillsApi.Progress(player, tree);
        if (progress.Level == 0) return;
        int mastery = progress.Rank("mastery");
        int speed = 10 * (progress.Rank("efficient") + mastery);
        int recovery = 2 * (progress.Rank("second-wind") + mastery);
        if (source is Tree || source is ResourceNode || source is ConstructionSite && turns >= 20)
            speed += 15 * progress.Rank("technique");
        if (source is QuarryResourceNode || source is ConstructionSite)
            recovery += 4 * progress.Rank("rhythm");
        if (turns > 0 && speed > 0) turns = Math.Max(1, (int)((long)turns * (100 - speed) / 100));
        if (progress.Level < SkillsApi.MaxLevel || recovery > 0)
            complete += Reward(player, tree, recovery);
    }

    private static Action Reward(Player player, SkillTree tree, int recovery)
    {
        int epoch = SkillsApi.Epoch;
        bool credited = false;
        return () => {
            if (credited || epoch != SkillsApi.Epoch || !SkillsApi.Current(player)) return;
            credited = true;
            if (recovery > 0) player.energy.Value += recovery;
            SkillsApi.AwardExperience(player, tree.Id, tree == SkillTree.Construction ? 15 : 10);
        };
    }
}
