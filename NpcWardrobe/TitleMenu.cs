using System.Reflection;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Ui;

namespace NpcWardrobe;

// Makes the editor work on the main menu, with no game loaded.
//
// The game neither shows mod windows nor gives mods their keys there, so this patches its internals:
//   AddScreens          - draws the window over the menu;
//   UiKey               - the mod's own key, and Esc, which on that menu quits the game without asking;
//   FillTitleCharacters - draws the preview, which that menu leaves out.
// Those internals can change between Meitou releases. If they do, the main menu has no button and the editor works in game as always.
static class TitleMenu
{
    const string Slot = "npcwardrobe.title"; // only this class lays it out, so other mods' windows stay off the menu
    const string LayerProperty = "ModLayer"; // how the game marks what goes over its screens

    static WardrobeWindow? window;
    static ModKeyAction? key;
    static Action<string> log = _ => { };
    static bool patched, previewPatched;
    static bool? wasOnTitle;

    delegate object? Reader(object owner);

    static FieldInfo uiHost = null!, screens = null!;
    static PropertyInfo openScreens = null!;
    static Reader titleOpen = null!, meitouTitle = null!, visible = null!, editing = null!,
        mode = null!, screenWidth = null!, screenHeight = null!, cameraOfHost = null!, eyeOfCamera = null!;
    static FieldInfo hostOfTitle = null!, feedOfHost = null!;
    static PropertyInfo charactersOfHost = null!, looksOfFeed = null!, requestsOfCharacters = null!;
    static MethodInfo addRequests = null!, addInstances = null!;

    // Whether the window is being shown on the main menu, and whether that menu can draw the preview.
    public static bool Showing { get; private set; }
    public static bool HasPreview { get; private set; }

    public static void Start(WardrobeWindow newWindow, ModKeyAction newKey, Harmony harmony, Action<string> newLog)
    {
        (window, key, log, wasOnTitle) = (newWindow, newKey, newLog, null);
        try
        {
            if (!patched) Patch(harmony);
            patched = true;
        }
        catch (Exception e)
        {
            log("NpcWardrobe: not available on the main menu in this Meitou version: " + e.Message);
            return;
        }
        try
        {
            if (!previewPatched) PatchPreview(harmony);
            previewPatched = true;
        }
        catch (Exception e)
        {
            log("NpcWardrobe: no preview on the main menu in this Meitou version: " + e.Message);
        }
    }

    public static void Register(UiRegistration ui, Func<UiFrameContext, UiNode> build, string buttonStyle)
    {
        ui.Contribute(Slot, build);
        var open = ui.RegisterAction("openOnTitle", _ => { if (window is not null) window.IsOpen = true; });
        ui.AddScreenControls("title", "OptionsButton", UiAnchorPlacement.Right, _ => !patched || window is null or { IsOpen: true } ? null
            : new UiNode("nw.title.open", UiNodeKind.Button)
            {
                Text = "NPC EDITOR", Action = open, Style = buttonStyle,
                Placement = new UiPlacement(new UiLength(130, 0), new UiLength(0, 1), new UiLength(16, 0), new UiLength(0, 0), null, null)
            });
    }

    static T Need<T>(T? member, string name) where T : class => member ?? throw new MissingMemberException(name);

    // Reads a property or field, whichever this Meitou version has.
    static Reader Getter(Type type, string name)
    {
        if (AccessTools.Property(type, name) is { } property) return property.GetValue;
        return Need(AccessTools.Field(type, name), name).GetValue;
    }

    static void Patch(Harmony harmony)
    {
        var player = Need(typeof(UiNode).Assembly.GetType("Meitou.Game.PlayerInterface"), "PlayerInterface");
        uiHost = Need(AccessTools.Field(player, "_uiHost"), "_uiHost");
        screens = Need(AccessTools.Field(player, "FaithfulScreens"), "FaithfulScreens");
        openScreens = Need(AccessTools.Property(screens.FieldType, "OpenScreens"), "OpenScreens");
        titleOpen = Getter(player, "TitleOpen");
        meitouTitle = Getter(player, "MeitouMainMenu");
        visible = Getter(player, "UiVisible");
        editing = Getter(player, "UiEditing");
        mode = Getter(player, "UiMode");
        screenWidth = Getter(player, "Width");
        screenHeight = Getter(player, "Height");
        var add = Need(AccessTools.Method(player, "AddScreens", new[] { typeof(List<UiControl>), typeof(bool) }), "AddScreens");
        var press = Need(AccessTools.Method(player, "UiKey", new[] { typeof(Key), typeof(bool), typeof(bool) }), "UiKey");
        // The keys first: a window on the menu without them would let Esc quit the game.
        harmony.Patch(press, prefix: new HarmonyMethod(typeof(TitleMenu), nameof(BeforeKey)));
        harmony.Patch(add, postfix: new HarmonyMethod(typeof(TitleMenu), nameof(AfterAddScreens)));
    }

    static void PatchPreview(Harmony harmony)
    {
        var game = typeof(UiNode).Assembly;
        var title = Need(game.GetType("Meitou.Game.Title.TitleScreen"), "TitleScreen");
        var fill = Need(AccessTools.Method(title, "FillTitleCharacters"), "FillTitleCharacters");
        hostOfTitle = Need(AccessTools.Field(title, "<host>P"), "TitleScreen.host");
        feedOfHost = Need(AccessTools.Field(hostOfTitle.FieldType, "Characters"), "Characters");
        charactersOfHost = Need(AccessTools.Property(hostOfTitle.FieldType, "ActiveCharacters"), "ActiveCharacters");
        var camera = Need((MemberInfo?)AccessTools.Property(hostOfTitle.FieldType, "Camera") ?? AccessTools.Field(hostOfTitle.FieldType, "Camera"), "Camera");
        cameraOfHost = Getter(hostOfTitle.FieldType, "Camera");
        eyeOfCamera = Getter(camera is PropertyInfo p ? p.PropertyType : ((FieldInfo)camera).FieldType, "Eye");
        looksOfFeed = Need(AccessTools.Property(feedOfHost.FieldType, "RecordLooks"), "RecordLooks");
        requestsOfCharacters = Need(AccessTools.Property(charactersOfHost.PropertyType, "PortraitRequests"), "PortraitRequests");
        addRequests = Need(AccessTools.Method(looksOfFeed.PropertyType, "AddRequests", new[] { charactersOfHost.PropertyType }), "AddRequests");
        addInstances = Need(AccessTools.Method(looksOfFeed.PropertyType, "AddInstances",
            new[] { fill.GetParameters().Single().ParameterType, typeof(System.Numerics.Vector3) }), "AddInstances");
        harmony.Patch(fill, postfix: new HarmonyMethod(typeof(TitleMenu), nameof(AfterFillCharacters)));
    }

    static bool Is(Reader property, object player) => (bool)property(player)!;

    // On the menu itself: not under its load, import or new game windows.
    static bool OnBareTitle(object player) =>
        Is(titleOpen, player) && ((IReadOnlyList<string>)openScreens.GetValue(screens.GetValue(player))!).Count == 1;

    static void AfterAddScreens(object __instance, List<UiControl> controls)
    {
        Showing = false;
        if (window is null) return;
        // Starting a game or leaving one closes the window; what was being edited stays.
        if (wasOnTitle is { } was && was != Is(titleOpen, __instance)) window.IsOpen = false;
        wasOnTitle = Is(titleOpen, __instance);
        if (!window.IsOpen || !OnBareTitle(__instance)) return;

        Showing = true;
        HasPreview = previewPatched && Is(meitouTitle, __instance); // the Faithful menu draws no characters at all
        int width = (int)screenWidth(__instance)!, height = (int)screenHeight(__instance)!;
        var drawn = ((UiHost)uiHost.GetValue(__instance)!).Arrange((UiMode)mode(__instance)!, width, height, new UiBindings(),
            new Dictionary<string, UiRect> { [Slot] = new(0, 0, width, height) });
        controls.AddRange(drawn.Select(c => c with
        {
            Properties = new Dictionary<string, string>(c.Properties) { [LayerProperty] = nameof(UiOverlayLayer.Popup) }
        }));
    }

    static bool BeforeKey(object __instance, Key key, bool ctrl, bool shift, ref bool __result)
    {
        if (window is null || !Is(visible, __instance) || !OnBareTitle(__instance)) return true;
        if (key == Key.Escape && window.IsOpen)
        {
            window.IsOpen = false;
            return Taken(ref __result);
        }
        if (Is(editing, __instance)) return true; // typing in a search box
        if (!ctrl && !shift && TitleMenu.key?.Keys.Contains(Binding.Of(key)) == true)
        {
            window.IsOpen = !window.IsOpen;
            return Taken(ref __result);
        }
        // These would press the menu's buttons under the window: Enter is Continue.
        if (window.IsOpen && key is (Key.Enter or Key.Space or Key.Tab)) return Taken(ref __result);
        return true;
    }

    static bool Taken(ref bool result)
    {
        result = true;
        return false;
    }

    // What the game does for these portraits while playing.
    static void AfterFillCharacters(object __instance, object __0)
    {
        try
        {
            var host = hostOfTitle.GetValue(__instance)!;
            if (charactersOfHost.GetValue(host) is not { } characters) return;
            ((System.Collections.IList)requestsOfCharacters.GetValue(characters)!).Clear();
            if (!Showing) return;
            var looks = looksOfFeed.GetValue(feedOfHost.GetValue(host))!;
            addRequests.Invoke(looks, new[] { characters });
            addInstances.Invoke(looks, new[] { __0, eyeOfCamera(cameraOfHost(host)!) });
        }
        catch (Exception e)
        {
            // Once: the preview then stays off on this menu.
            if (previewPatched) log("NpcWardrobe: the preview failed on the main menu: " + e);
            previewPatched = false;
        }
    }
}
