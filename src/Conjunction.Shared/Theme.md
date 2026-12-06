# Conjunction look (shared by the web admin page and the launcher)

One source of truth. The web admin's `app.css` `:root` block uses these exact values; the launcher mirrors them in WPF.
Change a value here first, then in both.

## Colours
| Token | Value | Use |
|---|---|---|
| bg | `#10151d` | page behind the wallpaper (shows while the photo loads, or if it fails) |
| glass | `rgba(20, 27, 38, 0.74)` | panels over the wallpaper, with a 18 px background blur |
| glass-solid | `#161d28` | the same panels where blur is not available (WPF without acrylic, reduced transparency) |
| side | `rgba(12, 17, 25, 0.80)` | navigation rail over the wallpaper (solid fallback `#0f141c`) |
| raised | `#232c39` | inputs, hovered rows, secondary surfaces |
| line | `rgba(255, 255, 255, 0.09)` | hairlines and borders |
| text | `#f2f4f8` | main text |
| muted | `#a7b1bf` | labels, help text, captions |
| accent | `#5b9bff` | the one accent (from the ODY logo's blue): active nav bar, links, focus ring |
| accent-fill | `#2f6fe4` | filled primary buttons, white text on it (5.1:1) |
| accent-hover | `#3f7ef0` | primary button hover |
| ok / warn / bad | `#6fd09a` / `#f0c264` / `#ff7a70` | status pills and messages only, never decoration |

## Type
- Display (page titles, big numbers): Segoe UI Variable Display, fallback Segoe UI, system-ui. Weight 300 for titles and figures, 600 for section headings.
- Text: Segoe UI Variable Text, fallback Segoe UI, system-ui. 15 px body, 13-13.5 px labels and help.
- Mono (console, logs only): Cascadia Mono, fallback Consolas.
- Scale (px): 13 label, 15 body, 16 section heading, 34 page title, 40-44 hero title, 34 figures. Sentence case everywhere, no all-caps labels.

## Spacing and shape
- 4 px grid; common steps 8, 12, 16, 24, 32, 48.
- Panel padding 24 x 28; gap between panels 20.
- Radius: 4 px on panels, inputs, buttons. Status pills fully round. The logo tile 8 px.
- No bevels, gradients on controls, or glows. One soft shadow only under floating things (dialog, toast): 0 20 60 rgba(3,6,10,.55).

## Wallpaper
- A NASA photo fills the window behind everything (cover, centred), with a scrim on top so text stays readable:
  left-to-right `rgba(9,13,20,.82)` at 0 % to `rgba(9,13,20,.45)` at 60 %, plus bottom-to-top `rgba(9,13,20,.55)` to transparent.
- Panels sit on it as glass (above). The photo's title and credit show small in the bottom-right corner, muted, linking to its NASA page.
- Gallery and credits: `src/Conjunction.Server/WebAdmin/wallpapers.json`; images in `WebAdmin/img/<id>.jpg` (1920 x 1080) and `<id>-thumb.jpg` (320 x 180).
- Each release adds one photo with its `release` set; the newest one not after the running version is the default.
- The server owner can pick another or upload their own (admin page, Look).

## Logo and version
- ODY wordmark (SpaceODY), top-left in the launcher and web admin: an optional square mod-logo slot (40 px, shown only when `mod-logo.png` exists; the official mark is the light-ring red orbit mark, `_brand/conjunction-orbit-red-mark-light.png`, also the web admin favicon), then ODY in white (77x32) with a living glow. Assets: `ody-fill.png` (letters) and `ody-glow.png` (halo), one 308x128 frame. Layers back to front: bloom (#4FB3FF masked by the fill, blur 12 px, opacity 0.2-0.6), halo (white to #4FB3FF to white band masked by the glow, opacity 0.35-0.9, the band slides across in 4.5 s and rests 4.5 s), white fill. Breathing 3 s each way, sine ease. With reduced motion: still, halo 0.55, bloom 0.35. "Conjunction" and the version sit below it. Favicons stay `favicon-32.png` / `favicon-180.png`.
- The running version shows under the logo ("Server 0.10.1") and on the Status page; a newer release adds a small accent pill.

## Buttons (added by the launcher, 2026-12-06)
Buttons must stay legible over every wallpaper, so none are bare outlines on the photo.
| Token | Value | Use |
|---|---|---|
| glass-fill | `rgba(255, 255, 255, 0.14)` | glass button tint (hover `0.22`, pressed `0.08`) |
| glass-shade | `rgba(9, 13, 20, 0.22)` | under the tint, over the blurred photo: keeps white text >= 4.5:1 on bright photos |
| glass-stroke | `rgba(255, 255, 255, 0.30)` | 1 px border of a glass button |
| glass-highlight | `rgba(255, 255, 255, 0.25)` | 1 px inner top edge (glass and primary buttons) |
| btn-shadow | `0 3px 16px rgba(3, 6, 10, 0.55)` | under glass and primary buttons |
| icons | Segoe Fluent Icons, fallback Segoe MDL2 Assets | 14 px glyph before the label, 8 px gap (add E710, edit E70F, delete E74D, refresh E72C) |

- Primary (one per view, e.g. Add server, Join server): accent-fill, white semibold text, glass-highlight top edge, btn-shadow.
- Glass (secondary actions on the photo, e.g. Edit, Remove, Refresh): `backdrop-filter: blur(18px)` (WPF: a blurred copy of the wallpaper cut to the button), then glass-shade, glass-fill, glass-stroke, glass-highlight, btn-shadow. Radius 4, padding 8 x 14.
- Ghost (outline only) is for buttons on solid panels and dialogs, never directly on the photo.
- Checked on all six photos: worst white-text contrast on a glass button 5.7:1 (The Bahamas from orbit).

## Server status (added by the launcher, 2026-12-06): no coloured dots
- Round trip as four ascending signal bars (3 px wide, 4/7/10/13 px tall, 2 px gap, 1 px radius) before the "18 ms" figure.
  Lit bars use the text colour, unlit bars `rgba(255, 255, 255, 0.22)`. Bars lit: under 60 ms 4, under 120 ms 3, under 250 ms 2, else 1; no answer 0.
- Unreachable servers (offline, address not found, bad address) dim the whole row to 55 % opacity, with a short word on the right:
  "Offline" in muted, "Not found" / "Bad address" in bad. A reachable server shows a word only when it matters: "Password" (muted), "Other version" (warn).
- The selected row keeps its 3 px accent bar on the left edge.
- Check results use glyphs, not dots: blocked E711 in bad, warning E7BA in warn, matches E73E in ok (Segoe Fluent Icons).
- The web admin's Status pill follows the same rule: a word ("Running", "Stopped"), no dot.

## Mod lists (added by the launcher, 2026-12-06: no pillar of mods)
- Summary lines, not one line per mod: "12 mods ready" / "12 mods synced" (Good, check E73E), "3 mods not yet tested
  with Conjunction" (Accent, info E946). Status words match the web admin: ok, required, untested, newer, visual, block.
- A mod gets its own line only for a real problem: blocked, missing, wrong version, missing DLC (Bad, E711), failed
  download or checksum. Extras not on the server's list: one Warn line with up to 3 names "and N more".
- Everything else sits behind a "Show all" / "Show less" link (Link style, bottom left of the dialog).
- Install confirm: "N mods to download, X MB, from host1, host2" + "N mods only another server uses will come out".
- While installing: one status line (latest step); the full log is behind Show all.
