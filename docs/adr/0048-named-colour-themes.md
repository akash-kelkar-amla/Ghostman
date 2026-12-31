# ADR 0048: Named colour themes

Status: accepted (extends ADR 0013)

## Context
ADR 0013 gave Ghostman a Light and a Dark palette. Users want more character than two neutral looks, without new packages or new control templates.

## Decision
- Four more palettes next to `Light.xaml` and `Dark.xaml` in `App/Themes`, each defining exactly the same keys: **Midnight** (dark navy, indigo accent), **Mocha** (dark warm browns, burnt-orange accent), **Sakura** (light blush, rose accent) and **Paper** (light sepia, ink-brown accent). `Styles.xaml` is unchanged: every control already reads the palette through `DynamicResource`.
- `ThemeChoice` gains `Midnight, Mocha, Sakura, Paper`; each value is the name of its palette file. `ThemeManager.Resolve` now returns the palette to load (System becomes Light or Dark) and `IsDarkPalette` decides the Windows title bar.
- Every palette's `AccentFill` keeps white text (Send button) at a contrast of at least 4.5:1.
- Data version 11 with an empty step: older values stay valid, but a build that only knows version 10 would fail to read `"Theme": "Paper"` and set the whole file aside, so the bump makes it refuse the file instead (ADR 0028).

## Options considered
- Themes as user-editable files or a colour editor: rejected for now; nobody asked for custom colours, and a fixed set needs no file format or validation.
- Reading darkness from a key in each palette: rejected, one switch in `ThemeManager` is simpler than a non-brush key every palette must carry.

## Trade-offs
- Adding a palette means a XAML file, an enum value and (if dark) one entry in `IsDarkPalette`; `ThemeTests` checks every palette has Light's keys and restyles the window.
- The pass/fail/warn brushes and the method colours stay fixed across palettes.

## Amendment (2026-12-31): ten more palettes
- Dark: **Fjord** (slate blue-grey, ice blue), **Evergreen** (forest green, lime), **Neon** (violet-black, hot pink), **Merlot** (dark wine, rose), **Obsidian** (true black, gold) and **Abyss** (deep-sea blue, cyan). Light: **Glacier** (icy white, cobalt), **Matcha** (tea green, leaf green), **Lavender** (pale lilac, violet) and **Apricot** (peach cream, terracotta). Same keys, no new styles.
- Data version 30 with an empty step, for the same reason as version 11: an older build must refuse a file that names a theme it does not know.
- Adding a palette now means an `.axaml` file in `src/Ghostman.Desktop/Themes`, a `ThemeChoice` value, an entry in `ThemeVariants` (ADR 0059) and a data version. `PaletteParityTests` checks that every value has a palette, with all the keys and a readable accent fill.
