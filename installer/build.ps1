# Renuxcord RUST, the Renuxcord mod for Discord Phoenix
# SPDX-License-Identifier: EUPL-1.2
#
# Builds the Windows installer with the C# compiler that ships with Windows (.NET Framework 4.x). The
# launcher and phoenix.dll from `cargo build --release -p phoenix-loader -p phoenix-inject` go inside it,
# so the installer works offline and downloads nothing.
#   powershell -ExecutionPolicy Bypass -File installer/build.ps1 [-Release <dir>] [-Repo owner/repo] [-Out dist/RenuxcordRUST-Setup.exe]

param(
    [string]$Release,
    [string]$Repo,
    [string]$Out = "dist/RenuxcordRUST-Setup.exe"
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

$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe" }
if (-not (Test-Path $csc)) { throw "The .NET Framework 4 C# compiler wasn't found" }

$work = Join-Path ([IO.Path]::GetTempPath()) ("renuxcord-rust-installer-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $work | Out-Null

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

    # The number placeholder first: the version one is a prefix of it.
    $source = Get-Content (Join-Path $here "RenuxcordRustInstaller.cs") -Raw
    $source = $source.Replace("RENUXCORD_RUST_VERSION_NUMBER", $number)
    $source = $source.Replace("RENUXCORD_RUST_VERSION", $version)
    $source = $source.Replace("RENUXCORD_RUST_REPO", $Repo)
    # The Discord Phoenix build the installer offers: web/discord.json's Windows x64 pin.
    $pin = (Get-Content (Join-Path $root "web\discord.json") -Raw | ConvertFrom-Json).distros.'windows-x86_64'
    if (-not $pin -or -not $pin.url -or -not $pin.sha256 -or -not $pin.size) { throw "web/discord.json has no windows-x86_64 pin" }
    if ($pin.url -notmatch '^https://[a-z0-9.-]+\.dl2\.discordapp\.net/') { throw "The Discord Phoenix pin isn't on Discord's servers: $($pin.url)" }
    $source = $source.Replace("PHOENIX_VERSION", $pin.version)
    $source = $source.Replace("PHOENIX_URL", $pin.url)
    $source = $source.Replace("PHOENIX_SHA256", $pin.sha256)
    $source = $source.Replace("PHOENIX_SIZE", [string][long]$pin.size)
    $sourcePath = Join-Path $work "RenuxcordRustInstaller.cs"
    [IO.File]::WriteAllText($sourcePath, $source)

    $outPath = if ([IO.Path]::IsPathRooted($Out)) { $Out } else { Join-Path $root $Out }
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $outPath) | Out-Null

    & $csc /nologo /target:winexe /optimize+ /platform:anycpu "/out:$outPath" "/win32icon:$iconPath" `
        "/resource:$launcher,RenuxcordRUST.exe" "/resource:$dll,phoenix.dll" "/resource:$iconPath,renuxcord-rust.ico" `
        /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
        $sourcePath
    if ($LASTEXITCODE -ne 0) { throw "csc failed" }

    Write-Host "Built $outPath ($version, github.com/$Repo)"
}
finally {
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
