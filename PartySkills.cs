using CompanionParty;
using Silverpine.ModdingTools;

namespace SilverpineSkills;

internal static class PartySkills
{
    internal static void Install()
    {
        var tree = SkillTree.Leadership;
        PartySkillApi.Register(tree.Id, (player, npc) => {
            var progress = SkillsApi.Progress(player, tree);
            return new PartySkillBonuses {
                CarryCapacity = 4 * progress.Rank("quartermaster"),
                AttackDamage = progress.Rank("vanguard"),
                MaxEnergy = 10 * progress.Rank("trail-rations"),
                NormalArmor = 2 * progress.Rank("shield-drill"),
                MaxHealth = 12 * progress.Rank("rally")
            };
        });
        PartySkillApi.PlayerActivity += (player, activity, members) => {
            if (activity == PartyActivity.TravelledTogether) SkillsApi.AwardExperience(player, tree.Id, 6);
            if (activity == PartyActivity.HelpedUp) SkillsApi.AwardExperience(player, tree.Id, 12);
        };
        SkillsApi.SkillChanged += (_, id, benefitsChanged) => {
            if (benefitsChanged && id == tree.Id) PartySkillApi.Refresh();
        };
        ModSaveData.Loaded += PartySkillApi.Refresh;
    }
}
