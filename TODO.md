# To do

Minor findings from the code reviews. None of them breaks anything you'd notice in normal use.

- [ ] **A picture being saved when the plugin unloads is left behind.**
  `Plugin.Dispose` (PenumbraGearPreview/Plugin.cs, around line 92) stops a scan and saves the index, but doesn't wait
  for or cancel a picture that is still being written. The JPEG ends up in the gallery folder without an index entry,
  and its texture copy is never disposed. `GalleryStore` never cleans up files that aren't in the index either.
  Fix: in Dispose, wait briefly for `GalleryCapture`'s in-flight save (or cancel it and delete the partial file), and on
  load delete picture files that no index entry names.

- [ ] **A texture wrapper can leak if the copy fails straight away.**
  In `GalleryCapture.StartSave` (PenumbraGearPreview/Gallery/GalleryCapture.cs, around line 275) the `wrap` for the
  Try On texture is only disposed in the continuation of `CreateFromExistingTextureAsync`. If that call throws before
  returning a task, the catch doesn't dispose `wrap`. Fix: dispose `wrap` in that catch too.

- [ ] **The gallery loads every picture at full size, even on small cards.**
  Each picture is 576×960, about 2 MB of video memory once loaded, whatever the card size. With small cards in a big
  window about 110 cards show at once, and the gallery also preloads a screen above and below (so scrolling doesn't
  show blanks), which can hold several hundred MB while scrolling. Fix: save a small copy (about 288 wide) next to each
  picture when it's taken (and make them for old pictures in the background), use it for cards up to that width, and
  the full picture only for bigger cards and the tooltip.

## Noticed while fixing

- [ ] **Zoom isn't noticed if the Try On view was already zoomed when the plugin loaded.**
  The view counts as zoomed when the camera's projection differs from the one learnt just after the Try On window
  opens or the view is reset (the game keeps no zoom value of its own). If the plugin loads while the window is open
  and already zoomed, that zoom is taken as the start until the next reset. Turning is always noticed.
