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
    readonly Factions factions;

    // Unsaved edits, kept per NPC while the game is open.
    readonly Dictionary<string, Assignment> drafts = new();
    Config config = new();
    readonly Dictionary<string, Assignment> saved = new(); // by NPC ID

    public bool IsOpen;
    string npcFilter = "", itemFilter = "", status = "";
    GameRecord? selected;
    enum LeftPanel { Npcs, Clothing, Weapons, Quality, Outfits, Profiles, Patches, Export }
    LeftPanel panel; // what the first column shows
    bool onlyModified;

    // Outfits of the profile in use, by name. The open one shows its contents in the list.
    List<Outfit> outfits = new();
    string typedName = "", outfitFilter = "", openOutfit = "";
    const string NothingToSave = "Nothing to save: add clothing, weapons or a quality first.";
    enum Naming { None, New, Rename, NewProfile, CopyProfile, RenameProfile }
    Naming naming; // what the name being typed is for
    Assignment? sketch; // the outfit being edited, worn by the selected NPC only in this window
    readonly Dictionary<string, string> basedOn = new(); // the outfit an NPC followed before its unsaved changes
    bool choosingOutfit; // the list of outfits above the assignment is open

    // Which assigned piece the preview wears, per NPC and group (see GroupOf); null = none. Not saved.
    readonly Dictionary<(string Npc, string Group), string?> choices = new();
    string? trying; // item of the picker that only the preview wears, without assigning it

    // The random combination in the preview: its number for the game to roll with (0 = none), how many were asked for, and its pieces.
    int roll, rolls;
    string rollNpc = "";
    HashSet<string>? rolled;

    string? npcMod, itemMod; // null = all mods
    int? typeFilter, materialFilter; // null = all
    enum ItemList { None, Mod, Type, Material }
    ItemList choosing; // which item filter list is open
    enum NpcList { None, Mod, Faction, Kind }
    NpcList choosingNpc; // which NPC filter list is open
    int? factionFilter, kindFilter; // null = all; only for All NPCs
    static readonly string[] KindNames = { "Unique", "Generic" };

    // Folded sections: body parts for clothing, types for weapons, factions for modified NPCs.
    readonly HashSet<(LeftPanel Panel, int Section)> folded = new();
    int? jumpTo; // section whose page to show, after folding or unfolding it
    int npcPage, itemPage;
    string centeredStyle = "", npcMods = "", npcFactions = "", npcKinds = "", setFaction = "", setKind = "", itemMods = "", setNpcMod = "", setItemMod = "",
        npcPaging = "", itemPaging = "", itemTypes = "", armourMaterials = "", setType = "", setMaterial = "";

    string panelStyle = "", sectionStyle = "", foldSection = "", foldAll = "",
        pictureStyle = "", clearFilter = "", drag = "", turn = "",
         rowStyle = "", buttonStyle = "", textStyle = "";
    string filterNpcs = "", filterItems = "", selectNpc = "", close = "", cycleMode = "",
        toggle = "", addClothing = "", addWeapon = "", cancel = "", cycleView = "", showModified = "", editQuality = "", setQuality = "", clearQuality = "",
        wear = "", tryOn = "", randomize = "", setWeight = "", pick = "", remove = "", save = "";
    string editOutfits = "", nameOutfit = "", filterOutfits = "", saveOutfit = "", newOutfit = "", saveNewOutfit = "",
        renameOutfit = "", saveOutfitName = "", cancelName = "", editOutfit = "", cancelEdit = "", showOutfit = "", applyOutfit = "", deleteOutfit = "",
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
        factions = new Factions(data);
        Reload();
        ChangeOutfits(false, (shared, profiles) => false);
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
            patched = Patches.ByNpc(config);
            fromPatch = config.FromPatch.Where(id => saved.TryGetValue(id, out var a) && !Patches.SaysNothing(a)).ToHashSet();
        }
        catch (Exception e)
        {
            status = $"Cannot read the profile \"{Store.Active}\" (see log)";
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
        copy.Weights = new();
        foreach (var (from, to) in assignment.Clothing.Zip(copy.Clothing).Concat(assignment.Weapons.Zip(copy.Weapons)))
            if (assignment.Weights.TryGetValue(from, out var weight)) copy.Weights[to] = weight;
        return copy;
    }

    // The assignment to show for an NPC: the unsaved one if there is one, then the saved one, then the one of a patch.
    Assignment Current(string id) =>
        PatchOf(id) is not null ? patched[id].Assignment : drafts.TryGetValue(id, out var d) ? d : saved.TryGetValue(id, out var s) ? s : new Assignment();

    // What the window shows and changes: the outfit being edited, or the selected NPC's assignment.
    Assignment Shown => sketch ?? Current(selected!.StringId);

    bool IsModified(string id) => saved.ContainsKey(id) || patched.ContainsKey(id) || drafts.TryGetValue(id, out var d) && !d.IsEmpty();

    // Pieces that compete for the same place: one body part, or all the weapons.
    string GroupOf(string item) => data.Find(item) is { Type: FcsRecordType.Armour } r ? "slot" + Gear.Slot(r) : "weapon";

    string? Trying => panel is LeftPanel.Clothing or LeftPanel.Weapons ? trying : null;

    int Roll => Trying is null && rollNpc == selected?.StringId ? roll : 0;

    // Ends the random combination, leaving its assigned pieces on.
    void KeepRolled()
    {
        if (Roll != 0 && rolled is not null)
            foreach (var group in Shown.Clothing.Concat(Shown.Weapons).GroupBy(GroupOf))
                choices[(selected!.StringId, group.Key)] = group.FirstOrDefault(rolled.Contains);
        roll = rolls = 0;
    }

    // The piece of a group the preview wears: the chosen one, or the first.
    string? Worn(string npc, string group, IEnumerable<string> items)
    {
        var list = items.ToList();
        if (choices.TryGetValue((npc, group), out var choice) && (choice is null || list.Contains(choice))) return choice;
        return list.FirstOrDefault();
    }

    Assignment Draft(string id)
    {
        // Changing what a patch gives starts from a copy of it.
        if (PatchOf(id) is not null) return drafts[id] = patched[id].Assignment.Copy();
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
                if (!drafts.TryGetValue(id, out var draft)) continue;
                var index = config.Assignments.FindIndex(a =>
                {
                    var found = Records.Find(data, a.Npc, FcsRecordType.Character);
                    return found.Count == 1 && found[0].StringId == id;
                });
                if (index >= 0) config.Assignments.RemoveAt(index);
                // An NPC of a patch can be left as the game has it, with nothing assigned.
                if (!draft.IsEmpty() || !draft.Enabled && patched.ContainsKey(id)) config.Assignments.Insert(index >= 0 ? index : config.Assignments.Count, draft);
                else config.FromPatch.Remove(id); // nothing left to choose from
            }
            Store.Save(Store.Active, config);
            foreach (var id in ids)
            {
                drafts.Remove(id);
                basedOn.Remove(id);
            }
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

    // Reads the outfits again, so manual edits are not lost, and saves them if the change returns true. The change gets the
    // shared outfits and the profiles it is for: the one in use or, for a change to the shared outfits, all of them.
    // NPCs that follow an outfit get its new gear, or keep the last one on their own if it is gone.
    bool ChangeOutfits(bool everywhere, Func<List<Outfit>, List<Config>, bool> change, (Outfit Old, string Name)? renamed = null)
    {
        try
        {
            // Everything is read before anything is written, so a file that cannot be read stops the change as a whole.
            var active = Store.Active;
            var shared = Store.LoadOutfits();
            var profiles = (everywhere ? Store.Profiles() : new() { active })
                .Select(name => (Name: name, Config: Store.Load(name))).ToList();
            var current = profiles.Find(p => Store.Same(p.Name, active)).Config;
            if (change(shared, profiles.Select(p => p.Config).ToList()))
            {
                void Bring(IReadOnlyCollection<Assignment> assignments, Config profile)
                {
                    foreach (var a in assignments)
                        if (renamed?.Old.IsNamed(a.Outfit) == true) a.Outfit = renamed.Value.Name;
                    var seen = Outfit.SeenBy(profile, shared);
                    Release(assignments, seen);
                    Outfit.Update(assignments, seen);
                }
                foreach (var (name, profile) in profiles)
                {
                    Bring(profile.Assignments, profile);
                    Store.Save(name, profile);
                }
                Store.SaveOutfits(shared);
                Bring(drafts.Values, current);
                foreach (var (id, name) in basedOn.ToList())
                    if (renamed?.Old.IsNamed(name) == true) basedOn[id] = renamed.Value.Name;
                Reload();
            }
            sharedOutfits = shared;
            outfits = Outfit.SeenBy(current, shared).OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase).ToList();
            ListProfiles();
            return true;
        }
        catch (Exception e)
        {
            status = "Cannot read or save the outfits (see log)";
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

    // How many other NPCs change with an outfit.
    int OtherFollowers(Outfit outfit) =>
        saved.Count(s => outfit.IsNamed(s.Value.Outfit) && s.Key != selected?.StringId);

    // The outfit that Save outfit replaces: the edited one, or the one this NPC follows or followed until its unsaved changes.
    Outfit? CurrentOutfit()
    {
        if (selected is null || sketch is null && PatchOf(selected.StringId) is not null) return null;
        var name = sketch?.Outfit ?? Current(selected.StringId).Outfit;
        if (name == "") basedOn.TryGetValue(selected.StringId, out name);
        return name is null ? null : outfits.Find(o => o.IsNamed(name));
    }

    // Replaces the current outfit with the gear shown.
    void SaveOutfit()
    {
        if (CurrentOutfit() is not { } old) return;
        var outfit = Outfit.From(old.Name, Shown);
        int others = OtherFollowers(old);
        if (Shown.IsEmpty()) status = NothingToSave;
        else if (profiles.Count > 1 && (IsOwn(old) || !outfit.SameAs(old))) AskWhere(outfit, others);
        else if (others == 0 || outfit.SameAs(old)
            || Confirmed($"Other NPCs that use \"{old.Name}\" and will change too: {others}. Click Save outfit again to confirm."))
            StoreOutfit(outfit, true);
    }

    void SaveNewOutfit()
    {
        if (selected is null || sketch is not null) return;
        var name = typedName.Trim();
        if (Shown.IsEmpty()) status = NothingToSave;
        else if (IsFree(name, null)) StoreOutfit(Outfit.From(name, Shown), true);
    }

    // Checks a name for a new outfit, or for the one being renamed.
    bool IsFree(string name, Outfit? renamed)
    {
        if (name == "") status = "Type a name for the outfit first.";
        else if (outfits.Any(o => o != renamed && o.IsNamed(name))) status = $"\"{name}\" already exists. Type another name.";
        else return true;
        return false;
    }

    // Saves an outfit for all profiles, in place of any version they had, or as the version of the profile in use.
    void StoreOutfit(Outfit outfit, bool everywhere)
    {
        if (!ChangeOutfits(everywhere, (shared, profiles) =>
            {
                foreach (var profile in profiles) profile.Outfits.RemoveAll(o => o.IsNamed(outfit.Name));
                if (everywhere)
                {
                    shared.RemoveAll(o => o.IsNamed(outfit.Name));
                    shared.Add(outfit);
                }
                else if (shared.Find(o => o.IsNamed(outfit.Name))?.SameAs(outfit) != true) profiles[0].Outfits.Add(outfit);
                return true;
            })) return;

        naming = Naming.None;
        openOutfit = outfit.Name;
        status = $"Outfit \"{outfit.Name}\" saved"
            + (profiles.Count < 2 ? "." : everywhere ? " for all profiles." : $" for the profile \"{Store.Active}\" only.");
        int followers = Followers(outfit);
        if (followers > 0) status += $" NPCs updated: {followers}. IMPORT your save to see it.";
        if (sketch is not null)
        {
            sketch = null;
            panel = LeftPanel.Outfits;
            return;
        }

        // This NPC now has the same gear, so it follows the outfit too: already saved like that, or once it is saved.
        var id = selected!.StringId;
        if (KeepsOwn(id)) return;
        basedOn.Remove(id);
        if (saved.TryGetValue(id, out var a) && outfit.IsNamed(a.Outfit) && a.Enabled == Current(id).Enabled) drafts.Remove(id);
        else
        {
            Draft(id).Outfit = outfit.Name;
            status += " Click Save to use it on this NPC.";
        }
    }

    // Puts the outfit in place of what the NPC had assigned. Like any other edit, it is kept only after Save.
    void ApplyOutfit(string name)
    {
        if (selected is null || IsEditing() || UsesPatch() || outfits.Find(o => o.Name == name) is not { } outfit) return;
        var draft = new Assignment { Npc = selected.StringId };
        outfit.ApplyTo(draft);
        drafts[selected.StringId] = draft;
        basedOn.Remove(selected.StringId);
        status = $"Outfit \"{name}\" applied. Click Save to keep it.";
    }

    // Edits an outfit on one of the NPCs that use it, or on the selected one if there are none.
    // The NPC only shows the gear: its own assignment does not change until the outfit is saved.
    void EditOutfit(string name)
    {
        if (selected is null || IsEditing() || outfits.Find(o => o.Name == name) is not { } outfit) return;
        bool Follows(GameRecord npc) => outfit.IsNamed(Current(npc.StringId).Outfit);
        if (!Follows(selected) && npcs.Find(Follows) is { } npc)
        {
            selected = npc;
            preview.FaceFront();
        }
        sketch = new Assignment { Npc = selected.StringId };
        outfit.ApplyTo(sketch);
        naming = Naming.None;
        status = $"Editing \"{name}\". Change its gear, then click Save outfit.";
    }

    // Only one thing at a time: the edited outfit must be saved or cancelled first.
    bool IsEditing()
    {
        if (sketch is null) return false;
        status = $"You are editing \"{sketch.Outfit}\": click Save outfit or Cancel edit first.";
        return true;
    }

    void RenameOutfit()
    {
        var name = typedName.Trim();
        if (IsEditing() || outfits.Find(o => o.Name == openOutfit) is not { } old || !IsFree(name, old)) return;
        if (!ChangeOutfits(true, (shared, profiles) =>
            {
                var versions = shared.Concat(profiles.SelectMany(p => p.Outfits)).Where(o => o.IsNamed(old.Name)).ToList();
                foreach (var outfit in versions) outfit.Name = name;
                return versions.Count > 0;
            }, renamed: (old, name))) return;
        naming = Naming.None;
        openOutfit = name;
        status = $"Outfit \"{old.Name}\" is now \"{name}\". NPCs using it: {saved.Values.Count(a => a.Outfit == name)}.";
    }

    void DeleteOutfit(string name)
    {
        if (IsEditing() || !Confirmed($"Click Delete again to delete \"{name}\"{(profiles.Count > 1 ? " from all profiles" : "")}. NPCs using it keep their gear.")) return;
        if (ChangeOutfits(true, (shared, profiles) =>
                profiles.Sum(p => p.Outfits.RemoveAll(o => o.IsNamed(name))) + shared.RemoveAll(o => o.IsNamed(name)) > 0)) status = $"Outfit \"{name}\" deleted.";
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
        npcMods = ui.RegisterAction("npcMods", c => Toggle(NpcList.Mod));
        npcFactions = ui.RegisterAction("npcFactions", c => Toggle(NpcList.Faction));
        npcKinds = ui.RegisterAction("npcKinds", c => Toggle(NpcList.Kind));
        setFaction = ui.RegisterAction("setFaction", c =>
        {
            factionFilter = int.TryParse(c.Argument, out var i) ? i : null;
            choosingNpc = NpcList.None;
            npcPage = 0;
        });
        setKind = ui.RegisterAction("setKind", c =>
        {
            kindFilter = int.TryParse(c.Argument, out var i) ? i : null;
            choosingNpc = NpcList.None;
            npcPage = 0;
        });
        itemMods = ui.RegisterAction("itemMods", c => Toggle(ItemList.Mod));
        itemTypes = ui.RegisterAction("itemTypes", c => Toggle(ItemList.Type));
        armourMaterials = ui.RegisterAction("armourMaterials", c => Toggle(ItemList.Material));
        setNpcMod = ui.RegisterAction("setNpcMod", c =>
        {
            npcMod = c.Argument == "" ? null : c.Argument;
            choosingNpc = NpcList.None;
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
            if (panel == LeftPanel.Npcs) npcPage = 0;
            else itemPage = 0;
        });
        selectNpc = ui.RegisterAction("selectNpc", c =>
        {
            if (selected?.StringId != c.Argument) preview.FaceFront();
            selected = data.Find(c.Argument);
            naming = Naming.None;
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
        showModified = ui.RegisterAction("showModified", c =>
        {
            onlyModified = c.Argument == "yes";
            choosingNpc = NpcList.None;
            npcPage = 0;
        });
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
            KeepRolled();
            var draft = Shown;
            var group = GroupOf(c.Argument);
            if (Trying is { } tried && GroupOf(tried) == group) // back from the item being tried
            {
                trying = null;
                choices[(selected.StringId, group)] = c.Argument;
                return;
            }
            var worn = Worn(selected.StringId, group, draft.Clothing.Concat(draft.Weapons).Where(x => GroupOf(x) == group));
            choices[(selected.StringId, group)] = worn == c.Argument ? null : c.Argument;
        });
        cancel = ui.RegisterAction("cancel", c => panel = LeftPanel.Npcs);
        tryOn = ui.RegisterAction("tryOn", c =>
        {
            KeepRolled();
            trying = trying == c.Argument ? null : c.Argument;
        });
        randomize = ui.RegisterAction("randomize", c => Randomize());
        setWeight = ui.RegisterAction("setWeight", c => SetWeight(c.Argument, c.Text ?? ""));
        pick = ui.RegisterAction("pick", c =>
        {
            if (selected is null) return;
            KeepRolled();
            trying = null;
            choices[(selected.StringId, GroupOf(c.Argument))] = c.Argument;
            var current = Shown;
            if (current.Clothing.Contains(c.Argument) || current.Weapons.Contains(c.Argument)) return;
            Change(d => (panel == LeftPanel.Weapons ? d.Weapons : d.Clothing).Add(c.Argument));
        });
        remove = ui.RegisterAction("remove", c => Change(d =>
        {
            d.Clothing.Remove(c.Argument);
            d.Weapons.Remove(c.Argument);
            d.Weights.Remove(c.Argument);
        }));
        save = ui.RegisterAction("save", c => { if (selected is not null) Save(selected.StringId); });
        saveAll = ui.RegisterAction("saveAll", c => Save(drafts.Keys.ToArray()));

        editOutfits = ui.RegisterAction("editOutfits", c =>
        {
            panel = LeftPanel.Outfits;
            naming = Naming.None;
        });
        nameOutfit = ui.RegisterAction("nameOutfit", c => typedName = c.Text ?? "");
        filterOutfits = ui.RegisterAction("filterOutfits", c => outfitFilter = c.Text ?? "");
        saveOutfit = ui.RegisterAction("saveOutfit", c => SaveOutfit());
        newOutfit = ui.RegisterAction("newOutfit", c => StartNaming(Naming.New, ""));
        saveNewOutfit = ui.RegisterAction("saveNewOutfit", c => SaveNewOutfit());
        renameOutfit = ui.RegisterAction("renameOutfit", c => { if (!IsEditing()) StartNaming(Naming.Rename, c.Argument); });
        saveOutfitName = ui.RegisterAction("saveOutfitName", c => RenameOutfit());
        cancelName = ui.RegisterAction("cancelName", c => naming = Naming.None);
        editOutfit = ui.RegisterAction("editOutfit", c => EditOutfit(c.Argument));
        cancelEdit = ui.RegisterAction("cancelEdit", c =>
        {
            sketch = null;
            panel = LeftPanel.Outfits;
            status = "Outfit not changed.";
        });
        showOutfit = ui.RegisterAction("showOutfit", c =>
        {
            openOutfit = openOutfit == c.Argument ? "" : c.Argument;
            naming = Naming.None;
        });
        applyOutfit = ui.RegisterAction("applyOutfit", c => ApplyOutfit(c.Argument));
        chooseOutfit = ui.RegisterAction("chooseOutfit", c => choosingOutfit = !choosingOutfit);
        deleteOutfit = ui.RegisterAction("deleteOutfit", c => DeleteOutfit(c.Argument));

        RegisterProfiles(ui);
        RegisterPatches(ui);

        ui.Contribute(UiSlots.Overlay, BuildSafely, 0, null);
        TitleMenu.Register(ui, BuildSafely, centeredStyle);

        UiNode BuildSafely(UiFrameContext frame)
        {
            try { return Build(frame.Viewport.Width, frame.Viewport.Height); }
            catch (Exception e)
            {
                IsOpen = false;
                log("NpcWardrobe UI: " + e);
                return new UiNode("nw.error", UiNodeKind.Panel) { Visible = false };
            }
        }
    }

    void Randomize()
    {
        if (selected is null) return;
        trying = null;
        if (Roll == 0) rolls = 0;
        rolls++;
        rollNpc = selected.StringId;
        roll = Random.Shared.Next(1, int.MaxValue);
    }

    void SetWeight(string item, string text)
    {
        int.TryParse(string.Concat(text.Where(char.IsAsciiDigit)), out var weight);
        if (weight == Shown.Weight(item)) return;
        Change(d =>
        {
            if (weight == Assignment.DefaultWeight) d.Weights.Remove(item);
            else d.Weights[item] = weight;
        });
    }

    void StartNaming(Naming what, string name)
    {
        naming = what;
        typedName = name;
    }

    void StartPicking(LeftPanel items)
    {
        if (selected is null) return;
        panel = items;
        trying = null;
        itemFilter = "";
        itemMod = null;
        typeFilter = materialFilter = null;
        choosing = ItemList.None;
        itemPage = 0;
    }

    void Toggle(NpcList list) => choosingNpc = choosingNpc == list ? NpcList.None : list;
    void Toggle(ItemList list) => choosing = choosing == list ? ItemList.None : list;

    void Change(Action<Assignment> change, bool isGear = true)
    {
        if (selected is null || sketch is null && UsesPatch()) return;
        KeepRolled();
        var draft = sketch ?? Draft(selected.StringId);
        change(draft);
        status = "Unsaved changes";
        if (sketch is not null || !isGear || draft.Outfit == "") return;

        // Different gear from the outfit: the NPC stops following it, unless the change is saved to the outfit.
        status = $"Unsaved changes. Save: only this NPC, without the outfit. Save outfit: all NPCs using \"{draft.Outfit}\".";
        basedOn[selected.StringId] = draft.Outfit;
        draft.Outfit = "";
    }
}
