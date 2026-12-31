using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Fcs;

namespace NpcWardrobe;

// What a patch file holds. A patch is a mod without code: a .mod with no records, which only names the mods it needs, and this file.
sealed class PatchFile
{
    public int Format { get; set; } = Patches.Format;
    public List<string> Requires { get; set; } = new();
    public List<Assignment> Assignments { get; set; } = new();
}

// A patch enabled in the launcher. Its assignments use IDs and only have what the loaded mods can provide.
sealed class Patch
{
    public required string Name { get; init; }
    public List<Assignment> Assignments { get; } = new();
    public List<string> MissingMods { get; } = new();
    public int SkippedNpcs { get; set; }
    public int SkippedItems { get; set; }
    public string? Problem { get; set; } // why it is not used
}

// What a profile remembers of the last patch made from it.
public sealed class PatchExport
{
    public string Name { get; set; } = "";
    public List<string> LeftOut { get; set; } = new(); // NPC IDs
}

// Patches other people made with this editor, and making them.
static class Patches
{
    public const int Format = 1;
    const string FileName = "npcwardrobe.patch.json";

    // In load order. Read once: which mods are enabled only changes with a restart.
    public static List<Patch> Loaded { get; private set; } = new();

    static string? modsFolder;     // Kenshi/mods
    static string ownModFile = ""; // this mod, which every patch needs
    static List<ModInfo> installed = new();

    public static void Load(GameDatabase data, string ownMod, Action<string> report)
    {
        Loaded = new();
        ownModFile = ownMod + ".mod";
        if (GameInstall.Locate() is not { } install)
        {
            report("Patches: the Kenshi folder was not found");
            return;
        }
        modsFolder = install.ModsDirectory;
        installed = ModList.Discover(install);
        var byFile = installed.ToDictionary(m => m.Name + ".mod", m => m.Folder);
        foreach (var file in data.Files)
        {
            if (!byFile.TryGetValue(file, out var folder)) continue;
            var path = Path.Combine(folder, FileName);
            if (!File.Exists(path)) continue;
            var patch = Read(data, path, Path.GetFileNameWithoutExtension(file), report);
            Loaded.Add(patch);
            report($"Patch: {patch.Name}, {patch.Assignments.Count} NPCs"
                + (patch.Problem is null ? "" : ". NOT USED: " + patch.Problem)
                + (patch.MissingMods.Count == 0 ? "" : ". Mods not enabled: " + string.Join(", ", patch.MissingMods))
                + (patch.SkippedNpcs + patch.SkippedItems == 0 ? "" : $". Skipped: {patch.SkippedNpcs} NPCs, {patch.SkippedItems} items"));
        }
    }

    // A patch that cannot be read never stops the others. The file comes from someone else, so nothing in it is taken for granted.
    static Patch Read(GameDatabase data, string path, string name, Action<string> report)
    {
        var patch = new Patch { Name = name };
        try
        {
            var file = Store.Read<PatchFile>(path) ?? throw new InvalidDataException("The file is empty: " + path);
            if (file.Format > Format)
            {
                patch.Problem = "made with a newer version";
                return patch;
            }
            patch.MissingMods.AddRange((file.Requires ?? new()).Where(m => m is not null
                && !data.Files.Contains(m, StringComparer.OrdinalIgnoreCase)).Distinct());
            foreach (var a in file.Assignments ?? new())
            {
                if (a is not { Enabled: true, Npc: not null }) continue;
                if (data.Find(a.Npc) is not { Type: FcsRecordType.Character })
                {
                    patch.SkippedNpcs++;
                    continue;
                }
                patch.SkippedItems += Clean(data, a);
                if (!a.IsEmpty()) patch.Assignments.Add(a);
            }
        }
        catch (Exception e)
        {
            patch.Assignments.Clear();
            patch.Problem = "its file cannot be read";
            report("ERROR: " + e);
        }
        return patch;
    }

    // Leaves only what can be used, and returns how many items the loaded mods do not have.
    static int Clean(GameDatabase data, Assignment a)
    {
        List<string> Known(List<string>? items, FcsRecordType type) =>
            (items ?? new()).Where(i => i is not null && data.Find(i)?.Type == type).Distinct().ToList();
        Dictionary<string, int> Chances(Dictionary<string, int>? chances) =>
            (chances ?? new()).ToDictionary(c => c.Key, c => Math.Clamp(c.Value, 0, 100));

        int listed = (a.Clothing?.Count ?? 0) + (a.Weapons?.Count ?? 0), clothing = a.Clothing?.Count ?? 0;
        a.Clothing = Known(a.Clothing, FcsRecordType.Armour);
        a.Weapons = Known(a.Weapons, FcsRecordType.Weapon);
        a.ClothingQuality = Chances(a.ClothingQuality);
        a.WeaponQuality = Chances(a.WeaponQuality);
        a.Weights ??= new();
        a.Outfit = ""; // the user's outfit of that name is another one
        a.Mode = a.Mode?.ToLowerInvariant() is "replace" or "add" ? a.Mode.ToLowerInvariant() : "slot";
        // Without some of its pieces, taking all the original clothing off would leave the NPC half naked.
        if (a.Mode == "replace" && a.Clothing.Count < clothing) a.Mode = "slot";
        return listed - a.Clothing.Count - a.Weapons.Count;
    }

    public static bool IsOn(Patch patch, Config profile) => !profile.PatchesOff.Any(p => Store.Same(p, patch.Name));

    // What the patches in use say of each NPC. When several have the same one, the last in the load order wins.
    public static Dictionary<string, (Patch Patch, Assignment Assignment)> ByNpc(Config profile)
    {
        var result = new Dictionary<string, (Patch, Assignment)>();
        foreach (var patch in Loaded.Where(p => IsOn(p, profile)))
            foreach (var a in patch.Assignments) result[a.Npc] = (patch, a);
        return result;
    }

    // Everything to apply: the profile's own assignments, and those of the patches for the NPCs it says nothing of
    // or that were told to use the patch.
    // An own assignment that is not enabled still counts: it keeps the NPC as the game has it.
    public static List<Assignment> Effective(GameDatabase data, Config profile)
    {
        var patched = ByNpc(profile);
        var own = profile.Assignments.Where(a => !SaysNothing(a)).ToList();
        if (patched.Count > 0)
            own.RemoveAll(a =>
            {
                if (Records.Find(data, a.Npc, FcsRecordType.Character) is not { Count: 1 } npc) return false;
                var id = npc[0].StringId;
                if (profile.FromPatch.Contains(id)) return patched.ContainsKey(id);
                patched.Remove(id);
                return false;
            });
        return own.Where(a => a.Enabled).Concat(patched.Values.Select(p => p.Assignment)).ToList();
    }

    public static bool SaysNothing(Assignment a) => a.Enabled && a.IsEmpty();

    // The mods some assignments need, in load order.
    public static List<string> Needs(GameDatabase data, IEnumerable<Assignment> assignments)
    {
        var files = assignments.SelectMany(a => a.Clothing.Concat(a.Weapons).Append(a.Npc))
            .Select(id => data.Find(id)?.DefinedBy).OfType<string>().ToHashSet();
        return data.Files.Where(f => files.Contains(f) && !LoadOrder.BaseFiles.Contains(f)).Distinct().ToList();
    }

    // Why a patch cannot have a name; null when it can.
    public static string? NameProblem(string name)
    {
        if (Store.NameProblem(name) is { } problem) return problem;
        if (name.Contains(',') || !GameNameEncoding.CanEncode(name)) return "A patch name cannot have commas or symbols that Kenshi does not know.";
        if (modsFolder is null) return "The Kenshi folder was not found, so there is nowhere to save the patch.";
        var folder = Path.Combine(modsFolder, name);
        // Only a patch is ever written over, never another mod.
        bool taken = Directory.Exists(folder) ? !Exists(name) && Directory.EnumerateFileSystemEntries(folder).Any()
            : installed.Any(m => Store.Same(m.Name, name));
        return taken ? $"There is already a mod called \"{name}\". Type another name." : null;
    }

    public static bool Exists(string name) => modsFolder is not null && File.Exists(Path.Combine(modsFolder, name, FileName));

    // Writes a patch as a local mod. If it exists, only its contents and the mods it needs change: what was typed in FCS stays.
    public static void Export(GameDatabase data, string name, List<Assignment> assignments)
    {
        var folder = Path.Combine(modsFolder!, name);
        var modFile = Path.Combine(folder, name + ".mod");
        var needs = Needs(data, assignments);
        var mod = File.Exists(modFile) ? FcsReader.ReadFile(modFile) : new FcsFile
        {
            Description = "NPC gear made with NPC In Game Editor, which is needed to use it.",
            Merge = new FcsMergeInfo(1, 0, []), DeleteRequests = [] // as in a new mod made in FCS
        };
        mod.Dependencies.Clear();
        mod.Dependencies.AddRange(needs.Append(ownModFile).Where(m => !m.Contains(',')).Distinct()); // the header separates them with commas

        Directory.CreateDirectory(folder);
        FcsWriter.WriteFile(mod, modFile + ".tmp");
        File.Move(modFile + ".tmp", modFile, true);
        Store.Save(Path.Combine(folder, FileName), new PatchFile { Requires = needs, Assignments = assignments });
    }
}
