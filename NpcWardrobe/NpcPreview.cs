using System.Collections;
using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Simulation;
using Meitou.Simulation.Population;

namespace NpcWardrobe;

enum PreviewView { Full, Upper, Lower }

enum PreviewState { Loading, Ready, Failed }

// Shows an NPC wearing gear that is not saved yet, without touching the game's data.
//
// The game can draw the portrait of a CHARACTER record, but only its head and only in the record's own gear.
// Two patches on its internal RecordPortraitLooks class change that for the portrait IDs made here:
//   Begin       - builds the look from the assignment being edited instead of the record;
//   AddRequests - frames the body instead of the head.
// A third one, on the portrait renderer, turns the character. Without it the preview only shows the front.
// Those internals can change between Meitou releases. If they do, Available is false and the editor works without a preview.
sealed class NpcPreview
{
    const string Prefix = "npcwardrobe.preview:";
    const string LooksType = "Meitou.Game.Host.RecordPortraitLooks";
    const string RendererPose = "BeginPortraitPose";

    // Centre and height of the picture, as fractions of the body's height.
    static readonly (float Centre, float Height)[] Framings = { (0.52f, 1.1f), (0.75f, 0.62f), (0.27f, 0.62f) };

    static NpcPreview? current;           // the one the patches serve
    static ConstructorInfo? entryConstructor;
    static PropertyInfo? entryNumber, requests, framing;
    static FieldInfo? entries;
    static long keyBit;
    static bool turnPatched;

    readonly GameDatabase data;
    readonly IAppearanceSource? appearances;
    readonly IReadOnlyDictionary<string, FcsRecord> originals;
    readonly Action<string> log;

    readonly Dictionary<string, int> numbers = new();              // what is worn -> index in looks
    readonly List<Task<CharacterAppearance?>> looks = new();
    readonly Dictionary<long, PreviewView> views = new();          // draw key of each preview -> what it frames

    public bool Available { get; }
    public bool CanTurn => Available && turnPatched;

    // How far the character is turned, in whole degrees from 0 to 359; 0 is the front.
    public int Angle { get; private set; }

    public void Turn(int degrees) => Angle = ((Angle + degrees) % 360 + 360) % 360;
    public void FaceFront() => Angle = 0;

    public NpcPreview(GameDatabase data, IAppearanceSource? appearances, Harmony harmony,
        IReadOnlyDictionary<string, FcsRecord> originals, Action<string> log)
    {
        this.data = data;
        this.appearances = appearances;
        this.originals = originals;
        this.log = log;
        current = this;
        try
        {
            if (entryConstructor is null) Patch(harmony);
            Available = appearances is not null;
        }
        catch (Exception e)
        {
            log("NpcWardrobe: no preview in this Meitou version: " + e.Message);
            return;
        }
        try
        {
            if (!turnPatched) PatchTurn(harmony);
        }
        catch (Exception e)
        {
            log("NpcWardrobe: the preview cannot turn in this Meitou version: " + e.Message);
        }
    }

    static void PatchTurn(Harmony harmony)
    {
        var renderer = typeof(Meitou.Game.Rendering.Characters.PortraitRequest).Assembly
            .GetType("Meitou.Game.Rendering.Characters.CharacterRenderer");
        var pose = renderer?.GetMethod(RendererPose, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new MissingMemberException("CharacterRenderer", RendererPose);
        if (pose.GetParameters().FirstOrDefault()?.ParameterType != typeof(Meitou.Game.Rendering.Characters.PortraitRequest))
            throw new MissingMemberException(RendererPose, "request");
        harmony.Patch(pose, transpiler: new HarmonyMethod(typeof(NpcPreview), nameof(AddTurn)));
        turnPatched = true;
    }

    // The renderer stands the character at the origin with world = CreateScale(scale). This adds the turn to that matrix,
    // so the camera and the light stay in front.
    static IEnumerable<CodeInstruction> AddTurn(IEnumerable<CodeInstruction> instructions)
    {
        var scale = AccessTools.Method(typeof(Matrix4x4), nameof(Matrix4x4.CreateScale), new[] { typeof(float) });
        var code = instructions.ToList();
        if (code.Count(c => c.Calls(scale)) != 1) throw new MissingMemberException(RendererPose, "CreateScale");
        int at = code.FindIndex(c => c.Calls(scale)) + 1;
        code.InsertRange(at, new[]
        {
            new CodeInstruction(OpCodes.Ldarg_1), // the portrait request
            new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(NpcPreview), nameof(Turned)))
        });
        return code;
    }

    static Matrix4x4 Turned(Matrix4x4 world, Meitou.Game.Rendering.Characters.PortraitRequest request) =>
        current is { } preview && preview.views.ContainsKey(request.Key)
            ? world * Matrix4x4.CreateRotationY(request.Serial * MathF.PI / 180)
            : world;

    static void Patch(Harmony harmony)
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        static T Need<T>(T? member, string name) where T : class => member ?? throw new MissingMemberException(LooksType, name);

        var type = Need(typeof(Meitou.Game.Ui.UiNode).Assembly.GetType(LooksType), "type");
        var begin = Need(type.GetMethod("Begin", Any, new[] { typeof(string) }), "Begin");
        var add = Need(type.GetMethod("AddRequests", Any), "AddRequests");
        var renderer = add.GetParameters().Single().ParameterType;
        entries = Need(type.GetField("_entries", Any), "_entries");
        keyBit = (long)Need(type.GetField("KeyBit", Any), "KeyBit").GetRawConstantValue()!;
        entryNumber = Need(begin.ReturnType.GetProperty("Number"), "Entry.Number");
        requests = Need(renderer.GetProperty("PortraitRequests", Any), "PortraitRequests");
        framing = Need(requests.PropertyType.GetGenericArguments()[0].GetProperty("BodyFraming"), "BodyFraming");
        var constructor = Need(begin.ReturnType.GetConstructor(
            new[] { typeof(int), typeof(uint), typeof(Task<CharacterAppearance?>) }), "Entry");

        harmony.Patch(begin, prefix: new HarmonyMethod(typeof(NpcPreview), nameof(BeforeBegin)),
            postfix: new HarmonyMethod(typeof(NpcPreview), nameof(AfterBegin)));
        harmony.Patch(add, postfix: new HarmonyMethod(typeof(NpcPreview), nameof(AfterAddRequests)));
        entryConstructor = constructor;
    }

    // The portrait ID of the NPC wearing the assignment, for UiNode.Portrait. Cheap when nothing changed, so it can be asked every frame.
    // "shown" are the IDs of the assigned pieces to put on. With a roll other than 0 they are not used: the game picks the gear
    // among everything the NPC can get, as when it spawns.
    public string Portrait(GameRecord npc, Assignment assignment, IReadOnlyCollection<string> shown, PreviewView view,
        out PreviewState state, int roll = 0)
    {
        if (roll == 0 && assignment.Weights.Count > 0)
        {
            assignment = assignment.Copy(); // the pieces to show are known, whatever their weight
            assignment.Weights.Clear();
        }
        var worn = assignment.Enabled
            ? string.Join('\n', assignment.Clothing.Prepend(assignment.Mode).Append("|").Concat(assignment.Weapons)
                .Append("|").Concat(roll == 0 ? shown : assignment.Weights.Select(w => w.Key + "=" + w.Value)))
            : "";
        var key = npc.StringId + "\n" + roll + "\n" + worn;
        if (!numbers.TryGetValue(key, out int number))
        {
            numbers[key] = number = looks.Count;
            looks.Add(StartLook(npc, assignment, shown, roll));
        }

        var look = looks[number];
        state = !look.IsCompleted ? PreviewState.Loading
            : look.IsCompletedSuccessfully && look.Result is not null ? PreviewState.Ready : PreviewState.Failed;
        return $"{Prefix}{number}:{(int)view}";
    }

    // The clothing and weapons in a portrait, by ID; null while it is not ready.
    public HashSet<string>? GearIn(string portrait) =>
        TryParse(portrait, out int number, out _) && looks[number] is { IsCompletedSuccessfully: true, Result.Loadout: { } gear }
            ? gear.Clothing.Select(c => c.Record.StringId).Concat(gear.Weapons.Select(w => w.Weapon.StringId)).ToHashSet()
            : null;

    // Reads the game's records here, on the interface's thread; only the slow part runs on a worker.
    Task<CharacterAppearance?> StartLook(GameRecord npc, Assignment assignment, IReadOnlyCollection<string> shown, int roll)
    {
        try
        {
            var dressed = originals.TryGetValue(npc.StringId, out var original)
                ? GameRecord.Local(original, "NpcWardrobe").ToFcsRecord() // a copy
                : npc.ToFcsRecord();
            if (assignment.Enabled)
            {
                foreach (var (list, change) in Gear.Changes(data, dressed, assignment))
                    Gear.Set(dressed, list, change);
                if (roll == 0) Gear.KeepOnly(data, dressed, assignment, shown);
            }
            var record = GameRecord.Local(dressed, "NpcWardrobe");
            return Task.Run(() => BuildLook(record, roll));
        }
        catch (Exception e)
        {
            log("NpcWardrobe preview: " + e);
            return Task.FromResult<CharacterAppearance?>(null);
        }
    }

    CharacterAppearance? BuildLook(GameRecord record, int roll)
    {
        try
        {
            // The seed depends only on the NPC, so its race, face and body stay the same while the gear changes.
            int seed = unchecked((int)Rng.StableHash(record.StringId));
            if (appearances!.Create(record.StringId, null, seed) is not { Loadout: { } body }) return null;
            var gear = CharacterGenerator.RollGear(data, record, body, body.Faction, roll == 0 ? seed : roll, SquadTemplate.CrossbowLevelsOf(null));
            return appearances.Create(record.StringId, gear);
        }
        catch (Exception e)
        {
            log("NpcWardrobe preview: " + e);
            return null;
        }
    }

    static bool TryParse(string record, out int number, out PreviewView view)
    {
        number = 0;
        view = default;
        if (!record.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        var parts = record[Prefix.Length..].Split(':');
        number = int.Parse(parts[0]);
        view = (PreviewView)int.Parse(parts[1]);
        return true;
    }

    static bool BeforeBegin(object __instance, string record, ref object __result)
    {
        if (!TryParse(record, out int number, out _)) return true;
        var look = current is { } preview && number < preview.looks.Count
            ? preview.looks[number]
            : Task.FromResult<CharacterAppearance?>(null);
        __result = entryConstructor!.Invoke(new object[] { ((ICollection)entries!.GetValue(__instance)!).Count, 0u, look });
        return false;
    }

    // The game starts its numbers again with new game data, so a number can stop being a preview's.
    static void AfterBegin(string record, object __result)
    {
        if (current is not { } preview) return;
        long key = keyBit | (uint)(int)entryNumber!.GetValue(__result)!;
        if (TryParse(record, out _, out var view)) preview.views[key] = view;
        else preview.views.Remove(key);
    }

    static void AfterAddRequests(object __0)
    {
        if (current is not { views.Count: > 0 } preview) return;
        var list = (IList)requests!.GetValue(__0)!;
        for (int i = 0; i < list.Count; i++)
        {
            var request = (Meitou.Game.Rendering.Characters.PortraitRequest)list[i]!;
            if (!preview.views.TryGetValue(request.Key, out var view)) continue;
            // The serial only turns the camera of head portraits. Here it carries the angle, and a new one makes the game redraw.
            object framed = request with { Serial = (uint)preview.Angle };
            framing!.SetValue(framed, ((float, float)?)Framings[(int)view]);
            list[i] = framed;
        }
    }
}
