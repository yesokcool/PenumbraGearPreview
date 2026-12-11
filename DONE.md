# Done

Finished work, newest first. Open work is in TODO.md.

## v0.7.0 (2026-12-10)

- **Favorites in the gallery.** Click the star on a card (or right-click → Add to favorites) to star a whole mod or one piece; a Favorites tab lists them. Stars are saved in the plugin's settings. Items starred in Glamourer keep a paler star but aren't listed in the tab.
- **Card size per tab.** Each gallery tab keeps its own card size (for example small feet, big whole mods).
- **The size slider saved the settings file every frame while dragging.** It now saves once you let go.
- **Turning and zooming the preview were very slow.** Dragging across the picture turned the character about 3 degrees: the game's view already scales mouse movement, and the window scaled it down again (by 100 for turning, 10 for zoom). It now passes the movement through as the game's own Try On window does.
- **Equip and Open in Penumbra in the preview window.** Each item in the list has an Equip button; Open in Penumbra sits with the other buttons.

## v0.6.0 (2026-12-10)

- **Gallery cards disappeared after scrolling.** Once the gallery was scrolled more than about a screen, no cards were drawn: they were placed a whole scroll-height above the view. Cards are now placed by screen position, and the pictures a screen above and below start loading early.
- **Equip from the gallery.** Right-click a card → Equip turns the mod on in your collection if it was off and puts its items on through Glamourer.
- **Bigger cards.** The size slider goes up to the window's width (pictures are scaled up past 576 pixels).
- **License** changed from AGPL-3.0 to MIT; the plugin's author is listed as yesokcool.

## v0.5.1 (2026-12-10)

- Fixes from the code review of the gallery (v0.5), first public version.
