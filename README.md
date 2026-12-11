# Penumbra Gear Preview

Hover a gear mod in Penumbra and see it on your character right away. Nothing is equipped or saved.

## Install

Needs Penumbra. Glamourer is optional (for Equip and its favorites).

1. `/xlsettings` → **Experimental** → **Custom Plugin Repositories**
2. Add `https://github.com/yesokcool/PenumbraGearPreview/releases/latest/download/repo.json`, tick it, **Save and Close**
3. `/xlplugins` → **Penumbra Gear Preview** → **Install**

## Features

- **Hover to preview**: hover or click a mod in Penumbra; a window shows your character wearing all of its gear
- **Drag to turn, scroll to zoom**
- **Just that mod**: other mods and your own gear are hidden while previewing (both optional)
- **Pose picker** and **outfits** (keep mods on while you hover others)
- **Equip** any item for real through Glamourer, **Open in Penumbra**
- **Gear gallery**: a picture of every mod you've previewed, by slot
  - Take all the missing pictures in one go
  - Favorites tab: click the star on a card
  - Badges for mods that are off, overridden by another mod, or changed since the picture
  - Card size per tab, zoom to the slot
  - Right-click a card: equip, new picture, open in Penumbra
- **Everything is temporary**: mods go back to how they were when the preview ends

## Commands

- `/gearpreview`: settings
- `/gearpreview show`: preview window
- `/gearpreview gallery`: gear gallery
- `/gearpreview end`: end the preview

## Build

`.\build.ps1` (needs the .NET 10 SDK). Releases: raise the version, push a `vX.Y.Z` tag.

How it works, testing and all the details: [docs/DETAILS.md](docs/DETAILS.md).

## License

[MIT](LICENSE)
