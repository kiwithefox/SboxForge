# SboxForge

SboxForge is a free, open-source desktop 3D map editor for **s&box** (Source 2). It imports Source 1 `.bsp` maps with their textures, props, displacements and entities. You can edit the geometry in a 3D viewport and export a ready-to-mount s&box addon.

![SboxForge with the sample scene open](docs/screenshot.png)

Made By Kiwi The Pscychedelic Fox.

## Features

- **Source 1 BSP import.** Reads VBSP v19-21 maps: brush geometry, displacements, static props, entities, lights, skybox and the embedded pakfile. Materials come from VMT/VTF files and models from MDL files.
- **Content discovery.** Finds installed Source 1 games, Garry's Mod addons and Workshop items on Windows, and mounts VPK folders, GMA archives, addon folders and loose folders. You can also mount content by hand in the Asset Browser.
- **3D editing.** A 2x2 viewport grid (perspective, top, front, side) with picking, move/rotate/scale gizmos, grid, wireframe mode, textured preview and camera bookmarks.
- **Mesh tools.** Object, face, edge and vertex modes; extrude, inset, bevel, weld, collapse edges, flip normals, dissolve coplanar faces, loop cut and slice; CSG union, subtract and intersect; UV projection, fit, justify and transform; Box, Wedge, Cylinder, Sphere, Torus, Arch, Stairs and Terrain primitives.
- **Sculpting.** Turn on Sculpt mode in the Tools panel and left-drag in a viewport to raise, lower, smooth or flatten the selected mesh or displacement with a brush.
- **Inspector and outliner.** Edit object transforms and mesh properties, layers, entity key-values and connections, and document settings. Edits can be undone and redone. **Edit > Undo history** lists every step and lets you jump back or forward.
- **Addon export.** Writes a ready-to-open s&box project: a valid `.sbproj`, everything under `Assets/` — a binary DMX `.vmap` (real `CMapRootElement` / `CMapMesh` / `CMapEntity` format), a `.scene` with a `Sandbox.MapInstance`, `.vmat` materials that use the real s&box shader variables, and `.vmdl` models compiled from OBJ + MTL sources — plus entity mappings and an export report. Open the project folder in the s&box editor; the editor compiles the materials and models, and Hammer compiles the `.vmap` into the map that the scene loads. Export settings are remembered per project; **File > Export again** repeats the last export and writes the same models and props again.
- **Auto polish.** Exports smooth geometry shading by default: face normals that meet at a shallow angle are blended into smooth vertex normals, and hard corners stay sharp. Solid, opaque, single-sided materials that have no bump map also get a soft depth normal map (at most 256 px) derived from their colour texture. Unlit, water/refract, glass and other two-sided, translucent, cut-out/foliage and decal materials, and stand-in materials, do not get one, so their pictures stay as they are. Turn it off with **Auto polish** in the export dialog or with `--no-polish` on the command line.
- **Shared textures.** Materials that resolve to the same picture (for example the per-position materials a Source map uses for one wall texture) point to one shared PNG instead of writing copies. The PNG keeps the file name of the first material that wrote it. This keeps the project small and keeps the first load faster.
- **Terrain blends.** Source paints the blend between two ground textures into the displacement vertices, which the s&box shaders cannot read. The exporter mixes both textures into one seamless, tiling picture instead. The share of the second texture follows the mean vertex alpha of the map's displacements (0 = base texture only), so flat ground shows the base texture and the blended areas show the measured mix, without the horizontal bands a fade would give.
- **Model materials.** Source models often store short material names without a folder. The exporter looks for that VMT next to the model first (`materials/models/<model folder>/<name>.vmt`), then anywhere in the mounted content, preferring the file whose folders match the model path, so props keep their real textures instead of a stand-in.
- **Projects and prefabs.** Save and load `.sforge` projects. Save a selection as a `.sfprefab` prefab and place it in this map or another one. Append a BSP map or a project to the open map, or open several maps in separate windows. Align and distribute selections from the Edit menu.
- **Material repair.** The Materials panel lists every material of the map with its state (OK, missing VMT, missing texture, built-in). Replace a material with one from the mounted content, or give it a flat colour; the exporter writes a real solid-colour material for it.
- **Logic panel.** The Logic panel shows entity connections and resolves common logic targets (`logic_auto`, `logic_relay`, `logic_timer`, `func_button`, `func_door`, `func_door_rotating`, `trigger_multiple`). The exported project uses only real s&box types; Source I/O logic is not converted to game code.
- **Viewport helpers.** Lights draw their range, the sun draws its direction, and triggers and clips draw their volumes (**View > Entity overlays**). Water, glass and other see-through materials draw with a preview texture.
- **Work safety.** Unsaved work is autosaved to a recovery copy every two minutes; after a crash or closing the window with unsaved changes, SboxForge offers to open it on the next start.
- **Themes.** Forge Dark, Kiwi Green, Midnight Purple, Ocean Blue, Ember Red, Daylight and High Contrast. Pick one in `View > Theme`, or set it with `--theme`.
- **Command line.** Batch `--import` conversion, and `--smoke` for a headless pipeline self-check.

## Install (Windows)

Download the latest `SboxForge-Setup-<version>.exe` from the [Releases page](../../releases/latest) and run it.

- Installs for the current user without administrator rights. The installer can also install for all users when you pick that option.
- Adds a Start Menu shortcut, an uninstaller in Windows Settings > Apps, and an optional desktop shortcut.
- Includes the .NET runtime, so nothing else must be installed.
- The installer is not code-signed. Windows SmartScreen can show a warning. Choose **More info**, then **Run anyway**, if you trust the download.

The installed folder also contains `LICENSE` and `THIRD-PARTY-NOTICES.md`.

## Build from source

Requirements: Windows 10 or 11, x64, and the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0).

```powershell
dotnet build SboxForge.sln -c Release
.\src\SboxForge.App\bin\Release\net9.0\SboxForge.App.exe
```

Run the tests and the headless smoke check:

```powershell
dotnet test tests/SboxForge.Tests -c Release
.\src\SboxForge.App\bin\Release\net9.0\SboxForge.App.exe --smoke
```

The tests need no game files: they build a synthetic BSP map in code and read small fixtures from `tests/SboxForge.Tests/Fixtures`.

Build the installer:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File installer\build-installer.ps1
```

The script publishes a self-contained win-x64 copy of the editor and compiles `installer\SboxForge.iss` with Inno Setup 6. If Inno Setup is not installed, the script downloads a portable copy to the `%TEMP%` folder. The installer is written to `dist\SboxForge-Setup-<version>.exe`. The version number comes from `Directory.Build.props`.

## Use

### Import and export

1. Start the editor and choose **File > Import BSP map...** (or start it with `--open <map.bsp>`). Content from installed Source 1 games is mounted automatically. You can add or remove content sources in the **Asset Browser**.
2. Edit the map. Select objects in the **Outliner** or in a viewport, then use the gizmos, the **Inspector** and the **Tools** panel.
3. Choose **File > Export addon...**, pick an output folder and an addon ident. Export runs in the background. The project is written to `<output folder>\<ident>\`.
4. Open `<output folder>\<ident>\<ident>.sbproj` in the s&box editor. The editor compiles the materials and models. Open `Assets/maps/<map>.vmap` in Hammer and build the map, so s&box compiles it into `maps/<map>.vpk` (Hammer writes the `.vpk` next to the `.vmap`). Build the map again after each new export, because the `.vpk` is not part of the export. Then open `Assets/scenes/<map>.scene`; its `Sandbox.MapInstance` component loads the compiled map. If the `.vpk` is missing, the console shows `Unable to find maps/<map>.vpk ... Has the map been compiled?` and the scene load waits for a long time. The `StartupScene` metadata field is for information only: s&box does not open it automatically. When the scene plays, s&box loads the world, the physics and all map entities from the vpk. The console may show `Failed to load maps/<map>/world.scene_c`; this warning is harmless. The entities still spawn, and official s&box maps log the same warning.
5. Press **Play**. The scene contains a first-person `PlayerController` (WASD, mouse look, jump, use; `V` or the view button switches to third person) at the map's first `info_player_*` spawn, and a `Main Camera`. No extra setup is needed.

A warning such as `Base material '...' was not found`, `Base texture '...' was not found` or `VMT not found in VFS` in the export report means that the material's Source files were not in the mounted content; the exporter writes a generated stand-in texture for it. Most such files belong to Counter-Strike: Source or Half-Life 2. If those games are installed, SboxForge mounts them automatically; otherwise install the game or add its `gameDir` with `--vpk <gameDir>` (or in the Asset Browser), then export again. The report lists these materials under `stand_in_materials` and missing prop models under `missing_models`. Water and refract materials have no colour texture of their own and always use a stand-in.

### Exported project layout

```text
<ident>/
  <ident>.sbproj           valid ProjectConfig (Type addon, Resources null; StartupScene + PrimaryAsset metadata for tools)
  Assets/
    maps/<map>.vmap        binary DMX 9, format vmap 29
    scenes/<map>.scene     ResourceVersion 3 scene: Map (Sandbox.MapInstance), Main Camera, Player Controller rig
    materials/...          .vmat files + PNG textures (complex, standard unlit, sky shaders)
    models/...             .obj + _materials.mtl + .vmdl (modeldoc30) per prop model
  Config/entity_mappings.json
  sboxforge_export_report.json
```

- **`.vmap`** uses the real editor format: `CMapRootElement` > `CMapWorld` with `CMapMesh` nodes (`CDmePolygonMesh` half-edge topology, per-face `texcoord`/`normal` streams, materials as face data) and `CMapEntity` nodes. Meshes use the same half-edge layout Hammer writes: opposite half-edges sit at consecutive indices, and open surfaces (displacements, single faces) use boundary half-edges with no owning face (`-1`) instead of hidden faces. Vertices are baked to world space. Nodraw faces are removed from every brush that keeps at least one visible face, and helper solids that sit inside the 3D sky camera room (the white sky box and the room walls around `sky_camera`) are left out, so they do not show up as large flat planes in the map. Each mesh is cleaned before export: vertices closer than 0.1 units are welded, collapsed corners, zero-area faces and duplicate faces are removed. Terrain displacements wind all triangles from the grid order (one orientation per patch, not per triangle), so folded triangles keep a valid half-edge graph without duplicate edges.
- **Entities** map to runtime classes the s&box map loader knows: `light`/`light_dynamic` -> `light_omni`, `light_spot` -> `light_spot`, `light_environment` -> `light_environment`, `info_player_*` -> `info_player_start`, `env_fog_controller` -> `env_gradient_fog`, `env_cubemap` -> `env_cubemap` (up to 24), brush entities -> `func_brush` with child meshes, static props and `prop_*` entities -> `prop_dynamic` with the converted `.vmdl`. A converted sky adds one `env_sky` entity.
- **`.scene`** holds three top-level objects: `Map` with `Sandbox.MapInstance`, `Main Camera` (main camera, 90 degree horizontal field of view), and `Player Controller` with a `Rigidbody`, the walk/swim/ladder move modes, `PlayerController` (first person, camera controls on), `Dresser`, a `Body` child (`SkinnedModelRenderer` with the s&box citizen model) and a `Colliders` child (capsule + box). The rig stands 4 units above the first `info_player_start` (then `info_player_any`, then any other `info_player_*`) and faces its yaw angle. Maps without a player spawn get the rig at the map origin.
- **`.vmat`** files only set variables and features that the s&box shaders declare: `shaders/complex.shader` for lit materials, `shaders/standard.shader_c` with `F_UNLIT` for unlit and tool materials, and `shaders/sky.shader` for skies. Missing skybox faces produce a generated 2:1 PNG sky so the sky material always compiles.
- **Models** are exported as Wavefront OBJ (Source Z-up, counter-clockwise faces) with an MTL and a modeldoc30 `.vmdl` that remaps each `mat_N` slot to its VMAT and adds a render-mesh hull. Missing or empty models use a placeholder box.

### Controls

| Input | Action |
| --- | --- |
| Left click | Pick an object or sub-object. Ctrl or Shift adds to the selection. |
| Right drag | Orbit in the perspective view, or pan in an orthographic view. Shift + right drag pans in the perspective view. |
| Middle drag | Pan |
| Mouse wheel | Zoom |
| W / E / R | Move / rotate / scale gizmo |
| X | Toggle local and world gizmo space |
| F | Frame the selection |
| F5 | Wireframe |
| Esc | Clear the selection |
| Sculpt mode (Tools panel) | Left-drag in a viewport to sculpt the selected object (Raise, Lower, Smooth or Flatten). |
| Ctrl+Z / Ctrl+Y | Undo / redo |
| Ctrl+D | Duplicate |
| Delete | Delete the selection |
| Ctrl+A | Select all |
| Ctrl+N / Ctrl+O / Ctrl+S / Ctrl+Shift+S | New map / open project / save / save as |
| Ctrl+E | Export addon |

`Help > Controls & shortcuts` shows the same list in the app.

### Command line

```text
SboxForge.App [--open <map.bsp | project.sforge>] [--theme <name>]
SboxForge.App --smoke
SboxForge.App --import <path...> [--out <addonDir>] [options]
```

`--import` takes one or more `.bsp` files, folders (all `.bsp` files inside) or `@list.txt` files with one path per line. One map exports to `--out`. Several maps export one addon per map to `<out>\<map name>\`, print progress and write a JSON summary to `--summary <file>` (default `<out>\sboxforge_batch_summary.json`). The exit code is 0 when every map succeeded, 1 when any map failed, and 2 for a usage error.

| Option | Effect |
| --- | --- |
| `--theme <name>` | Start with a colour theme (`Forge Dark`, `Kiwi Green`, `Midnight Purple`, `Ocean Blue`, `Ember Red`, `Daylight`, `High Contrast`). The choice is not saved. |
| `--ident <addon_ident>` | Addon ident to write into the export (batch: name prefix for each map) |
| `--scale <n>` | World scale (default `1.0`) |
| `--merged` | Merge render meshes per material instead of editable convex solids |
| `--vpk <gameDir>` | Extra game or mod folder to discover VPK archives from |
| `--clips` | Import player clips |
| `--no-props` | Skip static props |
| `--no-displacements` | Skip displacements |
| `--no-brush-entities` | Skip brush entities |
| `--no-lights` | Skip lights and environment entities |
| `--no-steam` | Do not scan installed Steam content (CLI import only). Only useful for tests: without Steam content, more materials and models need stand-ins. |
| `--no-polish` | Turn off auto polish (mesh normal smoothing and new normal-map textures). Auto polish is on by default; `--polish` turns it back on. |
| `--summary <file>` | Batch import: write the JSON summary to this file |
| `--recursive` | Batch import: search folders for `.bsp` files recursively |

`--help` prints the common options.

### Themes

Themes are picked in **View > Theme** and saved to `%APPDATA%\SboxForge\settings.json`. A theme given with `--theme` applies to that run only.

## Project layout

| Path | Contents |
| --- | --- |
| `src/SboxForge.App` | Desktop editor: window, UI, viewports, themes, command line, `.sforge` project handling |
| `src/SboxForge.Core` | Document model, math, half-edge meshes and editing, CSG, primitives, BVH, undo, project format, entity mappings |
| `src/SboxForge.Source1` | Source 1 readers: BSP, VTF, VMT, MDL, PHY, GMA, VPK, VFS, content auto-mount, importer |
| `src/SboxForge.SboxExport` | Project exporter: binary `.vmap` writer, `.scene`, `.vmat`, OBJ/MTL/`.vmdl` models, `.sbproj`, report, resource compiler finder |
| `src/SboxForge.Renderer` | OpenGL scene renderer, cameras, GPU objects |
| `tests/SboxForge.Tests` | xUnit tests and the synthetic BSP fixture builder |
| `Config/entity_mappings.json` | Source 1 entity to s&box entity mapping table |
| `installer/` | Inno Setup script and installer build script |
| `assets/sboxforge.ico` | App and installer icon |
| `docs/` | Images used in this README |

## Limitations and notes

- Water and Refract materials are imported and exported. The viewport draws a preview texture and tint for them, not the in-game refraction.
- Flat-colour repaired materials export as a solid colour material and texture. The viewport shows the colour swatch in the Materials panel, but draws the faces untextured until export.
- SboxForge does not include game assets. It reads textures and models from the Source 1 content on your PC or from folders you mount. Make sure you have the right to use and share any map or asset you import and export.
- Exported projects contain source assets only. Open the `.sbproj` in the s&box editor to compile and publish it. SboxForge no longer runs `resourcecompiler`. The editor compiles materials and models; open the `.vmap` in Hammer to compile the map that `Sandbox.MapInstance` loads from the `.scene`.
- Entities that have no s&box equivalent (for example `env_sprite`, `ambient_generic`, `logic_*`) are not written to the `.vmap`; the export report lists them by class and count in its warnings. Brush entities made only of nodraw or invisible brushes (hidden helper buttons, doors and triggers) have no visible geometry and are listed the same way.
- Source 1 logic (entity inputs/outputs), trigger volumes and clip brushes are not exported. Brush entities with visible solids become static `func_brush` geometry; static props and `prop_*` entities become static `prop_dynamic` models. s&box needs game code for gameplay.
- Materials are converted to lit complex materials, unlit materials and skies. Water refraction, projected textures and some Source-only shading features are approximated.
- Cut-out (`$alphatest`) and translucent (`$translucent`) materials write `TextureTranslucency`: the s&box complex and standard shaders take opacity from that texture's alpha channel, not from `TextureColor`'s alpha. An explicit Source `$alphatestreference` becomes `g_flAlphaTestReference`.
- WorldVertexTransition terrain materials become one picture per material: both textures mixed with a seamless organic mask whose share follows the mean vertex alpha of the map's displacements. The blend is fixed in the picture, so it does not change from vertex to vertex across the terrain as it does in Source.
- Each `env_cubemap` becomes a realtime reflection probe in s&box, so only the first 24 are exported; the rest are listed in the export report warnings.
- Textures, models and sky faces that the mounted Source content does not contain become generated stand-in textures, a placeholder sky, or a placeholder box model, so the project still compiles.
- Several maps open in separate windows, not in tabs. When a BSP is appended, its embedded pakfile stays mounted until the content mounts are rebuilt.
- The installer is for Windows x64 and is not code-signed.
- SboxForge is not affiliated with or endorsed by Facepunch Studios, Valve Corporation or the s&box team. s&box, Source, Steam, Garry's Mod and Half-Life are trademarks of their respective owners.

## Contributing

Bug reports, ideas, documentation fixes and code changes are welcome. Read [CONTRIBUTING.md](CONTRIBUTING.md) first. Everyone who takes part must follow the [Code of Conduct](CODE_OF_CONDUCT.md). Report security problems privately as described in [SECURITY.md](SECURITY.md).

## License

SboxForge is released under the [MIT License](LICENSE).

Third-party components and their licenses are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
