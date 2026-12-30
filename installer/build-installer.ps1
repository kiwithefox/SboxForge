# Builds the SboxForge installer: publishes a self-contained win-x64 copy of the editor and packages it with Inno Setup.
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File installer\build-installer.ps1 [-Version 1.0.0] [-SkipPublish] [-KeepPublish]
# The version defaults to <Version> in Directory.Build.props. Inno Setup is downloaded to %TEMP% as a portable copy when ISCC.exe is not installed.
param(
    [string]$Version = "",
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [switch]$SkipPublish,
    [switch]$KeepPublish
)
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"

$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root "dist"
$publish = Join-Path $dist "publish"
$appProject = Join-Path $root "src\SboxForge.App\SboxForge.App.csproj"
$iss = Join-Path $PSScriptRoot "SboxForge.iss"

if (-not $Version) {
    # Directory.Build.props is the single source of the version number.
    $props = Join-Path $root "Directory.Build.props"
    $match = Select-String -Path $props -Pattern "<Version>([^<]+)</Version>" | Select-Object -First 1
    $Version = if ($match) { $match.Matches[0].Groups[1].Value.Trim() } else { "1.0.0" }
}
$setupName = "SboxForge-Setup-$Version.exe"

if (-not (Test-Path (Join-Path $root "assets\sboxforge.ico"))) {
    throw "Missing assets\sboxforge.ico (the app and installer icon)."
}

if (-not $SkipPublish) {
    if (Test-Path $publish) { Remove-Item -Recurse -Force $publish }
    New-Item -ItemType Directory -Force -Path $dist | Out-Null
    Write-Host "Publishing $appProject ($Configuration, $Runtime, self-contained, version $Version)..."
    & dotnet publish $appProject -c $Configuration -r $Runtime --self-contained true -o $publish -p:Version=$Version -p:DebugType=none -p:GenerateDocumentationFile=false -v q
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }
    if (-not (Test-Path (Join-Path $publish "SboxForge.App.exe"))) { throw "Publish output is missing SboxForge.App.exe" }
}

function Find-Iscc {
    $onPath = Get-Command "ISCC.exe" -ErrorAction SilentlyContinue
    if ($onPath) { return $onPath.Source }
    $candidates = @(
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "${env:ProgramFiles}\Inno Setup 6\ISCC.exe",
        (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe")
    )
    foreach ($c in $candidates) { if ($c -and (Test-Path $c)) { return $c } }
    return $null
}

try {
    $iscc = Find-Iscc
    if (-not $iscc) {
        # Use a portable copy of the Inno Setup compiler in the temp folder (nothing is installed on this machine).
        $toolDir = Join-Path $env:TEMP "sboxforge-innosetup"
        $candidate = Join-Path $toolDir "ISCC.exe"
        if (-not (Test-Path $candidate)) {
            Write-Host "Inno Setup 6 compiler not found; downloading a portable copy..."
            $setup = Join-Path $env:TEMP "sboxforge-innosetup-setup.exe"
            Invoke-WebRequest -Uri "https://files.jrsoftware.org/is/6/innosetup-6.7.4.exe" -OutFile $setup -UseBasicParsing
            if (Test-Path $toolDir) { Remove-Item -Recurse -Force $toolDir }
            New-Item -ItemType Directory -Force -Path $toolDir | Out-Null
            # /PORTABLE=1 unpacks the compiler into the target folder without registry entries or an uninstaller.
            # The /DIR value is quoted because %TEMP% can contain spaces.
            $p = Start-Process -FilePath $setup -ArgumentList "/PORTABLE=1", "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/DIR=`"$toolDir`"" -Wait -PassThru
            Remove-Item -Force $setup -ErrorAction SilentlyContinue
            if ($p.ExitCode -ne 0) { throw "Portable Inno Setup setup failed with exit code $($p.ExitCode)" }
        }
        if (Test-Path $candidate) { $iscc = $candidate } else { throw "Inno Setup compiler (ISCC.exe) is not available." }
    }

    Write-Host "Compiling installer with $iscc ..."
    & $iscc "/DMyAppVersion=$Version" "/DMyAppSource=$publish" "/DMyAppOutput=$dist" $iss
    if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE" }

    $setupPath = Join-Path $dist $setupName
    if (-not (Test-Path $setupPath)) { throw "Installer was not produced: $setupPath" }
    $sizeMb = [Math]::Round((Get-Item $setupPath).Length / 1MB, 1)
    Write-Host "Installer ready: $setupPath ($sizeMb MB)"
}
finally {
    # The installer is self-contained; the raw publish folder is only a build step.
    if (-not $KeepPublish -and (Test-Path $publish)) { Remove-Item -Recurse -Force $publish -ErrorAction SilentlyContinue }
}
