# `deytt./connect` Brand & Style Guide

Guidelines for keeping consistent terminology and visual identity across the README, documentation, and Android/Windows/Linux assets.

## Naming & Copy

- Always write the application name as `deytt./connect` and the service as `deytt.`, both lowercase.
- Always capitalize `Android`, `Windows`, and `Linux`.
- Refer to the product in the singular ("the app" / "приложение").
- Keep user-facing text concise and direct: action first, minimum OS/version next, then any critical warning or constraint.
- Never promise compatibility, availability, or features not verified in the current release.
- Note: Public GitHub `README.md` cards (`assets/readme-*.svg`) use Russian lowercase UI copy; keep SVG `alt`, `<title>`, and `<desc>` synchronized with the rendered artwork.

## Color Palette

| Role | Hex | Usage |
|---|---|---|
| Primary background | `#09111F` | Banners and dark brand surfaces |
| Surface | `#0B1222` | Cards and buttons on light backgrounds |
| Border | `#34466D` | Thin card and button borders |
| Primary text | `#F5F8FC` | Headings and primary copy on dark surfaces |
| Secondary text | `#9EADC1` | Short captions on dark surfaces |
| Accent | `#6378F6` | Indigo glow and brand highlight in banners |
| Android | `#65E6CD` | Android badges, arrows, and links |
| Windows | `#A9BEFF` | Windows badges, arrows, and links |

Use system `Inter`, `Segoe UI`, or `sans-serif` (in-app UI uses bundled `Inter Tight`, `Unbounded`, and `JetBrains Mono`). Do not introduce unapproved decorative colors or external fonts.

## Images & Navigation

- Store repo assets in `assets/` and link them via relative repository paths.
- Include `<title>` and `<desc>` in SVGs and accurate `alt` text in Markdown.
- Use platform accents only next to that platform's download or instructions.
- Keep platform download cards uniform in shape, height, and padding, without decorative stripes or route lines.
- Group short landing facts in clean grids and place multi-step guides in collapsible sections or dedicated docs.
