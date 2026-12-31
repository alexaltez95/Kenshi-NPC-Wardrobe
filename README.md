# NPC In Game Editor

An in-game editor for MeitouClient (Kenshi) to choose what unique and generic NPCs wear and carry, without FCS.

It was called NPC Wardrobe before. The mod folder, the files and the mod id keep the name `NpcWardrobe`, so existing installs, assignments and outfits keep working.

## Features

- Assign clothing, armour and weapons to each NPC.
- Three modes:
  - **slot** replaces only the body parts you assign.
  - **replace** replaces all clothing if you assign clothing, and all weapons if you assign weapons.
  - **add** keeps the original gear as alternatives.
- Search items, and filter them by mod, type and material.
- Search NPCs, and filter them by mod, faction and type (unique or generic).
- Set a chance for each quality grade, for clothing and for weapons.
- Give each piece a weight, so that some are picked more often than others, and preview random combinations.
- Preview the NPC, turn it around, and try items on before adding them.
- See a list of the NPCs you have modified, grouped by faction.
- Saved outfits: store an NPC's clothing, weapons and quality under a name and apply it to others.
- Profiles: keep several sets of assignments, for different games or to try things out, and switch between them.
- Patches: share your NPCs with others as a mod, and use the ones they share.

## Requirements

- MeitouClient 0.48 or later. The preview needs 0.53 or later.
- .NET 10 SDK, to build the mod.

## Build

1. In `NpcWardrobe/NpcWardrobe.csproj`, set `MeitouVersion` to your MeitouClient version.
2. In the `NpcWardrobe` folder, run:

   ```
   dotnet build -c Release
   ```

## Install

1. With the game closed, create an empty mod called `NpcWardrobe` in FCS.
2. Copy `NpcWardrobe.dll` (from `bin/Release/net10.0`) and `meitou.json` into `Kenshi/mods/NpcWardrobe`, next to `NpcWardrobe.mod`.
3. Enable the mod last in the load order and accept the code mod.

## Use

1. Press **N** in game, or **N** or **Options > NPC EDITOR** on the main menu.
2. Pick an NPC, then click **Add clothing** or **Add weapon**. Clicking an item's name only shows it in the preview; the **Add** button of its row assigns it.
3. Click **Save**.
4. Import your save or start a new game. No restart is needed, and loading is not enough.

If an import does not show a change, restart the game and import again.

### On the main menu

With no game loaded you can edit, save and then import or start a game. **Esc** closes the editor; with the editor closed, it quits the game as usual. The preview and **Randomize** need the main menu style set to Meitou. In a Meitou version whose main menu the mod does not know, the editor works only in game.

### Finding NPCs

**All NPCs** can be filtered by mod, by faction and by type (unique or generic). **Modified** lists only the NPCs you have changed, grouped by faction; click a faction to collapse it, or use **Collapse all**.

An NPC's faction is that of the squads it spawns in, so a generic NPC can have several. It shows up in the filter of each one, and in **Modified** under the main one.

### Weights and random combinations

When a slot has several pieces, the NPC gets one of them at random. Each piece has a weight, and the resulting chance is shown beside it: a piece with weight 100 is picked ten times as often as one with weight 10. The default is 100; 0 or empty means never. Weapons work the same way, but any weapon that can be picked has a chance of at least 1%. Weights are saved in outfits.

**Randomize**, above the preview, shows a random combination of what the NPC can get, picked with the same rules the game uses. Click it again for another one. It does not change the assignment.

### Outfits

An outfit is a named set of clothing, weapons, weights, quality and mode that several NPCs can share. NPCs follow the outfit you apply to them: when the outfit changes, all of them get the new version on the next import.

Under YOUR ASSIGNMENT:

- **Outfit: ... [change]** opens the list of saved outfits. It stays open while you click through NPCs, so you can dress several in a row. **Save all** then saves every NPC with unsaved changes.
- **Save outfit** replaces the outfit the NPC uses with the gear shown. If other NPCs use it, it asks first, because they change too.
- **Save as new outfit** asks for a name and creates an outfit.

If you change the gear of an NPC that follows an outfit and only click **Save**, that NPC keeps its own gear and stops following the outfit.

In the **Outfits** panel, click an outfit to open it:

- **Apply outfit** puts it on the selected NPC. Click **Save** to keep it.
- **Rename** changes its name. NPCs that use it stay linked.
- **Edit** changes the outfit itself. It is shown on an NPC that uses it, or on the selected NPC as a dummy, without assigning it. Finish with **Save outfit** or **Cancel edit**.
- **Delete** removes it. NPCs that used it keep their gear.

### Profiles

A profile is a complete set of assignments. One is in use at a time; the button beside **Close** shows which one and opens the list. What you had before profiles is **Default**, which cannot be renamed or deleted.

- **New empty profile** starts with no assignments.
- **Use** switches to a profile. As with any other change, import your save afterwards.
- **Duplicate** copies a profile and uses the copy. Unsaved changes go to the copy, so you can try something and leave the original alone.
- **Rename** and **Delete** do just that.

Outfits are shared by all profiles, but a profile can have its own version of one. With more than one profile, **Save outfit** asks where to save it:

- **This profile only** gives this profile its own version, marked with `*` in the **Outfits** panel. The other profiles do not change.
- **All profiles** changes the shared version and replaces any version of their own that profiles had.

**Use shared version**, in the **Outfits** panel, drops the profile's own version. Renaming or deleting an outfit applies to all profiles.

### Patches

A patch is a small mod with NPC assignments made in this editor. Whoever uses it needs this mod and the mods the gear comes from.

To use patches, enable them in the launcher like any other mod. In the editor, open the profile list and click **Patches**:

- **Enable** and **Disable** choose whether the profile in use takes that patch. Import your save afterwards.
- A mod the patch needs and you have not enabled is listed under it. Gear and NPCs that you do not have are skipped, and the rest of the patch still works.

When several patches have the same NPC, the last one in the load order wins. Your own assignments win over patches, unless you choose otherwise. NPCs that get their gear from a patch are in **Modified**, and show FROM PATCH instead of YOUR ASSIGNMENT:

- Any change you make to one is saved as your own assignment. The patch does not change.
- **Enabled: no** and **Save** leaves that NPC as the game has it.
- **Use patch**, on an NPC that has both, makes it use the patch and keeps your own assignment for later. **Use profile** goes back to yours. While it uses the patch, its gear cannot be changed.

To make a patch from the profile in use:

1. Save your changes, then open the profile list, **Patches**, **Export this profile as a patch**.
2. Untick the NPCs you do not want in it, type a name and click **Export**. NPCs that come from other patches are not included.
3. The patch is now a mod in `Kenshi/mods`. Export again with the same name to update it; the author and description typed in FCS stay.

## Files

The assignments of the Default profile are kept in `%LOCALAPPDATA%\Meitou\NpcWardrobe\assignments.json`, outside the save games. In the same folder, `profiles` has one file per profile, `outfits.json` the shared outfits, `settings.json` the profile in use, and `backup-before-profiles` a copy of your files from before the first version with profiles.

## License

GPL-3.0-or-later. See [LICENSE](LICENSE).
