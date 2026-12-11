# Penumbra Gear Preview

A separate Dalamud plugin (Penumbra is not modified). Hover a mod in Penumbra's mod list and, after a short pause, your character appears wearing that mod's gear in a **Gear Preview** window. Nothing is equipped and nothing is saved.

## Install

Needs Penumbra. Glamourer is optional: the gallery shows its favorites, and **Equip** uses it.

1. In game: `/xlsettings` → **Experimental** → **Custom Plugin Repositories**.
2. Paste `https://github.com/yesokcool/PenumbraGearPreview/releases/latest/download/repo.json` into the empty row, press **+**, make sure it's ticked, then **Save and Close**.
3. `/xlplugins` → search for **Penumbra Gear Preview** → **Install**.

Updates then arrive like any other plugin's. Every release is built by GitHub from the code in this repo (see [Releasing](#releasing)).

Settings: `/gearpreview`. `/gearpreview end` ends a preview. `/gearpreview show` opens the preview window. `/gearpreview gallery` opens the gear gallery.

## Gear gallery (v0.5; Equip and bigger cards in v0.6; favorites in v0.7)

Every time a preview has fully loaded, Gear Preview saves a picture of it (if the gallery doesn't already have an up-to-date one). **Gallery** (in the preview window or settings) shows all your gear mods as cards:

- **Tabs**: *Whole mods*, *Favorites*, or one tab per slot (Head, Body, Hands, Legs, Feet, Ears, Neck, Wrists, Rings, Main hand, Off hand) with one card per item a mod changes. With **Zoom to slot** on, slot cards show just that part of the picture (head, legs, feet...); hover a card to see the whole picture.
- **Favorites**: hover a card and click the star in its top-left corner (or right-click → Add to favorites) to star it; click it again to take the star off. A whole-mod card stars the mod, a slot card stars that piece of the mod. Stars are saved in Gear Preview's own settings (`GalleryFavorites`). The *Favorites* tab lists everything you starred. Items starred in Glamourer show a paler star on their cards and count for the **Favorites** filter, but aren't listed in the tab (they're read from Glamourer's `favorites.json`, never written; to change those, use Glamourer).
- **Filters**: search (mod or item names), **Favorites** (your favorites and items starred in Glamourer), **Enabled mods**, **With pictures**; sort by mod name, item name or newest picture; card size slider (each tab keeps its own size, so feet can be small and whole mods big; up to the window's width; pictures are 576×960, so very big cards are scaled up).
- **Badges**: gold star = your favorite; pale gold star = an item starred in Glamourer; **OFF** = the mod is off in your collection; orange warning = another enabled mod with a higher priority changes the same item, so in game you'd see *that* one (the tooltip names it); yellow warning = a mod with the *same* priority changes it too, so which one wins isn't certain; circling arrows = the mod's files or option choices changed since the picture was taken; two squares = files from other mods may be mixed into the picture.
- **Overridden mods are pictured as themselves**: while a picture is taken, the other mods that change the same gear are turned off (temporarily), so you see the original even when it loses in game. The warning badge tells you it's overridden.
- **Click** a card to preview it. **Right-click**: preview, equip, add to or remove from favorites, take a new picture, delete this mod's pictures, open the mod in Penumbra, copy the name.
- **Equip** (needs Glamourer) puts the card's gear on your own character: the item of a slot card, or one item per slot (the ones in the picture) for a whole-mod card. It turns the mod on in your character's Penumbra collection if it was off (that stays on, like ticking it in Penumbra) and has Glamourer put the items on undyed, like a change made in Glamourer's window (`Glamourer.SetItem.V3` with the Once flag). Undo it in Glamourer (revert) and Penumbra. The chat says what was put on, what wasn't and why, and when a higher-priority mod shows instead.
- **Take missing pictures** previews every listed mod without a picture, one after another (a couple of seconds each; you can pause or stop). Hovering in Penumbra is ignored while it runs. While it runs it uses the default pose, only the mod's gear and only this mod; those controls are locked and show that, and your own settings aren't changed. A mod that hasn't loaded after 30 seconds is skipped. Mods it couldn't picture are left out the next time (until you right-click → take a new picture).

Pictures are only taken when they'd match the rest: only the mod's gear shown, only this mod, default pose, view not turned or zoomed, in the preview window or in the game's own Try On window (a **Reset view** button appears when it is), no outfit kept. The preview window says when and why a picture isn't taken. Pictures come straight from the Try On render (576×960 JPEG, ~60 KB each, no screenshot of your screen) and are stored in `%AppData%\XIVLauncher\pluginConfigs\PenumbraGearPreview\gallery\` (`pictures\` plus `index.json`). Weapons are pictured sheathed, so they usually don't show.

Some ideas (settling before a picture, cropping at display time, a fully automatic capture run) came from [WardrobePlugin](https://github.com/ThatKwistine/WardrobePlugin); it's AGPL-3.0, so no code was copied from it.

## How it works

- **Which mod**: Penumbra has no "mod hovered" API. All Dalamud plugins share one ImGui context, though, and Penumbra draws each mod row inside `PushID(node)`, `PushID(mod index)`, `TreeNode(mod name)`. Gear Preview keeps ImGui's built-in ID Stack Tool query running while the mouse is over Penumbra. From the hovered row's ID stack it finds the mod index whose hash fits, then checks the mod name. See `Hover/ImGuiHoverProbe.cs`.
- **Also works without hover**: clicking a mod (Penumbra's official `PreSettingsTabBarDraw` event), and hovering an item in a Changed Items list (`ChangedItemTooltip` event).
- **Turning the mod on**: Penumbra **temporary settings** on your collection (`SetTemporaryModSettings`, locked with Gear Preview's own key, high priority so the mod wins conflicts, your own option choices if you have any). They are removed when you preview another mod, close Try On, close Penumbra, or press End preview. They're never written to disk.
- **Showing it**: the game's own Try On (`AgentTryon.TryOn`). Penumbra treats the Try On character as you, so it wears your mods. Every preview starts a fresh outfit: the agent's `SaveDeleteOutfit` flag is cleared before the first item (the same thing Glamaholic does for plates), then one item per slot the mod changes is tried on. Items your race/sex can't wear, and items that would cover another slot the mod changes, are avoided. The next frames check that every slot took and retry the ones that didn't, with another item for that slot if needed. The Try On view is emptied right after the try-ons (the game skips its own reset while your character is reloading its gear, which is what left old pieces on before v0.4), and once it settles anything still worn that the mod doesn't change is cleared again; as a last resort the Try On window is closed and reopened once. When everything is on, those slots are force-reloaded so a model that was already on picks up the new mod's files. The Try On render texture is shown in Gear Preview's window, which can be resized freely. Drag the picture to turn the character and scroll to zoom, at the game's own speed: mouse pixels and wheel steps go to the view unscaled (it turns 0.01 radian per pixel and zooms about 6.5% per step; before v0.7 they were divided by 100 and 10, which made it crawl).
- **Only the mod's gear** (on by default): turns on the Fitting Room's own "hide other equipment" while previewing, so slots the mod doesn't change are empty (with it off, they show your own gear, and gear you are wearing is never mistaken for something left over from an earlier preview) instead of showing your gear. Your setting is put back afterwards.
- **Only show this mod** (on by default): your other enabled mods that change the same gear are turned off with temporary settings while you preview, so their files don't mix in (for example another recolor of the same item). Only mods that change nothing but gear are turned off: body, skin and other character mods never are, and the bare-body "Emperor's New" items don't count as a clash. Mods kept on for an outfit are protected the same way. Mods another plugin has a temporary setting on (Glamourer mod associations, for example) are never overridden: the window lists them as left on, since they may still mix in. The window lists what is turned off; it's turned back on when you preview something else or the preview ends.
- **In the window**: each item the mod changes has an **Equip** button (puts that item on your own character through Glamourer, like the gallery's Equip, and turns the mod on in your collection if it's off), and **Open in Penumbra** opens the previewed mod in Penumbra.
- **Outfits** (opt-in): **Start an outfit with this** / **Add to outfit** keeps a mod on, and its items are put back on top of every fresh outfit while you hover others. **Clear outfit** goes back to the default.
- **Pose**: sets the Try On character's `Timeline.BaseOverride` to an idle, ground-sitting, chair or lying loop found in the ActionTimeline sheet and plays it right away (`TimelineSequencer.PlayTimeline`); Default idle plays `normal/idle` (row 3).
- **Non-gear mods** (skin, body): the window says so. **Preview anyway** turns the mod on and reloads every Try On slot. Body textures should show; face and hair may not.

## Debugging

Every load starts `%AppData%\XIVLauncher\pluginConfigs\PenumbraGearPreview\trace.log`: each request, the plan, every TryOn call, and the Try On state (tried-on list, what the character wears, model ids) once the game has rebuilt the character. Game behavior this relies on (read from the game code with Iced): with the Fitting Room's Save/Delete Outfit flag off, TryOn clears every tried-on item first; the character is rebuilt (unequip, your gear unless "hide other equipment", then tried items) once new items have resolved, but the unequip step (`CharaView.UnequipGear`) is skipped while your own character isn't fully loaded (TryonCharaView.Update 0x140C7B5F0 checks Control_LocalPlayer's virtual function 33), so Gear Preview calls UnequipGear itself; the view's "loaded" flag goes false when a slot is reloaded and stays false until the next rebuild, so poses must not wait for it; a slot whose model didn't change is not reloaded, so Gear Preview reloads every slot after each preview.

**Self-test** (for testing without anyone at the keyboard): write commands to `selftest.txt` in the same folder. The plugin picks it up within a second, renames it to `selftest.last.txt`, runs it, logs `[test]` lines (PASS/FAIL per preview: every planned slot worn and nothing left over) to `trace.log`, and saves PNG snapshots of the preview window to `snapshots\`. Commands: `mod NAME`, `rapid FRAMES A | B | C` (fast hovering), `sweep COUNT [TEXT]`, `find TEXT`, `clashes COUNT [TEXT]` (which enabled mods would be turned off), `pose ID`, `poses`, `keys TEXT` (ActionTimeline rows), `hideother on|off`, `conflicts on|off`, `snap`, `snapfull`, `state`, `keep` / `unkeep` (outfit), `foreign on|disable|off NAME` (a temporary setting made as if by another plugin, removed when the script ends), `setting NAME`, `wearing` (your gear and mods that change it), `wait FRAMES`, `end`. Gallery: `shoot NAME` (preview and wait for the picture), `retake NAME`, `scan COUNT [TEXT]`, `stopscan`, `waitcapture`, `autocapture on|off`, `gallery [close]`, `galleryview SLOT|mods|favorites [SEARCH]`, `snapgallery LABEL`, `galleryinfo`, `shotinfo NAME` (options saved with its pictures), `scanstart COUNT [TEXT]` / `waitscan` (scan while the script goes on), `gearstable`, `saveconfig`, `keepsettings`, `camera YAW PITCH ZOOM`, `rawcamera YAW PITCH ZOOM` (as the game's own window would), `viewpose`, `resetview`. Equip: `wearcheck` (the Glamourer and Penumbra calls answer, aimed at nothing so nothing changes), `wearitems TEXT` (what Equip would put on). Favorites: `startest TEXT` (stars a mod and one of its pieces, checks they're listed and saved, then puts them back; PASS/FAIL). The game must be logged in to a character. Settings it changes are put back. See `SelfTest.cs`.

## Known limits / untested

Built against Dalamud API 15, Penumbra 1.7.2.1 (API 5.x) and ImGui 1.88 (Dalamud's). First in-game test (2026-12-09): hover detection and the preview window worked; only one slot showed and slots piled up across mods (v0.2). Gear stuck from earlier previews and poses not switching were fixed in v0.4 and checked in game with the self-test: 45 different gear mods, fast switching 1 to 8 frames apart, conflicts, poses. The gallery (v0.5) was checked the same way on 2026-12-10: 15 pictures taken (by hand and with Take missing pictures), "already has this picture" on repeats, held up while the view is turned and taken after Reset view, an overridden mod pictured with the overriding one turned off, every tab and the slot zoom. Still to confirm by hand:

- Hover detection: Settings → Status shows "Hover detection working: yes" after you hover a mod.
- The picture: if it's offset or has empty space, use Settings → Picture crop. It is the game's Try On render scaled up, so it gets soft when the window is much bigger than the game's own Try On window.
- "Move the game's Try On window off-screen" is **off** by default until it's confirmed that the picture keeps updating while the window is off-screen. Its old position is saved, so it's always put back.

## Build

Needs the .NET 10 SDK and Dalamud (XIVLauncher installs Dalamud; elsewhere, set `DALAMUD_HOME` to a Dalamud folder).

- `.\build.ps1` builds. `.\build.ps1 -InstallTo C:\some\folder` also copies the plugin there to load it as a dev plugin: `/xlsettings` → **Experimental** → **Dev Plugin Locations** → add that folder's `PenumbraGearPreview.dll`, then enable it in `/xlplugins` → **Dev Tools**. Dalamud reloads a dev plugin by itself when it's rebuilt.
- A `build.local.ps1` next to `build.ps1` (not in git) can set `$Dotnet` (path to a .NET 10 `dotnet.exe`) and `$DevPluginFolder`, so a plain `.\build.ps1` uses them.
- Don't load a dev copy and the installed plugin at the same time.

## Releasing

1. Raise `<Version>` in `PenumbraGearPreview/PenumbraGearPreview.csproj` and commit.
2. Tag and push it: `git tag v0.6.1`, then `git push origin main v0.6.1`.

GitHub then builds that exact code and publishes a release with `latest.zip` and `repo.json` ([.github/workflows/release.yml](.github/workflows/release.yml)). Dalamud offers the update to everyone who added the repository link.

## License

[MIT](LICENSE).
