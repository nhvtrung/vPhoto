# vPhoto

**Version 1.0**

A light, fast photo viewer for Windows that replaces Windows Photos. Single exe (WPF, .NET Framework 4.8), dark UI: photo area #1c1c1c, window bar #2a2a2a.

## Opening photos
- Double-click a photo (after "Set as default photo viewer…"), pass paths on the command line, use **Open** (Ctrl+O, multi-select), or drop files / a folder on the window.
- With nothing open, the window shows a dashed drop box (up to 380 x 240: "Drag & drop here", OR, an **Open photo** button in #1f67db; 8 px of visible gap above and below OR); the box turns blue while files are dragged over it.
- One photo: browse its whole folder (name order, like Explorer). Several photos (Explorer selection, Open dialog, drop): browse only those. The title bar shows `3 / 5 selected`.
- Browsing stops at the first and last photo (a short bump + "That's the last photo…"); it never loops.
- Explorer starts one process per selected file; the first vPhoto listens for 1.5 s on a named pipe and collects the others into one window (`App.Forward` / `App.Listen`). Explorer's "Open" allows at most 15 files.

## Formats
JPEG, PNG, TIFF, BMP, GIF (first frame), ICO, JPEG XR, plus HEIC / HEIF / AVIF / WebP when their Windows extensions are installed.
RAW: Sony ARW, Canon CR2 / CR3 and the other common RAW types.
- The embedded camera JPEG is shown first (no demosaic): about 15–100 ms.
- CR2 and CR3 carry a full-size JPEG (CR3: first `trak`), used for 100% zoom.
- When a RAW has only a small preview (Sony ARW: 1616 px), the full RAW is decoded through the Microsoft Raw Image Extension (installed: about 0.3–0.9 s), when the screen needs it or when you zoom past the preview. The codec's colours differ slightly from the camera JPEG.

## Viewing
- Fit to window in window and full-screen mode (enlarges small photos too); re-fits on resize.
- Hold Ctrl or the right mouse button and turn the wheel to go to the previous / next photo (wheel down = next); after a right-button browse, releasing the button does not open the menu.
- Previous / next buttons on the sides: half-transparent backgrounds, fade in over 260 ms and out over 520 ms (sine ease-in-out).
- Mouse wheel zooms (eased) and brings the spot under the pointer to the centre of the view; while the pointer stays put, a burst of notches keeps centring the same spot. From fit to 3200%. Z, double-click or the zoom figure toggle fit / 100%. Drag pans when zoomed.
- Small pictures enlarged past 100% (e.g. screenshots) are resampled once with Catmull-Rom at the exact screen size when the zoom settles (output up to 9 MP), so text in them stays smooth; larger zooms use the GPU (bilinear, nearest past 3x).
- Rotate (R right, Shift+R left, window-bar button, right-click menu): turns the view with a short animation. View only: the file is not changed; the rotation is kept per file until vPhoto closes.
- The window bar shows app name, file name, type, resolution, file size, position and zoom (click the zoom: fit / 100%), file facts with small icons (aspect frame for the resolution, floppy for the file size, photo stack for the position) separated by 0.5 px bars, then the actions: Open, Delete, Rotate, Compare (right-click: mode menu), Full screen, Properties, More (keyboard shortcuts (F1), set as default photo viewer). Narrow windows drop the facts, then the position, then the app name and Open.
- Properties pane (I or Alt+Enter): file facts and camera EXIF (date, camera, lens, shutter, aperture, ISO, focal length).
- Full screen (F / F11) covers the whole monitor: no 1 px glass edge and no Windows 11 window border (`Native.Border`). The window bar appears when the pointer reaches the top edge; its restore button also leaves full screen. The pointer hides after 2.5 s.
- The window remembers full screen / maximized / size / properties pane / last compare mode. Window mode always opens centred on the display under the pointer.

## Copy
Ctrl+C copies the file (paste in Explorer); Ctrl+Shift+C (also in the right-click menu) copies its full path as text.

## Delete
Delete asks first (unless "Don't ask me again"), then the photo leaves the list and a toast shows "Deleted name · Undo" with a 5 s countdown. Undo (or Ctrl+Z) puts it back. The file goes to the Recycle Bin when the countdown ends, when you delete another photo, or when the window closes.

## Compare (P, or the title-bar / rail button)
1. **Reference** (1): the left photo stays, Left / Right change the right photo. Swap (S) puts the reference on the other side.
2. **Overlay** (2): the two photos on top of each other with a line; drag the line (or `[` / `]`), D switches vertical / horizontal. The reference is the left part (vertical line) or the bottom part (horizontal line). Each photo shows only on its own side of the line; where it does not reach, the background shows (a larger photo never shows behind a smaller one).
Hold Shift and press Left / Right (Reference) to see only the left or right photo full size; release Shift to go back. In Reference mode the compare bar shows a Shift-key icon: not a button, it explains this in its tooltip and turns blue while Shift is held. (The old Side by side mode was removed on request: Reference + Shift covers it.)
With fewer than two photos open (or none), P / the Compare button shows one drop box per side in the open-screen style (Drag & drop here, OR, Open photo: the button picks the photo for that side); an empty side keeps that box until both sides have a photo. The side under the pointer turns blue while dragging. A photo already open goes on the left. Dropping two photos (or a folder: its first two) fills both sides. When both sides have a photo, a normal Reference compare starts (left = reference) and Overlay works from there too; Esc or P before that leaves and keeps the photo that was dropped.
The compare bar's background and border are 50 % transparent (text and icons stay solid). With two photos in compare you can still drop a photo on either side: the side under the pointer gets a blue dashed box with "Drop to open", and the drop replaces that side (Reference: that pane; Overlay with a vertical line: the left half is the reference; with a horizontal line the zones are top and bottom, the bottom being the reference). Over a single photo the drag shows the same dashed box. Zoom and pan are linked between the two panes. In two-pane modes, Delete / Copy / Rotate act on the pane under the pointer. Esc or P closes compare and always goes back to the photo you started from.

## Window
Frameless (WindowChrome). The minimize / maximize / close hover fill covers the whole button (no focus-ring inset). The 6 px resize band wins over the window-bar buttons (`EdgeHook`, WM_NCHITTEST), so the top-right corner resizes like the other corners.

## Default viewer
More > "Set as default photo viewer…" registers vPhoto for the current user (HKCU: ProgID `vPhoto.Image`, `Applications\vPhoto.exe`, `RegisteredApplications`) and opens Windows Settings > Default apps, where you pick vPhoto. `vPhoto.exe --unregister` removes it.

## Build
`cmd /c ".\build.bat"` (optional argument: another output path). `tools\make-icon.bat` regenerates `res\vPhoto.ico` and `res\icon.png` from `res\icon-source.png` (white background keyed out; small sizes stored as BMP frames).
Settings: `vPhoto.ini` next to the exe. Errors: `error.log` next to the exe.

## Testing
`VPHOTO_SCRIPT=<file>` runs a command script and saves snapshots (see `src\TestHook.cs`); `VPHOTO_OFFSCREEN=1` keeps the window off screen and unfocused; `VPHOTO_INI=<file>` uses a separate settings file; `VPHOTO_TIMING=<file>` logs decode times.

## Not done / not verified
- Not verified by hand: real mouse wheel / drag feel, title-bar dragging and snap, maximize padding, multi-monitor DPI changes, the default-app registration.
- Not done: animated GIF playback, saving a rotation to the file, editing, keyboard panning when zoomed, watching the folder for new files.
