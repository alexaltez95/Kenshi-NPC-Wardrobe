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
    readonly List<string> edited = new();
    GameDatabase? db;

    // Each edited NPC as it was before this mod touched it.
    readonly Dictionary<string, FcsRecord> originals = new();

    // Assignments with quality chances, by NPC ID.
    readonly Dictionary<string, Assignment> qualities = new();

    public void EditData(ModDataContext data) { }

    public void EditLateData(ModDataContext data)
    {
        db = data.Data;
        try
        {
            Export(data.Data);
            foreach (var a in Store.Load().Assignments.Where(a => a.Enabled))
                Apply(data, a);
        }
        catch (Exception e)
        {
            report.AppendLine("ERROR: " + e);
        }
        Store.Write("report.txt", report.ToString());
    }

    public void Initialize(ModContext c)
    {
        WriteVerification();

        if (qualities.Count > 0)
            c.AddSystem("quality", ctx => new QualitySystem(ctx.Data, c.RngPurpose, qualities), SystemAnchor.End);

        var window = new WardrobeWindow(c.Data, originals,
            new NpcPreview(c.Data, c.Population.Appearances, c.Harmony, originals, c.Log), c.Log);
        c.AddUi(window);
        var keys = Binding.TryParse("N", out var n) ? new[] { n } : Array.Empty<Binding>();
        c.AddKeyAction("toggle", "NPC Wardrobe: open or close",
            _ => window.IsOpen = !window.IsOpen, keys);

        c.Log($"NpcWardrobe: {edited.Count} NPCs edited. Folder: {Store.Folder}");
    }

    // Runs after all data is merged: shows how each edited NPC ended up.
    void WriteVerification()
    {
        var text = new StringBuilder();
        foreach (var id in edited)
        {
            var npc = db!.Find(id);
            if (npc is null) continue;
            text.AppendLine($"# {npc.Name} [{id}]");
            foreach (var list in new[] { "clothing", "weapons" })
                foreach (var r in npc.GetReferences(list))
                    text.AppendLine($"  {list}: {db.Find(r.TargetStringId)?.Name ?? r.TargetStringId} (chance {r.Values.Value1})");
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
        {
            qualities[npc.StringId] = a;
            report.AppendLine($"OK: {npc.Name} [{npc.StringId}] quality set");
        }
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

        edited.Add(npc.StringId);
        report.AppendLine($"OK: {npc.Name} [{npc.StringId}] mode {mode}, {clothing.Count} clothing, {weapons.Count} weapons");
    }

    static string Csv(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";

    static void Export(GameDatabase data)
    {
        var npcs = new StringBuilder("name,unique,id,source_mod\n");
        foreach (var r in data.OfType(FcsRecordType.Character).OrderBy(r => r.Name))
            npcs.AppendLine($"{Csv(r.Name)},{(r.GetBool("unique", false) ? "yes" : "no")},{Csv(r.StringId)},{Csv(r.DefinedBy)}");

        var gear = new StringBuilder("name,type,slot,id,source_mod\n");
        var types = new[] { FcsRecordType.Armour, FcsRecordType.Weapon, FcsRecordType.Crossbow, FcsRecordType.Container };
        foreach (var r in types.SelectMany(t => data.OfType(t)).OrderBy(r => r.Name))
            gear.AppendLine($"{Csv(r.Name)},{r.Type},{r.GetInt("slot", -1)},{Csv(r.StringId)},{Csv(r.DefinedBy)}");

        Store.Write("npcs.csv", npcs.ToString());
        Store.Write("gear.csv", gear.ToString());
    }
}
