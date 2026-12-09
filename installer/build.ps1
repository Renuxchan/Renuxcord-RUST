# Renuxcord RUST, the Renuxcord mod for Discord Phoenix
# SPDX-License-Identifier: EUPL-1.2
#
# Builds both Windows installers with the C# compiler that ships with Windows (.NET Framework 4.x):
#   RenuxcordRUST-Setup.exe carries the launcher and phoenix.dll from
#     `cargo build --release -p phoenix-loader -p phoenix-inject`, and can also install Discord Phoenix.
#   DiscordPhoenix-Setup.exe installs Discord Phoenix alone, unofficially, and carries the launcher only
#     to unpack Discord's package.
# Both download only the Discord Phoenix package web/discord.json pins, from Discord's servers, and check
# its SHA-256.
#   powershell -ExecutionPolicy Bypass -File installer/build.ps1 [-Release <dir>] [-Repo owner/repo]
#       [-Out dist/RenuxcordRUST-Setup.exe] [-PhoenixOut dist/DiscordPhoenix-Setup.exe]

param(
    [string]$Release,
    [string]$Repo,
    [string]$Out = "dist/RenuxcordRUST-Setup.exe",
    [string]$PhoenixOut = "dist/DiscordPhoenix-Setup.exe"
)

$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$root = Split-Path -Parent $here

if (-not $Release) {
    $target = if ($env:CARGO_TARGET_DIR) { $env:CARGO_TARGET_DIR } else { Join-Path $root "target" }
    $Release = Join-Path $target "release"
}
$launcher = Join-Path $Release "phoenix-inject.exe"
$dll = Join-Path $Release "phoenix.dll"
foreach ($file in $launcher, $dll) {
    if (-not (Test-Path $file)) {
        throw "$file is missing. Build it first: cargo build --release -p phoenix-loader -p phoenix-inject"
    }
}

if (-not $Repo) {
    $remote = (git -C $root remote get-url origin 2>$null)
    if ($remote -match "github\.com[:/](.+?)(\.git)?$") { $Repo = $Matches[1] }
}
if (-not $Repo) { $Repo = "Renuxchan/Renuxcord-RUST" }

$versionLine = Select-String -Path (Join-Path $root "Cargo.toml") -Pattern '^version\s*=\s*"([^"]+)"' | Select-Object -First 1
if (-not $versionLine) { throw "No workspace version in Cargo.toml" }
$version = $versionLine.Matches[0].Groups[1].Value
$parts = @(($version -split '[-+]')[0].Split('.') | ForEach-Object { [int]$_ })
while ($parts.Count -lt 4) { $parts += 0 }
$number = ($parts[0..3] -join '.')

# The Discord Phoenix build both installers offer: web/discord.json's Windows x64 pin.
$pin = (Get-Content (Join-Path $root "web\discord.json") -Raw | ConvertFrom-Json).distros.'windows-x86_64'
if (-not $pin -or -not $pin.url -or -not $pin.sha256 -or -not $pin.size) { throw "web/discord.json has no windows-x86_64 pin" }
if ($pin.url -notmatch '^https://[a-z0-9.-]+\.dl2\.discordapp\.net/') { throw "The Discord Phoenix pin isn't on Discord's servers: $($pin.url)" }

$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe" }
if (-not (Test-Path $csc)) { throw "The .NET Framework 4 C# compiler wasn't found" }

$work = Join-Path ([IO.Path]::GetTempPath()) ("renuxcord-rust-installer-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $work | Out-Null

# Copies installer/<name> into the work folder with the build's values filled in.
function Expand-Source([string]$name) {
    $source = Get-Content (Join-Path $here $name) -Raw
    # The number placeholder first: the version one is a prefix of it.
    $source = $source.Replace("RENUXCORD_RUST_VERSION_NUMBER", $number)
    $source = $source.Replace("RENUXCORD_RUST_VERSION", $version)
    $source = $source.Replace("RENUXCORD_RUST_REPO", $Repo)
    $source = $source.Replace("PHOENIX_VERSION", $pin.version)
    $source = $source.Replace("PHOENIX_URL", $pin.url)
    $source = $source.Replace("PHOENIX_SHA256", $pin.sha256)
    $source = $source.Replace("PHOENIX_SIZE", [string][long]$pin.size)
    $path = Join-Path $work $name
    [IO.File]::WriteAllText($path, $source)
    return $path
}

function Resolve-Out([string]$path) {
    $full = if ([IO.Path]::IsPathRooted($path)) { $path } else { Join-Path $root $path }
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $full) | Out-Null
    return $full
}

try {
    # Icon: Renuxcord's orange rounded square with a dark R, plus RUST underneath, as a PNG-backed .ico
    Add-Type -AssemblyName System.Drawing
    $size = 256
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = "AntiAlias"
    $g.TextRenderingHint = "AntiAliasGridFit"
    $brush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 90, 44))
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 128
    $path.AddArc(0, 0, $d, $d, 180, 90); $path.AddArc($size - $d, 0, $d, $d, 270, 90)
    $path.AddArc($size - $d, $size - $d, $d, $d, 0, 90); $path.AddArc(0, $size - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    $g.FillPath($brush, $path)
    $fmt = New-Object System.Drawing.StringFormat
    $fmt.Alignment = "Center"; $fmt.LineAlignment = "Center"
    $ink = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(12, 12, 13))
    $big = New-Object System.Drawing.Font "Segoe UI Black", 118, ([System.Drawing.FontStyle]::Bold), ([System.Drawing.GraphicsUnit]::Pixel)
    $g.DrawString("R", $big, $ink, (New-Object System.Drawing.RectangleF 0, -22, $size, $size), $fmt)
    $small = New-Object System.Drawing.Font "Segoe UI Black", 44, ([System.Drawing.FontStyle]::Bold), ([System.Drawing.GraphicsUnit]::Pixel)
    $g.DrawString("RUST", $small, $ink, (New-Object System.Drawing.RectangleF 0, 168, $size, 64), $fmt)
    $g.Dispose()

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $png = $ms.ToArray()
    $ico = New-Object System.IO.MemoryStream
    $w = New-Object System.IO.BinaryWriter $ico
    $w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]1)
    $w.Write([Byte]0); $w.Write([Byte]0); $w.Write([Byte]0); $w.Write([Byte]0)
    $w.Write([UInt16]1); $w.Write([UInt16]32); $w.Write([UInt32]$png.Length); $w.Write([UInt32]22)
    $w.Write($png)
    $iconPath = Join-Path $work "renuxcord-rust.ico"
    [IO.File]::WriteAllBytes($iconPath, $ico.ToArray())

    $common = Expand-Source "Common.cs"
    $references = @("/r:System.dll", "/r:System.Core.dll", "/r:System.Drawing.dll", "/r:System.Windows.Forms.dll")

    $outPath = Resolve-Out $Out
    & $csc /nologo /target:winexe /optimize+ /platform:anycpu "/out:$outPath" "/win32icon:$iconPath" `
        "/resource:$launcher,RenuxcordRUST.exe" "/resource:$dll,phoenix.dll" "/resource:$iconPath,renuxcord-rust.ico" `
        $references (Expand-Source "RenuxcordRustInstaller.cs") $common
    if ($LASTEXITCODE -ne 0) { throw "csc failed on RenuxcordRustInstaller.cs" }
    Write-Host "Built $outPath ($version, github.com/$Repo)"

    $phoenixPath = Resolve-Out $PhoenixOut
    & $csc /nologo /target:winexe /optimize+ /platform:anycpu "/out:$phoenixPath" "/win32icon:$iconPath" `
        "/resource:$launcher,unpacker.exe" `
        $references (Expand-Source "DiscordPhoenixInstaller.cs") $common
    if ($LASTEXITCODE -ne 0) { throw "csc failed on DiscordPhoenixInstaller.cs" }
    Write-Host "Built $phoenixPath (Discord Phoenix $($pin.version))"
}
finally {
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
