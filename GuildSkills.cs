using AdventurersGuild;

namespace SilverpineSkills;

internal static class GuildSkills
{
    internal static void Install()
    {
        var tree = SkillTree.Guild;
        GuildApi.PlayerSigning += quest => {
            var progress = SkillsApi.Progress(Player.Instance, tree);
            int tenths = progress.Rank("negotiator") + progress.Rank("patron");
            if (quest.Objective is Work.Procurement or Work.Courier) tenths += progress.Rank("broker");
            int gold = (int)((long)quest.Gold * tenths / 10);
            if (quest.Objective is Work.Bounty or Work.Rescue) gold += 10 * progress.Rank("hazard-pay");
            return new GuildSkillBonus(gold, progress.Rank("distinction"));
        };
        GuildApi.PlayerCompleted += quest =>
            SkillsApi.AwardExperience(Player.Instance, tree.Id, 15 + 10 * (int)quest.RequiredRank);
    }
}
