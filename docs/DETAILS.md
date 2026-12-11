# Technical details

Reference for working on the plugin: how each part works, game behavior it relies on, testing and releasing. The README is the short version for people.

## How the preview works

- **Which mod is hovered**: Penumbra has no "mod hovered" API. All Dalamud plugins share one ImGui context, though, and Penumbra draws each mod row inside `PushID(node)`, `PushID(mod index)`, `TreeNode(mod name)`. Gear Preview keeps ImGui's built-in ID Stack Tool query running while the mouse is over Penumbra. From the hovered row's ID stack it finds the mod index whose hash fits, then checks the mod name. See `Hover/ImGuiHoverProbe.cs`.
- **Also without hover**: clicking a mod (Penumbra's `PreSettingsTabBarDraw` event), and hovering an item in a Changed Items list (`ChangedItemTooltip` event).
- **Turning the mod on**: Penumbra temporary settings on your collection (`SetTemporaryModSettings`, locked with Gear Preview's key 0x47505256, high priority so the mod wins conflicts, your own option choices if you have any). Removed when you preview another mod, close Try On, close Penumbra, or press End preview. Never written to disk.
- **Showing it**: the game's own Try On (`AgentTryon.TryOn`). Penumbra treats the Try On character as you, so it wears your mods.
  - Every preview starts a fresh outfit: the agent's `SaveDeleteOutfit` flag is cleared before the first item (as Glamaholic does for plates), then one item per slot the mod changes is tried on.
  - Items your race/sex can't wear, and items that would cover another slot the mod changes, are avoided.
  - The next frames check every slot took and retry the ones that didn't, with another item for that slot if needed.
  - The Try On view is emptied right after the try-ons (the game skips its own reset while your character is reloading its gear, which left old pieces on before v0.4). Once it settles, anything still worn that the mod doesn't change is cleared again; as a last resort the Try On window is closed and reopened once.
  - When everything is on, those slots are force-reloaded so a model that was already on picks up the new mod's files.
  - The Try On render texture is shown in Gear Preview's window.
- **Turning and zooming**: mouse pixels and wheel steps go to the view unscaled. `CharaView.SetCameraYawAndPitch` turns 0.01 radian per unit and `SetCameraDistance` zooms about 6.5% per unit (measured with the self-test's `rawcamera`). Before v0.7 they were divided by 100 and 10, which made it crawl.
- **Only the mod's gear** (on by default): turns on the Fitting Room's own "hide other equipment" while previewing, so slots the mod doesn't change are empty. Your setting is put back afterwards.
- **Only show this mod** (on by default): your other enabled mods that change the same gear are turned off with temporary settings while you preview, so their files don't mix in.
  - Only mods that change nothing but gear are turned off: body, skin and other character mods never are, and the bare-body "Emperor's New" items (model 279) don't count as a clash.
  - Mods kept on for an outfit are protected the same way.
  - Mods another plugin has a temporary setting on (Glamourer mod associations, for example) are never overridden; the window lists them as left on.
- **Outfits** (opt-in): Start an outfit with this / Add to outfit keeps a mod on; its items are put back on top of every fresh outfit while you hover others.
- **Pose**: sets the Try On character's `Timeline.BaseOverride` to an idle, ground-sitting, chair or lying loop from the ActionTimeline sheet and plays it right away (`TimelineSequencer.PlayTimeline`); Default idle plays `normal/idle` (row 3).
- **Non-gear mods** (skin, body): Preview anyway turns the mod on and reloads every Try On slot. Body textures should show; face and hair may not.

## Equip

- Gallery right-click → Equip, or the Equip button per item in the preview window (`Gallery/GalleryWear.cs`).
- Turns the mod on in your character's collection if its own (non-temporary) setting is off: `Penumbra.TrySetMod.V5` (collection, directory, name, enabled). That stays on, like ticking it in Penumbra.
- Puts items on with `Glamourer.SetItem.V3` (object 0, ApiEquipSlot, item id, no dyes, key 0, flag Once = 1), like a change made in Glamourer's window. Undo it in Glamourer (revert).
- A whole-mod card puts on one item per slot, the ones in its picture.
- ApiEquipSlot: MainHand 1, OffHand 2, Head 3, Body 4, Hands 5, Legs 7, Feet 8, Ears 9, Neck 10, Wrists 11, RFinger 12.

## Gallery

- After every fully loaded preview, a picture is saved if the gallery doesn't already have an up-to-date one.
- Pictures are only taken when they'd match the rest: only the mod's gear shown, only this mod, default pose, view not turned or zoomed, no outfit kept. The preview window says when and why a picture isn't taken (a Reset view button appears when the view is turned).
- Pictures come from the Try On render texture (576×960 JPEG, ~60 KB), never a screenshot. Stored in `%AppData%\XIVLauncher\pluginConfigs\PenumbraGearPreview\gallery\` (`pictures\` plus `index.json`).
- Overridden mods are pictured as themselves: while a picture is taken, other mods that change the same gear are turned off temporarily.
- Weapons are pictured sheathed (drawing them changed the stance but the modded weapon still didn't render), so they usually don't show.
- Take missing pictures previews every listed mod without a picture, one after another. While it runs: hover is ignored, default pose, only the mod's gear, only this mod (controls locked, your settings unchanged). A mod that hasn't loaded after 30 seconds is skipped and left out next time until you take a new picture of it.
- Tabs: Whole mods, Favorites, one per slot (one card per mod per slot). Zoom to slot crops slot cards to that part of the picture (`GalleryWindow.Zones`: centre across and down, and height, measured on the pictures). Rings go on the character's right hand (the picture's left); gloves and bracelets get both hands and forearms.
- Favorites: the plugin's own list (`Configuration.GalleryFavorites`: mod directory for a whole mod, `directory|slot` for a piece). The Favorites tab lists only these. Items starred in Glamourer are only used with the setting "Glamourer favorites in the gallery" (off by default): it adds a "Glamourer favorites" filter and a tooltip line. Read from Glamourer's `favorites.json`, never written; not read at all while the setting is off.
- Card size is per tab (`Configuration.GalleryCardWidths`, falls back to `GalleryCardWidth`), up to the window's width.
- Badges: gold star = your favorite; OFF = mod off in your collection; orange warning = a higher-priority enabled mod changes the same item (it shows in game instead); yellow warning = same priority, either may win; circling arrows = files or option choices changed since the picture; two squares = files from other mods may be mixed in.
- Cards are drawn only for the visible rows, placed by screen position (`GetCursorStartPos` already has the scroll taken off and `SetCursorPos` takes it off again). Pictures a screen above and below start loading early.
- Ideas (settling before a picture, cropping at display time, an automatic capture run) came from [WardrobePlugin](https://github.com/ThatKwistine/WardrobePlugin) (AGPL-3.0); no code was copied.

## Game behavior relied on

Read from the game code with Iced:

- With the Fitting Room's Save/Delete Outfit flag off, TryOn clears every tried-on item first.
- The character is rebuilt (unequip, your gear unless "hide other equipment", then tried items) once new items have resolved, but the unequip step (`CharaView.UnequipGear`) is skipped while your own character isn't fully loaded (TryonCharaView.Update checks Control_LocalPlayer's virtual function 33), so Gear Preview calls UnequipGear itself.
- The view's "loaded" flag goes false when a slot is reloaded and stays false until the next rebuild, so poses must not wait for it.
- A slot whose model didn't change is not reloaded, so Gear Preview reloads every slot after each preview.
- Turning the view shows only as the Try On character's `GameObject.Rotation` (0 = facing the camera); zooming only as the render camera's `ProjectionMatrix.M22` (1.1 at the start). `CharaView.ResetPositions` resets both.

## Debugging and self-test

- Every load starts `%AppData%\XIVLauncher\pluginConfigs\PenumbraGearPreview\trace.log`: each request, the plan, every TryOn call, and the Try On state once the game has rebuilt the character.
- Slow frames (over 40 ms) are written to the trace as `Slow update` / `Slow drawing` with which part took the time (preview, gallery, self-test, hover, windows).
- Self-test (testing without anyone at the keyboard): write commands to `selftest.txt` in that folder. The plugin picks it up within a second, renames it to `selftest.last.txt`, runs it, logs `[test]` lines (PASS/FAIL where it checks something) to `trace.log`, and saves PNG snapshots to `snapshots\`. The game must be logged in. Settings it changes are put back. See `SelfTest.cs`.
- Commands:
  - Preview: `mod NAME`, `rapid FRAMES A | B | C` (fast hovering), `sweep COUNT [TEXT]`, `find TEXT`, `clashes COUNT [TEXT]`, `pose ID`, `poses`, `keys TEXT`, `hideother on|off`, `conflicts on|off`, `snap`, `snapfull`, `state`, `keep` / `unkeep`, `foreign on|disable|off NAME`, `setting NAME`, `wearing`, `wait FRAMES`, `end`.
  - Gallery: `shoot NAME`, `retake NAME`, `scan COUNT [TEXT]`, `stopscan`, `waitcapture`, `autocapture on|off`, `gallery [close]`, `galleryview SLOT|mods|favorites [SEARCH]`, `snapgallery LABEL`, `galleryinfo`, `shotinfo NAME`, `scanstart COUNT [TEXT]` / `waitscan`, `gearstable`, `saveconfig`, `keepsettings`.
  - View: `camera YAW PITCH ZOOM`, `rawcamera YAW PITCH ZOOM`, `viewpose`, `resetview`.
  - Equip and favorites: `wearcheck` (calls aimed at nothing, so nothing changes), `wearitems TEXT`, `startest TEXT` (stars a mod and a piece, rebuilds every card, checks, puts them back).
  - Speed: `perf` times reading the mod list, every mod's items, the gallery cards, settings and file checks (run it twice: the first run includes start-up costs).
- ImGui behavior can be checked without the game: load Dalamud's `Dalamud.Bindings.ImGui.dll` + `cimgui.dll` in a console app (fonts need `io.Fonts.Build()`, then `GetTexDataAsRGBA32(t, ...)` / `SetTexID(t, ...)` per atlas texture).

## Tested so far

- Built against Dalamud API 15, Penumbra 1.7.2.1 (API 5.x), Glamourer 1.7.1.3.
- v0.4: fast switching 1 to 8 frames apart, conflicts, poses (self-test).
- v0.5: gallery pictures by hand and with Take missing pictures, repeats, turned view + Reset view, overridden mods, every tab and slot zoom.
- v0.6/v0.7: Equip and favorites through no-change self-tests (`wearcheck`, `wearitems`, `startest`); scrolling fix checked with headless ImGui.
- After v0.7.0: speed measured in game with `perf`: every part under 2 ms once warm, about 60 ms the first time after load.
- Still to confirm by hand: hover detection (Settings → Status), the picture crop, "Move the game's Try On window off-screen" (off by default until it's confirmed the picture keeps updating off-screen; its old position is saved).

## Build

- Needs the .NET 10 SDK and Dalamud (XIVLauncher installs it; elsewhere set `DALAMUD_HOME`).
- `.\build.ps1` builds. `.\build.ps1 -InstallTo C:\some\folder` also copies the plugin there to load as a dev plugin (`/xlsettings` → Experimental → Dev Plugin Locations, then enable it in `/xlplugins` → Dev Tools). Dalamud reloads a dev plugin by itself when it's rebuilt.
- A git-ignored `build.local.ps1` can set `$Dotnet` and `$DevPluginFolder`.
- Don't load a dev copy and the installed plugin at the same time.

## Releasing

1. Raise `<Version>` in `PenumbraGearPreview/PenumbraGearPreview.csproj` and commit.
2. `git tag vX.Y.Z`, then `git push origin main vX.Y.Z`.

GitHub builds that exact code and publishes `latest.zip` + `repo.json` ([release workflow](../.github/workflows/release.yml)); the tag must match the csproj version. Dalamud then offers the update to everyone with the repository link.
