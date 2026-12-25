---
name: Tether for Windows
description: The PC screen and sound, live on a tablet, inside a sheet of smoked glass.
colors:
  ink: "#0A0C12"
  ink-deep: "#080A10"
  ink-surface: "#0A0D14"
  ink-sheet-top: "rgba(11, 14, 22, 0.85)"
  ink-sheet-bottom: "rgba(10, 12, 19, 0.72)"
  text: "#F4F1F3"
  on-rose: "#FFF6F8"
  muted: "#B9B4C0"
  faint: "#8E8996"
  glass: "rgba(255, 255, 255, 0.08)"
  glass-hover: "rgba(255, 255, 255, 0.13)"
  glass-active: "rgba(255, 255, 255, 0.17)"
  rose: "#D2688C"
  rose-hover: "#D26A8E"
  rose-deep: "#B8486C"
  rose-text: "#F3A9BF"
  mint: "#5FE0BE"
  amber: "#F5C86B"
  coral: "#FF8D97"
  paper: "#FFFFFF"
typography:
  display:
    fontFamily: "Segoe UI Variable Display, Segoe UI"
    fontSize: "30px"
    fontWeight: 600
  headline:
    fontFamily: "Segoe UI Variable Display, Segoe UI"
    fontSize: "26px"
    fontWeight: 600
  headline-small:
    fontFamily: "Segoe UI Variable Display, Segoe UI"
    fontSize: "24px"
    fontWeight: 600
  title:
    fontFamily: "Segoe UI Variable Text, Segoe UI"
    fontSize: "16px"
    fontWeight: 600
  section:
    fontFamily: "Segoe UI Variable Text, Segoe UI"
    fontSize: "14.5px"
    fontWeight: 600
  wordmark:
    fontFamily: "Segoe UI Variable Text, Segoe UI"
    fontSize: "18px"
    fontWeight: 600
  body:
    fontFamily: "Segoe UI Variable Text, Segoe UI"
    fontSize: "12px"
    fontWeight: 400
  control:
    fontFamily: "Segoe UI Variable Text, Segoe UI"
    fontSize: "11.5px"
    fontWeight: 500
  button:
    fontFamily: "Segoe UI Variable Text, Segoe UI"
    fontSize: "12px"
    fontWeight: 600
  body-small:
    fontFamily: "Segoe UI Variable Text, Segoe UI"
    fontSize: "11px"
    fontWeight: 400
    lineHeight: "17px"
  label:
    fontFamily: "Segoe UI Variable Text, Segoe UI"
    fontSize: "9.5px"
    fontWeight: 600
  mono:
    fontFamily: "Cascadia Mono, Consolas, monospace"
    fontSize: "11.5px"
    fontWeight: 400
rounded:
  field: "10px"
  control: "12px"
  chip: "13px"
  window: "8px"
  code: "16px"
  sheet: "18px"
  card: "22px"
  pill: "999px"
spacing:
  xs: "4px"
  sm: "8px"
  md: "12px"
  lg: "18px"
  xl: "24px"
components:
  button-primary:
    backgroundColor: "{colors.rose}"
    textColor: "{colors.on-rose}"
    typography: "{typography.button}"
    rounded: "{rounded.control}"
    padding: "0 16px"
    height: "38px"
  button-primary-hover:
    backgroundColor: "{colors.rose-hover}"
    textColor: "{colors.on-rose}"
    rounded: "{rounded.control}"
  button-glass:
    backgroundColor: "{colors.glass}"
    textColor: "{colors.text}"
    typography: "{typography.control}"
    rounded: "{rounded.control}"
    padding: "0 14px"
    height: "34px"
  tab-active:
    backgroundColor: "{colors.glass-active}"
    textColor: "{colors.text}"
    typography: "{typography.control}"
    rounded: "{rounded.control}"
    width: "108px"
    height: "34px"
  card-glass:
    backgroundColor: "{colors.glass}"
    textColor: "{colors.text}"
    rounded: "{rounded.card}"
    padding: "18px"
  sheet-facts:
    backgroundColor: "{colors.ink-sheet-top}"
    textColor: "{colors.text}"
    rounded: "{rounded.sheet}"
    padding: "12px 18px 13px"
  field:
    backgroundColor: "{colors.glass}"
    textColor: "{colors.text}"
    typography: "{typography.body}"
    rounded: "{rounded.field}"
    padding: "0 10px"
    height: "34px"
  switch-on:
    backgroundColor: "{colors.rose}"
    rounded: "{rounded.pill}"
    width: "44px"
    height: "26px"
  code-sheet:
    backgroundColor: "{colors.paper}"
    textColor: "{colors.ink}"
    rounded: "{rounded.code}"
    padding: "13px"
    width: "174px"
    height: "174px"
---

# Design System: Tether for Windows

## Overview

**Creative North Star: "The Projection Booth at Dusk"**

Tether is a live image with an instrument laid over it. The desktop picture is the ground, and every control is a sheet of smoked glass floating above that picture. The room is dark but not black: a rose light leak enters from the upper left, a mint tally glow rises from the lower right, and a faint violet wash sits in the far corner. The mood is a projection booth after sunset, when the only light in the room is the thing being projected. The interface should feel quiet, exact, and physically present.

The old shape, a narrow stack of opaque cards, is rejected. This system is wide, calm, and spatial. One large picture holds the left side; a slim rail of glass sheets holds the controls. The tablet page changes the rhythm to one wide scanning strip and three equal cards, so setup reads as a bench of tools rather than a settings dialog.

Density is moderate. Labels are small and factual, values are legible at a glance, and every surface has room to breathe. Glass is never decoration: it is the material that keeps the picture present while the controls stay readable. Separation comes from tone and shadow. A decorative stroke would break the illusion of layered glass, so there are almost none.

**Key Characteristics:**
- Ink ground with a rose, mint, and violet ambient bloom.
- Translucent white glass sheets at three tonal levels: ground, glass, inset.
- Deep, soft, downward shadows; no decorative outlines.
- One large live picture, its edge faded into the ambient ground; controls in a restrained side rail.
- The picture never contains Tether itself: every Tether window is excluded from the screen capture.
- Rose for the live signal and the primary action, mint for live and OK, amber and coral only for warnings.
- Segoe UI Variable Display above 24px; Segoe UI Variable Text everywhere else; mono only for the address.
- Large resizable window (1080x760 default, 900x620 minimum).

## Colors

The palette is a dark projection room with two signal lights: rose for the thing that is live or primary, mint for the thing that is connected and well. Everything else is ink, glass, or type.

### Primary
- **Projection Rose** (`rose`): the brand mark, the primary action, the microphone level, and the live sound bars. It is a warm signal against cool ink, never a neutral surface.
- **Rose Light** (`rose-text`): the readable rose for small text, focus rings, and the sound-only caption. It is the light-leak color lifted until it passes on ink.
- **Deep Rose** (`rose-deep`): the shadow end of the primary gradient and the logo mark. It grounds the button without turning it maroon.

### Secondary
- **Tally Mint** (`mint`): the connected and live state. It appears on the live dot, the connected device line, and success feedback. It is a tally light, not a second brand color.

### Tertiary
- **Caution Amber** (`amber`): a warning that still allows work to continue, such as a missing optional driver.
- **Fault Coral** (`coral`): a failed action or a broken link. It is brighter and redder than rose so it cannot be mistaken for the brand.

### Neutral
- **Booth Ink** (`ink`): the window ground and the darkest ambient corner.
- **Deep Ink** (`ink-deep`): the deepest bloom corner and the color behind the scrim.
- **Glass Ink** (`ink-surface`): the smoked fill of the window and the large sheets.
- **Sheet Smoke** (`ink-sheet-top`, `ink-sheet-bottom`): the gradient of the frosted facts sheet, from nearly opaque at the top to more transparent at the foot.
- **House White** (`text`): primary type.
- **Muted Grey** (`muted`): supporting copy, notes, and secondary labels.
- **Faint Grey** (`faint`): the quietest captions and placeholders. It still clears 4.5:1 on ink.
- **Glass White** (`glass`, `glass-hover`, `glass-active`): the translucent white fill of cards, fields, and selected tabs. These are tonal steps, not separate colors.
- **Paper** (`paper`): the QR code sheet only. It is the one true white surface in the product.

### Named Rules
**The Rose Is a Signal Rule.** Rose marks the live signal or the one primary action. It never fills a neutral card, a background, or a decorative shape. If rose is everywhere, the live state stops reading.

**The Two Lights Rule.** Ambient light is rose from the upper left and mint from the lower right, with one faint violet wash in the upper right. All three fade before they reach a window corner; none becomes a visible circle.

## Typography

**Display Font:** Segoe UI Variable Display (with Segoe fallback)
**Body Font:** Segoe UI Variable Text (with Segoe fallback)
**Label/Mono Font:** Cascadia Mono (with Consolas fallback)

**Character:** A native Windows voice, set with the same family at two optical sizes. Display is open and calm; Text is compact and exact. The mono face appears once, for the address, so the network value reads as data rather than prose.

### Hierarchy
- **Display** (600, 30px): the page title and the large live state line. It is the loudest type in the product and appears once per page.
- **Headline** (600, 26px): the scan strip title. **Headline Small** (600, 24px) is the sound-only hero state. Both are rare; they mark a change in what the picture is showing.
- **Title** (600, 16px): card titles on the tablet page.
- **Section** (600, 14.5px): rail card titles and other compact section heads.
- **Wordmark** (600, 18px): the product name in the titlebar only.
- **Body** (400, 12px): supporting copy and field text.
- **Control** (500, 11.5px): glass buttons and tab labels.
- **Button** (600, 12px): the one primary action.
- **Body Small** (400, 11px, 17px line height): notes, explanations, and field help. Keep it to short paragraphs.
- **Label** (600, 9.5px, uppercase): metric captions such as WATCHING, DATA, SCREEN, SOUND, and LEVEL. Uppercase is for measured labels, never for sentences.
- **Mono** (400, 11.5px): the local address only.

### Named Rules
**The Display Above 24 Rule.** Segoe UI Variable Display is used only at 24px and above. Every control, card title, label, and note uses Segoe UI Variable Text. The optical display cut is a reward for the few largest lines, not a default.

**The Mono Address Rule.** Cascadia Mono is reserved for the stream address. It never sets body copy, labels, or button text.

## Layout

The shell is a fixed-height titlebar over one page. The default window is 1080x760 with a minimum of 900x620, both resizable through a custom chrome. The titlebar is 66px. The page sits inside 24px side margins and 6px above the window foot. A page header carries the title and one subtitle on the left and a segmented Stream/Tablet track on the right.

On the Stream page the body is a two-column grid: the live picture takes all remaining width, and a 336px rail sits on the right with a 20px gutter. The rail is a vertical stack of glass sheets with 12px between them; it scrolls on its own only when the window is too short. The facts sheet is pinned across the lower edge of the picture, inset 18px, so the readings belong to the image rather than to the rail. The window is hidden from screen capture, so the picture shows the desktop and never a copy of Tether inside itself.

The Tablet page is a vertical stack: a wide scan strip, then three equal cards for the app, the microphone, and wireless debugging. Cards use 22px by 20px internal padding and 14px between columns. The page scrolls vertically when the window is short; it never scrolls horizontally. The feedback strip is an auto-height row at the window foot, hidden entirely when there is nothing to say.

Spacing runs on a 4px base with a practical rhythm of 4, 8, 12, 18, and 24. Tight groups use 4 to 8; card internals use 12 to 14; page sections use 18 to 24. More space sits above a heading than below it.

## Elevation & Depth

Depth is a hybrid of real material and drawn light. Windows 11 supplies an acrylic backdrop through DWM; older systems fall back to accent blur, then to the window's own translucent ink. Above that material, every control is a translucent white sheet. Shadows are soft, downward, and structural: they tell you which sheet is above which. There are no zero-offset halos.

The tonal stack has three levels. The ground is Booth Ink. Glass is a translucent white gradient, brightest at the upper left. An inset is a darker translucent fill used for tracks, wells, and scrims. A sheet may sit on the ground or on the picture; the picture itself is the deepest layer, and it has no frame at all.

### Shadow Vocabulary
- **Card lift** (`0 12px 34px rgba(0, 0, 0, 0.34)`): every glass card and rail sheet at rest.
- **Sheet lift** (`0 8px 24px rgba(0, 0, 0, 0.30)`): the facts sheet and the feedback strip.
- **Action lift** (`0 6px 18px rgba(0, 0, 0, 0.35)`): the primary rose button only.
- **Code lift** (`0 10px 26px rgba(0, 0, 0, 0.42)`): the white QR square, so paper reads as a physical object on glass.
- **Popup lift** (`0 12px 44px rgba(0, 0, 0, 0.50)`): the separate scan-code window.
- **Thumb lift** (`0 2px 8px rgba(0, 0, 0, 0.28)`): switch knobs and scrollbar thumbs.

### Named Rules
**The Shadow Carries the Edge Rule.** A floating sheet is separated by tone and a downward soft shadow. A decorative border is never used to compensate for weak depth. The only strokes in the product are functional: the 1.5px focus ring, the line icons, and the QR close glyph.

**The Picture Melts Rule.** The live picture keeps its whole frame. Only a thin band at its boundary fades to nothing, so the desktop looks projected into the room without losing any of the picture. Readings and state stay outside the fade and keep full contrast.

**The Two Glass Levels Rule.** Glass may sit on ink or on the live picture, never as a third nested translucent card. When a sheet needs to sit inside another, it becomes an inset fill or a solid tonal step, not another pane.

## Shapes

The form language is soft and machined. The window is an 8px rounded rectangle shaped by the Windows 11 frame, with the glass clipped one pixel tighter so no desktop shows inside the curve. Large cards are 22px, sheets are 18px, and the QR sheet is 16px. Controls are 12px, fields 10px, chips 13px, and pills fully round. The live picture alone has no drawn edge: it fills its whole frame and dissolves only in the last 22px.

Corners are consistent within a family: a card and its internal controls do not share a radius. The outer shape is always softer than the inner one. Icons are 1.7px to 1.8px line geometries with round caps, drawn on the same optical grid as the type. The QR code is the only hard-edged, high-contrast square in the product; its white paper and crisp modules are deliberately unlike the glass around it.

No decorative outline defines a surface. The one border-like device is the keyboard focus ring: a 1.5px rose-light ring offset outside the control, following the control's radius. The close glyph and every line icon are strokes only because they are icons, not frames.

## Components

### Buttons
- **Shape:** gently rounded (12px), 34px standard height, 38px for the primary action.
- **Primary:** a three-stop rose gradient, lighter at the top and deep at the foot, House White text, 16px side padding, and a soft action lift. It is used once per view, for Open on tablet.
- **Hover / Focus:** the primary brightens and lifts by a hair; every button gets a 1.5px `rose-text` focus ring. Pressed state removes the lift and darkens the fill.
- **Secondary:** a glass-white fill at 8% with House White text, 14px side padding, no border. It is the default for Copy, full screen, driver setup, and other supporting actions.
- **Title buttons:** 38x30, transparent at rest, glass on hover, closing red for Close. They carry the Windows minimize, maximize or restore, and close-to-tray glyphs.
- **Tab buttons:** see Navigation.

### Cards / Containers
- **Corner Style:** 22px for cards, 18px for sheets. The live picture dissolves instead of taking a corner radius.
- **Background:** a translucent white gradient for cards; a smoked ink gradient for sheets that must hold text over a picture.
- **Shadow Strategy:** card lift at rest; sheet lift for the facts and feedback. The picture carries no lift of its own. See Elevation & Depth.
- **Border:** none. Separation is tone plus shadow.
- **Internal Padding:** 18px standard; 22px by 20px on the Tablet page; 18px by 12px on the facts sheet.

### Inputs / Fields
- **Style:** a 34px glass well at 8% white, 10px radius, 10px side padding, House White text. Placeholder text uses Faint Grey.
- **Focus:** the fill steps up to 13% white and the standard rose-light focus ring appears outside the field.
- **Error / Disabled:** errors are spoken by the feedback strip and by Fault Coral text, never by a red border. Disabled fields drop to 40% opacity and keep their geometry.

### Navigation
- **Style:** a 66px glass titlebar with the rose logo mark, the wordmark, and the window buttons. The page header below it is not a second bar; it is part of the page.
- **Tabs:** a segmented glass track (14px radius, 4px padding) holding Stream and Tablet. The active pill is 17% white with semibold text; the inactive label is muted. Each tab is at least 108px wide and 34px tall.
- **State:** switching pages fades the new page in over 230ms and lifts it 9px into place over 300ms with an ease-out curve. This is the only page-level motion.

### Feedback Strip
- **Style:** a smoked sheet at the window foot, 14px radius, 14px by 8px padding, 11.5px text. It is collapsed when empty, so it never reserves an empty band.
- **State:** mint text for success, amber for a caution, coral for a failure. The strip is the only place a transient message appears while the window is on screen.
- **Windows notifications:** only while Tether sits in the tray, where the strip cannot be seen. The same sentence never repeats, so a link that keeps asking for approval asks once.

### Signature: The Facts Sheet
The four running values of the session sit on the picture, not in a dashboard. A smoked sheet spans the lower edge of the hero with four equal columns: WATCHING, DATA, SCREEN, SOUND. Captions are 9.5px uppercase labels in Faint Grey; values are 14px semibold in House White. The sheet is inset 18px from the picture edges and carries the sheet lift. It is the system's signature move: the instrument is printed on the image it measures.

### Signature: The Scan Code
The QR code is a white paper square with 13px of quiet margin, a 16px radius, and the code lift. It sits at the left of the wide scan strip, 148px of modules at native scale. The square is a real button: click, Enter, or Space opens the large scan window. A 1.5px rose-light ring at 20px radius is the keyboard focus state. The large window repeats the sheet language with a 22px card, a quiet title row, and its own close control.

### Icons
Line geometries at 1.7px to 1.8px, round caps, 11px to 18px depending on the control. Icons inherit the surrounding text color; the live dot and warning states are the only colored fills. No icon font and no glyph characters.

## Do's and Don'ts

### Do:
- **Do** keep three tonal levels: ink ground, glass sheet, inset well. Every surface earns its level.
- **Do** use rose only for the live signal, the logo, and the one primary action; use mint only for connected, live, or success.
- **Do** put the facts sheet on the live picture, inset 18px, so the values belong to the image.
- **Do** separate surfaces with tone and a downward soft shadow; use the card, sheet, action, code, popup, and thumb lifts as documented.
- **Do** let the live picture fade at its edge instead of framing it.
- **Do** keep the focus ring at 1.5px `rose-text`, offset outside the control and matched to its radius.
- **Do** use Segoe UI Variable Display only at 24px and above, and Cascadia Mono only for the address.
- **Do** collapse the feedback strip when there is nothing to say.
- **Do** preserve the tray behavior: Close hides to the tray; Exit lives in the tray menu.

### Don't:
- **Don't** use a decorative border, divider, or outline to define a card, field, or button.
- **Don't** reintroduce the old opaque card stack or a settings-dialog layout.
- **Don't** nest a third sheet of glass inside a card; use an inset fill or a darker tonal step.
- **Don't** use rose as a neutral background or mint as a second accent for ordinary actions.
- **Don't** use the display face for controls, labels, or card titles below 24px.
- **Don't** set body copy, labels, or buttons in Cascadia Mono.
- **Don't** use a zero-offset colored halo, a glow without a shadow offset, or a hard offset shadow.
- **Don't** add page-level motion beyond the 230ms fade and 300ms, 9px settle.
- **Don't** use pure black or pure grey for text; use House White, Muted Grey, or Faint Grey.
