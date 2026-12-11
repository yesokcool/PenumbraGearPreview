If `private/README.md` exists, read it first.

# Penumbra Gear Preview

A Dalamud plugin for FINAL FANTASY XIV, separate from Penumbra (Penumbra is not modified). Hover a gear mod in Penumbra's mod list and, after a short pause, your character appears wearing it in a **Gear Preview** window (the game's Try On, with Penumbra temporary settings). A **Gear Gallery** keeps a picture of every previewed mod, browsable by slot, and can equip a card's gear through Glamourer.

Public repo: https://github.com/yesokcool/PenumbraGearPreview (MIT). Friends install it from the custom repository link in README.md.

## Build and run

- Needs the .NET 10 SDK and Dalamud (API 15). `.\build.ps1` builds; `.\build.ps1 -InstallTo <folder>` also copies the plugin there to load as a dev plugin. A git-ignored `build.local.ps1` can set `$Dotnet` and `$DevPluginFolder` so a plain `.\build.ps1` uses them.
- Dalamud reloads a dev plugin by itself after a rebuild; the trace log's first line then says `Gear Preview X.Y.Z started.`
- Test in game without anyone at the keyboard with the self-test: write commands to `selftest.txt` in `%AppData%\XIVLauncher\pluginConfigs\PenumbraGearPreview\` and read the `[test]` lines in `trace.log` there. Commands are listed in docs/DETAILS.md and `SelfTest.cs`. The game must be logged in.
- Release: raise `<Version>` in the csproj, commit, push a matching tag `vX.Y.Z`. `.github/workflows/release.yml` builds it and publishes `latest.zip` + `repo.json`.

## Where things are

- `PenumbraGearPreview/Plugin.cs`: services, wiring, `/gearpreview` command.
- `Hover/`: finding the hovered Penumbra mod through ImGui's ID stack.
- `Preview/`: `ModCatalog` (what gear each mod changes), `PreviewController` (temporary settings, the preview's life).
- `Game/`: Try On (`TryOnService`), item rules, poses, the Try On texture.
- `Gallery/`: pictures (`GalleryCapture`, `GalleryStore`), the card list (`GalleryCatalog`), Glamourer favorites, Equip (`GalleryWear`).
- `Ipc/`: Penumbra and Glamourer IPC. `PenumbraEnums.cs` mirrors Penumbra.Api's enums by name (Dalamud IPC matches types by name), so Penumbra.Api isn't referenced.
- `Windows/`: preview, gallery and settings windows.
- docs/DETAILS.md: how everything works, game-code findings, IPC details, self-test commands, build and release. README.md is the short version for people. TODO.md is open work, DONE.md finished work.

## Rules

- Hovering a mod shows ALL its gear slots; every new mod starts fresh (nothing kept from the last one). Outfits (keeping mods on across previews) only when asked.
- The preview window resizes freely. Other enabled mods that change the same gear must not mix into a preview; overridden mods are pictured as themselves, with a warning badge.
- Nothing the plugin does while previewing is saved: temporary settings only, removed when the preview ends. Equip is the one action that changes the player's own setup, and only when clicked.
- No explanatory text in the interface (titles, data, buttons; tooltips are fine).
- README.md stays short and scannable (what it does, install, commands): a feature list, no essays. Every detail goes in docs/DETAILS.md (the owner asked for this, 2026-12-10).
- Public repo: nothing personal in tracked files or commits (no real names, personal emails, user-folder paths, PC names, IPs, character names or race, the owner's mod names or counts, keys). This PC's own notes go in `private/` (git-ignored).
- Commit with `TZ=UTC` (for example `TZ=UTC git commit ...`): a commit date carries the local time zone, which showed the owner's country (history rewritten to UTC on 2026-12-10).
- Push only `main` and version tags. Local `backup-*` branches hold old history and are never pushed.

## Decisions

- 2026-12-09: Penumbra has no "mod hovered" API, so hover is read from ImGui's ID stack (shared ImGui context) rather than patching Penumbra.
- 2026-12-09: preview through the game's own Try On, not a cloned actor: the game handles loading and Penumbra treats the Try On character as the player.
- 2026-12-10: pictures come from the Try On render texture (JPEG), not screenshots, so other windows never end up in them.
- 2026-12-10: WardrobePlugin (AGPL-3.0) used for ideas only; no code copied.
- 2026-12-10: Equip goes through Glamourer (`SetItem.V3`, flag Once) rather than the game's own equipment: it works for items the player doesn't own and is undone in Glamourer. It also turns the mod on for good (`TrySetMod.V5`), since equipping without the mod would show the unmodded item.
- 2026-12-10: MIT over AGPL-3.0: a small plugin, matches the owner's other public repos.
- 2026-12-10: gallery cards are placed by screen position. `GetCursorStartPos()` already has the scroll subtracted and `SetCursorPos()` subtracts it again, which drew every card off screen once scrolled (checked with a headless ImGui run).
- 2026-12-10: gallery favorites are the plugin's own (`Configuration.GalleryFavorites`: mod directory, or "directory|slot" for a piece), not written into Glamourer's `favorites.json` (Glamourer owns that file and would overwrite it). The Favorites tab lists only these (the owner chose that: older Glamourer stars would bury a fresh list). Glamourer stars are never shown on cards; with the setting "Glamourer favorites in the gallery" (off by default) the toolbar gets a "Glamourer favorites" filter instead of a favorites one (the owner: stars set in Glamourer are for unmodded looks, so they mean nothing here unless asked for). Card size is per tab (`GalleryCardWidths`), since pieces like feet want smaller cards than whole mods.
- 2026-12-10: the preview window passes mouse pixels and wheel steps to the Try On view unscaled. `CharaView.SetCameraYawAndPitch` turns 0.01 radian per unit and `SetCameraDistance` zooms about 6.5% per unit (measured in game with the self-test's `rawcamera`), so the old ×0.01 / ×0.1 made dragging and zooming crawl.
