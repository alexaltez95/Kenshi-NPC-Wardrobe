using Meitou.Data;
using Meitou.Game.Ui;

namespace NpcWardrobe;

// Patches: the ones enabled in the launcher, and making one from the profile in use.
sealed partial class WardrobeWindow
{
    Dictionary<string, (Patch Patch, Assignment Assignment)> patched = new(); // by NPC ID, with the profile in use
    HashSet<string> fromPatch = new(); // NPCs that use the patch and keep a saved assignment for later

    string patchName = "";
    HashSet<string> leftOut = new(); // NPCs not to export
    int exportPage;

    string showPatches = "", togglePatch = "", startExport = "", namePatch = "", exportPatch = "", includeNpc = "", includeAll = "",
        exportPaging = "", usePatch = "", useOwn = "";

    void RegisterPatches(UiRegistration ui)
    {
        showPatches = ui.RegisterAction("showPatches", c =>
        {
            panel = LeftPanel.Patches;
            naming = Naming.None;
        });
        togglePatch = ui.RegisterAction("togglePatch", c => TogglePatch(c.Argument));
        startExport = ui.RegisterAction("startExport", c =>
        {
            panel = LeftPanel.Export;
            exportPage = 0;
            patchName = config.Patch?.Name ?? "";
            leftOut = new(config.Patch?.LeftOut ?? new());
        });
        namePatch = ui.RegisterAction("namePatch", c => patchName = c.Text ?? "");
        exportPatch = ui.RegisterAction("exportPatch", c => ExportPatch());
        includeNpc = ui.RegisterAction("includeNpc", c => { if (!leftOut.Remove(c.Argument)) leftOut.Add(c.Argument); });
        includeAll = ui.RegisterAction("includeAll", c => leftOut = c.Argument == "all" ? new() : Exportable().Select(e => e.Npc.StringId).ToHashSet());
        exportPaging = ui.RegisterAction("exportPaging", c => exportPage += c.Argument == "next" ? 1 : -1);
        usePatch = ui.RegisterAction("usePatch", c => ChooseSource(true));
        useOwn = ui.RegisterAction("useOwn", c => ChooseSource(false));
    }

    // The user's own assignment of an NPC, unsaved or saved; null when it has none or an empty one.
    Assignment? Own(string id) =>
        (drafts.GetValueOrDefault(id) ?? saved.GetValueOrDefault(id)) is { } a && !Patches.SaysNothing(a) ? a : null;

    // The patch that an NPC gets its assignment from, if any.
    Patch? PatchOf(string id) => patched.TryGetValue(id, out var p) && (fromPatch.Contains(id) || Own(id) is null) ? p.Patch : null;

    // Whether an NPC uses a patch while the profile keeps another assignment for it.
    bool KeepsOwn(string id) => fromPatch.Contains(id) && patched.ContainsKey(id);

    // Changing the gear of such an NPC would replace the assignment that is kept, so it has to be back in use first.
    bool UsesPatch()
    {
        if (!KeepsOwn(selected!.StringId)) return false;
        status = "This NPC uses the patch. Click Use profile to go back to your own gear and change it.";
        return true;
    }

    // Switches the selected NPC between the patch and the profile's own assignment, which is never lost. Saved at once.
    void ChooseSource(bool patch)
    {
        if (selected is null || IsEditing()) return;
        var id = selected.StringId;
        if (patch && drafts.ContainsKey(id)
            && !Confirmed("This NPC has unsaved changes. Save them first, or click Use patch again to lose them.")) return;
        Try(() =>
        {
            var profile = Store.Load();
            profile.FromPatch.Remove(id);
            if (patch) profile.FromPatch.Add(id);
            Store.Save(Store.Active, profile);
            if (patch)
            {
                drafts.Remove(id);
                basedOn.Remove(id);
            }
            Reload();
            status = (patch ? "This NPC uses the patch. Your own gear is kept." : "This NPC uses the profile's own gear.")
                + " Now IMPORT your save, no restart needed.";
        });
    }

    void TogglePatch(string name) => Try(() =>
    {
        var profile = Store.Load();
        bool on = profile.PatchesOff.RemoveAll(p => Store.Same(p, name)) > 0;
        if (!on) profile.PatchesOff.Add(name);
        Store.Save(Store.Active, profile);
        Reload();
        status = $"\"{name}\" is {(on ? "enabled" : "disabled")} in this profile. Now IMPORT your save, no restart needed (loading is not enough).";
    });

    // What can go in a patch: the saved assignments of the profile in use, not those that come from other patches.
    List<(GameRecord Npc, Assignment Assignment)> Exportable() => saved.Where(s => s.Value.Enabled && !s.Value.IsEmpty())
        .Select(s => (Npc: data.Find(s.Key)!, s.Value)).OrderBy(e => e.Npc.Name, StringComparer.OrdinalIgnoreCase).ToList();

    void ExportPatch()
    {
        var name = patchName.Trim();
        var chosen = Exportable().Where(e => !leftOut.Contains(e.Npc.StringId)).Select(e =>
        {
            var a = e.Assignment.Copy();
            a.Npc = e.Npc.StringId;
            foreach (var items in new[] { a.Clothing, a.Weapons }) items.RemoveAll(i => data.Find(i) is null); // of mods no longer enabled
            return a;
        }).Where(a => !a.IsEmpty()).ToList();
        if (chosen.Count == 0) status = "Tick at least one NPC first.";
        else if (Patches.NameProblem(name) is { } problem) status = problem;
        else if (!Patches.Exists(name) || Confirmed($"\"{name}\" already exists. Click Export again to replace its NPCs with these."))
            Try(() =>
            {
                Patches.Export(data, name, chosen);
                var profile = Store.Load();
                profile.Patch = new PatchExport { Name = name, LeftOut = leftOut.ToList() };
                Store.Save(Store.Active, profile);
                Reload();
                status = $"Patch with {chosen.Count} NPCs saved in Kenshi\\mods\\{name}. Restart to see it in the launcher.";
            }, "Could not save the patch (see log)");
    }

    void BuildPatches(IList<UiNode> w)
    {
        w.Add(Label("nw.patchesTitle", $"PATCHES: {Patches.Loaded.Count}", left.X, ToolbarY, left.Width - 90));
        w.Add(Button("nw.back", "Back", editProfiles, left.X + left.Width - 80, ToolbarY, 80, "", centeredStyle));
        w.Add(Button("nw.startExport", "Export this profile as a patch", startExport, left.X, 70, left.Width, "", centeredStyle));

        var list = Scroll("nw.patchList", left.X, 104, left.Width, bottom);
        int width = left.Width - 18, y = 0, n = 0;
        void Line(string text)
        {
            list.Children.Add(Label("nw.pl." + n++, Fit(text, width - 12), 12, y, width - 12));
            y += Row;
        }
        foreach (var patch in Patches.Loaded)
        {
            bool on = patch.Problem is null && Patches.IsOn(patch, config);
            int used = patched.Count(p => PatchOf(p.Key) == patch);
            var note = $"  ({patch.Assignments.Count} NPCs{(on ? "" : ", off")})";
            list.Children.Add(Label("nw.patch." + n, Fit(patch.Name, width - 86 - note.Length * 8) + note, 0, y, width - 82));
            if (patch.Problem is null)
                list.Children.Add(Button("nw.togglePatch." + n, on ? "Disable" : "Enable", togglePatch,
                    width - 76, y, 76, patch.Name, centeredStyle));
            n++;
            y += Row;
            if (patch.Problem is { } problem) Line("Not used: " + problem);
            if (on && used < patch.Assignments.Count) Line($"Used for {used}, the rest is overridden");
            foreach (var mod in patch.MissingMods) Line("Mod not enabled: " + mod);
            if (patch.SkippedNpcs > 0) Line($"NPCs you do not have: {patch.SkippedNpcs}");
            if (patch.SkippedItems > 0) Line($"Items you do not have: {patch.SkippedItems}");
        }
        if (n == 0)
        {
            Line("No patches are enabled.");
            Line("Enable them in the launcher, like any mod.");
        }
        w.Add(list);
    }

    void BuildExport(IList<UiNode> w)
    {
        var npcs = Exportable();
        var chosen = npcs.Where(e => !leftOut.Contains(e.Npc.StringId)).ToList();
        w.Add(Label("nw.exportTitle", $"EXPORT: {chosen.Count} of {npcs.Count} NPCs", left.X, ToolbarY, left.Width - 90));
        w.Add(Button("nw.back", "Back", showPatches, left.X + left.Width - 80, ToolbarY, 80, "", centeredStyle));
        w.Add(Label("nw.patchNameLabel", "Name:", left.X, 70, 48));
        w.Add(TextBox("nw.patchName", patchName, namePatch, left.X + 50, 70, left.Width - 138, 40));
        w.Add(Button("nw.export", "Export", exportPatch, left.X + left.Width - 80, 70, 80, "", centeredStyle));
        int half = (left.Width - 8) / 2;
        w.Add(Button("nw.includeAll", "Tick all", includeAll, left.X, 100, half, "all", centeredStyle));
        w.Add(Button("nw.includeNone", "Untick all", includeAll, left.X + half + 8, 100, half, "none", centeredStyle));

        var page = Page(w, "nw.exportPage", npcs, ref exportPage, exportPaging);
        var list = Scroll("nw.exportList." + exportPage, left.X, 132, left.Width, bottom - 30);
        int width = left.Width - 18, y = 0, n = 0;
        void Line(string text)
        {
            list.Children.Add(Label("nw.el." + n++, Fit(text, width), 0, y, width));
            y += Row;
        }
        if (npcs.Count == 0) Line("This profile has no saved NPCs yet.");
        if (drafts.Count > 0) Line($"Unsaved changes are not included: {drafts.Count}");
        foreach (var mod in Patches.Needs(data, chosen.Select(e => e.Assignment))) Line("Needs: " + mod);
        foreach (var (npc, a) in page)
        {
            var note = "  " + Summary(a);
            list.Children.Add(Button("nw.include." + n++, Fit((leftOut.Contains(npc.StringId) ? "[  ] " : "[x] ") + npc.Name, width - note.Length * 8) + note,
                includeNpc, 0, y, width, npc.StringId, rowStyle));
            y += Row;
        }
        w.Add(list);
    }
}
