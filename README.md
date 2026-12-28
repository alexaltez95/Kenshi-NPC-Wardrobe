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
- Preview the NPC and turn it around.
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
2. Pick an NPC and add items.
3. Click **Save**.
4. Import your save. No restart is needed, and loading is not enough.

If an import does not show a change, restart the game and import again.

To reuse a set, open **Outfits**, type a name and click **Save outfit**. On another NPC, open **Outfits**, pick it, click **Apply outfit** and then **Save**.

NPCs keep following the outfit you applied: when you change it, all of them get the new version on the next import. To change an outfit, edit any NPC that uses it, open **Outfits** and click **Save outfit** twice. If you only click **Save**, that NPC keeps its own gear and stops following the outfit. Deleting an outfit leaves its NPCs as they are.

To dress several NPCs, click the **Outfit: ... [change]** button above YOUR ASSIGNMENT. It opens the list of saved outfits and stays open while you click through NPCs. **Save all** saves every NPC with unsaved changes.

## Files

Your assignments are kept in `%LOCALAPPDATA%\Meitou\NpcWardrobe\assignments.json`, outside the save games. Saved outfits are in `outfits.json` in the same folder.

## License

GPL-3.0-or-later. See [LICENSE](LICENSE).
