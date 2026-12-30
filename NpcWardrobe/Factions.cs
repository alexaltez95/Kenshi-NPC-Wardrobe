using Meitou.Data;
using Meitou.Data.Fcs;

namespace NpcWardrobe;

// Which factions each NPC appears with in the game.
//
// The game gives a character the faction of the squad it spawns in: the squad's own, or else that of the town or faction
// that lists the squad. The faction written in the NPC's record does not count for that, so here it is only used
// for NPCs that are in no such squad.
sealed class Factions
{
    static readonly string[] Members = { "leader", "squad", "squad2", "choosefrom list" };
    static readonly string[] SquadsMade = { "slaves", "prisoners", "housemates" }; // by another squad, for its own faction
    static readonly string[] FactionSquads =
        { "squads", "squad default", "special squads", "residents", "bar squads", "default resident" };
    static readonly string[] TownSquads = { "residents", "bar squads", "roaming squads", "default resident" };

    // In alphabetical order; the last one is for NPCs without a faction.
    public string[] Names { get; }

    readonly Dictionary<string, int[]> byNpc = new();
    readonly int[] none;

    // Positions in Names, the main one first. Never empty.
    public int[] Of(GameRecord npc) => byNpc.GetValueOrDefault(npc.StringId, none);

    public Factions(GameDatabase data)
    {
        var factions = data.OfType(FcsRecordType.Faction)
            .OrderBy(Name, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.StringId, StringComparer.Ordinal).ToList();
        var repeated = factions.GroupBy(Name).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        Names = factions.Select(f => repeated.Contains(Name(f)) ? $"{Name(f)}  [{f.StringId}]" : Name(f)).Append("No faction").ToArray();
        none = new[] { factions.Count };
        var index = factions.Select((f, i) => (f.StringId, i)).ToDictionary(f => f.StringId, f => f.i);

        int? Own(GameRecord record)
        {
            foreach (var r in record.GetReferences("faction"))
                if (index.TryGetValue(r.TargetStringId, out int i)) return i;
            return null;
        }

        var squads = data.OfType(FcsRecordType.SquadTemplate).Concat(data.OfType(FcsRecordType.UniqueSquadTemplate))
            .ToDictionary(s => s.StringId, s => (Record: s, Own: Own(s), Factions: new HashSet<int>()));

        // A squad with a faction of its own keeps it, whoever uses it. One without can end up with several.
        void Use(string squad, int faction)
        {
            if (!squads.TryGetValue(squad, out var s) || (s.Own ?? faction) != faction || !s.Factions.Add(faction)) return;
            foreach (var r in SquadsMade.SelectMany(s.Record.GetReferences)) Use(r.TargetStringId, faction);
        }
        void UseLists(GameRecord record, string[] lists, int faction)
        {
            foreach (var r in lists.SelectMany(record.GetReferences)) Use(r.TargetStringId, faction);
        }

        var uses = new Dictionary<string, Dictionary<int, int>>(); // NPC -> faction -> in how many squads
        void Count(string npc, int faction)
        {
            if (!uses.TryGetValue(npc, out var counts)) uses[npc] = counts = new();
            counts[faction] = counts.GetValueOrDefault(faction) + 1;
        }

        foreach (var (id, squad) in squads)
            if (squad.Own is { } own) Use(id, own);
        foreach (var town in data.OfType(FcsRecordType.Town))
            if (Own(town) is { } owner) UseLists(town, TownSquads, owner);
        for (int i = 0; i < factions.Count; i++)
        {
            UseLists(factions[i], FactionSquads, i);
            foreach (var r in factions[i].GetReferences("campaigns"))
            {
                if (data.Find(r.TargetStringId) is not { } campaign) continue;
                UseLists(campaign, new[] { "squads to use" }, i);
                foreach (var leader in campaign.GetReferences("special leader")) Count(leader.TargetStringId, i);
            }
        }

        foreach (var squad in squads.Values)
            foreach (var npc in Members.SelectMany(squad.Record.GetReferences).Select(r => r.TargetStringId).Distinct())
                foreach (int faction in squad.Factions) Count(npc, faction);

        foreach (var npc in data.OfType(FcsRecordType.Character))
        {
            int? own = Own(npc);
            if (uses.TryGetValue(npc.StringId, out var counts))
                byNpc[npc.StringId] = counts.OrderByDescending(c => c.Key == own).ThenByDescending(c => c.Value).ThenBy(c => c.Key)
                    .Select(c => c.Key).ToArray();
            else if (own is { } declared) byNpc[npc.StringId] = new[] { declared };
        }
    }

    static string Name(GameRecord faction) => faction.Name.Trim() is { Length: > 0 } name ? name : faction.StringId;
}
