using System.Text;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Game.Host.Input;
using Meitou.Modding;
using Meitou.Simulation;

namespace NpcWardrobe;

public sealed class NpcWardrobeMod : IMod, IModDataPhase
{
    readonly StringBuilder report = new();

    // Each edited NPC as it was before this mod touched it.
    readonly Dictionary<string, FcsRecord> originals = new();

    // Assignments with quality chances, by NPC ID. Replaced as a whole, never changed: a running world still reads the old one.
    IReadOnlyDictionary<string, Assignment> qualities = new Dictionary<string, Assignment>();

    public void EditData(ModDataContext data) { }

    public void EditLateData(ModDataContext data)
    {
        try
        {
            Store.BackUpOnce();
            Export(data.Data);
            report.AppendLine("Profile: " + Store.Active);
            LoadPatches(data);
            foreach (var a in Patches.Effective(data.Data, Store.Load()))
                Apply(data, a);
        }
        catch (Exception e)
        {
            report.AppendLine("ERROR: " + e);
        }
        Store.Write("report.txt", report.ToString());
    }

    // Without patches, the user's own assignments still work.
    void LoadPatches(ModDataContext data)
    {
        try { Patches.Load(data.Data, data.Name, line => report.AppendLine(line)); }
        catch (Exception e) { report.AppendLine("ERROR: cannot look for patches. " + e); }
    }

    public void Initialize(ModContext c)
    {
        // The game builds its systems again for every world (new game, load, import), before any NPC of it is made.
        // That is when changes saved since the game started are applied.
        c.AddSystem("quality", ctx =>
        {
            Refresh(ctx.Data.Db, c.Log);
            return new QualitySystem(ctx.Data, c.RngPurpose, qualities);
        }, SystemAnchor.End);

        var window = new WardrobeWindow(c.Data, originals,
            new NpcPreview(c.Data, c.Population.Appearances, c.Harmony, originals, c.Log), c.Log);
        c.AddUi(window);
        var keys = Binding.TryParse("N", out var n) ? new[] { n } : Array.Empty<Binding>();
        var toggle = c.AddKeyAction("toggle", "NPC In Game Editor: open or close",
            _ => window.IsOpen = !window.IsOpen, keys);
        TitleMenu.Start(window, toggle, c.Harmony, c.Log);

        c.Log($"NpcWardrobe: {originals.Count} NPCs edited, profile \"{Store.Active}\". Folder: {Store.Folder}");
    }

    // Brings the game data in line with the assignments file. Meitou does not officially support changing records after
    // the game has started, so only NPCs whose assignment changed are touched, and a restart always gives the same result.
    void Refresh(GameDatabase data, Action<string> log)
    {
        try
        {
            var assignments = new Dictionary<string, List<Assignment>>();
            foreach (var a in Patches.Effective(data, Store.Load()))
            {
                var found = Records.Find(data, a.Npc, FcsRecordType.Character);
                if (found.Count != 1) continue;
                if (!assignments.TryGetValue(found[0].StringId, out var list))
                    assignments[found[0].StringId] = list = new();
                list.Add(a);
            }
            qualities = assignments.Where(e => e.Value.Any(a => a.HasQuality()))
                .ToDictionary(e => e.Key, e => e.Value.Last(a => a.HasQuality()));

            int changed = 0;
            // NPCs edited before and no longer assigned are included, to get their original gear back.
            foreach (var id in originals.Keys.Union(assignments.Keys).ToList())
            {
                if (data.Find(id) is not { } npc) continue;
                if (!originals.TryGetValue(id, out var original)) originals[id] = original = npc.ToFcsRecord();
                if (Gear.Update(data, npc, original, assignments.GetValueOrDefault(id) ?? new())) changed++;
            }
            if (changed > 0) log($"NpcWardrobe: {changed} NPCs updated without a restart");
            WriteVerification(data);
        }
        catch (Exception e)
        {
            log("NpcWardrobe: could not apply the saved changes, restart the game to apply them. " + e);
        }
    }

    // Shows how each edited NPC ended up.
    void WriteVerification(GameDatabase db)
    {
        var text = new StringBuilder($"Profile: {Store.Active}\n");
        foreach (var id in originals.Keys)
        {
            var npc = db.Find(id);
            if (npc is null) continue;
            text.AppendLine($"# {npc.Name} [{id}]");
            foreach (var list in new[] { "clothing", "weapons" })
                foreach (var r in npc.GetReferences(list))
                    text.AppendLine($"  {list}: {db.Find(r.TargetStringId)?.Name ?? r.TargetStringId} (chance {(list == "clothing" ? r.Values.Value1 : r.Values.Value2 == 0 ? 100 : r.Values.Value2)})");
        }
        Store.Write("verification.txt", text.ToString());
    }

    GameRecord? Resolve(GameDatabase data, string text, FcsRecordType type)
    {
        var found = Records.Find(data, text, type);
        if (found.Count == 1) return found[0];
        report.AppendLine(found.Count == 0
            ? $"NOT FOUND ({type}): {text}"
            : $"DUPLICATE NAME ({type}) '{text}', use one of these IDs: {string.Join(", ", found.Select(r => r.StringId))}");
        return null;
    }

    void Apply(ModDataContext data, Assignment a)
    {
        var npc = Resolve(data.Data, a.Npc, FcsRecordType.Character);
        if (npc is null) return;

        var clothing = a.Clothing.Select(x => Resolve(data.Data, x, FcsRecordType.Armour)).OfType<GameRecord>().ToList();
        var weapons = a.Weapons.Select(x => Resolve(data.Data, x, FcsRecordType.Weapon)).OfType<GameRecord>().ToList();
        if (a.HasQuality())
            report.AppendLine($"OK: {npc.Name} [{npc.StringId}] quality set");
        if (clothing.Count == 0 && weapons.Count == 0) return;

        var mode = a.Mode.ToLowerInvariant();
        if (mode is not ("slot" or "replace" or "add"))
        {
            report.AppendLine($"UNKNOWN MODE: {a.Mode} ({npc.Name})");
            return;
        }

        var original = npc.ToFcsRecord();
        originals.TryAdd(npc.StringId, original);
        var record = data.Edit(npc.StringId);
        foreach (var (list, change) in Gear.Changes(data.Data, original, a))
            Gear.Set(record, list, change);

        report.AppendLine($"OK: {npc.Name} [{npc.StringId}] mode {mode}, {clothing.Count} clothing, {weapons.Count} weapons");
    }

    static string Csv(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";

    static void Export(GameDatabase data)
    {
        var npcs = new StringBuilder("name,unique,id,source_mod,factions\n");
        var factions = new Factions(data);
        foreach (var r in data.OfType(FcsRecordType.Character).OrderBy(r => r.Name))
            npcs.AppendLine($"{Csv(r.Name)},{(r.GetBool("unique", false) ? "yes" : "no")},{Csv(r.StringId)},{Csv(r.DefinedBy)},{Csv(string.Join("; ", factions.Of(r).Select(f => factions.Names[f])))}");

        var gear = new StringBuilder("name,type,slot,id,source_mod\n");
        var types = new[] { FcsRecordType.Armour, FcsRecordType.Weapon, FcsRecordType.Crossbow, FcsRecordType.Container };
        foreach (var r in types.SelectMany(t => data.OfType(t)).OrderBy(r => r.Name))
            gear.AppendLine($"{Csv(r.Name)},{r.Type},{r.GetInt("slot", -1)},{Csv(r.StringId)},{Csv(r.DefinedBy)}");

        Store.Write("npcs.csv", npcs.ToString());
        Store.Write("gear.csv", gear.ToString());
    }
}
