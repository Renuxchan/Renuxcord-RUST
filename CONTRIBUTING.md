# Contributing

Read [AGENTS.md](AGENTS.md) before changing code. It maps the crates, the build and debug loops, and the privacy and style rules. Report bugs and ask questions in [GitHub Issues](https://github.com/Renuxchan/Renuxcord-RUST/issues).

## Sending a change

Fork the repository, branch from `renuxcord-rust` (the default branch) and open a pull request against it. Keep each pull request to one change, and say in its description what you tested and on which Discord Phoenix build.

- Commit subjects read `area: lowercase imperative`, for example `runtime: add select settings`. A body is optional and explains why.
- Keep clippy clean on every target the change touches, and run `cargo test` for the crates you changed. AGENTS.md lists the targets.
- Test on a real Discord Phoenix for anything that touches hooks, the UI or Discord requests. A clean build doesn't exercise them.
- Never include tokens, message content or private account details in commits, logs or screenshots.

## Plugins

Plugins live in `plugins/<name>`: a Rust crate (`Cargo.toml` and `src/lib.rs`) built into a WebAssembly component, or TypeScript (`manifest.ts` and `src/index.ts`). Build one with `node web/tools/bundle-plugins.ts --out <dir> <name>` and install the result from Settings › Renuxcord RUST. A plugin joins the catalog once its pull request is merged and the site is rebuilt with `scripts/build-site.ps1`.

## Releases

A release bumps the workspace version in `Cargo.toml`, builds both setups with `installer/build.ps1`, attaches `RenuxcordRUST-Setup.exe`, `DiscordPhoenix-Setup.exe` and their `SHA256SUMS.txt` to a `v<version>` GitHub release, and publishes `dist\site` from `scripts/build-site.ps1` as the `gh-pages` branch.
