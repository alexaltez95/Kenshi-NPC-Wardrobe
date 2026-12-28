using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Meitou.Data;
using Meitou.Data.Fcs;

namespace NpcWardrobe;

public sealed class Assignment
{
    public string Npc { get; set; } = "";         // name or ID
    public string Mode { get; set; } = "slot";    // slot | replace | add
    public List<string> Clothing { get; set; } = new();
    public List<string> Weapons { get; set; } = new();
    public bool Enabled { get; set; } = true;

    // Name of the outfit this NPC follows, or empty. The gear above is then a copy of it, used if the outfit is missing.
    public string Outfit { get; set; } = "";

    // Chance of each quality grade by name (see Quality); empty = the game's own quality.
    public Dictionary<string, int> ClothingQuality { get; set; } = new();
    public Dictionary<string, int> WeaponQuality { get; set; } = new();

    // How often each piece is picked among those of its slot, by item; missing = DefaultWeight, 0 = never.
    public Dictionary<string, int> Weights { get; set; } = new();
    public const int DefaultWeight = 100;
    public int Weight(string item) => Math.Clamp(Weights.GetValueOrDefault(item, DefaultWeight), 0, 1000);

    public bool HasQuality() => ClothingQuality.Values.Any(v => v > 0) || WeaponQuality.Values.Any(v => v > 0);
    public bool IsEmpty() => Clothing.Count == 0 && Weapons.Count == 0 && !HasQuality();

    public Assignment Copy() => new()
    {
        Npc = Npc, Mode = Mode, Enabled = Enabled, Outfit = Outfit,
        Clothing = new(Clothing), Weapons = new(Weapons),
        ClothingQuality = new(ClothingQuality), WeaponQuality = new(WeaponQuality), Weights = new(Weights)
    };
}

public sealed class Config
{
    public List<Assignment> Assignments { get; set; } = new();
}

// A named set of gear. NPCs it is applied to follow it: they change when it does.
public sealed class Outfit
{
    public string Name { get; set; } = "";
    public string Mode { get; set; } = "slot";
    public List<string> Clothing { get; set; } = new();
    public List<string> Weapons { get; set; } = new();
    public Dictionary<string, int> ClothingQuality { get; set; } = new();
    public Dictionary<string, int> WeaponQuality { get; set; } = new();
    public Dictionary<string, int> Weights { get; set; } = new();

    public static Outfit From(string name, Assignment a) => new()
    {
        Name = name, Mode = a.Mode, Clothing = new(a.Clothing), Weapons = new(a.Weapons),
        ClothingQuality = new(a.ClothingQuality), WeaponQuality = new(a.WeaponQuality), Weights = new(a.Weights)
    };

    public bool IsNamed(string name) => string.Equals(Name, name.Trim(), StringComparison.OrdinalIgnoreCase);

    public bool SameAs(Outfit other) => JsonSerializer.Serialize(this) == JsonSerializer.Serialize(other);

    public void ApplyTo(Assignment a)
    {
        a.Outfit = Name;
        a.Mode = Mode;
        a.Clothing = new(Clothing);
        a.Weapons = new(Weapons);
        a.ClothingQuality = new(ClothingQuality);
        a.WeaponQuality = new(WeaponQuality);
        a.Weights = new(Weights);
    }

    // Brings assignments that follow an outfit up to date.
    public static void Update(IEnumerable<Assignment> assignments, List<Outfit> outfits)
    {
        foreach (var a in assignments.Where(a => a.Outfit != ""))
            outfits.Find(o => o.IsNamed(a.Outfit))?.ApplyTo(a);
    }
}

record Loadout(List<(string Item, int Chance)> Clothing, List<(string Item, int Chance)> Weapons)
{
    public static Loadout Of(FcsRecord npc)
    {
        // A weapon's chance is its third value, where 0 means always.
        return new(
            Gear.References(npc, "clothing").Select(r => (r.TargetStringId, r.Value1)).ToList(),
            Gear.References(npc, "weapons").Select(r => (r.TargetStringId, Gear.WeaponChance(r))).ToList());
    }
}

// How an assignment changes an NPC's gear. Used both to apply it and to preview it.
static class Gear
{
    const int Removed = int.MaxValue; // how a .mod marks a deleted reference

    // Body parts in the order they are listed. The numbers are the game's "slot" values.
    public static readonly (int Slot, string Name)[] Slots =
    {
        (3, "Head"), (4, "Eyes"), (11, "Neck"), (5, "Body armour"), (8, "Shirt"), (10, "Gloves"),
        (6, "Legs"), (9, "Boots"), (14, "Belt"), (12, "Back")
    };

    public static int Slot(GameRecord item) => item.GetInt("slot", 5); // the game treats a missing slot as body

    public static int WeaponChance(FcsReference r) => r.Value2 == 0 ? 100 : r.Value2;

    public static IReadOnlyList<FcsReference> References(FcsRecord npc, string list) =>
        npc.References.TryGetValue(list, out var refs) ? refs : Array.Empty<FcsReference>();

    // The references to set on the NPC, given its original record. Items that cannot be resolved are left out.
    public static List<(string List, FcsReference Change)> Changes(GameDatabase data, FcsRecord npc, Assignment a)
    {
        List<(GameRecord Item, int Weight)> Resolve(List<string> items, FcsRecordType type) => items
            .Select(x => (Found: Records.Find(data, x, type), Weight: a.Weight(x)))
            .Where(f => f.Found.Count == 1).Select(f => (f.Found[0], f.Weight)).ToList();

        var changes = new List<(string, FcsReference)>();
        var clothing = Resolve(a.Clothing, FcsRecordType.Armour);
        var weapons = Resolve(a.Weapons, FcsRecordType.Weapon);
        var mode = a.Mode.ToLowerInvariant();
        if (mode is not ("slot" or "replace" or "add")) return changes;

        if (clothing.Count > 0)
        {
            var slots = clothing.Select(c => Slot(c.Item)).ToHashSet();
            var chance = 100;
            foreach (var r in References(npc, "clothing"))
            {
                var item = data.Find(r.TargetStringId);
                bool sameSlot = item is not null && slots.Contains(Slot(item));
                if (mode == "replace" || (mode == "slot" && sameSlot))
                    changes.Add(("clothing", new(r.TargetStringId, Removed, Removed, Removed)));
                else if (mode == "add" && sameSlot)
                    chance = Math.Max(chance, r.Value1);
            }
            // Clothing is picked by relative chance, so the weights can be used as they are.
            foreach (var (item, weight) in clothing.Where(c => c.Weight > 0))
                changes.Add(("clothing", new(item.StringId, 1, Math.Max(1, chance * weight / 100), 0)));
        }

        if (weapons.Count > 0)
        {
            // Weapons are picked by absolute chance, in order, so the chances have to share 100: with 100 each,
            // the first one would always win. They are whole numbers, so 1% is the least. Value 1 puts them with the weapons carried on the back.
            int left = 100, total = weapons.Sum(w => w.Weight), count = weapons.Count(w => w.Weight > 0);
            if (mode == "add")
            {
                var rivals = References(npc, "weapons").Where(r => r.Value0 > 0 && r.Value1 != 0
                    && weapons.All(w => w.Item.StringId != r.TargetStringId)).ToList();
                int sum = Math.Max(100, rivals.Sum(WeaponChance)), own = rivals.Count * Assignment.DefaultWeight;
                foreach (var r in rivals)
                {
                    int chance = Math.Max(1, (int)(WeaponChance(r) * 100L * own / ((long)sum * Math.Max(1, own + total))));
                    changes.Add(("weapons", new(r.TargetStringId, r.Value0, r.Value1, chance)));
                }
                left = Math.Max(count, 100 * total / Math.Max(1, own + total));
            }
            else
            {
                foreach (var r in References(npc, "weapons"))
                    changes.Add(("weapons", new(r.TargetStringId, Removed, Removed, Removed)));
            }
            foreach (var (item, weight) in weapons.Where(w => w.Weight > 0))
            {
                count--; // each of the rest needs at least 1
                int chance = Math.Max(1, Math.Min(left * weight / total, left - count));
                changes.Add(("weapons", new(item.StringId, 1, 1, chance)));
                left -= chance;
                total -= weight;
            }
        }
        return changes;
    }

    // How likely the NPC is to get each piece with the assignment, in %. Its own remaining pieces are included.
    public static Dictionary<string, float> Chances(GameDatabase data, FcsRecord npc, Assignment a)
    {
        var record = new FcsRecord();
        foreach (var list in new[] { "clothing", "weapons" })
            foreach (var r in References(npc, list)) Set(record, list, r);
        foreach (var (list, c) in Changes(data, npc, a)) Set(record, list, c);

        var chances = new Dictionary<string, float>();
        var clothing = References(record, "clothing").Where(r => r.Value0 != Removed && r.Value0 != 0 && r.Value1 > 0)
            .Select(r => (Ref: r, Item: data.Find(r.TargetStringId))).Where(c => c.Item is { Type: FcsRecordType.Armour });
        foreach (var slot in clothing.GroupBy(c => Slot(c.Item!)))
            foreach (var (r, _) in slot)
                chances[r.TargetStringId] = r.Value1 * 100f / slot.Sum(c => c.Ref.Value1);

        // One roll out of 100 for the weapon on the hip and another for the one on the back.
        foreach (var place in References(record, "weapons").Where(r => r.Value0 != Removed && r.Value0 > 0).GroupBy(r => r.Value1 != 0))
        {
            float left = 100;
            foreach (var r in place)
            {
                chances[r.TargetStringId] = Math.Min(left, WeaponChance(r));
                left -= chances[r.TargetStringId];
            }
        }
        return chances;
    }

    // Changes a loaded NPC to its original gear plus the assignments. False when it already has that.
    public static bool Update(GameDatabase data, GameRecord npc, FcsRecord original, List<Assignment> assignments)
    {
        var change = new FcsRecord { StringId = npc.StringId, RecordType = npc.Type, Name = npc.Name, Flags = 1 }; // 1 = modifies
        var changes = new FcsRecord();
        foreach (var (list, c) in assignments.SelectMany(a => Changes(data, original, a))) Set(changes, list, c);

        foreach (var list in new[] { "clothing", "weapons" })
        {
            // The same rules the game merges a .mod with: a known target keeps its place, a new one goes last.
            var wanted = References(original, list).ToList();
            foreach (var c in References(changes, list))
            {
                int at = wanted.FindIndex(r => r.TargetStringId == c.TargetStringId);
                if (c.Value0 == Removed) { if (at >= 0) wanted.RemoveAt(at); }
                else if (at >= 0) wanted[at] = c;
                else wanted.Add(c);
            }

            var current = npc.GetReferences(list)
                .Select(r => new FcsReference(r.TargetStringId, r.Values.Value0, r.Values.Value1, r.Values.Value2)).ToList();
            if (current.SequenceEqual(wanted)) continue;
            // All out and in again, so the order is right too.
            change.References[list] = current
                .Select(r => new FcsReference(r.TargetStringId, Removed, Removed, Removed)).Concat(wanted).ToList();
        }
        if (change.References.Count == 0) return false;
        data.Change(change, "NpcWardrobe");
        return true;
    }

    // Leaves only the pieces to show among the alternatives of each slot the assignment fills.
    public static void KeepOnly(GameDatabase data, FcsRecord npc, Assignment a, IReadOnlyCollection<string> shown)
    {
        var slots = a.Clothing.Select(data.Find).OfType<GameRecord>().Select(Slot).ToHashSet();
        foreach (var r in References(npc, "clothing").ToList())
            if (!shown.Contains(r.TargetStringId) && data.Find(r.TargetStringId) is { } item && slots.Contains(Slot(item)))
                Set(npc, "clothing", new(r.TargetStringId, Removed, Removed, Removed));

        if (a.Weapons.Count == 0) return;
        foreach (var r in References(npc, "weapons").ToList())
            Set(npc, "weapons", shown.Contains(r.TargetStringId)
                ? new(r.TargetStringId, r.Value0, r.Value1, 100)
                : new(r.TargetStringId, Removed, Removed, Removed));
    }

    public static void Set(FcsRecord record, string list, FcsReference change)
    {
        if (!record.References.TryGetValue(list, out var refs))
            record.References[list] = refs = new List<FcsReference>();
        refs.RemoveAll(r => r.TargetStringId == change.TargetStringId);
        refs.Add(change);
    }
}

static class Records
{
    // Match by ID first, then by name.
    public static List<GameRecord> Find(GameDatabase data, string text, FcsRecordType type)
    {
        if (data.Find(text) is { } record && record.Type == type) return new() { record };
        return data.OfType(type).Where(r => string.Equals(
            r.Name.Trim(), text.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
    }
}

// The files live outside the save games, so they apply to all of them.
static class Store
{
    public static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Meitou", "NpcWardrobe");

    static string FilePath => Path.Combine(Folder, "assignments.json");
    static string OutfitsPath => Path.Combine(Folder, "outfits.json");

    static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping // keeps apostrophes readable
    };

    public static void Write(string file, string text)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, file), text, new UTF8Encoding(true));
    }

    public static Config Load()
    {
        Directory.CreateDirectory(Folder);
        if (!File.Exists(FilePath)) Save(ImportOldFile());
        var config = JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath), Options) ?? new();
        try { Outfit.Update(config.Assignments, LoadOutfits()); }
        catch (JsonException) { } // the window reports it; the NPCs keep the copy of their outfit
        return config;
    }

    public static void Save(Config config) => Save(FilePath, config);

    public static List<Outfit> LoadOutfits() => File.Exists(OutfitsPath)
        ? JsonSerializer.Deserialize<List<Outfit>>(File.ReadAllText(OutfitsPath), Options) ?? new()
        : new();

    public static void SaveOutfits(List<Outfit> outfits) => Save(OutfitsPath, outfits);

    static void Save<T>(string path, T content)
    {
        Directory.CreateDirectory(Folder);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(content, Options));
        File.Move(temp, path, true);
    }

    // One-time import of the v0.2 file (Spanish keys). The old file is left as is.
    static Config ImportOldFile()
    {
        var config = new Config();
        var old = Path.Combine(Folder, "asignaciones.json");
        if (!File.Exists(old)) return config;

        using var doc = JsonDocument.Parse(File.ReadAllText(old), new JsonDocumentOptions
            { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        if (!doc.RootElement.TryGetProperty("asignaciones", out var entries)) return config;

        foreach (var e in entries.EnumerateArray())
        {
            string Text(string key, string fallback) =>
                e.TryGetProperty(key, out var v) ? v.GetString() ?? fallback : fallback;
            List<string> Strings(string key) => e.TryGetProperty(key, out var v)
                ? v.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x != "").ToList()
                : new();

            config.Assignments.Add(new Assignment
            {
                Npc = Text("npc", ""),
                Mode = Text("modo", "slot") switch
                    { "reemplazar" => "replace", "agregar" => "add", _ => "slot" },
                Clothing = Strings("ropa"),
                Weapons = Strings("armas"),
                Enabled = !e.TryGetProperty("activo", out var on) || on.GetBoolean()
            });
        }
        return config;
    }
}
