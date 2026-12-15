using System;
using System.Threading.Tasks;
using HarmonyLib;

namespace SilverpineSkills;

[HarmonyPatch]
internal static class SocialSkills
{
    // Silverpine calls its generators for greetings, trades and NPC-to-NPC lines too.
    private static readonly AccessTools.FieldRef<DialogBox, bool> SubmittedInput =
        AccessTools.FieldRefAccess<DialogBox, bool>("playerInputAnything");
    internal const int FriendLevel = 15;
    private static NeuralNPC.DialogElement currentLine;
    private static bool credited;

    [HarmonyPostfix, HarmonyPatch(typeof(DialogBox), nameof(DialogBox.CloseBox))]
    private static void Closed() => currentLine = null;

    [HarmonyPrefix, HarmonyPatch(typeof(NeuralNPC), "GenerateDialog")]
    private static void Solo(NeuralNPC __instance, ref Action successCallback) =>
        OnReply(__instance, false, ref successCallback);

    [HarmonyPrefix, HarmonyPatch(typeof(NeuralNPC), "GenerateMultiDialog")]
    private static void Group(NeuralNPC speaker, ref Action successCallback) =>
        OnReply(speaker, NeuralNPC.multiDialogParticipants?.Count > 1, ref successCallback);

    private static void OnReply(NeuralNPC speaker, bool group, ref Action successCallback)
    {
        var player = Player.Instance;
        if (!SkillsApi.Current(player) || !speaker || !DialogBox.Instance || !SubmittedInput(DialogBox.Instance)) return;
        var history = speaker.dialogElements;
        if (history == null || history.Count == 0) return;
        var line = history[history.Count - 1];
        if (line == null || line.speakerType != SpeakerType.Player || string.IsNullOrWhiteSpace(line.contents)) return;

        // Multiple attempts at generating a reply share one player line. Only
        // the first successful answer to the still-pending line can claim it.
        if (currentLine != line)
        {
            currentLine = line;
            credited = false;
        }
        if (credited) return;
        int epoch = SkillsApi.Epoch;
        successCallback += () => {
            if (credited || currentLine != line || !speaker || epoch != SkillsApi.Epoch) return;
            var progress = SkillsApi.Progress(player, SkillTree.Social);
            if (progress.Level == 0) return;
            credited = true;
            int sanity = progress.Rank("good-company");
            if (speaker.relationshipLevel >= FriendLevel)
                sanity += 2 * progress.Rank("heart-to-heart");
            if (sanity > 0) player.sanity.ChangeQuiet(sanity);
            if (progress.Rank("life-of-the-party") > 0)
                player.energy.ChangeQuiet(group ? 5 : 2);
            SkillsApi.AwardExperience(player, SkillTree.Social.Id, group ? 15 : 10);
        };
    }
}

[HarmonyPatch(typeof(NPCFunction_IncreaseRelationship), nameof(NPCFunction_IncreaseRelationship.Invoke))]
internal static class SocialReaction
{
    private readonly struct Reaction
    {
        private readonly Player player;
        private readonly NeuralNPC npc;
        private readonly int epoch, before;
        internal readonly int Bonus;

        internal Reaction(NeuralNPC owner)
        {
            player = Player.Instance;
            npc = owner;
            epoch = SkillsApi.Epoch;
            before = npc.relationshipLevel;
            var progress = SkillsApi.Progress(player, SkillTree.Social);
            Bonus = progress.Rank("rapport");
            if (before < SocialSkills.FriendLevel) Bonus += progress.Rank("first-impressions");
        }

        internal void Apply()
        {
            if (!npc || epoch != SkillsApi.Epoch || !SkillsApi.Current(player) || npc.relationshipLevel <= before) return;
            int cap = npc.GetRelationshipLevelCap();
            if (npc.relationshipLevel >= cap) return;
            npc.relationshipLevel = Math.Min(npc.relationshipLevel + Bonus, cap);
            if (RelationshipBar.Instance && NeuralNPC.currentActiveDialogNeuralNPC == npc)
                RelationshipBar.Instance.SetValue(npc.relationshipLevel, cap);
        }
    }

    private static void Prefix(NPCFunction_IncreaseRelationship __instance, out Reaction __state) =>
        __state = __instance.owner ? new Reaction(__instance.owner) : default;

    private static void Postfix(Reaction __state, ref Task __result)
    {
        if (__state.Bonus == 0 || __result == null) return;
        if (!__result.IsCompleted) __result = AfterIncrease(__result, __state);
        else if (__result.IsCompletedSuccessfully) __state.Apply();
    }

    private static async Task AfterIncrease(Task reaction, Reaction state)
    {
        await reaction;
        state.Apply();
    }
}
