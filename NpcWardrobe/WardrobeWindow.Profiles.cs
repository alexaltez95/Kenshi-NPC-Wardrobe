using Meitou.Game.Ui;

namespace NpcWardrobe;

// Profiles: each one has its own assignments and, if wanted, its own versions of the shared outfits.
sealed partial class WardrobeWindow
{
    // What the list shows of each profile. Read again only after a change; Npcs is null when its file cannot be read.
    sealed record ProfileInfo(string Name, int? Npcs, List<string> OwnOutfits);
    List<ProfileInfo> profiles = new();
    List<Outfit> sharedOutfits = new();
    string openProfile = "";

    // An outfit waiting to know which profiles to save it for, and the NPC it was made on.
    (string Npc, Outfit Outfit)? asking;

    string editProfiles = "", showProfile = "", newProfile = "", saveNewProfile = "", useProfile = "", copyProfile = "", saveCopy = "",
        renameProfile = "", saveProfileName = "", deleteProfile = "", saveHere = "", saveEverywhere = "", cancelSave = "", useShared = "";

    void RegisterProfiles(UiRegistration ui)
    {
        editProfiles = ui.RegisterAction("editProfiles", c =>
        {
            panel = panel == LeftPanel.Profiles ? LeftPanel.Npcs : LeftPanel.Profiles;
            openProfile = Store.Active;
            naming = Naming.None;
            ListProfiles();
        });
        showProfile = ui.RegisterAction("showProfile", c =>
        {
            openProfile = openProfile == c.Argument ? "" : c.Argument;
            naming = Naming.None;
        });
        newProfile = ui.RegisterAction("newProfile", c => { if (!IsEditing()) StartNaming(Naming.NewProfile, ""); });
        saveNewProfile = ui.RegisterAction("saveNewProfile", c => CreateProfile(null));
        useProfile = ui.RegisterAction("useProfile", c => UseProfile(c.Argument));
        copyProfile = ui.RegisterAction("copyProfile", c => { if (!IsEditing()) StartNaming(Naming.CopyProfile, FreeName(c.Argument)); });
        saveCopy = ui.RegisterAction("saveCopy", c => CreateProfile(openProfile));
        renameProfile = ui.RegisterAction("renameProfile", c => { if (!IsEditing()) StartNaming(Naming.RenameProfile, c.Argument); });
        saveProfileName = ui.RegisterAction("saveProfileName", c => RenameProfile());
        deleteProfile = ui.RegisterAction("deleteProfile", c => DeleteProfile(c.Argument));
        saveHere = ui.RegisterAction("saveHere", c => Answer(false));
        saveEverywhere = ui.RegisterAction("saveEverywhere", c => Answer(true));
        cancelSave = ui.RegisterAction("cancelSave", c =>
        {
            asking = null;
            status = "Outfit not saved.";
        });
        useShared = ui.RegisterAction("useShared", c => UseShared(c.Argument));
    }

    void ListProfiles() => profiles = Store.Profiles().Select(name =>
    {
        try
        {
            var profile = Store.Load(name);
            return new ProfileInfo(name, profile.Assignments.Count, profile.Outfits.Select(o => o.Name).ToList());
        }
        catch (Exception e)
        {
            log("NpcWardrobe: " + e);
            return new ProfileInfo(name, null, new());
        }
    }).ToList();

    // Whether the profile in use has its own version of an outfit.
    bool IsOwn(Outfit outfit) => config.Outfits.Any(o => o.IsNamed(outfit.Name));

    List<string> OthersWithOwn(Outfit outfit) => profiles
        .Where(p => !Store.Same(p.Name, Store.Active) && p.OwnOutfits.Any(outfit.IsNamed)).Select(p => p.Name).ToList();

    void AskWhere(Outfit outfit, int others)
    {
        asking = (selected!.StringId, outfit);
        status = $"Save \"{outfit.Name}\" for which profiles?";
        if (others > 0) status += $" Other NPCs that change here: {others}.";
        if (OthersWithOwn(outfit) is { Count: > 0 } names) status += $" \"All\" also replaces the version of: {string.Join(", ", names)}.";
    }

    // The outfit being asked about, until the NPC or the gear shown is another.
    Outfit? Asking
    {
        get
        {
            if (asking is not { } a) return null;
            if (selected?.StringId != a.Npc || CurrentOutfit() is not { } current || !Outfit.From(current.Name, Shown).SameAs(a.Outfit)) asking = null;
            return asking?.Outfit;
        }
    }

    void Answer(bool everywhere)
    {
        if (Asking is not { } outfit) return;
        asking = null;
        StoreOutfit(outfit, everywhere);
    }

    void UseShared(string name)
    {
        if (IsEditing() || !Confirmed($"Click Use shared version again to drop this profile's version of \"{name}\".")) return;
        if (ChangeOutfits(false, (shared, profiles) => profiles[0].Outfits.RemoveAll(o => o.IsNamed(name)) > 0))
            status = $"This profile uses the shared version of \"{name}\" again. IMPORT your save to see it.";
    }

    // Another profile cannot keep the unsaved changes of this one.
    bool CanLeave() => !IsEditing() && (drafts.Count == 0
        || Confirmed($"NPCs with unsaved changes: {drafts.Count}. Save them first, or click again to lose them."));

    void UseProfile(string name)
    {
        if (Store.Same(name, Store.Active) || !CanLeave()) return;
        Try(() =>
        {
            Store.Load(name); // one that cannot be read is not used
            Store.Active = name;
            Entered(false);
            status = $"Profile \"{name}\" in use. Now IMPORT your save, no restart needed (loading is not enough).";
        });
    }

    // Shows the profile that is now in use.
    void Entered(bool keepDrafts)
    {
        if (!keepDrafts)
        {
            drafts.Clear();
            basedOn.Clear();
            choices.Clear();
            roll = rolls = 0;
        }
        naming = Naming.None;
        asking = null;
        openProfile = Store.Active;
        saved.Clear();
        Reload();
        ChangeOutfits(false, (shared, profiles) => false);
    }

    // Makes an empty profile, or a copy of another, and uses it. A copy of the one in use takes its unsaved changes along:
    // to try something without touching the original.
    void CreateProfile(string? source)
    {
        var name = typedName.Trim();
        if (!IsFreeProfile(name, null)) return;
        bool keep = source is not null && Store.Same(source, Store.Active);
        if (!keep && !CanLeave()) return;
        Try(() =>
        {
            Store.Save(name, source is null ? new Config() : Store.Load(source));
            Store.Active = name;
            Entered(keep);
            status = source is null ? $"Profile \"{name}\" created and in use. It has no changes yet." : $"Profile \"{name}\" created from \"{source}\" and in use."
                + (drafts.Count > 0 ? " Your unsaved changes are now in this one." : "");
        });
    }

    void RenameProfile()
    {
        var name = typedName.Trim();
        var old = openProfile;
        if (IsEditing() || Store.IsDefault(old) || !IsFreeProfile(name, old)) return;
        Try(() =>
        {
            Store.RenameProfile(old, name);
            naming = Naming.None;
            openProfile = name;
            ListProfiles();
            status = $"Profile \"{old}\" is now \"{name}\".";
        });
    }

    void DeleteProfile(string name)
    {
        bool isActive = Store.Same(name, Store.Active);
        if (IsEditing() || Store.IsDefault(name) || !Confirmed($"Click Delete again to delete the profile \"{name}\" and its assignments."
                + (isActive ? " Default will be used." : ""))) return;
        Try(() =>
        {
            Store.DeleteProfile(name);
            if (isActive) Entered(false);
            else ListProfiles();
            status = $"Profile \"{name}\" deleted." + (isActive ? " Default is in use: IMPORT your save to see it." : "");
        });
    }

    bool IsFreeProfile(string name, string? renamed)
    {
        if (Store.NameProblem(name) is { } problem) status = problem;
        else if (Store.Profiles().Any(p => Store.Same(p, name) && !(renamed is not null && Store.Same(p, renamed))))
            status = $"\"{name}\" already exists. Type another name.";
        else return true;
        return false;
    }

    static string FreeName(string source)
    {
        var used = Store.Profiles();
        var stem = source.Length > 30 ? source[..30].TrimEnd() : source;
        for (int i = 2; ; i++)
            if (!used.Any(p => Store.Same(p, $"{stem} {i}"))) return $"{stem} {i}";
    }

    void Try(Action action, string failed = "Could not change the profile (see log)")
    {
        try { action(); }
        catch (Exception e)
        {
            status = failed;
            log("NpcWardrobe: " + e);
        }
    }

    void BuildProfiles(IList<UiNode> w)
    {
        w.Add(Label("nw.profilesTitle", $"PROFILES: {profiles.Count}", left.X, ToolbarY, left.Width - 90));
        w.Add(Button("nw.cancel", "Done", cancel, left.X + left.Width - 80, ToolbarY, 80, "", centeredStyle));
        if (naming == Naming.NewProfile) BuildNameBox(w, "nw.newProfile", saveNewProfile, left.X, 70, left.Width);
        else
        {
            int half = (left.Width - 8) / 2;
            w.Add(Button("nw.newProfile", "New empty profile", newProfile, left.X, 70, half, "", centeredStyle));
            w.Add(Button("nw.patches", $"Patches ({Patches.Loaded.Count})", showPatches, left.X + half + 8, 70, half, "", centeredStyle));
        }

        var list = Scroll("nw.profileList", left.X, 104, left.Width, bottom);
        int width = left.Width - 18, y = 0, n = 0;
        foreach (var profile in profiles)
        {
            bool open = profile.Name == openProfile, active = Store.Same(profile.Name, Store.Active);
            var note = profile.Npcs is { } count ? $"  ({count} NPCs)" : "  (cannot be read)";
            list.Children.Add(Button("nw.p." + n++, Fit((active ? "> " : "   ") + profile.Name, width - note.Length * 8) + note, showProfile,
                0, y, width, profile.Name, active ? buttonStyle : rowStyle));
            y += Row;
            if (!open) continue;

            if (naming is Naming.CopyProfile or Naming.RenameProfile)
                BuildNameBox(list.Children, "nw.nameProfile", naming == Naming.CopyProfile ? saveCopy : saveProfileName, 12, y, width - 12);
            else
            {
                var buttons = new List<(string Id, string Text, string Action)>();
                if (!active) buttons.Add(("nw.useProfile", "Use", useProfile));
                buttons.Add(("nw.copyProfile", "Duplicate", copyProfile));
                if (!Store.IsDefault(profile.Name))
                {
                    buttons.Add(("nw.renameProfile", "Rename", renameProfile));
                    buttons.Add(("nw.deleteProfile", "Delete", deleteProfile));
                }
                int each = (width - 12 - 6 * (buttons.Count - 1)) / buttons.Count, x = 12;
                foreach (var (id, text, action) in buttons)
                {
                    list.Children.Add(Button(id, text, action, x, y, each, profile.Name, centeredStyle));
                    x += each + 6;
                }
            }
            y += Row;
            foreach (var outfit in profile.OwnOutfits)
            {
                list.Children.Add(Label("nw.po." + n++, Fit("Own outfit version: " + outfit, width - 12), 12, y, width - 12));
                y += Row;
            }
        }
        w.Add(list);
    }
}
