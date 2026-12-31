using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Game.Ui;

namespace NpcWardrobe;

// Draws the editor window: NPC list or item picker | original gear | your assignment | preview.
sealed partial class WardrobeWindow
{
    const int Row = 26;                 // height of a list row
    const int Margin = 12, Gap = 16;
    const int ToolbarY = 40, TitleY = 98, ListY = 126;

    readonly record struct Column(int X, int Width);
    Column left, original, mine, right;
    int bottom;
    Dictionary<string, float> chances = new(); // of each piece, with the assignment shown

    // Fits the window to the screen and shares its width among the four columns.
    (int Width, int Height) Measure(float screenWidth, float screenHeight)
    {
        int width = (int)Math.Clamp(screenWidth - 40, 1000, 1460), height = (int)Math.Clamp(screenHeight - 40, 560, 840);
        int free = width - 2 * Margin - 3 * Gap;
        left = new(Margin, free * 28 / 100);
        original = new(left.X + left.Width + Gap, free * 22 / 100);
        mine = new(original.X + original.Width + Gap, free * 25 / 100);
        right = new(mine.X + mine.Width + Gap, free - left.Width - original.Width - mine.Width);
        bottom = height - Margin;
        return (width, height);
    }

    static UiPlacement At(float x, float y, float width, float height) => new(
        new UiLength(width, 0), new UiLength(height, 0),
        new UiLength(x, 0), new UiLength(y, 0), null, null);

    UiNode Label(string id, string text, float x, float y, float width) =>
        new(id, UiNodeKind.Label) { Text = text, Style = textStyle, Placement = At(x, y, width, 22) };

    UiNode Button(string id, string text, string action, float x, float y, float width,
        string argument = "", string? style = null) =>
        new(id, UiNodeKind.Button)
        {
            Text = text, Action = action, Argument = argument,
            Style = style ?? buttonStyle, Placement = At(x, y, width, 24)
        };

    UiNode TextBox(string id, string text, string action, float x, float y, float width, int length, string argument = "") =>
        new(id, UiNodeKind.TextBox)
        {
            Text = text, Action = action, Argument = argument, MaxLength = length,
            Style = rowStyle, Placement = At(x, y, width, 24)
        };

    // The search box of the first column, with a button that empties it.
    void SearchBox(IList<UiNode> w, string id, string text, string action, string which)
    {
        w.Add(TextBox(id, text, action, left.X + 64, 70, left.Width - 96, 60));
        w.Add(Button(id + ".clear", "X", clearFilter, left.X + left.Width - 28, 70, 28, which, centeredStyle));
    }

    // A list that ends on a whole row: the game squeezes the text of a row that is cut in half.
    UiNode Scroll(string id, float x, float y, float width, float end) =>
        new(id, UiNodeKind.ScrollView)
        {
            ScrollBar = true, ScrollStep = Row, Placement = At(x, y, width, MathF.Floor((end - y) / Row) * Row)
        };

    string ItemName(string id) => data.Find(id)?.Name ?? id;

    // Cuts long names so they stay inside their column (about 8 px per character).
    static string Fit(string text, int width)
    {
        int max = Math.Max(4, width / 8);
        return text.Length <= max ? text : text[..(max - 3)] + "...";
    }

    // List of source mods to filter by, with how many records each one has.
    void BuildModList(IList<UiNode> w, string id, IEnumerable<GameRecord> source, string action, int y)
    {
        var list = Scroll(id, left.X, y, left.Width, bottom);
        int width = left.Width - 18, row = 1;
        list.Children.Add(Button(id + ".all", "All mods", action, 0, 0, width, "", rowStyle));
        foreach (var mod in source.GroupBy(r => r.DefinedBy).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            list.Children.Add(Button($"{id}.{row}", Fit($"{mod.Key}  ({mod.Count()})", width), action,
                0, row * Row, width, mod.Key, rowStyle));
            row++;
        }
        w.Add(list);
    }

    // List of item types or materials, with how many of the source records each one has.
    void BuildValueList(IList<UiNode> w, string id, IEnumerable<GameRecord> source, Func<GameRecord, int> value,
        string[] names, string action, int y)
    {
        var counts = source.CountBy(value).ToDictionary();
        var list = Scroll(id, left.X, y, left.Width, bottom);
        int width = left.Width - 18;
        list.Children.Add(Button(id + ".all", $"All  ({counts.Values.Sum()})", action, 0, 0, width, "", rowStyle));
        for (int i = 0; i < names.Length; i++)
            list.Children.Add(Button($"{id}.{i}", $"{names[i]}  ({counts.GetValueOrDefault(i)})", action,
                0, (i + 1) * Row, width, i.ToString(), rowStyle));
        w.Add(list);
    }

    // The game treats values outside the known range as the nearest known one.
    static int ArmourClass(GameRecord r) => Math.Clamp(r.GetInt("class", 0), 0, ClassNames.Length - 1);
    static int ArmourMaterial(GameRecord r) => Math.Clamp(r.GetInt("material type", 0), 0, MaterialNames.Length - 1);

    static int WeaponType(GameRecord r)
    {
        int index = Array.IndexOf(WeaponCategories, r.GetInt("skill category", -1));
        return index >= 0 ? index : WeaponTypeNames.Length - 1;
    }

    // One page of rows, plus the previous/next buttons at the bottom of the first column.
    List<T> Page<T>(IList<UiNode> w, string id, List<T> matches, ref int page, string action)
    {
        int pages = Math.Max(1, (matches.Count + PageSize - 1) / PageSize), y = bottom - 24;
        page = Math.Clamp(page, 0, pages - 1);
        w.Add(Button(id + ".prev", "<", action, left.X, y, 40, "prev", centeredStyle));
        w.Add(Label(id + ".page", $"Page {page + 1} / {pages}", left.X + 52, y, left.Width - 104));
        w.Add(Button(id + ".next", ">", action, left.X + left.Width - 40, y, 40, "next", centeredStyle));
        return matches.Skip(page * PageSize).Take(PageSize).ToList();
    }

    static bool Matches(GameRecord r, string filter, string? mod) =>
        r.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) && (mod is null || r.DefinedBy == mod);

    UiNode Build(float screenWidth, float screenHeight)
    {
        if (!IsOpen) return new UiNode("nw.closed", UiNodeKind.Panel) { Visible = false };

        var (width, height) = Measure(screenWidth, screenHeight);
        var window = new UiNode("nw.window", UiNodeKind.Panel)
        {
            Style = panelStyle,
            Layer = UiOverlayLayer.Popup,
            Pickable = true,
            Placement = new UiPlacement(
                new UiLength(width, 0), new UiLength(height, 0),
                new UiLength(-width / 2, 0.5f), new UiLength(-height / 2, 0.5f), null, null)
        };
        var w = window.Children;
        w.Add(Label("nw.title", "NPC In Game Editor", Margin, 8, left.Width));
        w.Add(Button("nw.close", "Close", close, width - Margin - 80, 8, 80, "", centeredStyle));

        // The profile is chosen here, with or without an NPC selected.
        const int profileWidth = 220;
        w.Add(Button("nw.profile", Fit("Profile: " + Store.Active, profileWidth), editProfiles,
            width - Margin - 88 - profileWidth, 8, profileWidth, "", centeredStyle));

        switch (selected is null && panel is not (LeftPanel.Profiles or LeftPanel.Patches or LeftPanel.Export) ? LeftPanel.Npcs : panel)
        {
            case LeftPanel.Profiles: BuildProfiles(w); break;
            case LeftPanel.Patches: BuildPatches(w); break;
            case LeftPanel.Export: BuildExport(w); break;
            case LeftPanel.Npcs: BuildNpcs(w); break;
            case LeftPanel.Quality: BuildQuality(w); break;
            case LeftPanel.Outfits: BuildOutfits(w); break;
            default: BuildPicker(w); break;
        }

        if (selected is null)
        {
            w.Add(Label("nw.help", "Pick an NPC from the list.", original.X, ToolbarY, 500));
            w.Add(Label("nw.status", status, original.X, 70, width - Margin - original.X));
            return window;
        }

        var draft = Shown;
        int span = width - Margin - original.X;
        w.Add(Label("nw.name", Fit((sketch is null ? "" : "Outfit shown on: ") + $"{selected.Name}   [{selected.StringId}]   {FactionsOf(selected)}", span - 96 - profileWidth), original.X, 8, span - 96 - profileWidth));

        // The toolbar shares the width of the last three columns.
        var tools = new (string Id, string Text, string Action)[]
        {
            ("nw.mode", "Mode: " + draft.Mode, cycleMode),
            ("nw.enabled", "Enabled: " + (draft.Enabled ? "yes" : "no"), toggle),
            ("nw.addC", "Add clothing", addClothing), ("nw.addW", "Add weapon", addWeapon),
            ("nw.quality", "Quality", editQuality), ("nw.outfits", "Outfits", editOutfits), ("nw.save", "Save", save)
        };
        if (sketch is not null) // an outfit has no NPC options
            tools = tools.Where(t => t.Id is not ("nw.enabled" or "nw.outfits" or "nw.save"))
                .Append(("nw.saveEdit", "Save outfit", saveOutfit)).Append(("nw.cancelEdit", "Cancel edit", cancelEdit)).ToArray();
        if (Asking is not null) // nothing else until it is answered
            tools = new[]
            {
                ("nw.saveHere", "This profile only", saveHere), ("nw.saveEverywhere", "All profiles", saveEverywhere),
                ("nw.cancelSave", "Cancel", cancelSave)
            };
        int each = (span - 8 * (tools.Length - 1)) / tools.Length;
        for (int i = 0; i < tools.Length; i++)
            w.Add(Button(tools[i].Id, tools[i].Text, tools[i].Action, original.X + i * (each + 8), ToolbarY, each, "", centeredStyle));
        bool others = sketch is null && drafts.Keys.Any(id => id != selected.StringId); // unsaved changes that Save would leave out
        w.Add(Label("nw.status", status, original.X, 70, others ? span - 148 : span));
        if (others)
            w.Add(Button("nw.saveAll", $"Save all ({drafts.Count})", saveAll, original.X + span - 140, 70, 140, "", centeredStyle));

        BuildOriginal(w);
        chances = Gear.Chances(data, OriginalGear(), draft);
        BuildPreview(w, draft);
        BuildAssignment(w, draft);
        return window;
    }

    string FactionsOf(GameRecord npc) => string.Join(", ", factions.Of(npc).Select(f => factions.Names[f]));

    static int KindOf(GameRecord npc) => npc.GetBool("unique", false) ? 0 : 1;

    // Factions with NPCs to show. An NPC of several factions counts in each of them.
    void BuildFactionList(IList<UiNode> w, IEnumerable<GameRecord> source, int y)
    {
        var npcs = source.ToList();
        var counts = npcs.SelectMany(factions.Of).CountBy(f => f).OrderBy(c => c.Key);
        var list = Scroll("nw.factionList", left.X, y, left.Width, bottom);
        int width = left.Width - 18, row = 1;
        list.Children.Add(Button("nw.faction.all", $"All  ({npcs.Count})", setFaction, 0, 0, width, "", rowStyle));
        foreach (var (faction, count) in counts)
        {
            var note = $"  ({count})";
            list.Children.Add(Button("nw.faction." + faction, Fit(factions.Names[faction], width - note.Length * 8) + note, setFaction,
                0, row++ * Row, width, faction.ToString(), rowStyle));
        }
        w.Add(list);
    }

    void BuildNpcs(IList<UiNode> w)
    {
        int modified = saved.Keys.Union(drafts.Keys).Union(patched.Keys).Count(IsModified);
        int half = (left.Width - 8) / 2;
        w.Add(Button("nw.allNpcs", $"All NPCs ({npcs.Count})", showModified, left.X, ToolbarY, half, "no",
            onlyModified ? rowStyle : buttonStyle));
        w.Add(Button("nw.modified", $"Modified ({modified})", showModified, left.X + half + 8, ToolbarY, half, "yes",
            onlyModified ? buttonStyle : rowStyle));
        w.Add(Label("nw.searchLabel", "Search:", left.X, 70, 60));
        SearchBox(w, "nw.npcSearch", npcFilter, filterNpcs, "npc");

        // Each list counts what the other filters leave, so its numbers match the result of picking it.
        IEnumerable<GameRecord> Filtered(NpcList except) => (onlyModified ? npcs.Where(r => IsModified(r.StringId)) : npcs).Where(r =>
            Matches(r, npcFilter, except == NpcList.Mod ? null : npcMod)
            && (onlyModified || except == NpcList.Faction || factionFilter is not { } f || factions.Of(r).Contains(f))
            && (onlyModified || except == NpcList.Kind || kindFilter is null || KindOf(r) == kindFilter));

        var rows = Sectioned(Filtered(NpcList.None).ToList(), onlyModified, ref npcPage, out bool canFold);
        int modWidth = canFold ? left.Width - 116 : left.Width, top = 132;
        w.Add(Button("nw.npcMod", Fit("Mod: " + (npcMod ?? "All"), modWidth), npcMods, left.X, 100, modWidth));
        if (canFold) FoldAllButton(w, rows, left.X + left.Width - 108, 100);
        if (!onlyModified)
        {
            int kindWidth = left.Width * 38 / 100, factionWidth = left.Width - kindWidth - 8;
            w.Add(Button("nw.npcFaction", Fit("Faction: " + (factionFilter is { } f ? factions.Names[f] : "All"), factionWidth),
                npcFactions, left.X, 130, factionWidth));
            w.Add(Button("nw.npcKind", "Type: " + (kindFilter is { } k ? KindNames[k] : "All"),
                npcKinds, left.X + factionWidth + 8, 130, kindWidth));
            top = 162;
        }

        switch (choosingNpc)
        {
            case NpcList.Mod:
                BuildModList(w, "nw.npcModList", Filtered(NpcList.Mod), setNpcMod, top);
                return;
            case NpcList.Faction:
                BuildFactionList(w, Filtered(NpcList.Faction), top);
                return;
            case NpcList.Kind:
                BuildValueList(w, "nw.kindList", Filtered(NpcList.Kind), KindOf, KindNames, setKind, top);
                return;
        }

        var page = SectionPage(w, "nw.npcPage", rows, ref npcPage, npcPaging);
        var list = Scroll($"nw.npcs.{onlyModified}.{npcPage}", left.X, top, left.Width, bottom - 30);
        int width = left.Width - 18, indent = onlyModified ? 12 : 0, row = 0;
        foreach (var (section, npc, count) in page)
        {
            if (npc is null)
            {
                list.Children.Add(Heading(section, count, canFold, row++, width));
                continue;
            }
            var mark = drafts.ContainsKey(npc.StringId) ? "+ " : saved.ContainsKey(npc.StringId) ? "* " : "";
            var note = onlyModified ? "  " + (PatchOf(npc.StringId) is null ? Summary(Current(npc.StringId)) : "(patch)") : KindOf(npc) == 0 ? "  (unique)" : "";
            var name = Fit(mark + npc.Name, width - indent - note.Length * 8);
            list.Children.Add(Button("nw.npc." + row, name + note, selectNpc,
                indent, row * Row, width - indent, npc.StringId, npc == selected ? buttonStyle : rowStyle));
            row++;
        }
        if (row == 0)
            list.Children.Add(Label("nw.none", onlyModified ? "No modified NPCs here." : "No NPCs found.", 0, 0, width));
        w.Add(list);
    }

    static string Summary(Assignment a)
    {
        var parts = new List<string>();
        if (a.Outfit != "") parts.Add("outfit: " + Fit(a.Outfit, 120));
        else
        {
            if (a.Clothing.Count > 0) parts.Add($"{a.Clothing.Count} clothing");
            if (a.Weapons.Count > 0) parts.Add($"{a.Weapons.Count} wpn");
            if (a.HasQuality()) parts.Add("quality");
        }
        if (!a.Enabled) parts.Add("off");
        return $"({string.Join(", ", parts)})";
    }

    // Items under one heading per body part, then the weapons. Weapon and unknown items have no body part.
    List<(string Name, List<T> Items)> Grouped<T>(IEnumerable<T> clothing, IEnumerable<T> weapons, Func<T, string> id)
    {
        var bySlot = clothing.ToLookup(x => data.Find(id(x)) is { } r ? Gear.Slot(r) : -1);
        var groups = Gear.Slots.Select(s => (s.Name, bySlot[s.Slot].ToList())).ToList();
        groups.Add(("Other", bySlot.Where(g => Gear.Slots.All(s => s.Slot != g.Key)).SelectMany(g => g).ToList()));
        groups.Add(("Weapons", weapons.ToList()));
        return groups.Where(g => g.Item2.Count > 0).ToList();
    }

    // What the NPC had before this mod changed it.
    FcsRecord OriginalGear()
    {
        if (originals.TryGetValue(selected!.StringId, out var o)) return o;
        if (unchanged?.StringId != selected.StringId) unchanged = selected.ToFcsRecord(); // a copy, too slow for every frame
        return unchanged;
    }
    FcsRecord? unchanged;

    void BuildOriginal(IList<UiNode> w)
    {
        var record = OriginalGear();
        var gear = Loadout.Of(record);
        int width = original.Width - 18, y = 0, n = 0;
        w.Add(Label("nw.original", "ORIGINAL (chance)", original.X, TitleY, original.Width));
        var list = Scroll("nw.originalList." + selected!.StringId, original.X, ListY, original.Width, bottom);
        void Line(string text)
        {
            list.Children.Add(Label("nw.o." + n++, Fit(text, width), 0, y, width));
            y += Row;
        }

        // The game stores one clothing grade and the chance of getting the next one.
        int grade = Math.Clamp(record.Ints.GetValueOrDefault("armour grade", 1), 0, 5);
        int upgrade = grade == 5 ? 0 : record.Ints.GetValueOrDefault("armour upgrade chance", 5);
        Line("Clothing quality");
        Line($"  {Quality.ClothingGrades[grade]}" + (upgrade > 0 ? $", {upgrade}% {Quality.ClothingGrades[grade + 1]}" : ""));
        var own = Quality.OwnWeaponChances(data, selected);
        if (own.Any(c => c > 0)) Line("Weapon quality");
        for (int i = 0; i < own.Length; i++)
            if (own[i] > 0) Line($"  {Quality.WeaponGrades[i]}: {own[i] * 100:0.#}%");
        foreach (var (name, items) in Grouped(gear.Clothing, gear.Weapons, x => x.Item))
        {
            Line(name);
            foreach (var (item, chance) in items) Line($"  {ItemName(item)}  ({chance})");
        }
        w.Add(list);
    }

    // Clicking a piece shows it in the preview instead of the others of its group; clicking it again takes it off.
    void BuildAssignment(IList<UiNode> w, Assignment draft)
    {
        int width = mine.Width - 18, y = 0, n = 0, top = ListY;
        var patch = sketch is null ? PatchOf(selected!.StringId) : null;
        bool covers = sketch is null && patch is null && patched.ContainsKey(selected!.StringId); // the user's own instead of a patch
        var title = sketch is not null ? "EDITING OUTFIT: " + sketch.Outfit : patch is not null ? "FROM PATCH: " + patch.Name : "YOUR ASSIGNMENT";
        bool keepsOwn = sketch is null && KeepsOwn(selected!.StringId); // a patch instead of the user's own
        int titleWidth = covers || keepsOwn ? width - 100 : mine.Width;
        w.Add(Label("nw.mine", Fit(title, titleWidth), mine.X, TitleY, titleWidth));
        if (covers) w.Add(Button("nw.usePatch", "Use patch", usePatch, mine.X + width - 96, TitleY - 2, 96, "", centeredStyle));
        if (keepsOwn) w.Add(Button("nw.useOwn", "Use profile", useOwn, mine.X + width - 96, TitleY - 2, 96, "", centeredStyle));
        if (sketch is null)
        {
            BuildOutfitButtons(w, draft, width);
            top += 2 * Row + 4;
            if (choosingOutfit)
            {
                BuildOutfitChoice(w, draft, top);
                return;
            }
        }

        var list = Scroll("nw.assigned." + selected!.StringId, mine.X, top, mine.Width, bottom);
        void Line(string text)
        {
            list.Children.Add(Label("nw.a." + n++, Fit(text, width), 0, y, width));
            y += Row;
        }

        if (draft.IsEmpty()) Line("Nothing yet.");
        else if (preview.Available && draft.Clothing.Count + draft.Weapons.Count > 0) Line("Click a piece to preview it:");
        foreach (var (name, items) in Grouped(draft.Clothing, draft.Weapons, x => x))
        {
            Line(items.Count > 1 ? $"{name}  (1 of {items.Count}, by weight)" : name);
            foreach (var item in items)
            {
                bool worn = Roll != 0 ? rolled?.Contains(item) == true
                    : (Trying is null || GroupOf(Trying) != GroupOf(item))
                        && Worn(selected.StringId, GroupOf(item), items.Where(x => GroupOf(x) == GroupOf(item))) == item;
                // The weight only matters when there is something else to pick.
                int weight = draft.Weight(item), nameWidth = width - 32;
                if (items.Count > 1 || draft.Mode == "add" || weight != Assignment.DefaultWeight)
                {
                    nameWidth -= 84;
                    list.Children.Add(TextBox("nw.weight." + n, weight == 0 ? "" : weight.ToString(), setWeight, nameWidth + 4, y, 38, 3, item));
                    var chance = chances.GetValueOrDefault(item);
                    list.Children.Add(Label("nw.chance." + n, chance is > 0 and < 1 ? "<1%" : $"{chance:0}%", nameWidth + 46, y, 38));
                }
                list.Children.Add(Button("nw.wear." + n, Fit((worn ? "> " : "   ") + ItemName(item), nameWidth), wear,
                    0, y, nameWidth, item, worn ? buttonStyle : rowStyle));
                list.Children.Add(Button("nw.x." + n++, "X", remove, width - 28, y, 28, item, centeredStyle));
                y += Row;
            }
        }

        foreach (var line in QualityLines(draft)) Line(line);
        w.Add(list);
    }

    // The outfit of the NPC, and the buttons that save what it has as an outfit.
    void BuildOutfitButtons(IList<UiNode> w, Assignment draft, int width)
    {
        var outfit = CurrentOutfit();
        var name = outfit is null ? "none" : draft.Outfit == "" ? outfit.Name + " (edited)" : outfit.Name;
        w.Add(Button("nw.chooseOutfit", Fit("Outfit: " + name, width - 80) + (choosingOutfit ? "  [close]" : "  [change]"),
            chooseOutfit, mine.X, ListY, width));

        const int y = ListY + Row;
        if (naming == Naming.New)
        {
            BuildNameBox(w, "nw.newOutfit", saveNewOutfit, mine.X, y, width);
            return;
        }
        int half = outfit is null ? 0 : width * 2 / 5; // without an outfit there is nothing to replace
        if (outfit is not null) w.Add(Button("nw.saveOutfit", "Save outfit", saveOutfit, mine.X, y, half - 4, "", centeredStyle));
        w.Add(Button("nw.newOutfit", "Save as new outfit", newOutfit, mine.X + half, y, width - half, "", centeredStyle));
    }

    // Where the name of an outfit is typed.
    void BuildNameBox(IList<UiNode> w, string id, string accept, int x, int y, int width)
    {
        w.Add(Label(id + ".label", "Name:", x, y, 48));
        w.Add(TextBox(id + ".name", typedName, nameOutfit, x + 50, y, width - 138, 40));
        w.Add(Button(id + ".ok", "OK", accept, x + width - 84, y, 48, "", centeredStyle));
        w.Add(Button(id + ".cancel", "X", cancelName, x + width - 28, y, 28, "", centeredStyle));
    }

    // Stays open after a choice, to go from NPC to NPC in the first column and pick an outfit for each one.
    void BuildOutfitChoice(IList<UiNode> w, Assignment draft, int top)
    {
        var list = Scroll("nw.outfitChoice", mine.X, top, mine.Width, bottom);
        int width = mine.Width - 18, row = 0;
        foreach (var outfit in outfits)
        {
            bool current = outfit.IsNamed(draft.Outfit);
            list.Children.Add(Button("nw.choice." + row, Fit((current ? "> " : "   ") + outfit.Name, width), applyOutfit,
                0, row * Row, width, outfit.Name, current ? buttonStyle : rowStyle));
            row++;
        }
        if (row == 0) list.Children.Add(Label("nw.noChoice", "No outfits saved yet.", 0, 0, width));
        w.Add(list);
    }

    static IEnumerable<string> QualityLines(Assignment a)
    {
        foreach (var (title, chances, grades) in new[]
                 {
                     ("Clothing quality", a.ClothingQuality, Quality.ClothingGrades),
                     ("Weapon quality", a.WeaponQuality, Quality.WeaponGrades)
                 })
        {
            int total = Quality.Total(chances, grades);
            if (total == 0) continue;
            yield return title;
            foreach (var grade in grades.Where(g => Quality.Chance(chances, g) > 0))
                yield return $"  {grade}: {Quality.Chance(chances, grade) * 100f / total:0.#}%";
        }
    }

    // The NPC wearing the assignment as it is now, saved or not: full body above, close-up below.
    void BuildPreview(IList<UiNode> w, Assignment draft)
    {
        // Only useful if some piece is neither sure nor impossible.
        bool varies = preview.Available && (!TitleMenu.Showing || TitleMenu.HasPreview)
            && (draft.Enabled ? chances : Gear.Chances(data, OriginalGear(), new())).Values.Any(c => c is > 0 and < 100);
        var title = Trying is { } item ? "TRYING: " + ItemName(item) : Roll != 0 ? "RANDOM PICK " + rolls
            : preview.CanTurn ? "PREVIEW (drag to turn)" : "PREVIEW";
        int titleWidth = varies ? right.Width - 104 : right.Width;
        w.Add(Label("nw.previewTitle", Fit(title, titleWidth), right.X, TitleY, titleWidth));
        if (varies) w.Add(Button("nw.randomize", "Randomize", randomize, right.X + right.Width - 100, TitleY - 2, 100, "", centeredStyle));
        if (!preview.Available)
        {
            w.Add(Label("nw.previewOff", "Not available in this Meitou version", right.X, ListY, right.Width));
            return;
        }

        if (TitleMenu.Showing && !TitleMenu.HasPreview)
        {
            w.Add(Label("nw.previewOff", "Only while playing, or with the", right.X, ListY, right.Width));
            w.Add(Label("nw.previewOff2", "Meitou style of the main menu", right.X, ListY + 22, right.Width));
            return;
        }

        var shown = draft.Clothing.Concat(draft.Weapons).GroupBy(GroupOf)
            .Select(g => Worn(selected!.StringId, g.Key, g)).OfType<string>().ToList();
        if (Trying is { } tried) (draft, shown) = WithTried(draft, shown, tried);
        int size = Math.Min(right.Width, (bottom - ListY - 36) / 2), x = right.X + (right.Width - size) / 2;
        int side = preview.CanTurn ? 44 : 0; // room for the turn buttons
        Portrait(w, "nw.full", draft, shown, PreviewView.Full, x, ListY, size);
        w.Add(Button("nw.closeUp", "Close-up: " + (closeUp == PreviewView.Upper ? "upper body" : "lower body"), cycleView,
            x + side, ListY + size + 6, size - 2 * side, "", centeredStyle));
        if (preview.CanTurn)
        {
            w.Add(Button("nw.turnLeft", "<", turn, x, ListY + size + 6, 40, "left", centeredStyle));
            w.Add(Button("nw.turnRight", ">", turn, x + size - 40, ListY + size + 6, 40, "right", centeredStyle));
        }
        Portrait(w, "nw.close-up", draft, shown, closeUp, x, ListY + size + 36, size);
    }

    // The gear as it would look after adding an item: a copy, so the assignment does not change.
    (Assignment Draft, List<string> Shown) WithTried(Assignment draft, List<string> shown, string item)
    {
        var copy = draft.Copy();
        copy.Enabled = true;
        var items = data.Find(item)?.Type == FcsRecordType.Weapon ? copy.Weapons : copy.Clothing;
        if (!items.Contains(item)) items.Add(item);
        return (copy, shown.Where(x => GroupOf(x) != GroupOf(item)).Append(item).ToList());
    }

    void Portrait(IList<UiNode> w, string id, Assignment draft, List<string> shown, PreviewView view, int x, int y, int size)
    {
        var portrait = preview.Portrait(selected!, draft, shown, view, out var state, Roll);
        rolled = Roll == 0 ? null : preview.GearIn(portrait);
        var frame = new UiNode(id + ".frame", UiNodeKind.Panel)
        {
            Style = pictureStyle, Placement = At(x, y, size, size),
            Action = preview.CanTurn ? drag : "", Pointer = preview.CanTurn ? UiPointerEvents.Drag : UiPointerEvents.None
        };
        if (state == PreviewState.Ready)
            frame.Children.Add(new UiNode(id, UiNodeKind.Image) { Portrait = portrait, Placement = At(0, 0, size, size) });
        else
            frame.Children.Add(Label(id + ".text", state == PreviewState.Loading ? "Loading..." : "No preview for this NPC",
                12, 12, size - 24));
        w.Add(frame);
    }

    void BuildQuality(IList<UiNode> w)
    {
        var draft = Shown;
        w.Add(Label("nw.qualityTitle", "QUALITY", left.X, ToolbarY, left.Width - 90));
        w.Add(Button("nw.cancel", "Done", cancel, left.X + left.Width - 80, ToolbarY, 80, "", centeredStyle));
        w.Add(Label("nw.qualityHelp1", "Chance of each quality, in %. Rolled for each piece.", left.X, 70, left.Width));
        w.Add(Label("nw.qualityHelp2", "Empty: the NPC's own quality (see ORIGINAL).", left.X, 92, left.Width));

        int y = 126;
        foreach (var (key, title, chances, grades) in new[]
                 {
                     ("c", "Clothing", draft.ClothingQuality, Quality.ClothingGrades),
                     ("w", "Weapons", draft.WeaponQuality, Quality.WeaponGrades)
                 })
        {
            int total = Quality.Total(chances, grades);
            var sum = total is 0 or 100 ? "" : $"  (total {total}, scaled to 100)";
            w.Add(Label("nw.q." + key, title + sum, left.X, y, left.Width - 90));
            w.Add(Button("nw.qclear." + key, "Clear", clearQuality, left.X + left.Width - 80, y, 80, key, centeredStyle));
            y += 30;
            foreach (var grade in grades)
            {
                int chance = Quality.Chance(chances, grade);
                w.Add(Label($"nw.q.{key}.{grade}", grade, left.X + 12, y, 140));
                w.Add(TextBox($"nw.qbox.{key}.{grade}", chance == 0 ? "" : chance.ToString(), setQuality,
                    left.X + 160, y, 60, 3, $"{key}:{grade}"));
                w.Add(Label($"nw.qpct.{key}.{grade}", "%", left.X + 228, y, 30));
                y += Row + 2;
            }
            y += 14;
        }
    }

    void BuildOutfits(IList<UiNode> w)
    {
        w.Add(Label("nw.outfitsTitle", $"OUTFITS: {outfits.Count}", left.X, ToolbarY, left.Width - 90));
        w.Add(Button("nw.cancel", "Done", cancel, left.X + left.Width - 80, ToolbarY, 80, "", centeredStyle));
        w.Add(Label("nw.outfitSearchLabel", "Search:", left.X, 70, 60));
        SearchBox(w, "nw.outfitSearch", outfitFilter, filterOutfits, "outfit");

        const int top = 104;
        var list = Scroll("nw.outfitList", left.X, top, left.Width, bottom);
        int width = left.Width - 18, y = 0, n = 0;
        foreach (var outfit in outfits.Where(o => o.Name.Contains(outfitFilter.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            var gear = new Assignment();
            outfit.ApplyTo(gear);
            gear.Outfit = ""; // to list the contents
            bool open = outfit.Name == openOutfit;
            bool own = IsOwn(outfit);
            var note = "  " + Summary(gear) + (own ? " *" : "");
            list.Children.Add(Button("nw.outfit." + n++, Fit((open ? "- " : "+ ") + outfit.Name, width - note.Length * 8) + note,
                showOutfit, 0, y, width, outfit.Name, open ? buttonStyle : rowStyle));
            y += Row;
            if (!open) continue;

            void Line(string text)
            {
                list.Children.Add(Label("nw.of." + n++, Fit(text, width - 12), 12, y, width - 12));
                y += Row;
            }
            if (naming == Naming.Rename) BuildNameBox(list.Children, "nw.rename", saveOutfitName, 12, y, width - 12);
            else
            {
                int free = width - 12 - 3 * 6, x = 12;
                foreach (var (id, text, action, share) in new[]
                         {
                             ("nw.applyOutfit", "Apply outfit", applyOutfit, 36), ("nw.renameOutfit", "Rename", renameOutfit, 24),
                             ("nw.editOutfit", "Edit", editOutfit, 17), ("nw.deleteOutfit", "Delete", deleteOutfit, 23)
                         })
                {
                    list.Children.Add(Button(id, text, action, x, y, free * share / 100, outfit.Name, centeredStyle));
                    x += free * share / 100 + 6;
                }
            }
            y += Row;
            if (own && sharedOutfits.Any(o => o.IsNamed(outfit.Name)))
            {
                list.Children.Add(Button("nw.useShared", "Use shared version", useShared, 12, y, width - 12, outfit.Name, centeredStyle));
                y += Row;
            }
            if (own) Line("* Version of this profile only");
            if (OthersWithOwn(outfit) is { Count: > 0 } names) Line("Own version in: " + string.Join(", ", names));
            Line($"NPCs using it: {Followers(outfit)}");
            Line("Mode: " + outfit.Mode);
            foreach (var (name, items) in Grouped(outfit.Clothing, outfit.Weapons, x => x))
            {
                Line(name);
                foreach (var item in items) Line("  " + ItemName(item)
                    + (outfit.Weights.TryGetValue(item, out var weight) ? $"  (weight {weight})" : ""));
            }
            foreach (var line in QualityLines(gear)) Line(line);
        }
        if (n == 0)
            list.Children.Add(Label("nw.noOutfits", outfits.Count == 0 ? "No outfits saved yet." : "No outfits found.", 0, 0, width));
        w.Add(list);
    }

    void BuildPicker(IList<UiNode> w)
    {
        bool isWeapon = panel == LeftPanel.Weapons;
        var source = isWeapon ? weapons : armour;
        Func<GameRecord, int> typeOf = isWeapon ? WeaponType : ArmourClass;
        var typeNames = isWeapon ? WeaponTypeNames : ClassNames;

        // Each list counts what the other filters leave, so its numbers match the result of picking it.
        IEnumerable<GameRecord> Filtered(ItemList except) => source.Where(r =>
            Matches(r, itemFilter, except == ItemList.Mod ? null : itemMod)
            && (except == ItemList.Type || typeFilter is null || typeOf(r) == typeFilter)
            && (except == ItemList.Material || materialFilter is null || ArmourMaterial(r) == materialFilter));

        var matches = Filtered(ItemList.None).ToList();
        int half = (left.Width - 8) / 2;
        w.Add(Label("nw.pickTitle", $"{(isWeapon ? "WEAPONS" : "CLOTHING")}: {matches.Count}", left.X, ToolbarY, left.Width - 90));
        w.Add(Button("nw.cancel", "Done", cancel, left.X + left.Width - 80, ToolbarY, 80, "", centeredStyle));
        w.Add(Label("nw.itemSearchLabel", "Search:", left.X, 70, 60));
        SearchBox(w, "nw.itemSearch", itemFilter, filterItems, "item");
        w.Add(Button("nw.itemMod", Fit("Mod: " + (itemMod ?? "All"), left.Width), itemMods, left.X, 100, left.Width));
        w.Add(Button("nw.type", "Type: " + (typeFilter is { } t ? typeNames[t] : "All"), itemTypes,
            left.X, 130, isWeapon ? left.Width : half));
        if (!isWeapon)
            w.Add(Button("nw.material", "Material: " + (materialFilter is { } m ? MaterialNames[m] : "All"),
                armourMaterials, left.X + half + 8, 130, half));

        const int top = 162;
        switch (choosing)
        {
            case ItemList.Mod:
                BuildModList(w, "nw.itemModList", Filtered(ItemList.Mod), setItemMod, top);
                return;
            case ItemList.Type:
                BuildValueList(w, "nw.typeList", Filtered(ItemList.Type), typeOf, typeNames, setType, top);
                return;
            case ItemList.Material:
                BuildValueList(w, "nw.materialList", Filtered(ItemList.Material), ArmourMaterial, MaterialNames, setMaterial, top);
                return;
        }

        var rows = Sectioned(matches, true, ref itemPage, out bool canFold);
        if (canFold) FoldAllButton(w, rows, left.X + left.Width - 196, ToolbarY);

        var draft = Shown;
        var page = SectionPage(w, "nw.itemPage", rows, ref itemPage, itemPaging);
        var repeated = page.Select(r => r.Item?.Name).OfType<string>().GroupBy(n => n)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var list = Scroll($"nw.items.{panel}.{itemPage}", left.X, top, left.Width, bottom - 30);
        int width = left.Width - 18, row = 0;
        foreach (var (section, item, count) in page)
        {
            if (item is null) list.Children.Add(Heading(section, count, canFold, row, width));
            else
            {
                // The source mod is only shown to tell apart items that share a name.
                var text = repeated.Contains(item.Name) ? $"{item.Name}  [{item.DefinedBy}]" : item.Name;
                bool added = draft.Clothing.Contains(item.StringId) || draft.Weapons.Contains(item.StringId);
                const int addWidth = 60;
                int nameWidth = width - 12 - addWidth - 4;
                list.Children.Add(Button("nw.item." + row, Fit((item.StringId == Trying ? "> " : "") + text, nameWidth), tryOn,
                    12, row * Row, nameWidth, item.StringId, added ? buttonStyle : rowStyle));
                list.Children.Add(Button("nw.add." + row, added ? "Added" : "Add", pick,
                    width - addWidth, row * Row, addWidth, item.StringId, centeredStyle));
            }
            row++;
        }
        w.Add(list);
    }

    // Sections of the item picker, in the order they are listed.
    static readonly string[] SlotNames = Gear.Slots.Select(s => s.Name).Append("Other").ToArray();

    string[] SectionNames(LeftPanel panel) => panel switch
    {
        LeftPanel.Npcs => factions.Names,
        LeftPanel.Weapons => WeaponTypeNames,
        _ => SlotNames
    };

    int SectionOf(LeftPanel panel, GameRecord item)
    {
        if (panel == LeftPanel.Npcs) return factions.Of(item)[0];
        if (panel == LeftPanel.Weapons) return WeaponType(item);
        int index = Array.FindIndex(Gear.Slots, s => s.Slot == Gear.Slot(item));
        return index >= 0 ? index : SlotNames.Length - 1;
    }

    // Every section is a heading (no item) and, unless it is folded, its items by name. A lone section has nothing to fold.
    // Count is the size of the section. Without sections, only the items.
    List<(int Section, GameRecord? Item, int Count)> Sectioned(List<GameRecord> matches, bool inSections, ref int page, out bool canFold)
    {
        canFold = false;
        if (!inSections) return matches.Select(r => (0, (GameRecord?)r, 0)).ToList();

        var sections = matches.GroupBy(r => SectionOf(panel, r)).OrderBy(g => g.Key).ToList();
        canFold = sections.Count > 1;
        var rows = new List<(int Section, GameRecord? Item, int Count)>();
        foreach (var section in sections)
        {
            int count = section.Count();
            if (section.Key == jumpTo) page = rows.Count / PageSize;
            rows.Add((section.Key, null, count));
            if (!canFold || !folded.Contains((panel, section.Key))) rows.AddRange(section.Select(r => (section.Key, (GameRecord?)r, count)));
        }
        jumpTo = null;
        return rows;
    }

    // One page of rows. If it starts inside a section, its heading is repeated.
    List<(int Section, GameRecord? Item, int Count)> SectionPage(IList<UiNode> w, string id,
        List<(int Section, GameRecord? Item, int Count)> rows, ref int page, string action)
    {
        var shown = Page(w, id, rows, ref page, action);
        if (shown.Count > 0 && shown[0] is { Item: not null, Count: > 0 } first) shown.Insert(0, (first.Section, null, first.Count));
        return shown;
    }

    UiNode Heading(int section, int count, bool canFold, int row, int width)
    {
        var sign = !canFold ? "" : folded.Contains((panel, section)) ? "+ " : "- ";
        var note = $"  ({count})";
        return Button("nw.section." + section, Fit(sign + SectionNames(panel)[section], width - note.Length * 8) + note, foldSection,
            0, row * Row, width, canFold ? section.ToString() : "", sectionStyle);
    }

    void FoldAllButton(IList<UiNode> w, List<(int Section, GameRecord? Item, int Count)> rows, int x, int y)
    {
        bool anyOpen = rows.Any(r => r.Item is not null);
        w.Add(Button("nw.foldAll", anyOpen ? "Collapse all" : "Expand all", foldAll, x, y, 108, anyOpen ? "fold" : "unfold", centeredStyle));
    }
}
