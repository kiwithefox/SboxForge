# Contributing to SboxForge

Thanks for your interest in SboxForge. Bug reports, ideas, documentation fixes and code changes are welcome.

## Reporting a bug

Open an issue with the bug report form and include:

- the SboxForge version (shown in the About dialog or in the installer file name),
- what you did, step by step,
- what you expected and what happened instead,
- the Activity log or the import/export report text, if you have it,
- your Windows version and GPU.

Do not upload copyrighted game files (`.bsp`, `.vtf`, `.mdl` and so on). A small synthetic test map or a written description is better.

Report security problems privately as described in [SECURITY.md](SECURITY.md).

## Development setup

Requirements:

- Windows 10 or 11, x64
- .NET 9 SDK

```powershell
dotnet build SboxForge.sln -c Release
dotnet test tests/SboxForge.Tests -c Release
.\src\SboxForge.App\bin\Release\net9.0\SboxForge.App.exe --smoke
```

Run the editor from the build output:

```powershell
.\src\SboxForge.App\bin\Release\net9.0\SboxForge.App.exe
```

Build the installer. The script downloads a portable Inno Setup 6 to `%TEMP%` when `ISCC.exe` is not installed:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File installer\build-installer.ps1
```

### UI screenshots

To look at the UI without clicking through it, the editor can save one frame to a BMP file and exit:

```powershell
.\src\SboxForge.App\bin\Release\net9.0\SboxForge.App.exe --theme "Kiwi Green" --frames 90 --screenshot shot.bmp
```

## Making a change

1. Open an issue first for large changes, so the design can be discussed.
2. Keep the change focused. Do not mix unrelated refactoring with a fix.
3. Match the existing code style: C# 13, nullable reference types enabled, file-scoped namespaces, 4-space indentation. Do not add new NuGet packages without a good reason.
4. Add or update tests when you change logic in `SboxForge.Core`, `SboxForge.Source1` or `SboxForge.SboxExport`. Tests use a synthetic BSP builder and need no game files.
5. Check that these pass before you open a pull request:
   - `dotnet build SboxForge.sln -c Release` with no new warnings,
   - `dotnet test tests/SboxForge.Tests -c Release`,
   - `SboxForge.App.exe --smoke` prints `[smoke] PASS`.
6. For a UI change, run the editor and say what you checked. Add a screenshot to the pull request if it helps.

## Pull requests

- Describe what changed and why. Link the issue it fixes.
- Keep each commit purposeful. Write commit messages that say why the change is needed.
- By opening a pull request you agree that your contribution is licensed under the MIT License of this project.
- Only submit code, images or other assets that you wrote yourself or that are compatible with the MIT License.

## Releasing (maintainers)

1. Update `<Version>` in `Directory.Build.props` (for example `1.1.0`).
2. Commit the change.
3. Push a tag with the same number, prefixed with `v` (for example `git tag v1.1.0` and `git push origin v1.1.0`).
4. The **Release** GitHub Actions workflow checks the version, runs the tests, builds the installer and creates a GitHub release with `SboxForge-Setup-<version>.exe` attached.

## Code of conduct

Everyone who takes part in this project must follow the [Code of Conduct](CODE_OF_CONDUCT.md).
