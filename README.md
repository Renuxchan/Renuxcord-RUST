<div align="center">

<img src="site/logo.svg" width="88" alt="">

# Renuxcord RUST

The Renuxcord mod for Discord Phoenix, Discord's new native app.

[Website](https://renuxchan.github.io/Renuxcord-RUST/) · [Download for Windows](https://github.com/Renuxchan/Renuxcord-RUST/releases/latest/download/RenuxcordRUST-Setup.exe) · [Plugin API](crates/runtime/phoenix.d.ts) · [Renuxcord](https://github.com/Renuxchan/Renuxcord)

</div>

Renuxcord RUST brings plugins, themes and quality-of-life fixes to Discord Phoenix, the native client Discord is building in Rust. It's written in Rust too, runs every plugin in a sandbox (QuickJS for JavaScript, wasmtime for WebAssembly), and never patches Discord's own files, so a Discord update doesn't undo it. On regular Discord, use [Renuxcord](https://github.com/Renuxchan/Renuxcord) instead.

## Install on Windows

1. Download **[RenuxcordRUST-Setup.exe](https://github.com/Renuxchan/Renuxcord-RUST/releases/latest/download/RenuxcordRUST-Setup.exe)** (Windows 10 or 11, x64).
2. Run it. The setup isn't code-signed yet, so Windows may say it protected your PC: choose **More info**, then **Run anyway**.
3. Press **Install**. When Discord Phoenix isn't installed yet, leave **Install Discord Phoenix** ticked.

Discord Phoenix isn't on Discord's download page yet, so the setup gets it for you. It downloads the build Renuxcord RUST is tested with straight from Discord's own servers (`*.dl2.discordapp.net`), checks the download's size and SHA-256 against the pin in [`web/discord.json`](web/discord.json), and installs it to `%LOCALAPPDATA%\Programs\Discord Phoenix`. Renuxcord RUST itself is inside the setup, so nothing else is downloaded. It goes to `%LOCALAPPDATA%\RenuxcordRUST`, with a Start menu shortcut and an optional desktop one. No admin rights are needed.

Open Discord with the **Renuxcord RUST** shortcut, then open **Settings › Renuxcord RUST** to install plugins from the catalog, turn them on and change their settings. `Ctrl+Shift+X` opens the developer tools. The setup also points Discord Phoenix's own shortcuts at Renuxcord RUST, so they open it too (untick **Open Discord Phoenix's own shortcuts with Renuxcord RUST too** to keep them as they are). **Renuxcord RUST (troubleshooting, no plugins)** starts Discord without plugins, in case an update breaks one.

Only want Discord Phoenix? **[DiscordPhoenix-Setup.exe](https://github.com/Renuxchan/Renuxcord-RUST/releases/latest/download/DiscordPhoenix-Setup.exe)** is a small unofficial installer that installs just Discord Phoenix the same way, with a Start menu shortcut and an entry in **Settings › Apps** to uninstall it. It isn't made by Discord, and on its own Phoenix only opens for accounts in Discord's alpha.

To update, run the newest setup: it keeps your plugins and settings. To uninstall, open **Settings › Apps**, find Renuxcord RUST and press **Uninstall**. Discord Phoenix and your login stay.

The setup also runs from a terminal:

```powershell
.\RenuxcordRUST-Setup.exe --install --with-discord --start
```

`--install` takes `--with-discord` (also install Discord Phoenix when it's missing), `--no-desktop` and `--start`. `--uninstall` and `--status` do what they say.

Client mods are against Discord's Terms of Service, and Renuxcord RUST also opens the Phoenix alpha for accounts Discord hasn't let in yet. Discord rarely acts on mods alone, but the risk is never zero, so use an account you can afford to lose.

## Built to be safe

- Nothing is downloaded over your install. The launcher starts only the `phoenix.dll` installed beside it and never replaces itself or the DLL. Updates come only from a newer setup you choose to run.
- Plugins never see login, OAuth, two-factor or password-change requests, so a plugin can't read your password, codes or a new token.
- A plugin update that wants more permissions always asks first, including plugins that declared none.
- The debug shell always needs its per-start token, so other apps on your PC can't use it.
- Start at login and plugin update checks are off until you turn them on. The setup asks before pointing Discord Phoenix's own shortcuts, `discord://` links and startup entry at Renuxcord RUST, and it only ever touches the ones that start Discord Phoenix, never your regular Discord's.
- Discord downloads must come from a plain `*.dl2.discordapp.net` host and match their pinned size and SHA-256.
- Badge images are only taken from Discord's own CDN path, so a message can't make you load a URL its sender chose and leak your IP address.
- Requests made with your Discord session never follow a redirect, so your token can't be sent to another host.

## Plugins

The catalog is built from [`plugins/`](plugins/) by this repository and served by the [website](https://renuxchan.github.io/Renuxcord-RUST/), so installed plugins update in place. These run on Windows:

| Plugin | What it does |
|---|---|
| [`always-expand-roles`](plugins/always-expand-roles) | Always expands the role list in profile popouts |
| [`always-super`](plugins/always-super) | Sends every reaction you add as a super reaction |
| [`anonymise-file-names`](plugins/anonymise-file-names) | Anonymises filenames of uploaded attachments while keeping their extensions |
| [`bigger-stream-preview`](plugins/bigger-stream-preview) | Opens the preview of someone's stream full size from the menu on them |
| [`block-keywords`](plugins/block-keywords) | Hides messages containing words or patterns you choose |
| [`blur-nsfw`](plugins/blur-nsfw) | Blurs images, videos, and GIFs in NSFW channels until clicked |
| [`call-timer`](plugins/call-timer) | Shows how long you have been in a voice call (Desktop, after a restart) |
| [`clear-urls`](plugins/clear-urls) | Removes tracking parameters from links you send and receive |
| [`collapse-channels`](plugins/collapse-channels) | Collapses the channel list to the server rail and brings it back, from a header button or a shortcut |
| [`ctrl-enter-send`](plugins/ctrl-enter-send) | Enter starts a new line and Ctrl+Enter sends |
| [`dearrow`](plugins/dearrow) | Replaces YouTube titles and thumbnails in embeds using DeArrow |
| [`desktop-themes`](plugins/desktop-themes) | Live .theme.css themes on Desktop Phoenix |
| [`disable-call-idle`](plugins/disable-call-idle) | Stops Discord from leaving a DM call after 3 minutes alone and from moving or disconnecting idle members for server AFK |
| [`emoji-spam`](plugins/emoji-spam) | Reacts to a message with a series of emojis, or spells a word in letter emojis |
| [`favorite-anything`](plugins/favorite-anything) | Adds the GIF favorite star to images, image links and videos (Windows, x86-64 Linux, Android and iOS media viewer) |
| [`fix-embeds`](plugins/fix-embeds) | Rewrites X/Twitter, Instagram, TikTok, and custom links for working embeds |
| [`font-changer`](plugins/font-changer) | Change Discord's fonts on desktop or import a font on Android |
| [`game-activity-toggle`](plugins/game-activity-toggle) | Adds a game activity button next to Mute button |
| [`gif-names`](plugins/gif-names) | Names your GIFs so :name: in a message sends them, with a library of every name |
| [`gif-paste`](plugins/gif-paste) | Puts a GIF chosen in the picker into the message box instead of sending it |
| [`global-badges`](plugins/global-badges) | Shows user badges from other Discord client mods on profiles, fetched from Equibadges (badges.equicord.org) |
| [`hide-composer-buttons`](plugins/hide-composer-buttons) | Hides extra buttons in the message bar (Gift, Voice Message, etc.) |
| [`member-count`](plugins/member-count) | Shows how many members a server has, and how many are online, in its tooltip in the server list |
| [`message-latency`](plugins/message-latency) | Marks messages that took long to send with a clock in their header |
| [`more-quick-reactions`](plugins/more-quick-reactions) | Shows more quick reactions in the message hover bar |
| [`new-guild-settings`](plugins/new-guild-settings) | Automatically applies mute and notification settings when joining new servers |
| [`no-accidental-calls`](plugins/no-accidental-calls) | Hides the call buttons at the top of a DM, so a stray tap can't ring someone |
| [`no-ads`](plugins/no-ads) | Hides Nitro, Shop and Quests in the DM list and the Gift button in the message box |
| [`no-animations`](plugins/no-animations) | Turns off various Discord animations |
| [`no-blocked-messages`](plugins/no-blocked-messages) | Hides messages from blocked (and optionally ignored) users completely |
| [`no-f1`](plugins/no-f1) | Stops F1 from opening Discord's help page |
| [`no-pending-count`](plugins/no-pending-count) | Hides the badge counts of incoming friend requests and message requests |
| [`no-profile-themes`](plugins/no-profile-themes) | Strips profile themes, effects, avatar decorations, and name styles |
| [`no-reply-mention`](plugins/no-reply-mention) | Stops your replies from pinging the person you reply to |
| [`no-telemetry`](plugins/no-telemetry) | Blocks Discord's analytics events and client metrics |
| [`notification-volume`](plugins/notification-volume) | Plays notification, call and other app sounds quieter |
| [`questify`](plugins/questify) | Notifies you of new and finished quests, and hides the ones you don't want |
| [`quick-delete`](plugins/quick-delete) | Adds a message action that deletes your message without asking to confirm |
| [`read-all`](plugins/read-all) | Adds a button under Home in the server list that marks every server as read |
| [`reverse-image-search`](plugins/reverse-image-search) | Searches the web for an image in a message, from the message menu |
| [`send-and-forget`](plugins/send-and-forget) | Stays in the current channel after forwarding a message to one channel or DM |
| [`send-timestamps`](plugins/send-timestamps) | Turns a time in backticks, like `13:37` or `1:37pm`, into a Discord timestamp when you send it |
| [`server-list-indicators`](plugins/server-list-indicators) | Shows online friend and server counts under Home in the desktop server list |
| [`session-notifier`](plugins/session-notifier) | Notifies you when your account signs in on a new device |
| [`show-me-your-name`](plugins/show-me-your-name) | Shows people's usernames next to their nicknames and display names |
| [`show-timeout-duration`](plugins/show-timeout-duration) | Shows remaining timeout duration beside usernames |
| [`silent-message-toggle`](plugins/silent-message-toggle) | Sends messages without notifying anyone, always or when they start with a prefix |
| [`silent-typing`](plugins/silent-typing) | Prevents Discord from sending typing indicators |
| [`spoiler-mode`](plugins/spoiler-mode) | Adds a toggle to automatically spoiler everything you send |
| [`spotify-tweaks`](plugins/spotify-tweaks) | Keeps Spotify playing while you talk in voice and keeps its activity while you are idle |
| [`taptap`](plugins/taptap) | Double-tap a message to reply, or your own to edit |
| [`text-replace`](plugins/text-replace) | Rewrites your outgoing messages by find and replace rules |
| [`translate`](plugins/translate) | Translates messages from the message menu, or every message in selected channels, using Kagi or Google |
| [`typing-indicator`](plugins/typing-indicator) | Shows a typing icon at the end of a channel's row in the channel list while someone types in it (Desktop Phoenix on Windows) |
| [`unsuppress-embeds`](plugins/unsuppress-embeds) | Suppresses or unsuppresses embeds on messages from the message menu |
| [`valid-user`](plugins/valid-user) | Fixes mentions of people Phoenix hasn't loaded showing up as @unknown-user |
| [`view-icons`](plugins/view-icons) | Lets you copy and save avatars opened in the media viewer |
| [`view-raw`](plugins/view-raw) | Opens a message's raw text and JSON in a viewer |
| [`voice-indicator`](plugins/voice-indicator) | Shows a speaker icon next to the name of anyone in a voice channel you can see |

## Writing a plugin

A plugin is either one JavaScript file, which Renuxcord RUST runs in QuickJS with a typed `phoenix` object, or a WebAssembly component built from Rust against the `renuxcord:plugin` interfaces in [`wit/`](wit/). [`crates/runtime/phoenix.d.ts`](crates/runtime/phoenix.d.ts) is the JavaScript API reference, and [`plugins/example`](plugins/example/src/lib.rs) is a tour of the Rust one.

This JavaScript plugin adds a word count under long messages, in this client only:

```js
// @description Adds a word count below long messages
// @version 1.0.0
// @author you
// @permissions gateway

const settings = phoenix.settings.define({
  minWords: { type: "number", title: "Minimum words", default: 80 },
  includeBots: { type: "switch", title: "Include bots", default: false },
});

phoenix.hook(phoenix.gateway.messageCreate, {
  before(message) {
    if (!settings.includeBots && message.author.bot) return;
    const words = message.content.trim().split(/\s+/).filter(Boolean).length;
    if (words >= Math.max(1, Math.round(settings.minWords))) {
      message.content += `\n-# ${words} words`;
    }
  },
});
```

Install it from **Settings › Renuxcord RUST** with a file or a URL. The `// @` lines give its description, version, author, permissions and, optionally, `// @platform` (`desktop`, `mobile`, or an OS such as `windows`). Plugins in this repository keep the same fields in a typed `manifest.ts` (TypeScript) or in the crate's attributes (Rust), and the build writes them for you.

Declare only what a plugin uses. Settings, storage, logging, commands and simple UI need no permission. Everything else is refused until declared:

- `gateway`: gateway events, and the message cache through `stores`
- `discord`: Discord API requests made as you, and request and response interceptors
- `http`: `fetch` to any host, and images and links from any host
- `messages`: reading and rewriting message and composer text
- `hooks`: host modules, the raw view tree and outgoing gateway frames. It includes everything above.

Each plugin's page in Settings shows what it can reach. QuickJS isn't a browser, so don't count on DOM or web globals such as `URLSearchParams`, and use `type: "secret"` for API keys and tokens, which keeps them masked and out of the logs.

## Building from source

On Windows you need Rust (MSVC, stable), Visual Studio 2022's C++ build tools, and LLVM with `clang-cl` on `PATH`:

```powershell
cargo build --release -p phoenix-loader -p phoenix-inject
powershell -ExecutionPolicy Bypass -File installer/build.ps1
```

The first command builds `phoenix.dll` and the launcher. The second uses the C# compiler that ships with Windows to wrap them in `dist\RenuxcordRUST-Setup.exe`, and to build `dist\DiscordPhoenix-Setup.exe`, which carries only the launcher, to unpack Discord's package. Both bake in the Discord Phoenix pin from `web/discord.json`.

The plugins and the website need the nightly toolchain that [`plugins/rust-toolchain.toml`](plugins/rust-toolchain.toml) names (rustup installs it on first use), binaryen's `wasm-opt`, Node.js 24 or newer, and esbuild (set `WASM_OPT` and `ESBUILD` when they aren't on `PATH`):

```powershell
powershell -ExecutionPolicy Bypass -File scripts/build-site.ps1
```

That builds every plugin, writes the catalog and `version.json`, and puts the whole site in `dist\site`, which is what the `gh-pages` branch serves. `node web/tools/bundle-plugins.ts --out <dir> <plugin>` builds a single plugin for testing.

| Path | What |
|---|---|
| `crates/loader` | `phoenix.dll`, which the launcher loads into Discord |
| `crates/inject` | `RenuxcordRUST.exe`, the launcher, installer and uninstaller |
| `crates/runtime`, `crates/runtime-desktop` | The plugin runtime, the `phoenix` API, Settings pages and the tray |
| `crates/hook`, `crates/sigs`, `crates/sigscan` | Native hooks, build-independent binary locators and the `sigscan` CLI |
| `crates/ui-desktop` | Clipboard, links, notifications, the tray and GPUI hooks |
| `crates/sdk`, `crates/plugin-pack`, `wit/` | The Rust plugin SDK, the tool that packs plugins as components, and their interfaces |
| `plugins/` | The catalog's plugins |
| `installer/` | The two Windows setups and the code they share |
| `site/`, `scripts/build-site.ps1` | The website and its build |
| `web/` | The Discord Phoenix pin and the plugin bundler |

The Android, iOS, Linux and macOS code is still here, but only the Windows release is built and tested. [AGENTS.md](AGENTS.md) has the details, and [CONTRIBUTING.md](CONTRIBUTING.md) explains how to send a change.

## License

Renuxcord RUST is licensed under the [EUPL-1.2](LICENSE). It's a modified version of a work licensed under the EUPL-1.2, modified since 9 December 2026, and its changes are under the same licence. Not affiliated with Discord.
