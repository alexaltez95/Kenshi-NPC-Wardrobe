using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;
using Meitou.Simulation.Trading;

namespace NpcWardrobe;

// The six quality grades of the game, worst to best, and the chances an assignment gives each of them.
static class Quality
{
    public static readonly string[] ClothingGrades = { "Prototype", "Shoddy", "Standard", "High", "Specialist", "Masterwork" };
    public static readonly string[] WeaponGrades = { "Rusted", "Refitted", "Catun", "Mk", "Edge", "Meitou" };

    public static int Chance(Dictionary<string, int> chances, string grade) =>
        Math.Max(0, chances.GetValueOrDefault(grade));

    public static int Total(Dictionary<string, int> chances, string[] grades) => grades.Sum(g => Chance(chances, g));

    // The grade for a roll from 0 to 1; null when no chance is set. Chances that do not add up to 100 are scaled.
    public static int? Pick(Dictionary<string, int> chances, string[] grades, float roll)
    {
        float left = roll * Total(chances, grades);
        int? last = null;
        for (int i = 0; i < grades.Length; i++)
        {
            int chance = Chance(chances, grades[i]);
            if (chance == 0) continue;
            last = i;
            if (left < chance) return i;
            left -= chance;
        }
        return last;
    }

    // The chance of each weapon grade the game itself gives an NPC, adding up to 1. It comes from the NPC's own
    // manufacturers ("weapon level") and their models, so it also applies to weapons assigned without a quality.
    public static float[] OwnWeaponChances(GameDatabase data, GameRecord npc)
    {
        var chances = new float[WeaponGrades.Length];
        var levels = npc.GetReferences("weapon level");
        // A weight of 0 counts as 100. An NPC without manufacturers uses "Ancient".
        var makers = (levels.Count == 0
                ? new[] { (Record: data.Find("917-gamedata.base"), Weight: 100) }
                : levels.Select(r => (Record: data.Find(r.TargetStringId), Weight: Weight(r.Values.Value0))))
            .Where(m => m.Record is not null && m.Weight > 0).ToList();
        foreach (var (maker, weight) in makers)
        {
            float share = weight / (float)makers.Sum(m => m.Weight);
            var models = maker!.GetReferences("weapon models")
                .Where(r => data.Find(r.TargetStringId) is not null)
                .Select(r => (Level: r.Values.Value0, Weight: Weight(r.Values.Value1))).Where(m => m.Weight > 0).ToList();
            if (models.Count == 0) models.Add((0, 100));
            foreach (var model in models)
            {
                int level = model.Level != 0 ? model.Level : CharacterGenerator.FallbackWeaponMaker(data, maker).Level;
                chances[ShopQuality.WeaponGrade(level)] += share * model.Weight / models.Sum(m => m.Weight);
            }
        }
        return chances;

        static int Weight(int value) => value == 0 ? 100 : value;
    }
}

// Rolls the quality of what assigned NPCs wear when they spawn. The game's records only hold one grade
// and the chance of the next one, so a full set of chances has to be applied to the character itself.
//
// The game reports each item of a new character as it is made (Created), but that is no place to change the character,
// so it waits for the start of the next tick (Inputs). ICharacterSpawnObserver would be the natural hook, but the game
// (seen in 0.56) skips it for characters made in the current tick, which is all of them.
sealed class QualitySystem(PopulationData data, RngPurpose purpose, IReadOnlyDictionary<string, Assignment> assignments)
    : IItemCreatedObserver
{
    // Every weapon model the game's manufacturers make, by quality grade.
    readonly ILookup<int, WeaponGradeInfo> models = (
        from maker in data.Db.OfType(FcsRecordType.WeaponManufacturer).OrderBy(r => r.StringId, StringComparer.Ordinal)
        from model in maker.GetReferences("weapon models")
        where model.Values.Value0 != 0 && data.Db.Find(model.TargetStringId) is not null
        select new WeaponGradeInfo(maker.StringId, model.TargetStringId,
            (int)(model.Values.Value0 + maker.GetFloat("overall level", 0))))
        .ToLookup(m => ShopQuality.WeaponGrade(m.Level));

    readonly List<CharacterId> spawned = new(); // assigned NPCs whose gear is still to be rolled

    public void Created(World world, in ItemCreated created)
    {
        if (created.Kind != ItemCreatedKind.SpawnEquipment || spawned.Contains(created.Character)) return;
        if (world.Characters.TryResolveNext(created.Character, out int slot)
            && world.Characters.Cold(slot) is { } character && assignments.ContainsKey(character.RecordId))
            spawned.Add(created.Character);
    }

    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        foreach (var id in spawned) Roll(world, id);
        spawned.Clear();
    }

    void Roll(World world, CharacterId id)
    {
        if (!world.Characters.TryResolveNext(id, out int slot)
            || world.Characters.Cold(slot) is not { Inventory: { } inventory } character
            || !assignments.TryGetValue(character.RecordId, out var assignment)) return;

        ulong entity = Rng.Key(id), counter = Rng.StableHash(character.RecordId);
        bool changed = false;
        foreach (var item in inventory.Items)
        {
            if (item.Section == "main") continue; // carried, not worn
            float roll = Rng.Float(Rng.Hash(world.Seed, entity, purpose, counter++));
            float modelRoll = Rng.Float(Rng.Hash(world.Seed, entity, purpose, counter++));
            changed |= Apply(item, assignment, roll, modelRoll);
        }
        if (changed) CharacterRefresh.Refresh(data, character, CharacterRefreshKind.Equipment);
    }

    internal bool Apply(ItemInstance item, Assignment assignment, float roll, float modelRoll)
    {
        if (item.Type == FcsRecordType.Armour)
        {
            if (Quality.Pick(assignment.ClothingQuality, Quality.ClothingGrades, roll) is not { } grade) return false;
            // The game sets both when it makes clothing.
            item.Quality = item.Level = CharacterGenerator.QualityOfGrade(grade);
            return true;
        }
        if (item.Type == FcsRecordType.Weapon)
        {
            if (Quality.Pick(assignment.WeaponQuality, Quality.WeaponGrades, roll) is not { } grade) return false;
            // The same manufacturer if it makes that grade, else the weapons a player can craft, else any.
            var options = models[grade].Where(m => m.ManufacturerId == item.CompanyId).ToList();
            if (options.Count == 0) options = models[grade].Where(m => m.ManufacturerId == "PLAYER_WEAPONS").ToList();
            if (options.Count == 0) options = models[grade].ToList();
            if (options.Count == 0) return false;
            return WeaponGrades.Apply(item, options[Math.Min((int)(modelRoll * options.Count), options.Count - 1)]);
        }
        return false;
    }
}
