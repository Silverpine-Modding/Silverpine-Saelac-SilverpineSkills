using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SilverpineSkills;

internal sealed class SkillRecord
{
    [JsonProperty(Required = Required.Always)]
    public int Xp;
    [JsonProperty(Required = Required.Always)]
    public List<string> Learned = new();
}

// Read all ranks for one action with a single player check and save lookup.
internal readonly struct SkillProgress
{
    private readonly SkillRecord record;
    private readonly SkillTree tree;
    internal readonly int Level;
    internal int Xp => record?.Xp ?? 0;
    internal int Points => SkillsApi.EarnedPoints(Level) - (record?.Learned.Count ?? 0);

    internal SkillProgress(SkillTree tree, SkillRecord record)
    {
        this.tree = tree;
        this.record = record;
        Level = SkillsApi.Level(record?.Xp ?? 0);
    }

    internal bool Owns(string id) => record != null && record.Learned.Contains(id);
    internal int Rank(string id)
    {
        if (!Owns(id)) return 0;
        return tree.ByPerkId[id].Prerequisites.Count == 0 ? SkillsApi.Rank(Level) : 1;
    }

    internal bool HasParents(Perk perk)
    {
        for (int i = 0; i < perk.Prerequisites.Count; i++)
            if (!Owns(perk.Prerequisites[i])) return false;
        return true;
    }

    internal Perk Dependent(string id)
    {
        if (record == null) return null;
        foreach (string learned in record.Learned)
        {
            var perk = tree.ByPerkId[learned];
            if (perk.Prerequisites.Contains(id)) return perk;
        }
        return null;
    }
}

/// <summary>Queries and awards for the active player. Call from the Unity main thread.</summary>
public static class SkillsApi
{
    public const int MaxLevel = 10;
    public static IReadOnlyList<string> SkillIds { get; } = Array.AsReadOnly(SkillTree.All.Select(tree => tree.Id).ToArray());
    /// <summary>Fires after XP or perk selection changes. The final argument flags a level or selection change.</summary>
    public static event Action<Player, string, bool> SkillChanged;
    private static Dictionary<string, SkillRecord> records = new();
    internal static int Epoch { get; private set; }
    internal static bool RestoreFailed { get; private set; }
    internal static bool Current(Player player) => player && player == Player.Instance && !SerializationManager.loadingSave
        && !(MainMenuUI.Instance && MainMenuUI.Instance.IsOpen());

    internal static SkillProgress Progress(Player player, SkillTree tree)
    {
        if (!Current(player)) return default;
        records.TryGetValue(tree.Id, out var record);
        return new SkillProgress(tree, record);
    }

    private static SkillProgress Progress(Player player, string skillId) =>
        skillId != null && SkillTree.ById.TryGetValue(skillId, out var tree) ? Progress(player, tree) : default;

    public static int GetLevel(Player player, string skillId) => Progress(player, skillId).Level;
    public static int GetExperience(Player player, string skillId) =>
        Current(player) && skillId != null ? Xp(skillId) : 0;
    public static IReadOnlyList<Perk> GetPerks(string skillId) =>
        skillId != null && SkillTree.ById.TryGetValue(skillId, out var tree) ? tree.Perks : Array.Empty<Perk>();
    public static IReadOnlyList<string> GetLearnedPerks(Player player, string skillId) =>
        Current(player) && skillId != null && records.TryGetValue(skillId, out var record) ? record.Learned.ToArray() : Array.Empty<string>();
    /// <summary>Compatibility query returning the most recently learned perk still owned.</summary>
    public static string GetSelectedPerk(Player player, string skillId) =>
        Current(player) && skillId != null && records.TryGetValue(skillId, out var record) ? record.Learned.LastOrDefault() : null;
    public static int GetPerkRank(Player player, string skillId, string perkId) => Progress(player, skillId).Rank(perkId);

    private static readonly int[] PointLevels = { 2, 4, 5, 7, 10 };
    internal static int EarnedPoints(int level)
    {
        int earned = 0;
        while (earned < PointLevels.Length && level >= PointLevels[earned]) earned++;
        return earned;
    }
    internal static int NextPointLevel(int level) => level >= MaxLevel ? 0 : PointLevels[EarnedPoints(level)];
    public static int GetAvailablePoints(Player player, string skillId) => Progress(player, skillId).Points;

    internal static int Threshold(int level) => 25 * level * (level - 1) / 2;
    private static int Xp(string id) => records.TryGetValue(id, out var record) ? record.Xp : 0;
    internal static int Level(int xp)
    {
        int level = 1;
        while (level < MaxLevel && xp >= Threshold(level + 1)) level++;
        return level;
    }
    internal static int Rank(int level) => level >= 10 ? 3 : level >= 5 ? 2 : level >= 2 ? 1 : 0;

    public static bool AwardExperience(Player player, string skillId, int amount)
    {
        if (RestoreFailed || !Current(player) || amount <= 0 || skillId == null || !SkillTree.ById.TryGetValue(skillId, out var tree)) return false;
        records.TryGetValue(skillId, out var record);
        int before = record?.Xp ?? 0;
        int after = (int)Math.Min(Threshold(MaxLevel), (long)before + amount);
        if (after == before) return false;
        if (record == null) records.Add(skillId, record = new SkillRecord());
        record.Xp = after;
        int level = Level(after);
        int previousLevel = Level(before);
        if (level != previousLevel)
        {
            string extra = EarnedPoints(level) > EarnedPoints(previousLevel) ? " — perk point earned." : "";
            if (UpperNotificationUI.Instance) UpperNotificationUI.Instance.OneOff($"{tree.Name} reached level {level}{extra}");
        }
        Notify(player, skillId, level != previousLevel);
        return true;
    }

    public static bool SelectPerk(Player player, string skillId, string perkId) => LearnPerk(player, skillId, perkId);

    public static bool LearnPerk(Player player, string skillId, string perkId)
    {
        var progress = Progress(player, skillId);
        if (RestoreFailed || perkId == null || progress.Points < 1) return false;
        var tree = SkillTree.ById[skillId];
        var record = records[skillId];
        if (!Plugin.Available(tree) || !tree.ByPerkId.TryGetValue(perkId, out var perk) || record.Learned.Contains(perkId) ||
            progress.Level < perk.RequiredLevel || !progress.HasParents(perk)) return false;
        record.Learned.Add(perkId);
        Notify(player, skillId, true);
        return true;
    }

    public static bool RefundPerk(Player player, string skillId, string perkId)
    {
        var progress = Progress(player, skillId);
        if (RestoreFailed || !progress.Owns(perkId)) return false;
        var tree = SkillTree.ById[skillId];
        var record = records[skillId];
        if (!Plugin.Available(tree) || progress.Dependent(perkId) != null) return false;
        record.Learned.Remove(perkId);
        Notify(player, skillId, true);
        return true;
    }

    private static void Notify(Player player, string id, bool benefitsChanged)
    {
        var handlers = SkillChanged;
        if (handlers == null) return;
        foreach (Action<Player, string, bool> handler in handlers.GetInvocationList())
            try { handler(player, id, benefitsChanged); }
            catch (Exception ex) { Plugin.Log.LogWarning($"Skill observer {handler.Method} failed: {ex}"); }
    }

    internal static string Capture() => JsonConvert.SerializeObject(records);
    internal static void Reset()
    {
        Epoch++;
        records = new();
        RestoreFailed = false;
    }

    // Modding Tools retains a rejected payload and skips Capture for this save.
    // Suspend writes until the entire migration and restore have succeeded.
    internal static string Migrate(int from, string payload)
    {
        RestoreFailed = true;
        if (from != 1) throw new InvalidDataException("Unsupported player skills save version.");
        var saved = JObject.Parse(payload);
        foreach (var entry in saved.Properties())
        {
            if (!(entry.Value is JObject record)) throw new InvalidDataException("Invalid player skill progression.");
            var old = (string)record["Perk"];
            record["Learned"] = old == null ? new JArray() : new JArray(old);
            record.Remove("Perk");
        }
        return saved.ToString(Formatting.None);
    }
    internal static void Restore(string payload)
    {
        RestoreFailed = true;
        var saved = JsonConvert.DeserializeObject<Dictionary<string, SkillRecord>>(payload);
        if (saved == null || saved.Any(pair => !ValidRecord(pair.Key, pair.Value)))
            throw new InvalidDataException("Invalid player skill progression.");
        records = saved;
        RestoreFailed = false;
    }

    private static bool ValidRecord(string id, SkillRecord record)
    {
        if (record == null || record.Xp < 0 || record.Learned == null) return false;
        if (!SkillTree.ById.TryGetValue(id, out var tree)) return true;
        int level = Level(record.Xp);
        if (record.Xp > Threshold(MaxLevel) || record.Learned.Count > EarnedPoints(level) ||
            record.Learned.Distinct().Count() != record.Learned.Count) return false;
        return record.Learned.All(key => key != null && tree.ByPerkId.TryGetValue(key, out var perk) &&
            level >= perk.RequiredLevel && perk.Prerequisites.All(record.Learned.Contains));
    }
}
