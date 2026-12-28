# NPC Wardrobe

An in-game editor for MeitouClient (Kenshi) to choose what unique and generic NPCs wear and carry, without FCS.

## Features

- Assign clothing, armour and weapons to each NPC.
- Three modes:
  - **slot** replaces only the body parts you assign.
  - **replace** replaces all clothing if you assign clothing, and all weapons if you assign weapons.
  - **add** keeps the original gear as alternatives.
- Search, and filter by mod, type and material.
- Set a chance for each quality grade, for clothing and for weapons.
- Preview the NPC, turn it around, and try items on before adding them.
- See a list of the NPCs you have modified.
- Saved outfits: store an NPC's clothing, weapons and quality under a name and apply it to others.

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

1. Press **N** in game.
2. Pick an NPC, then click **Add clothing** or **Add weapon**. Clicking an item's name only shows it in the preview; the **Add** button of its row assigns it.
3. Click **Save**.
4. Import your save. No restart is needed, and loading is not enough.

If an import does not show a change, restart the game and import again.

### Outfits

An outfit is a named set of clothing, weapons, quality and mode that several NPCs can share. NPCs follow the outfit you apply to them: when the outfit changes, all of them get the new version on the next import.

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

## Files

Your assignments are kept in `%LOCALAPPDATA%\Meitou\NpcWardrobe\assignments.json`, outside the save games. Saved outfits are in `outfits.json` in the same folder.

## License

GPL-3.0-or-later. See [LICENSE](LICENSE).
