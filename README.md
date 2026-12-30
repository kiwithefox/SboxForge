# SboxForge

SboxForge is a free, open-source desktop 3D map editor for **s&box** (Source 2). It imports Source 1 `.bsp` maps with their textures, props, displacements and entities. You can edit the geometry in a 3D viewport and export a ready-to-mount s&box addon.

![SboxForge with the sample scene open](docs/screenshot.png)

Made By Kiwi The Pscychedelic Fox.

## Features

- **Source 1 BSP import.** Reads VBSP v19-21 maps: brush geometry, displacements, static props, entities, lights, skybox and the embedded pakfile. Materials come from VMT/VTF files and models from MDL files.
- **Content discovery.** Finds installed Source 1 games, Garry's Mod addons and Workshop items on Windows, and mounts VPK folders, GMA archives, addon folders and loose folders. You can also mount content by hand in the Asset Browser.
- **3D editing.** A 2x2 viewport grid (perspective, top, front, side) with picking, move/rotate/scale gizmos, grid, wireframe mode, textured preview and camera bookmarks.
- **Mesh tools.** Object, face, edge and vertex modes; extrude, inset, bevel, weld, collapse edges, flip normals, dissolve coplanar faces, loop cut and slice; CSG union, subtract and intersect; UV projection, fit, justify and transform; Box, Wedge, Cylinder, Sphere, Torus, Arch, Stairs and Terrain primitives.
- **Inspector and outliner.** Edit object transforms and mesh properties, layers, entity key-values and connections, and document settings. Edits can be undone and redone.
- **Addon export.** Writes a `.sbproj`, `.vmap` (KeyValues2 `CDmePolygonMesh`), `.scene`, `.vmat` materials with converted textures, `.glb` models with `.vmdl` wrappers, skybox, entity mappings and an export report. It can call s&box `resourcecompiler` when you give it a path.
- **Projects.** Save and load `.sforge` projects.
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
3. Choose **File > Export addon...**, pick an output folder and an addon ident. Export runs in the background. The addon is written to `<output folder>\<ident>\`.
4. Open the exported addon folder as a project in the s&box editor to compile and publish it.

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
| Ctrl+Z / Ctrl+Y | Undo / redo |
| Ctrl+D | Duplicate |
| Delete | Delete the selection |
| Ctrl+A | Select all |
| Ctrl+N / Ctrl+O / Ctrl+S / Ctrl+Shift+S | New map / open project / save / save as |
| Ctrl+E | Export addon |

`Help > Controls & shortcuts` shows the same list in the app.

### Command line

```text
SboxForge.App [--open <map.bsp>] [--theme <name>]
SboxForge.App --smoke
SboxForge.App --import <map.bsp> --out <addonDir> [options]
```

| Option | Effect |
| --- | --- |
| `--theme <name>` | Start with a colour theme (`Forge Dark`, `Kiwi Green`, `Midnight Purple`, `Ocean Blue`, `Ember Red`, `Daylight`, `High Contrast`). The choice is not saved. |
| `--ident <addon_ident>` | Addon ident to write into the export |
| `--scale <n>` | World scale (default `1.0`) |
| `--merged` | Merge render meshes per material instead of editable convex solids |
| `--vpk <gameDir>` | Extra game or mod folder to discover VPK archives from |
| `--clips` | Import player clips |
| `--no-props` | Skip static props |
| `--no-displacements` | Skip displacements |
| `--no-brush-entities` | Skip brush entities |
| `--no-lights` | Skip lights and environment entities |
| `--no-steam` | Do not scan installed Steam content (CLI import only) |

`--help` prints the common options.

### Themes

Themes are picked in **View > Theme** and saved to `%APPDATA%\SboxForge\settings.json`. A theme given with `--theme` applies to that run only.

## Project layout

| Path | Contents |
| --- | --- |
| `src/SboxForge.App` | Desktop editor: window, UI, viewports, themes, command line, `.sforge` project handling |
| `src/SboxForge.Core` | Document model, math, half-edge meshes and editing, CSG, primitives, BVH, undo, project format, entity mappings |
| `src/SboxForge.Source1` | Source 1 readers: BSP, VTF, VMT, MDL, PHY, GMA, VPK, VFS, content auto-mount, importer |
| `src/SboxForge.SboxExport` | Addon exporter: `.vmap`, `.scene`, `.vmat`, `.glb`, `.vmdl`, `.sbproj`, report, resource compiler bridge |
| `src/SboxForge.Renderer` | OpenGL scene renderer, cameras, GPU objects |
| `tests/SboxForge.Tests` | xUnit tests and the synthetic BSP fixture builder |
| `Config/entity_mappings.json` | Source 1 entity to s&box entity mapping table |
| `installer/` | Inno Setup script and installer build script |
| `assets/sboxforge.ico` | App and installer icon |
| `docs/` | Images used in this README |

## Limitations and notes

- Water and Refract materials are imported and exported, but the viewport draws them untextured.
- SboxForge does not include game assets. It reads textures and models from the Source 1 content on your PC or from folders you mount. Make sure you have the right to use and share any map or asset you import and export.
- Exported files are source assets. Open the addon in the s&box editor to compile and publish it. The optional resource compiler step needs the path to s&box's `resourcecompiler`.
- Source 1 entities are remapped by `Config/entity_mappings.json` to s&box-oriented class names and key-values. Game logic is not ported.
- The installer is for Windows x64 and is not code-signed.
- SboxForge is not affiliated with or endorsed by Facepunch Studios, Valve Corporation or the s&box team. s&box, Source, Steam, Garry's Mod and Half-Life are trademarks of their respective owners.

## Contributing

Bug reports, ideas, documentation fixes and code changes are welcome. Read [CONTRIBUTING.md](CONTRIBUTING.md) first. Everyone who takes part must follow the [Code of Conduct](CODE_OF_CONDUCT.md). Report security problems privately as described in [SECURITY.md](SECURITY.md).

## License

SboxForge is released under the [MIT License](LICENSE).

Third-party components and their licenses are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
