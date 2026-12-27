# Agent instructions

## Logging and diagnosis

- Write all Keep Style diagnostics and errors to `KeepStyle.log` in the mod's `SettingsFolder`, using `KeepStyleMod.WriteKeepStyleLog`. Do not write mod messages to Unity's `Debug.Log`, `Debug.LogWarning`, or `Player.log`.
- Include a UTC timestamp in each line. Keep logging bounded: never log per frame or repeatedly log an unchanged value. Remove temporary diagnostics after the issue is resolved unless a low-volume operational error remains useful.
- When a fix fails twice, stop making isolated speculative edits. Trace the full call path, inspect the fresh `KeepStyle.log`, and add bounded diagnostics at the stages that can identify the first divergence before changing behavior again.

## Persistence

- Store user-visible mod options in the game's mod `settings.json` through `SGModSettings`.
- Store global UI preferences in `KeepStyle.json` under the mod `SettingsFolder`. This includes style picker position, group expansion state, and each construction tab's exact selected style/group, palette, and primary/secondary palette indices. Persist the values the mod's picker uses; do not infer them from the built game model.
- Store city-specific built-lot state with that city save, under its `core/mods/<mod id>/lot-state.json` data. Do not put city-specific state in global settings.
- Do not add backward-compatibility migrations for unpublished old mod versions unless the user asks. Remove obsolete cache files when the current cache is initialized.

## Preview rendering

- Style preview thumbnails must use the `SGModPreview.material` returned by the game's preview API, not the source `VertexPull` building material. Capture with daytime lighting (prefer noon), with preview-only sunlight reduced, zoom the building to about 1.5x, and use a low, near-frontal camera aimed left of center so the building's left side stays in frame. Replace the preview stage's cube backdrop with a sphere for a rounded light falloff. Exclude white and near-white, low-saturation colors from random preview palette picks. The preview shader lacks the building tint mask, so bake the source material's `_TintMask` into its preview albedo using the primary color for blue, secondary for red, and white for green before capture. Keep the generated preview cache for reuse.
- When a preview is wrong, inspect the exact prefab material, shader properties, palette availability, applied renderer colors, lighting, and captured output in `KeepStyle.log`.

## Working and verification

- Preserve unrelated user changes and inspect the working diff before finishing.
- The user launches the game. Do not launch it; report runtime appearance as unverified until the user confirms it in game.
- Build/deploy with `dotnet build KeepStyle.csproj --no-restore -p:Deploy=true` when source changes need verification. Confirm the deployed DLL matches the build output when deployment matters.
- Do not repeatedly bring up the known MemoryPack/System.IO.Compression version warning; the user has said it is expected and does not prevent the mod from working.
- Do not push to Git unless the user explicitly asks.
- For UI placement, follow the user's screenshots and inspect the actual dialog hierarchy/layout before changing offsets. After repeated placement failures, identify the correct parent/layout cell rather than trying another blind offset.
