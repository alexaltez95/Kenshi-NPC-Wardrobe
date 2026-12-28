using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Game.Ui;

namespace NpcWardrobe;

// State and actions of the editor window. WardrobeWindow.Layout.cs draws it.
sealed partial class WardrobeWindow : IUiExtension
{
    const int PageSize = 100; // rows drawn at once

    // Names of the armour "class" and "material type" values, by index.
    static readonly string[] ClassNames = { "Clothing", "Light", "Medium", "Heavy" };
    static readonly string[] MaterialNames = { "Cloth", "Leather", "Chain", "Metal plate" };

    // Weapon types offered, by index, with their "skill category" value. Everything else
    // (unarmed, bows, turrets, creature attacks) goes under "Other".
    static readonly string[] WeaponTypeNames =
        { "Katanas", "Sabres", "Hackers", "Heavy weapons", "Blunt", "Polearms", "Other" };
    static readonly int[] WeaponCategories = { 0, 1, 4, 3, 2, 8 };

    readonly GameDatabase data;
    readonly Action<string> log;
    readonly IReadOnlyDictionary<string, FcsRecord> originals;
    readonly NpcPreview preview;
    PreviewView closeUp = PreviewView.Upper;
    const float DegreesPerPixel = 0.6f;
    float dragged; // part of a degree left over from the last drag
    readonly List<GameRecord> npcs, armour, weapons;

    // Unsaved edits, kept per NPC while the game is open.
    readonly Dictionary<string, Assignment> drafts = new();
    Config config = new();
    readonly Dictionary<string, Assignment> saved = new(); // by NPC ID

    public bool IsOpen;
    string npcFilter = "", itemFilter = "", status = "";
    GameRecord? selected;
    enum LeftPanel { Npcs, Clothing, Weapons, Quality, Outfits }
    LeftPanel panel; // what the first column shows
    bool onlyModified;

    // Saved outfits, by name. The open one shows its contents in the list.
    List<Outfit> outfits = new();
    string outfitName = "", outfitFilter = "", openOutfit = "";
    bool choosingOutfit; // the list of outfits above the assignment is open

    // Which assigned piece the preview wears, per NPC and group (see GroupOf); null = none. Not saved.
    readonly Dictionary<(string Npc, string Group), string?> choices = new();
    string? npcMod, itemMod; // null = all mods
    int? typeFilter, materialFilter; // null = all
    enum ItemList { None, Mod, Type, Material }
    ItemList choosing; // which item filter list is open
    bool choosingNpcMod;

    // Folded sections of the item picker: body parts for clothing, types for weapons.
    readonly HashSet<(LeftPanel Panel, int Section)> folded = new();
    int? jumpTo; // section whose page to show, after folding or unfolding it
    int npcPage, itemPage;
    string centeredStyle = "", npcMods = "", itemMods = "", setNpcMod = "", setItemMod = "",
        npcPaging = "", itemPaging = "", itemTypes = "", armourMaterials = "", setType = "", setMaterial = "";

    string panelStyle = "", sectionStyle = "", foldSection = "", foldAll = "",
        pictureStyle = "", clearFilter = "", drag = "", turn = "",
         rowStyle = "", buttonStyle = "", textStyle = "";
    string filterNpcs = "", filterItems = "", selectNpc = "", close = "", cycleMode = "",
        toggle = "", addClothing = "", addWeapon = "", cancel = "", cycleView = "", showModified = "", editQuality = "", setQuality = "", clearQuality = "",
        wear = "", pick = "", remove = "", save = "";
    string editOutfits = "", nameOutfit = "", filterOutfits = "", saveOutfit = "", showOutfit = "", applyOutfit = "", deleteOutfit = "",
        chooseOutfit = "", saveAll = "";

    public string Id => "npcwardrobe.window";
    public int ApiVersion => 1;

    public WardrobeWindow(GameDatabase data, IReadOnlyDictionary<string, FcsRecord> originals,
        NpcPreview preview, Action<string> log)
    {
        this.originals = originals;
        this.preview = preview;
        this.data = data;
        this.log = log;
        npcs = Sorted(FcsRecordType.Character);
        armour = Sorted(FcsRecordType.Armour);
        weapons = Sorted(FcsRecordType.Weapon);
        Reload();
        ChangeOutfits(list => false);
    }

    List<GameRecord> Sorted(FcsRecordType type) => data.OfType(type)
        .Where(r => r.Name.Trim().Length > 0)
        .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();

    void Reload()
    {
        try
        {
            config = Store.Load();
            saved.Clear();
            foreach (var a in config.Assignments)
            {
                var found = Records.Find(data, a.Npc, FcsRecordType.Character);
                if (found.Count == 1) saved[found[0].StringId] = WithIds(a);
            }
        }
        catch (Exception e)
        {
            status = "Cannot read assignments.json (see log)";
            log("NpcWardrobe: " + e);
        }
    }

    // Hand-written assignments can use names; the window works with IDs.
    Assignment WithIds(Assignment assignment)
    {
        List<string> Ids(List<string> items, FcsRecordType type) => items.Select(x =>
            data.Find(x) is null && Records.Find(data, x, type) is { Count: 1 } found ? found[0].StringId : x).ToList();
        var copy = assignment.Copy();
        copy.Clothing = Ids(copy.Clothing, FcsRecordType.Armour);
        copy.Weapons = Ids(copy.Weapons, FcsRecordType.Weapon);
        return copy;
    }

    // The assignment to show for an NPC: the unsaved one if there is one.
    Assignment Current(string id) =>
        drafts.TryGetValue(id, out var d) ? d : saved.TryGetValue(id, out var s) ? s : new Assignment();

    bool IsModified(string id) => saved.ContainsKey(id) || drafts.TryGetValue(id, out var d) && !d.IsEmpty();

    // Pieces that compete for the same place: one body part, or all the weapons.
    string GroupOf(string item) => data.Find(item) is { Type: FcsRecordType.Armour } r ? "slot" + Gear.Slot(r) : "weapon";

    // The piece of a group the preview wears: the chosen one, or the first.
    string? Worn(string npc, string group, IEnumerable<string> items)
    {
        var list = items.ToList();
        if (choices.TryGetValue((npc, group), out var choice) && (choice is null || list.Contains(choice))) return choice;
        return list.FirstOrDefault();
    }

    Assignment Draft(string id)
    {
        if (!drafts.TryGetValue(id, out var draft))
            drafts[id] = draft = saved.TryGetValue(id, out var a) ? a.Copy() : new Assignment { Npc = id };
        return draft;
    }

    void Save(params string[] ids)
    {
        try
        {
            config = Store.Load(); // re-read so manual edits are not lost
            foreach (var id in ids)
            {
                var draft = Draft(id).Copy();
                var index = config.Assignments.FindIndex(a =>
                {
                    var found = Records.Find(data, a.Npc, FcsRecordType.Character);
                    return found.Count == 1 && found[0].StringId == id;
                });
                if (index >= 0) config.Assignments.RemoveAt(index);
                if (!draft.IsEmpty()) config.Assignments.Insert(index >= 0 ? index : config.Assignments.Count, draft);
            }
            Store.Save(config);
            foreach (var id in ids) drafts.Remove(id);
            Reload();
            status = (ids.Length > 1 ? $"Saved {ids.Length} NPCs." : "Saved.") + " Now IMPORT your save, no restart needed (loading is not enough).";
        }
        catch (Exception e)
        {
            status = "Save failed (see log)";
            log("NpcWardrobe: " + e);
        }
    }

    // How many saved NPCs follow an outfit.
    int Followers(Outfit outfit) => saved.Values.Count(a => outfit.IsNamed(a.Outfit));

    // Reads the outfits again, so manual edits are not lost, and saves them if the change returns true.
    // NPCs that follow an outfit get its new gear, or keep the last one on their own if it is gone.
    bool ChangeOutfits(Func<List<Outfit>, bool> change)
    {
        try
        {
            var list = Store.LoadOutfits();
            if (change(list))
            {
                config = Store.Load(); // with the outfits as they were
                Release(config.Assignments, list);
                Outfit.Update(config.Assignments, list);
                Store.Save(config);
                Store.SaveOutfits(list);
                Release(drafts.Values, list);
                Outfit.Update(drafts.Values, list);
                Reload();
            }
            outfits = list.OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase).ToList();
            return true;
        }
        catch (Exception e)
        {
            status = "Cannot read or save outfits.json (see log)";
            log("NpcWardrobe: " + e);
            return false;
        }
    }

    static void Release(IEnumerable<Assignment> assignments, List<Outfit> outfits)
    {
        foreach (var a in assignments.Where(a => !outfits.Any(o => o.IsNamed(a.Outfit)))) a.Outfit = "";
    }

    // True on the second click, while the question that the first one asked is still shown.
    bool Confirmed(string question)
    {
        if (status == question) return true;
        status = question;
        return false;
    }

    void SaveOutfit()
    {
        if (selected is null) return;
        var draft = Current(selected.StringId);
        var name = outfitName.Trim();
        if (draft.IsEmpty()) status = "Nothing to save: add clothing, weapons or a quality first.";
        else if (name == "") status = "Type a name for the outfit first.";
        else if (outfits.Find(o => o.IsNamed(name)) is not { } old
            || Confirmed($"\"{name}\" already exists (NPCs using it: {Followers(old)}). Click Save outfit again to replace it."))
        {
            var outfit = Outfit.From(name, draft);
            if (!ChangeOutfits(list =>
                {
                    list.RemoveAll(o => o.IsNamed(name));
                    list.Add(outfit);
                    return true;
                })) return;

            // This NPC now has the same gear, so it follows the outfit too: already saved like that, or once it is saved.
            var id = selected.StringId;
            bool follows = saved.TryGetValue(id, out var a) && outfit.IsNamed(a.Outfit) && a.Enabled == draft.Enabled;
            if (follows) drafts.Remove(id);
            else Draft(id).Outfit = name;
            int followers = Followers(outfit);
            status = $"Outfit \"{name}\" saved."
                + (followers > 0 ? $" NPCs updated: {followers}. IMPORT your save to see it." : "")
                + (follows ? "" : " Click Save to use it on this NPC.");
            openOutfit = name;
            outfitName = outfitFilter = "";
        }
    }

    // Puts the outfit in place of what the NPC had assigned. Like any other edit, it is kept only after Save.
    void ApplyOutfit(string name)
    {
        if (selected is null || outfits.Find(o => o.Name == name) is not { } outfit) return;
        var draft = new Assignment { Npc = selected.StringId };
        outfit.ApplyTo(draft);
        drafts[selected.StringId] = draft;
        status = $"Outfit \"{name}\" applied. Click Save to keep it.";
    }

    void DeleteOutfit(string name)
    {
        if (!Confirmed($"Click Delete again to delete \"{name}\". NPCs using it keep their gear.")) return;
        if (ChangeOutfits(list => list.RemoveAll(o => o.Name == name) > 0)) status = $"Outfit \"{name}\" deleted.";
    }

    static UiStyle Style(float r, float g, float b, float a) => new()
    {
        Background = new Vector4(r, g, b, a),
        Text = new Vector4(0.92f, 0.90f, 0.85f, 1),
        Hover = new Vector4(0.35f, 0.30f, 0.20f, 1)
    };

    public void Register(UiRegistration ui)
    {
        panelStyle = ui.RegisterStyle("panel", Style(0.08f, 0.07f, 0.06f, 0.97f));
        rowStyle = ui.RegisterStyle("row", Style(0.14f, 0.12f, 0.10f, 1));
        buttonStyle = ui.RegisterStyle("button", Style(0.25f, 0.20f, 0.12f, 1));
        textStyle = ui.RegisterStyle("text", Style(0, 0, 0, 0));

        var section = Style(0.10f, 0.09f, 0.08f, 1);
        sectionStyle = ui.RegisterStyle("section", new UiStyle
        {
            Background = section.Background, Hover = section.Hover, Text = new Vector4(0.90f, 0.70f, 0.35f, 1)
        });

        pictureStyle = ui.RegisterStyle("picture", new UiStyle { Background = new Vector4(0.14f, 0.12f, 0.10f, 1) });

        var centered = Style(0.25f, 0.20f, 0.12f, 1);
        centeredStyle = ui.RegisterStyle("centered", new UiStyle
        {
            Background = centered.Background, Text = centered.Text, Hover = centered.Hover,
            TextAlign = "Center"
        });
        filterNpcs = ui.RegisterAction("filterNpcs", c => { npcFilter = c.Text ?? ""; npcPage = 0; });
        filterItems = ui.RegisterAction("filterItems", c => { itemFilter = c.Text ?? ""; itemPage = 0; });
        clearFilter = ui.RegisterAction("clearFilter", c =>
        {
            if (c.Argument == "npc") { npcFilter = ""; npcPage = 0; }
            else if (c.Argument == "outfit") outfitFilter = "";
            else { itemFilter = ""; itemPage = 0; }
        });
        npcMods = ui.RegisterAction("npcMods", c => choosingNpcMod = !choosingNpcMod);
        itemMods = ui.RegisterAction("itemMods", c => Toggle(ItemList.Mod));
        itemTypes = ui.RegisterAction("itemTypes", c => Toggle(ItemList.Type));
        armourMaterials = ui.RegisterAction("armourMaterials", c => Toggle(ItemList.Material));
        setNpcMod = ui.RegisterAction("setNpcMod", c =>
        {
            npcMod = c.Argument == "" ? null : c.Argument;
            choosingNpcMod = false;
            npcPage = 0;
        });
        setItemMod = ui.RegisterAction("setItemMod", c =>
        {
            itemMod = c.Argument == "" ? null : c.Argument;
            choosing = ItemList.None;
            itemPage = 0;
        });
        setType = ui.RegisterAction("setType", c =>
        {
            typeFilter = int.TryParse(c.Argument, out var i) ? i : null;
            choosing = ItemList.None;
            itemPage = 0;
        });
        setMaterial = ui.RegisterAction("setMaterial", c =>
        {
            materialFilter = int.TryParse(c.Argument, out var i) ? i : null;
            choosing = ItemList.None;
            itemPage = 0;
        });
        npcPaging = ui.RegisterAction("npcPaging", c => npcPage += c.Argument == "next" ? 1 : -1);
        itemPaging = ui.RegisterAction("itemPaging", c => itemPage += c.Argument == "next" ? 1 : -1);
        foldSection = ui.RegisterAction("foldSection", c =>
        {
            if (!int.TryParse(c.Argument, out var i)) return;
            if (!folded.Remove((panel, i))) folded.Add((panel, i));
            jumpTo = i;
        });
        foldAll = ui.RegisterAction("foldAll", c =>
        {
            folded.RemoveWhere(f => f.Panel == panel);
            if (c.Argument == "fold")
                for (int i = 0; i < SectionNames(panel).Length; i++) folded.Add((panel, i));
            itemPage = 0;
        });
        selectNpc = ui.RegisterAction("selectNpc", c =>
        {
            if (selected?.StringId != c.Argument) preview.FaceFront();
            selected = data.Find(c.Argument);
            status = "";
        });
        close = ui.RegisterAction("close", c => IsOpen = false);
        cycleMode = ui.RegisterAction("cycleMode", c => Change(d =>
            d.Mode = d.Mode.ToLowerInvariant() switch { "slot" => "replace", "replace" => "add", _ => "slot" }));
        toggle = ui.RegisterAction("toggleEnabled", c => Change(d => d.Enabled = !d.Enabled, isGear: false));
        addClothing = ui.RegisterAction("addClothing", c => StartPicking(LeftPanel.Clothing));
        addWeapon = ui.RegisterAction("addWeapon", c => StartPicking(LeftPanel.Weapons));
        cycleView = ui.RegisterAction("cycleView", c =>
            closeUp = closeUp == PreviewView.Upper ? PreviewView.Lower : PreviewView.Upper);
        drag = ui.RegisterAction("drag", c =>
        {
            if (c.Kind != UiEventKind.Drag) return;
            dragged += c.Delta.X * DegreesPerPixel;
            int degrees = (int)dragged;
            dragged -= degrees;
            preview.Turn(degrees);
        });
        turn = ui.RegisterAction("turn", c => preview.Turn(c.Argument == "right" ? 45 : -45));
        showModified = ui.RegisterAction("showModified", c => { onlyModified = c.Argument == "yes"; npcPage = 0; });
        editQuality = ui.RegisterAction("editQuality", c => panel = LeftPanel.Quality);
        setQuality = ui.RegisterAction("setQuality", c =>
        {
            // Argument: "c:High" (clothing) or "w:Edge" (weapon).
            int.TryParse(string.Concat((c.Text ?? "").Where(char.IsAsciiDigit)), out var chance);
            var grade = c.Argument[2..];
            Change(d =>
            {
                var chances = c.Argument.StartsWith("w:") ? d.WeaponQuality : d.ClothingQuality;
                if (chance == 0) chances.Remove(grade);
                else chances[grade] = Math.Min(chance, 100);
            });
        });
        clearQuality = ui.RegisterAction("clearQuality", c => Change(d =>
            (c.Argument == "w" ? d.WeaponQuality : d.ClothingQuality).Clear()));
        wear = ui.RegisterAction("wear", c =>
        {
            if (selected is null) return;
            var draft = Current(selected.StringId);
            var group = GroupOf(c.Argument);
            var worn = Worn(selected.StringId, group, draft.Clothing.Concat(draft.Weapons).Where(x => GroupOf(x) == group));
            choices[(selected.StringId, group)] = worn == c.Argument ? null : c.Argument;
        });
        cancel = ui.RegisterAction("cancel", c => panel = LeftPanel.Npcs);
        pick = ui.RegisterAction("pick", c =>
        {
            if (selected is null) return;
            choices[(selected.StringId, GroupOf(c.Argument))] = c.Argument;
            var current = Current(selected.StringId);
            if (current.Clothing.Contains(c.Argument) || current.Weapons.Contains(c.Argument)) return;
            Change(d => (panel == LeftPanel.Weapons ? d.Weapons : d.Clothing).Add(c.Argument));
        });
        remove = ui.RegisterAction("remove", c => Change(d =>
        {
            d.Clothing.Remove(c.Argument);
            d.Weapons.Remove(c.Argument);
        }));
        save = ui.RegisterAction("save", c => { if (selected is not null) Save(selected.StringId); });
        saveAll = ui.RegisterAction("saveAll", c => Save(drafts.Keys.ToArray()));

        editOutfits = ui.RegisterAction("editOutfits", c => panel = LeftPanel.Outfits);
        nameOutfit = ui.RegisterAction("nameOutfit", c => outfitName = c.Text ?? "");
        filterOutfits = ui.RegisterAction("filterOutfits", c => outfitFilter = c.Text ?? "");
        saveOutfit = ui.RegisterAction("saveOutfit", c => SaveOutfit());
        showOutfit = ui.RegisterAction("showOutfit", c => openOutfit = openOutfit == c.Argument ? "" : c.Argument);
        applyOutfit = ui.RegisterAction("applyOutfit", c => ApplyOutfit(c.Argument));
        chooseOutfit = ui.RegisterAction("chooseOutfit", c => choosingOutfit = !choosingOutfit);
        deleteOutfit = ui.RegisterAction("deleteOutfit", c => DeleteOutfit(c.Argument));

        ui.Contribute(UiSlots.Overlay, frame =>
        {
            try { return Build(frame.Viewport.Width, frame.Viewport.Height); }
            catch (Exception e)
            {
                IsOpen = false;
                log("NpcWardrobe UI: " + e);
                return new UiNode("nw.error", UiNodeKind.Panel) { Visible = false };
            }
        }, 0, null);
    }

    void StartPicking(LeftPanel items)
    {
        if (selected is null) return;
        panel = items;
        itemFilter = "";
        itemMod = null;
        typeFilter = materialFilter = null;
        choosing = ItemList.None;
        itemPage = 0;
    }

    void Toggle(ItemList list) => choosing = choosing == list ? ItemList.None : list;

    void Change(Action<Assignment> change, bool isGear = true)
    {
        if (selected is null) return;
        var draft = Draft(selected.StringId);
        change(draft);
        status = "Unsaved changes";
        if (!isGear || draft.Outfit == "") return;

        // Different gear from the outfit: the NPC stops following it, unless the change is saved to the outfit.
        outfitName = draft.Outfit;
        draft.Outfit = "";
        status = $"No longer follows \"{outfitName}\". Save: only this NPC. Outfits > Save outfit: every NPC using it.";
    }
}
