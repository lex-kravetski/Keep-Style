# Agent instructions

## Logging and diagnosis

- Keep runtime code free of diagnostic log writes unless the user explicitly requests logging.
- If the user requests temporary diagnostics, write them to `KeepStyle.log` in the mod's `SettingsFolder`, include a UTC timestamp, keep output bounded, and remove the temporary logging after the issue is understood.
- When a fix fails twice, stop making isolated speculative edits. Trace the full call path and inspect fresh application logs or add bounded diagnostics only when requested before changing behavior again.

## Persistence

- Store user-visible mod options in the game's mod `settings.json` through `SGModSettings`.
- Store global UI preferences in `KeepStyle.json` under the mod `SettingsFolder`. This includes style picker position, group expansion state, and each construction tab's exact selected style/group, palette, and primary/secondary palette indices. Persist the values the mod's picker uses; do not infer them from the built game model.
- Store city-specific built-lot state with that city save, under its `core/mods/<mod id>/lot-state.json` data. Do not put city-specific state in global settings.
- Do not add backward-compatibility migrations for unpublished old mod versions unless the user asks. Remove obsolete cache files when the current cache is initialized.
- Persist the style picker's global Multiselect mode in `KeepStyle.json`, alongside window placement and group expansion. Keep per-lot selected style/group state in the city's `lot-state.json` data.

## Style picker and multiselect

- The common picker is opened from construction and built-lot Census UI. Keep those contexts separate: construction settings are per construction tab; built-lot selection is per lot and city save.
- The construction style button is not shown while `LotTool.park` is true. Also exclude `RCI.S` with `ServiceType.Park` as a defensive service context.
- In single-select mode, choosing a style, group, or Default applies immediately and closes the picker. In multiselect mode, style and group clicks edit a draft; only OK commits it, while Cancel discards it.
- Multiselect stores a list of explicit groups and styles. Use Newtonsoft.Json for this selection payload so nested selection lists round-trip reliably. The chosen actual prefab may be a random member of the stored group/set, but keep the full user selection as the rule.
- In multiselect mode, top-level All selects every group and None clears the whole draft; they replace Default in the toolbar. Per-group All/None affect only that group. Group outlines are gold for complete selection and silver for partial selection.
- Format button captions in picker option order, matching the selected groups and styles in dialog and tooltip order. Keep abbreviated captions and the full tooltip based on the same group/style ordering.
- Income and building-height filters only change visible cards and previews. Both are independently clearable single-select toggles; with neither selected, show all styles and prefer the middle-income/MidRise preview, falling back to any available combination per style. A selected income or height hides styles without that variant, and groups with no matching styles are hidden. Do not change the stored style/group selection while filtering, scroll the list on filter changes, or auto-expand a selected style's group when opening the picker; restore saved group-collapse state as-is. Enumerate concrete `BuildingHeight` values from the game and omit `Any`. Treat `Any` families as fallbacks only where the game has no exact family for that estate and height. Merge same-group, same-name family variants into one style card; list income availability in the first suffix and partial height availability in a second suffix. Sort Built-In first, then groups and style labels alphabetically. Picker tooltips enumerate all valid income/height combinations and merge previews only when sections and material match. Do not draw black placeholders for unavailable combinations.
- Commit a built-lot choice before starting its mesh rebuild and protect that lot's selection from Census style-change callbacks during the rebuild. Do not let an update to the actual selected prefab replace the user's group/set rule.
- Place OK and Cancel inside the picker Content rect using its realized dimensions after canvas layout. Do not use the outer window's nominal dimensions for Content-local coordinates.

## Preview rendering

- Style preview thumbnails must use the `SGModPreview.material` returned by the game's preview API, not the source `VertexPull` building material. Capture with daytime lighting (prefer noon), with preview-only sunlight reduced, zoom the building to about 1.5x, and use a low, near-frontal camera aimed slightly right of center so the left wing sits close to the left edge with a small gap. Replace the preview stage's three backdrop planes with an inward-facing sphere for a rounded light falloff. Exclude white and near-white, low-saturation colors from random preview palette picks, including roof colors. The preview shader lacks the building tint mask, so bake the source material's `_TintMask` into its preview albedo using the primary color for blue, secondary for red, and a non-white preview roof color for green before capture. Render prop-anchor prefabs from the same block metadata into the preview stage, and remove the temporary render objects after capture. Keep the generated preview cache for reuse.
- When a preview is wrong, inspect the exact prefab material, shader properties, palette availability, applied renderer colors, lighting, and captured preview image.

## Working and verification

- Preserve unrelated user changes and inspect the working diff before finishing.
- The user launches the game. Do not launch it; report runtime appearance as unverified until the user confirms it in game.
- Build/deploy with `dotnet build KeepStyle.csproj --no-restore -p:Deploy=true` when source changes need verification. Confirm the deployed DLL matches the build output when deployment matters.
- Do not repeatedly bring up the known MemoryPack/System.IO.Compression version warning; the user has said it is expected and does not prevent the mod from working.
- Do not push to Git unless the user explicitly asks.
- For UI placement, follow the user's screenshots and inspect the actual dialog hierarchy/layout before changing offsets. After repeated placement failures, identify the correct parent/layout cell rather than trying another blind offset.
