# Done

Finished work, newest first. Open work is in TODO.md.

## Not released yet (2026-12-10)

- **"Preview size"** is the gallery slider's label now (was "Size").
- **Speed.** Reading what each mod changes reuses its field lookups; the gallery checks at most two mod folders per frame instead of every visible card at once; card names and the missing-picture count are remembered between frames; the gallery index is written in the background. Frames slower than 40 ms are noted in the trace log with what took the time.
- **Equip notes.** "Turned on" only when it really was; a note when the running preview has that mod turned off for now; correct wording when several mods outrank it.
- **Plainer text.** Empty gallery states and the preview item list no longer carry instructions; the hint moved to the item tooltip.
- **Moved Penumbra mod folder** is noticed within a minute (the outdated-picture check used the old one until reload).
- **Ring, bracelet and glove crops.** In those tabs a card zooms to the hand wearing the ring (it used to show the middle of the body and miss it), and to both hands and forearms for gloves and bracelets.
- **Only your own stars on cards.** Glamourer favorites no longer get a star; the toolbar's favorites checkbox is gone (the Favorites tab does that). A new setting, "Glamourer favorites in the gallery" (off by default), adds a "Glamourer favorites" filter.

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
