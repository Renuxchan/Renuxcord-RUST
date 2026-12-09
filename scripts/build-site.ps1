# Builds the Renuxcord RUST website and plugin catalog into one folder for GitHub Pages: the page from site/,
# the plugins web/tools/bundle-plugins.ts builds, version.json and discord.json. Those are what the runtime
# reads from https://renuxchan.github.io/Renuxcord-RUST/ (crates/runtime/src/update.rs).
#
#   powershell -ExecutionPolicy Bypass -File scripts/build-site.ps1 [-Out dist/site] [-Loader <phoenix.dll>] [-SkipPlugins]
#
# Building the plugins needs plugins/rust-toolchain.toml's nightly, binaryen's wasm-opt (or WASM_OPT) and esbuild
# (or ESBUILD). -Loader is the release phoenix.dll the setup ships, whose version marker version.json lists; it
# defaults to the one in CARGO_TARGET_DIR (or target). Publish the folder as the gh-pages branch.
param(
    [string]$Out = "dist/site",
    [string]$Loader,
    [switch]$SkipPlugins
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$targetDir = if ($env:CARGO_TARGET_DIR) { $env:CARGO_TARGET_DIR } else { Join-Path $root "target" }
if (-not $Loader) { $Loader = Join-Path $targetDir "release\phoenix.dll" }
if (-not (Test-Path $Loader)) { throw "No $Loader. Build it with cargo build --release -p phoenix-loader, or pass -Loader." }
$latin1 = [Text.Encoding]::GetEncoding(28591)
$marker = [regex]::Match($latin1.GetString([IO.File]::ReadAllBytes($Loader)), 'phoenix-version:([\w.-]+);')
if (-not $marker.Success) { throw "$Loader has no phoenix-version marker" }
$loaderVersion = $marker.Groups[1].Value

if (-not $SkipPlugins) {
    $env:LOADER_VERSION = $loaderVersion
    node web/tools/bundle-plugins.ts
    if ($LASTEXITCODE -ne 0) { throw "bundle-plugins.ts failed with exit code $LASTEXITCODE" }
}
foreach ($file in "web\plugins\index.json", "web\version.json") {
    if (-not (Test-Path $file)) { throw "No $file. Run without -SkipPlugins." }
}
$site = Get-Content "web\version.json" -Raw | ConvertFrom-Json
if ($site.loader -ne $loaderVersion) { throw "web\version.json lists loader $($site.loader), $Loader is $loaderVersion. Run without -SkipPlugins." }

$cargo = Get-Content "Cargo.toml" -Raw
$version = [regex]::Match($cargo, '(?m)^\[workspace\.package\][^\[]*?^version\s*=\s*"([^"]+)"').Groups[1].Value
if (-not $version) { throw "No workspace version in Cargo.toml" }
$pin = (Get-Content "web\discord.json" -Raw | ConvertFrom-Json).distros.'windows-x86_64'
if (-not $pin -or -not $pin.version) { throw "web/discord.json has no windows-x86_64 pin" }
$setup = Join-Path $root "dist\RenuxcordRUST-Setup.exe"
$setupSize = if (Test-Path $setup) { "about {0:0} MB" -f ((Get-Item $setup).Length / 1MB) } else { "about 30 MB" }
$phoenixSetup = Join-Path $root "dist\DiscordPhoenix-Setup.exe"
$phoenixSetupSize = if ((Test-Path $phoenixSetup) -and (Get-Item $phoenixSetup).Length -ge 1MB) { "about {0:0} MB" -f ((Get-Item $phoenixSetup).Length / 1MB) } else { "under 1 MB" }

$index = Get-Content "web\plugins\index.json" -Raw | ConvertFrom-Json
# The same filter as site/app.js: plugins for every platform, desktop or Windows.
$shown = @($index | Where-Object {
    $platforms = @($_.platform | Where-Object { $_ })
    $platforms.Count -eq 0 -or @($platforms | Where-Object { $_ -match '^(desktop|windows)' }).Count -gt 0
})

# Empties the folder rather than deleting it, which fails while a shell has it open.
if (Test-Path $Out) { Get-ChildItem $Out -Force | Remove-Item -Recurse -Force }
New-Item -ItemType Directory -Force (Join-Path $Out "plugins\platform-indicators") | Out-Null
Copy-Item "site\*" $Out -Recurse
$page = Join-Path $Out "index.html"
$html = [IO.File]::ReadAllText($page)
$html = $html.Replace("PHOENIX_VERSION", $pin.version).Replace("RENUXCORD_RUST_VERSION", $version)
$html = $html.Replace("PHOENIX_SETUP_SIZE", $phoenixSetupSize).Replace("SETUP_SIZE", $setupSize).Replace("PLUGIN_COUNT", [string]$shown.Count)
[IO.File]::WriteAllText($page, $html, (New-Object Text.UTF8Encoding $false))

Copy-Item "web\plugins\index.json" (Join-Path $Out "plugins")
foreach ($plugin in $index) {
    $extension = if ($plugin.format -eq "wasm") { "wasm" } else { "js" }
    Copy-Item ("web\plugins\{0}.{1}" -f $plugin.name, $extension) (Join-Path $Out "plugins")
}
Copy-Item "web\plugins\platform-indicators\*" (Join-Path $Out "plugins\platform-indicators")
Copy-Item "web\version.json", "web\discord.json" $Out
# Pages serves the files as they are.
New-Item -ItemType File (Join-Path $Out ".nojekyll") | Out-Null

$bytes = (Get-ChildItem $Out -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ("Built {0}: Renuxcord RUST {1}, loader {2}, {3} plugins ({4} for Windows), {5:0.0} MB" -f $Out, $version, $loaderVersion, $index.Count, $shown.Count, ($bytes / 1MB))
