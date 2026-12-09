//! `RenuxcordRUST.exe`, the Windows launcher, also `phoenix-inject [phoenix.dll] [--
//! discord args]`.
//!
//! `Discord.exe` resolves its imports from System32 only (`DependentLoadFlags`
//! 0x800), so a DLL planted beside it is never loaded. This starts it
//! suspended and queues `LoadLibraryW(phoenix.dll)` as an APC on its main
//! thread, which runs once the OS loader finishes and before Discord's own
//! code. Quit Discord first: a second instance hands off to the running one
//! and exits.
//!
//! Renuxcord RUST never downloads code. Without a DLL argument, a launcher
//! started from where it was built copies itself and the `phoenix.dll` built
//! beside it into `%LOCALAPPDATA%\RenuxcordRUST` (the folder name the runtime looks
//! for) and adds Start Menu and Desktop shortcuts; later starts use those
//! copies as they are. Updating means building again and running the new
//! launcher once. Discord's own files stay untouched, so its updates never
//! undo the mod. `--uninstall` removes both.
//!
//! `--channel <stable|prerelease>`, or `RENUXCORD_CHANNEL`, saves which channel
//! the plugin catalog follows in `launcher.conf`.
//!
//! `--discord <dir>`, or `RENUXCORD_DISCORD`, starts the Discord Phoenix in
//! `dir` (an install folder holding `app`, or the folder holding the
//! executable). Installing saves it in `discord.txt`, which later starts
//! follow. Without one saved, the launcher looks for Phoenix installs under
//! `%LOCALAPPDATA%` and asks which to use when it finds several.

#![cfg_attr(windows, windows_subsystem = "windows")]

#[cfg(windows)] mod discord;
#[cfg(windows)] mod shortcuts;
#[cfg(any(windows, test))]
#[allow(dead_code, reason = "runtime-desktop shares this file and uses all of it")]
mod version_info;

#[cfg(windows)]
fn main() {
   misstep::install_panic_hook();
   // The installer unpacks the Discord Phoenix package it downloaded through
   // this, and reports failures itself.
   let mut args = std::env::args_os().skip(1);
   if args.next().is_some_and(|arg| arg == "--unpack-discord") {
      let (Some(package), Some(to)) = (args.next(), args.next()) else {
         eprintln!("usage: --unpack-discord <package> <folder>");
         std::process::exit(2);
      };
      if let Err(err) = discord::unpack(std::path::Path::new(&package), std::path::Path::new(&to)) {
         eprintln!("unpacking {}: {err}", std::path::Path::new(&package).display());
         std::process::exit(1);
      }
      return;
   }
   if let Err(err) = windows::run() {
      windows::alert(&windows::describe(&err));
      std::process::exit(1);
   }
}

#[cfg(not(windows))]
fn main() {
   eprintln!("phoenix-inject only runs on Windows");
}

#[cfg(windows)]
mod windows {
   use std::{
      env,
      ffi::{
         OsStr,
         OsString,
         c_void,
      },
      fs,
      io,
      os::windows::ffi::{
         OsStrExt,
         OsStringExt,
      },
      path::{
         Path,
         PathBuf,
      },
      process::Command,
      ptr,
      time::Duration,
   };

   use misstep::{
      OptionExt,
      ResultExt,
   };

   type Handle = *mut c_void;

   #[repr(C)]
   struct ProcessInformation {
      process:    Handle,
      thread:     Handle,
      process_id: u32,
      thread_id:  u32,
   }

   /// What message boxes and the install picker are titled.
   const TITLE: &str = "Renuxcord RUST";

   const CREATE_SUSPENDED: u32 = 0x4;
   const MEM_COMMIT_RESERVE: u32 = 0x3000;
   const PAGE_READWRITE: u32 = 0x4;

   #[link(name = "kernel32")]
   unsafe extern "system" {
      fn CreateProcessW(
         application: *const u16,
         command_line: *mut u16,
         process_attributes: *const c_void,
         thread_attributes: *const c_void,
         inherit_handles: i32,
         flags: u32,
         environment: *const c_void,
         directory: *const u16,
         startup: *const c_void,
         info: *mut ProcessInformation,
      ) -> i32;
      fn VirtualAllocEx(
         process: Handle,
         address: *const c_void,
         size: usize,
         kind: u32,
         protect: u32,
      ) -> *mut c_void;
      fn WriteProcessMemory(
         process: Handle,
         address: *mut c_void,
         buffer: *const c_void,
         size: usize,
         written: *mut usize,
      ) -> i32;
      fn GetModuleHandleW(name: *const u16) -> Handle;
      fn GetProcAddress(module: Handle, name: *const u8) -> *mut c_void;
      fn LoadLibraryW(name: *const u16) -> Handle;
      fn QueueUserAPC(function: *mut c_void, thread: Handle, data: usize) -> u32;
      fn ResumeThread(thread: Handle) -> u32;
      fn TerminateProcess(process: Handle, code: u32) -> i32;
      fn CloseHandle(handle: Handle) -> i32;
      fn CreateToolhelp32Snapshot(flags: u32, process_id: u32) -> Handle;
      fn Process32FirstW(snapshot: Handle, entry: *mut c_void) -> i32;
      fn Process32NextW(snapshot: Handle, entry: *mut c_void) -> i32;
      fn OpenMutexW(access: u32, inherit: i32, name: *const u16) -> Handle;
      fn OpenProcess(access: u32, inherit: i32, process_id: u32) -> Handle;
      fn QueryFullProcessImageNameW(
         process: Handle,
         flags: u32,
         name: *mut u16,
         size: *mut u32,
      ) -> i32;
      fn WaitForSingleObject(handle: Handle, milliseconds: u32) -> u32;
   }

   #[link(name = "advapi32")]
   unsafe extern "system" {
      fn RegDeleteKeyValueW(key: isize, sub_key: *const u16, value: *const u16) -> i32;
      fn RegDeleteKeyW(key: isize, sub_key: *const u16) -> i32;
   }

   /// The Apps & features entry `installer/RenuxcordRustInstaller.cs` writes.
   const UNINSTALL_KEY: &str = r"Software\Microsoft\Windows\CurrentVersion\Uninstall\RenuxcordRUST";

   #[link(name = "user32")]
   unsafe extern "system" {
      fn MessageBoxW(window: Handle, text: *const u16, caption: *const u16, kind: u32) -> i32;
   }

   /// Shows `text` in a message box, since the launcher has no console.
   pub fn alert(text: &str) {
      // SAFETY: both strings are NUL-terminated and outlive the call.
      unsafe {
         MessageBoxW(
            ptr::null_mut(),
            wide(text).as_ptr(),
            wide(TITLE).as_ptr(),
            0x10,
         )
      };
   }

   /// `err` for a person: its outermost context, a sentence saying what
   /// happened and what to do, then the rest as details for a bug report.
   pub fn describe(err: &misstep::Report) -> String {
      let mut contexts = err.contexts().iter().rev();
      let Some(headline) = contexts.next() else {
         return err.to_string();
      };
      let details = contexts
         .map(ToString::to_string)
         .chain(err.chain().map(ToString::to_string))
         .collect::<Vec<_>>()
         .join(": ");
      format!("{headline}\n\nDetails: {details}")
   }

   /// Asks a yes or no question, true for yes.
   fn ask(text: &str) -> bool {
      // `MB_YESNO | MB_ICONQUESTION`, and `IDYES`.
      // SAFETY: both strings are NUL-terminated and outlive the call.
      unsafe {
         MessageBoxW(
            ptr::null_mut(),
            wide(text).as_ptr(),
            wide(TITLE).as_ptr(),
            0x24,
         ) == 6
      }
   }

   const SNAPSHOT_PROCESSES: u32 = 0x2;
   /// `TERMINATE | QUERY_LIMITED_INFORMATION | SYNCHRONIZE`.
   const PROCESS_ACCESS: u32 = 0x0010_1001;

   /// The UTF-16 text in `entry` from byte `at`, up to its NUL.
   fn entry_text(entry: &[u8], at: usize) -> OsString {
      let units: Vec<u16> = entry[at..]
         .as_chunks::<2>()
         .0
         .iter()
         .map(|pair| u16::from_le_bytes(*pair))
         .take_while(|&unit| unit != 0)
         .collect();
      OsString::from_wide(&units)
   }

   /// Every running process of `exe`, opened to end it: Discord's main
   /// process and its helpers.
   fn running(exe: &Path) -> Vec<(Handle, u32)> {
      let name = exe.file_name().unwrap_or_default();
      let want = exe.as_os_str().to_string_lossy().to_lowercase();
      // SAFETY: a process snapshot of the whole system.
      let snapshot = unsafe { CreateToolhelp32Snapshot(SNAPSHOT_PROCESSES, 0) };
      if snapshot as isize == -1 {
         return Vec::new();
      }
      // `PROCESSENTRY32W`: its size first, the pid at 8, the file name at 44.
      let mut entry = [0u64; 71];
      entry[0] = 568;
      let mut found = Vec::new();
      // SAFETY: `entry` is a 568-byte `PROCESSENTRY32W` with its size set.
      let mut more = unsafe { Process32FirstW(snapshot, entry.as_mut_ptr().cast()) } != 0;
      while more {
         let bytes: &[u8] = as_bytes(&entry);
         let pid = u32::from_le_bytes([bytes[8], bytes[9], bytes[10], bytes[11]]);
         if entry_text(bytes, 44).eq_ignore_ascii_case(name) {
            // SAFETY: opens by pid, checked for null below.
            let process = unsafe { OpenProcess(PROCESS_ACCESS, 0, pid) };
            if !process.is_null() {
               let mut path = [0u16; 1024];
               let mut len = u32::try_from(path.len()).unwrap_or(1024);
               // SAFETY: `path` holds `len` units.
               let named = unsafe {
                  QueryFullProcessImageNameW(process, 0, path.as_mut_ptr(), &raw mut len)
               } != 0;
               let path = String::from_utf16_lossy(&path[..len as usize]).to_lowercase();
               if named && path == want {
                  found.push((process, pid));
               } else {
                  // SAFETY: opened above, closed once.
                  unsafe { CloseHandle(process) };
               }
            }
         }
         // SAFETY: as above.
         more = unsafe { Process32NextW(snapshot, entry.as_mut_ptr().cast()) } != 0;
      }
      // SAFETY: the snapshot is closed once.
      unsafe { CloseHandle(snapshot) };
      found
   }

   /// The named mutex `crates/loader` holds in a Discord that runs the plugin
   /// runtime.
   fn runtime_mutex(pid: u32) -> String {
      format!(r"Local\RenuxcordRUST.Runtime.{pid}")
   }

   /// Whether Discord process `pid` runs the plugin runtime. One started for
   /// the access gate only, or by an older Renuxcord RUST, has phoenix.dll
   /// loaded without the mark.
   fn runs_runtime(pid: u32) -> bool {
      const SYNCHRONIZE: u32 = 0x0010_0000;
      let name = wide(runtime_mutex(pid));
      // SAFETY: a NUL-terminated name; a null handle means there is no mark.
      let mark = unsafe { OpenMutexW(SYNCHRONIZE, 0, name.as_ptr()) };
      if mark.is_null() {
         return false;
      }
      // SAFETY: opened above, closed once.
      unsafe { CloseHandle(mark) };
      true
   }

   const fn as_bytes(words: &[u64]) -> &[u8] {
      // SAFETY: any `u64`s are valid bytes, and the length covers them.
      unsafe { std::slice::from_raw_parts(words.as_ptr().cast(), size_of_val(words)) }
   }

   fn wide(text: impl AsRef<OsStr>) -> Vec<u16> {
      text.as_ref().encode_wide().chain([0]).collect()
   }

   fn append_quoted(command: &mut Vec<u16>, arg: &OsStr) {
      const QUOTE: u16 = b'"' as u16;
      const SLASH: u16 = b'\\' as u16;
      command.push(QUOTE);
      let mut slashes = 0;
      for unit in arg.encode_wide() {
         if unit == SLASH {
            slashes += 1;
            continue;
         }
         // Windows treats backslashes before a quote as escapes.
         let count = if unit == QUOTE {
            slashes * 2 + 1
         } else {
            slashes
         };
         command.extend(std::iter::repeat_n(SLASH, count));
         command.push(unit);
         slashes = 0;
      }
      command.extend(std::iter::repeat_n(SLASH, slashes * 2));
      command.push(QUOTE);
   }

   fn check(ok: bool) -> io::Result<()> {
      if ok {
         Ok(())
      } else {
         Err(io::Error::last_os_error())
      }
   }

   /// `--wait-pid <pid>`, which an in-app restart passes so this starts
   /// Discord only once the old one is gone.
   fn wait_pid(
      args: &mut std::iter::Peekable<impl Iterator<Item = OsString>>,
   ) -> misstep::Result<Option<u32>> {
      if args.next_if(|arg| arg == "--wait-pid").is_none() {
         return Ok(None);
      }
      let pid = args
         .next()
         .and_then(|pid| pid.to_str()?.parse::<u32>().ok())
         .context("--wait-pid needs a process id")?;
      Ok(Some(pid))
   }

   /// Waits up to `timeout` for process `pid` to exit. One already gone, or
   /// one this can't open, doesn't wait.
   fn wait_for_exit(pid: u32, timeout: Duration) {
      const SYNCHRONIZE: u32 = 0x0010_0000;
      // SAFETY: opens by pid, checked for null below.
      let process = unsafe { OpenProcess(SYNCHRONIZE, 0, pid) };
      if process.is_null() {
         return;
      }
      let millis = u32::try_from(timeout.as_millis()).unwrap_or(u32::MAX);
      // SAFETY: opened with SYNCHRONIZE above, and closed once.
      unsafe {
         WaitForSingleObject(process, millis);
         CloseHandle(process);
      }
   }

   /// Picks the plugin catalog's channel like `--channel`.
   const CHANNEL_VAR: &str = "RENUXCORD_CHANNEL";
   /// Picks the Discord install like `--discord`. Discord inherits it, so
   /// every restart through the launcher starts the same install.
   const DISCORD_VAR: &str = "RENUXCORD_DISCORD";

   /// Where the launcher takes Renuxcord RUST from, as `crates/runtime/src/update.rs`
   /// names them in `launcher.conf`.
   #[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
   enum Channel {
      #[default]
      Stable,
      Prerelease,
   }

   impl Channel {
      fn parse(name: &str) -> Option<Self> {
         match name.trim() {
            "stable" => Some(Self::Stable),
            "prerelease" => Some(Self::Prerelease),
            _ => None,
         }
      }

      const fn name(self) -> &'static str {
         match self {
            Self::Stable => "stable",
            Self::Prerelease => "prerelease",
         }
      }

      /// The last `channel=` line of `conf`; a missing or unknown one is
      /// stable.
      fn from_conf(conf: &str) -> Self {
         conf
            .lines()
            .rev()
            .find_map(|line| {
               let (key, value) = line.split_once('=')?;
               (key.trim() == "channel").then_some(value)
            })
            .and_then(Self::parse)
            .unwrap_or_default()
      }
   }

   /// `--channel <name>`, which comes before the other arguments.
   fn channel_arg(
      args: &mut std::iter::Peekable<impl Iterator<Item = OsString>>,
   ) -> misstep::Result<Option<Channel>> {
      if args.next_if(|arg| arg == "--channel").is_none() {
         return Ok(None);
      }
      let name = args
         .next()
         .context("--channel needs stable or prerelease")?;
      named_channel(&name.to_string_lossy()).map(Some)
   }

   /// `--discord <dir>`, which comes after `--channel`.
   fn discord_arg(
      args: &mut std::iter::Peekable<impl Iterator<Item = OsString>>,
   ) -> misstep::Result<Option<PathBuf>> {
      if args.next_if(|arg| arg == "--discord").is_none() {
         return Ok(None);
      }
      let dir = args
         .next()
         .filter(|dir| !dir.is_empty())
         .context("--discord needs the folder Discord Phoenix is installed in")?;
      Ok(Some(PathBuf::from(dir)))
   }

   /// Where the launcher saves the Discord install it starts.
   const DISCORD_FILE: &str = "discord.txt";

   /// The official installer's Discord, when nothing else names one.
   fn default_app(local: &Path) -> PathBuf {
      local.join(r"DiscordPhoenix\app")
   }

   /// The saved Discord install, while it still holds Phoenix.
   fn saved_app(home: &Path) -> Option<PathBuf> {
      let app = PathBuf::from(fs::read_to_string(home.join(DISCORD_FILE)).ok()?.trim());
      crate::discord::phoenix(&app).map(|_| app)
   }

   fn save_app(home: &Path, app: &Path) {
      let _ = fs::create_dir_all(home)
         .and_then(|()| fs::write(home.join(DISCORD_FILE), app.as_os_str().as_encoded_bytes()));
   }

   /// The folder holding Discord's executable: `--discord`'s, saved when this
   /// run installs Renuxcord RUST, else `RENUXCORD_DISCORD`'s, else the saved one
   /// unless this run installs, else the only Phoenix install found or the
   /// one the user picks, which is saved. `None` when the user closed the
   /// picker.
   fn discord_app(
      local: &Path,
      home: &Path,
      asked: Option<PathBuf>,
      installing: bool,
   ) -> Option<PathBuf> {
      let var = env::var_os(DISCORD_VAR)
         .filter(|dir| !dir.is_empty())
         .map(PathBuf::from);
      let app = if let Some(dir) = asked {
         let app = crate::discord::app_in(&dir);
         if installing && let Some(app) = &app {
            save_app(home, app);
         }
         app.unwrap_or(dir)
      } else if let Some(dir) = var {
         crate::discord::app_in(&dir).unwrap_or(dir)
      } else if let Some(app) = saved_app(home).filter(|_| !installing) {
         app
      } else {
         let mut found = crate::discord::installs(local);
         let picked = match found.len() {
            0 => return Some(default_app(local)),
            1 => 0,
            _ => pick(&found)?,
         };
         let app = found.swap_remove(picked);
         save_app(home, &app);
         app
      };
      // SAFETY: the launcher is single-threaded.
      unsafe { env::set_var(DISCORD_VAR, &app) };
      Some(app)
   }

   /// `TASKDIALOG_BUTTON`, which `commctrl.h` packs to 1 byte.
   #[repr(C, packed)]
   struct TaskButton {
      id:   i32,
      text: *const u16,
   }

   /// `TASKDIALOGCONFIG`, packed like its button.
   #[repr(C, packed)]
   struct TaskConfig {
      size:              u32,
      parent:            Handle,
      instance:          Handle,
      flags:             i32,
      common_buttons:    i32,
      title:             *const u16,
      icon:              *const u16,
      instruction:       *const u16,
      content:           *const u16,
      button_count:      u32,
      buttons:           *const TaskButton,
      default_button:    i32,
      radio_count:       u32,
      radios:            *const TaskButton,
      default_radio:     i32,
      verification:      *const u16,
      expanded:          *const u16,
      expanded_control:  *const u16,
      collapsed_control: *const u16,
      footer_icon:       *const u16,
      footer:            *const u16,
      callback:          *const c_void,
      callback_data:     isize,
      width:             u32,
   }

   /// Asks which of several Discord installs to start, by index. `None` when
   /// the user declines them all.
   fn pick(apps: &[PathBuf]) -> Option<usize> {
      let labels: Vec<String> = apps
         .iter()
         .map(|app| {
            let version = crate::discord::phoenix(app)
               .and_then(|exe| crate::discord::version(&exe))
               .unwrap_or_else(|| "of an unknown version".to_owned());
            format!("Discord {version}\n{}", app.display())
         })
         .collect();
      match command_links(&labels) {
         Choice::Picked(index) => return Some(index),
         Choice::Declined => return None,
         // Without Common Controls 6 there is no task dialog.
         Choice::NoDialog => {},
      }
      apps.iter().position(|app| {
         ask(&format!(
            "Renuxcord RUST found {} Discord Phoenix installs.\n\nStart Renuxcord RUST with the one in {}? No \
             offers the next one.",
            apps.len(),
            app.display()
         ))
      })
   }

   /// What the user did with the picker.
   enum Choice {
      Picked(usize),
      Declined,
      NoDialog,
   }

   /// A task dialog with one command link per label and Cancel.
   fn command_links(labels: &[String]) -> Choice {
      type Show = unsafe extern "system" fn(*const TaskConfig, *mut i32, *mut i32, *mut i32) -> i32;
      /// The first button's id; Cancel is 2.
      const FIRST: i32 = 100;
      // SAFETY: a NUL-terminated name.
      let comctl = unsafe { LoadLibraryW(wide("comctl32.dll").as_ptr()) };
      if comctl.is_null() {
         return Choice::NoDialog;
      }
      // SAFETY: a loaded module and a NUL-terminated name.
      let show = unsafe { GetProcAddress(comctl, c"TaskDialogIndirect".as_ptr().cast()) };
      if show.is_null() {
         return Choice::NoDialog;
      }
      // SAFETY: `TaskDialogIndirect`'s signature in `commctrl.h`.
      let show: Show = unsafe { std::mem::transmute(show) };
      let texts: Vec<Vec<u16>> = labels.iter().map(wide).collect();
      let buttons: Vec<TaskButton> = texts
         .iter()
         .zip(FIRST..)
         .map(|(text, id)| TaskButton { id, text: text.as_ptr() })
         .collect();
      let title = wide(TITLE);
      let instruction = wide("Which Discord should Renuxcord RUST start?");
      let content = wide(
         "Renuxcord RUST found more than one Discord Phoenix install and starts the one you pick from \
          now on. Run the Renuxcord RUST installer again to switch.",
      );
      let config = TaskConfig {
         size: size_of::<TaskConfig>().try_into().unwrap_or(u32::MAX),
         parent: ptr::null_mut(),
         instance: ptr::null_mut(),
         // `TDF_ALLOW_DIALOG_CANCELLATION | TDF_USE_COMMAND_LINKS`.
         flags: 0x18,
         // `TDCBF_CANCEL_BUTTON`.
         common_buttons: 0x8,
         title: title.as_ptr(),
         icon: ptr::null(),
         instruction: instruction.as_ptr(),
         content: content.as_ptr(),
         button_count: buttons.len().try_into().unwrap_or(0),
         buttons: buttons.as_ptr(),
         default_button: FIRST,
         radio_count: 0,
         radios: ptr::null(),
         default_radio: 0,
         verification: ptr::null(),
         expanded: ptr::null(),
         expanded_control: ptr::null(),
         collapsed_control: ptr::null(),
         footer_icon: ptr::null(),
         footer: ptr::null(),
         callback: ptr::null(),
         callback_data: 0,
         width: 0,
      };
      let mut chosen = 0;
      // SAFETY: the config's strings and buttons outlive the call, and the
      // outputs left null are optional.
      let result =
         unsafe { show(&raw const config, &raw mut chosen, ptr::null_mut(), ptr::null_mut()) };
      if result < 0 {
         return Choice::NoDialog;
      }
      usize::try_from(chosen - FIRST)
         .ok()
         .filter(|&index| index < labels.len())
         .map_or(Choice::Declined, Choice::Picked)
   }

   /// The channel `RENUXCORD_CHANNEL` asks for. It is removed, so Discord and
   /// the launcher an in-app restart starts don't inherit it: that restart
   /// follows a channel switched in the settings since.
   fn take_channel_env() -> Option<String> {
      let channel = env::var(CHANNEL_VAR).ok().filter(|name| !name.is_empty());
      // SAFETY: the launcher is single-threaded.
      unsafe { env::remove_var(CHANNEL_VAR) };
      channel
   }

   /// The channel `--channel`, or else `var`, asks for, if any.
   fn asked_channel(
      args: &mut std::iter::Peekable<impl Iterator<Item = OsString>>,
      var: Option<&str>,
   ) -> misstep::Result<Option<Channel>> {
      if let Some(channel) = channel_arg(args)? {
         return Ok(Some(channel));
      }
      var.map(named_channel).transpose()
   }

   fn named_channel(name: &str) -> misstep::Result<Channel> {
      Channel::parse(name).with_context(|| {
         format!("There is no Renuxcord RUST channel named {name:?}. Use stable or prerelease.")
      })
   }

   /// `launcher.conf` in Renuxcord RUST's home, which its settings write
   /// (`crates/runtime-desktop/src/config.rs`).
   fn conf_path(local: &Path) -> PathBuf {
      local
         .join("DiscordPhoenix")
         .join("renuxcord-rust")
         .join("launcher.conf")
   }

   /// The channel to update from: the one asked for, saved first so
   /// Renuxcord RUST's settings and later starts follow it, or the saved one.
   fn channel(local: &Path, asked: Option<Channel>) -> misstep::Result<Channel> {
      let path = conf_path(local);
      let conf = match fs::read_to_string(&path) {
         Ok(conf) => conf,
         Err(err) if err.kind() == io::ErrorKind::NotFound => String::new(),
         // Saving would drop the file's other settings unseen.
         Err(err) if asked.is_some() => {
            misstep::bail!("Renuxcord RUST couldn't read {}: {err}", path.display());
         },
         Err(_) => return Ok(Channel::default()),
      };
      let Some(asked) = asked else {
         return Ok(Channel::from_conf(&conf));
      };
      // Without a line it is stable, so going back needs no file.
      if Channel::from_conf(&conf) != asked {
         let fresh = path.with_extension("conf.launcher");
         fs::create_dir_all(path.parent().unwrap_or(local))
            .and_then(|()| fs::write(&fresh, with_channel(&conf, asked)))
            .and_then(|()| fs::rename(&fresh, &path))
            .with_context(|| format!("Renuxcord RUST couldn't save its channel in {}.", path.display()))?;
      }
      Ok(asked)
   }

   /// `conf` with its `channel=` lines replaced by one for `channel`.
   fn with_channel(conf: &str, channel: Channel) -> String {
      let mut text = String::new();
      for line in conf.lines() {
         if line
            .split_once('=')
            .is_none_or(|(key, _)| key.trim() != "channel")
         {
            text.push_str(line);
            text.push('\n');
         }
      }
      text.push_str("channel=");
      text.push_str(channel.name());
      text.push('\n');
      text
   }

   pub fn run() -> misstep::Result<()> {
      let local = env::var_os("LOCALAPPDATA")
         .filter(|dir| !dir.is_empty())
         .map(PathBuf::from)
         .context("Windows didn't say where your AppData folder is (LOCALAPPDATA is unset).")?;
      let home = local.join("RenuxcordRUST");
      let channel_var = take_channel_env();
      let mut args = env::args_os().skip(1).peekable();
      if let Some(pid) = wait_pid(&mut args)? {
         wait_for_exit(pid, Duration::from_secs(15));
      }
      let asked = asked_channel(&mut args, channel_var.as_deref())?;
      let asked_app = discord_arg(&mut args)?;
      if args.peek().is_some_and(|arg| arg == "--uninstall") {
         if !hand_over_uninstall(&home)? {
            // The installer and Apps & features' quiet uninstall report the result themselves.
            let quiet = env::args_os().any(|arg| arg == "--quiet");
            uninstall(&local, &home, asked_app.as_deref(), quiet);
         }
         return Ok(());
      }
      let installing = !same_file(&env::current_exe()?, &home.join("RenuxcordRUST.exe"));
      let Some(app) = discord_app(&local, &home, asked_app, installing) else {
         return Ok(());
      };
      let mut no_runtime = false;
      while args
         .next_if(|arg| arg == "--no-runtime" || arg == "--gate-only")
         .is_some()
      {
         no_runtime = true;
      }
      let exe = phoenix_exe(&app)?;
      let explicit = args.next_if(|arg| {
         Path::new(arg)
            .extension()
            .is_some_and(|ext| ext.eq_ignore_ascii_case("dll"))
      });
      while args
         .next_if(|arg| arg == "--no-runtime" || arg == "--gate-only")
         .is_some()
      {
         no_runtime = true;
      }
      let launcher = if explicit.is_some() {
         env::current_exe()?
      } else {
         home.join("RenuxcordRUST.exe")
      };
      let dll = if let Some(path) = &explicit {
         PathBuf::from(path)
      } else {
         install(&local, &home, &app, asked)?
      };
      let dll = dll.canonicalize().context(
         "Renuxcord RUST couldn't find its phoenix.dll. Run the launcher you built, from the \
          folder that holds the phoenix.dll built with it, to install both again.",
      )?;
      args.next_if(|arg| arg == "--");
      let args: Vec<OsString> = args.collect();

      // A second Discord hands off to the running one and exits, so Renuxcord RUST
      // would never run in the Discord the user sees.
      let open = running(&exe);
      if !open.is_empty() {
         let with_renuxcord = open.iter().any(|&(_, pid)| runs_runtime(pid));
         let restart = if no_runtime {
            with_renuxcord
               && ask(
                  "Discord is already running with Renuxcord RUST.\n\nRestart it without plugins? A call you \
                   are in will end.",
               )
         } else {
            !with_renuxcord
               && ask(
                  "Discord is already running without Renuxcord RUST's plugins.\n\nRestart it with Renuxcord \
                   RUST? A call you are in will end.",
               )
         };
         for &(process, _) in &open {
            if restart {
               // SAFETY: opened with TERMINATE by `running`.
               unsafe { TerminateProcess(process, 0) };
            }
         }
         for (process, _) in open {
            if restart {
               // SAFETY: opened with SYNCHRONIZE by `running`.
               unsafe { WaitForSingleObject(process, 5000) };
            }
            // SAFETY: opened by `running`, closed once.
            unsafe { CloseHandle(process) };
         }
         if !restart {
            // Brings the running Discord forward when it is what this start asked
            // for, or leaves it as the user chose.
            if with_renuxcord != no_runtime {
               Command::new(&exe).args(&args).current_dir(&app).spawn()?;
            }
            return Ok(());
         }
      }

      if let Err(err) = crate::discord::apply(&home, &app) {
         alert(&format!("{err:#}"));
      }
      // An update may have renamed the executable.
      let exe = crate::discord::client(&app).unwrap_or(exe);
      set_restart_env(&launcher, explicit.as_ref().map(|_| dll.as_path()), no_runtime);
      launch(&exe, &app, &dll, &args).context(
         "Renuxcord RUST couldn't start Discord. If an antivirus blocked it, allow Renuxcord RUST and open it \
          again.",
      )
   }

   /// Phoenix's executable in `app`, or why there is none.
   fn phoenix_exe(app: &Path) -> misstep::Result<PathBuf> {
      if let Some(exe) = crate::discord::phoenix(app) {
         return Ok(exe);
      }
      if crate::discord::client(app).is_some() {
         misstep::bail!(
            "{} holds the Electron Discord app. Renuxcord RUST runs on Discord Phoenix only.",
            app.display()
         );
      }
      misstep::bail!(
         "Discord Phoenix is not installed in {}. Install it first, then open Renuxcord RUST again.",
         app.display()
      );
   }

   fn set_restart_env(launcher: &Path, explicit_dll: Option<&Path>, no_runtime: bool) {
      let mut restart_args = Vec::new();
      if no_runtime {
         restart_args.extend("--no-runtime ".encode_utf16());
      }
      if let Some(dll) = explicit_dll {
         append_quoted(&mut restart_args, dll.as_os_str());
         restart_args.push(u16::from(b' '));
      }
      restart_args.extend("--".encode_utf16());
      // SAFETY: the launcher is single-threaded. Discord and its restart helper
      // inherit these settings with the rest of the environment.
      unsafe {
         env::set_var("RENUXCORD_RESTART_EXE", launcher);
         env::set_var("RENUXCORD_RESTART_ARGS", OsString::from_wide(&restart_args));
         if no_runtime {
            env::set_var("RENUXCORD_GATE_ONLY", "1");
         }
      }
   }

   fn launch(
      exe: &Path,
      app: &Path,
      dll: &Path,
      args: &[OsString],
   ) -> misstep::Result<()> {
      let mut command = Vec::new();
      append_quoted(&mut command, exe.as_os_str());
      for arg in args {
         command.push(u16::from(b' '));
         append_quoted(&mut command, arg);
      }
      command.push(0);

      // STARTUPINFOW is 104 bytes on x64 and only `cb` must be set.
      let mut startup = [0u64; 13];
      startup[0] = 104;
      let mut info = ProcessInformation {
         process:    ptr::null_mut(),
         thread:     ptr::null_mut(),
         process_id: 0,
         thread_id:  0,
      };
      // SAFETY: every pointer is valid for the call and the strings are
      // NUL-terminated.
      check(unsafe {
         CreateProcessW(
            wide(exe).as_ptr(),
            command.as_mut_ptr(),
            ptr::null(),
            ptr::null(),
            0,
            CREATE_SUSPENDED,
            ptr::null(),
            wide(app).as_ptr(),
            startup.as_ptr().cast(),
            &raw mut info,
         ) != 0
      })?;

      let queued = queue_load(&info, &wide(dll));
      if queued.is_err() {
         // SAFETY: `info.process` is the suspended child created above.
         unsafe { TerminateProcess(info.process, 1) };
      } else {
         // SAFETY: `info.thread` is the child's suspended main thread.
         unsafe { ResumeThread(info.thread) };
      }
      // SAFETY: both handles came from CreateProcessW and are closed once.
      unsafe {
         CloseHandle(info.thread);
         CloseHandle(info.process);
      }
      queued?;
      println!(
         "started Discord (pid {}) with {}",
         info.process_id,
         dll.display()
      );
      Ok(())
   }

   /// Copies `dll` into the child and queues `LoadLibraryW` on its main
   /// thread. kernel32 sits at the same address in every process of a boot.
   fn queue_load(info: &ProcessInformation, dll: &[u16]) -> io::Result<()> {
      let size = size_of_val(dll);
      // SAFETY: `info.process` is a live process handle with full access.
      let remote = unsafe {
         VirtualAllocEx(
            info.process,
            ptr::null(),
            size,
            MEM_COMMIT_RESERVE,
            PAGE_READWRITE,
         )
      };
      check(!remote.is_null())?;
      // SAFETY: `remote` holds `size` bytes and `dll` is `size` bytes long.
      check(unsafe {
         WriteProcessMemory(
            info.process,
            remote,
            dll.as_ptr().cast(),
            size,
            ptr::null_mut(),
         ) != 0
      })?;
      // SAFETY: kernel32 is always loaded and the names are NUL-terminated.
      let load = unsafe {
         GetProcAddress(
            GetModuleHandleW(wide("kernel32.dll").as_ptr()),
            c"LoadLibraryW".as_ptr().cast(),
         )
      };
      check(!load.is_null())?;
      // SAFETY: LoadLibraryW takes one pointer argument, as an APC does.
      check(unsafe { QueueUserAPC(load, info.thread, remote as usize) } != 0)
   }

   /// Copies this launcher and the `phoenix.dll` built beside it into `home`,
   /// with shortcuts, when started from somewhere else (a build folder), and
   /// returns the installed DLL. Nothing is downloaded, ever: what Discord
   /// loads is what you built. A start from the installed launcher uses the
   /// copies as they are.
   fn install(
      local: &Path,
      home: &Path,
      app: &Path,
      asked: Option<Channel>,
   ) -> misstep::Result<PathBuf> {
      channel(local, asked)?;
      fs::create_dir_all(home)?;
      let launcher = home.join("RenuxcordRUST.exe");
      let dll = home.join("phoenix.dll");
      // What an earlier install moved aside, once those copies were released.
      let _ = fs::remove_file(home.join("RenuxcordRUST.exe.old"));
      let _ = fs::remove_file(home.join("phoenix.dll.old"));
      let me = env::current_exe()?;
      if !same_file(&me, &launcher) {
         let built = me.with_file_name("phoenix.dll");
         if !built.is_file() {
            misstep::bail!(
               "Renuxcord RUST needs the phoenix.dll built with this launcher, next to it \
                ({}).\n\nBuild both with: cargo build --release -p phoenix-loader -p \
                phoenix-inject",
               built.display()
            );
         }
         copy_over(&me, &launcher).with_context(|| {
            format!("Renuxcord RUST couldn't install itself into {}.", home.display())
         })?;
         copy_over(&built, &dll).with_context(|| {
            format!("Renuxcord RUST couldn't install phoenix.dll into {}.", home.display())
         })?;
         // An older install may have left a loader version file, which nothing reads now.
         let _ = fs::remove_file(home.join("version.txt"));
         // Missing shortcuts never stop Discord from starting, and a shortcut
         // the user deleted stays deleted until they run the installer again.
         let _ = crate::shortcuts::sync(app, &launcher, false);
      }
      // Discord's own shortcuts are only routed here when the user asked for
      // it in settings. Routed shortcuts start the saved install, so only its
      // are routed.
      if take_over_discord(local) && saved_app(home).as_deref() == Some(app) {
         let _ = crate::shortcuts::route(app, &launcher);
      }
      if !dll.is_file() {
         misstep::bail!(
            "{} is missing. Run the launcher you built, from the folder that holds the \
             phoenix.dll built with it, to install both.",
            dll.display()
         );
      }
      Ok(dll)
   }

   /// Copies `from` over `dest` through a fresh file, since Windows lets a
   /// running launcher or a DLL a running Discord maps be renamed but not
   /// overwritten.
   fn copy_over(from: &Path, dest: &Path) -> io::Result<()> {
      let mut fresh = dest.as_os_str().to_owned();
      fresh.push(format!(".{}.new", std::process::id()));
      let fresh = PathBuf::from(fresh);
      fs::copy(from, &fresh)?;
      replace(dest, &fresh).inspect_err(|_| {
         let _ = fs::remove_file(&fresh);
      })
   }

   /// Puts `fresh` in place of `dest`. Windows lets a running launcher or a
   /// mapped DLL be renamed but not overwritten, so `dest` moves aside to
   /// `.old`, and back when `fresh` can't take its place.
   fn replace(dest: &Path, fresh: &Path) -> io::Result<()> {
      let mut old = dest.as_os_str().to_owned();
      old.push(".old");
      let old = PathBuf::from(old);
      let _ = fs::remove_file(&old);
      let moved = dest.is_file();
      if moved {
         fs::rename(dest, &old)?;
      }
      if let Err(err) = fs::rename(fresh, dest) {
         if moved {
            let _ = fs::rename(&old, dest);
         }
         return Err(err);
      }
      // Fails while the old copy still runs; the next start removes it.
      let _ = fs::remove_file(&old);
      Ok(())
   }

   /// Whether `launcher.conf`, which the settings write into the runtime's
   /// home (`crates/runtime-desktop/src/config.rs`), asks to route Discord's
   /// own shortcuts here. Off unless the user turned it on.
   fn take_over_discord(local: &Path) -> bool {
      fs::read_to_string(conf_path(local)).is_ok_and(|text| flag_on(&text, "take_over_discord"))
   }

   /// Whether `conf` sets `key=true`.
   fn flag_on(conf: &str, key: &str) -> bool {
      conf.lines().any(|line| {
         line
            .split_once('=')
            .is_some_and(|(name, value)| name.trim() == key && value.trim() == "true")
      })
   }

   fn same_file(a: &Path, b: &Path) -> bool {
      a.canonicalize()
         .ok()
         .zip(b.canonicalize().ok())
         .is_some_and(|(a, b)| a == b)
   }

   /// An uninstall started from the installed launcher, as Apps & features
   /// starts it, can't delete its own running file. A copy in `%TEMP%` takes
   /// over once this process has exited. True when it did.
   fn hand_over_uninstall(home: &Path) -> misstep::Result<bool> {
      let me = env::current_exe()?;
      let inside = me
         .canonicalize()
         .ok()
         .zip(home.canonicalize().ok())
         .is_some_and(|(me, home)| me.starts_with(home));
      if !inside {
         return Ok(false);
      }
      let pid = std::process::id();
      let copy = env::temp_dir().join(format!("renuxcord-rust-uninstall-{pid}.exe"));
      fs::copy(&me, &copy).context("Renuxcord RUST couldn't prepare its uninstaller.")?;
      Command::new(&copy)
         .arg("--wait-pid")
         .arg(pid.to_string())
         .args(env::args_os().skip(1))
         .spawn()
         .context("Renuxcord RUST couldn't start its uninstaller.")?;
      Ok(true)
   }

   /// Removes the shortcuts and `home`. Files a running Discord or launcher
   /// still holds stay until they exit, and the user is told so. Discord's
   /// shortcuts go back to the install `asked` names, else the saved one,
   /// else the official installer's.
   fn uninstall(local: &Path, home: &Path, asked: Option<&Path>, quiet: bool) {
      /// `HKEY_CURRENT_USER`, a sign-extended predefined handle.
      const HKEY_CURRENT_USER: isize = 0x8000_0001_u32.cast_signed() as isize;
      let app = asked
         .and_then(crate::discord::app_in)
         .or_else(|| saved_app(home))
         .unwrap_or_else(|| default_app(local));
      let _ = crate::shortcuts::sync(&app, &home.join("RenuxcordRUST.exe"), true);
      // SAFETY: the strings are NUL-terminated and outlive the calls. A value
      // or key that isn't there is not an error worth reporting.
      unsafe {
         RegDeleteKeyValueW(
            HKEY_CURRENT_USER,
            wide(r"Software\Microsoft\Windows\CurrentVersion\Run").as_ptr(),
            wide("Renuxcord RUST").as_ptr(),
         );
         RegDeleteKeyW(HKEY_CURRENT_USER, wide(UNINSTALL_KEY).as_ptr());
      }
      match fs::remove_dir_all(home) {
         Err(err) if err.kind() != io::ErrorKind::NotFound => {
            if !quiet {
               alert(&format!(
                  "The shortcuts are removed, but {} could not be deleted ({err}). Quit Discord \
                   and delete it.",
                  home.display()
               ));
            }
         },
         _ if quiet => {},
         _ => alert("Renuxcord RUST is uninstalled. Discord itself was not changed."),
      }
   }

   #[cfg(test)]
   mod tests {
      #[test]
      fn quotes_windows_arguments_for_restart() {
         for (arg, quoted) in [
            ("", r#""""#),
            ("two words", r#""two words""#),
            (r"C:\a b\", r#""C:\a b\\""#),
            (r#"a\"b"#, r#""a\\\"b""#),
         ] {
            let mut command = Vec::new();
            super::append_quoted(&mut command, arg.as_ref());
            assert_eq!(String::from_utf16(&command).unwrap(), quoted);
         }
      }

      #[test]
      fn describes_errors_for_people() {
         use misstep::ResultExt as _;

         fn install() -> misstep::Result<()> {
            Err(std::io::Error::other("access denied")).context("copying phoenix.dll")?;
            Ok(())
         }
         let err = install()
            .context("Renuxcord RUST couldn't install phoenix.dll.")
            .unwrap_err();
         assert_eq!(
            super::describe(&err),
            "Renuxcord RUST couldn't install phoenix.dll.\n\nDetails: copying phoenix.dll: \
             access denied"
         );
         let bare: misstep::Report = std::io::Error::other("no context").into();
         assert_eq!(super::describe(&bare), "no context");
      }

      #[test]
      fn replaces_a_file_through_old() {
         let dir = std::env::temp_dir().join(format!("renuxcord-replace-{}", std::process::id()));
         let _ = std::fs::remove_dir_all(&dir);
         std::fs::create_dir_all(&dir).unwrap();
         let dest = dir.join("RenuxcordRUST.exe");
         let fresh = dir.join("RenuxcordRUST.exe.1.new");
         std::fs::write(&dest, "old").unwrap();
         std::fs::write(&fresh, "new").unwrap();
         super::replace(&dest, &fresh).unwrap();
         assert_eq!(std::fs::read_to_string(&dest).unwrap(), "new");
         assert!(!fresh.exists() && !dir.join("RenuxcordRUST.exe.old").exists());
         // Without a fresh file it fails, and the current one goes back.
         assert!(super::replace(&dest, &fresh).is_err());
         assert_eq!(std::fs::read_to_string(&dest).unwrap(), "new");
         std::fs::remove_dir_all(&dir).unwrap();
      }

      #[test]
      fn takes_over_discord_only_when_asked() {
         assert!(!super::flag_on("", "take_over_discord"));
         assert!(!super::flag_on("take_over_discord=false\n", "take_over_discord"));
         assert!(!super::flag_on("other_take_over_discord=true\n", "take_over_discord"));
         assert!(super::flag_on(
            "onboarded=true\r\ntake_over_discord = true\r\n",
            "take_over_discord"
         ));
      }

      #[test]
      fn copies_over_a_file_in_use_by_renaming() {
         let dir = std::env::temp_dir().join(format!("rrd-copy-{}", std::process::id()));
         let _ = std::fs::remove_dir_all(&dir);
         std::fs::create_dir_all(&dir).unwrap();
         let built = dir.join("built.dll");
         let installed = dir.join("phoenix.dll");
         std::fs::write(&built, "new").unwrap();
         std::fs::write(&installed, "old").unwrap();
         super::copy_over(&built, &installed).unwrap();
         assert_eq!(std::fs::read_to_string(&installed).unwrap(), "new");
         assert_eq!(std::fs::read_to_string(&built).unwrap(), "new");
         let left = std::fs::read_dir(&dir).unwrap().count();
         assert_eq!(left, 2, "no .new or .old file stays behind");
         std::fs::remove_dir_all(&dir).unwrap();
      }

      #[test]
      fn reads_and_saves_the_channel() {
         use super::Channel;

         assert_eq!(Channel::from_conf(""), Channel::Stable);
         assert_eq!(
            Channel::from_conf("auto_update=true\r\nchannel = prerelease\r\n"),
            Channel::Prerelease
         );
         assert_eq!(Channel::from_conf("channel=nightly\n"), Channel::Stable);
         assert_eq!(
            super::with_channel("onboarded=true\nchannel=stable\n", Channel::Prerelease),
            "onboarded=true\nchannel=prerelease\n"
         );
         let args = |list: &[&str]| {
            list
               .iter()
               .map(std::ffi::OsString::from)
               .collect::<Vec<_>>()
               .into_iter()
               .peekable()
         };
         let mut given = args(&["--channel", "prerelease", "--uninstall"]);
         assert_eq!(
            super::channel_arg(&mut given).unwrap(),
            Some(Channel::Prerelease)
         );
         assert_eq!(given.next().as_deref(), Some("--uninstall".as_ref()));
         assert_eq!(super::channel_arg(&mut args(&["--", "x"])).unwrap(), None);
         assert!(super::channel_arg(&mut args(&["--channel", "beta"])).is_err());
         assert!(super::channel_arg(&mut args(&["--channel"])).is_err());

         let mut given = args(&["--discord", "C:\\Canary", "--", "x"]);
         assert_eq!(
            super::discord_arg(&mut given).unwrap(),
            Some("C:\\Canary".into())
         );
         assert_eq!(given.next().as_deref(), Some("--".as_ref()));
         assert_eq!(super::discord_arg(&mut args(&["x.dll"])).unwrap(), None);
         assert!(super::discord_arg(&mut args(&["--discord"])).is_err());
         assert!(super::discord_arg(&mut args(&["--discord", ""])).is_err());
      }

      #[test]
      fn names_the_runtime_mark_like_the_loader() {
         // `crates/loader` creates this name in a Discord running the runtime.
         assert_eq!(super::runtime_mutex(4242), r"Local\RenuxcordRUST.Runtime.4242");
         assert!(!super::runs_runtime(u32::MAX));
      }

      #[test]
      fn sees_a_runtime_mark_only_while_it_is_held() {
         #[link(name = "kernel32")]
         unsafe extern "system" {
            fn CreateMutexW(
               attributes: *const std::ffi::c_void,
               owner: i32,
               name: *const u16,
            ) -> super::Handle;
         }
         let pid = std::process::id();
         let name = super::wide(super::runtime_mutex(pid));
         // SAFETY: default security, not owned, and a NUL-terminated name.
         let mark = unsafe { CreateMutexW(std::ptr::null(), 0, name.as_ptr()) };
         assert!(!mark.is_null());
         assert!(super::runs_runtime(pid));
         // SAFETY: created above, closed once.
         unsafe { super::CloseHandle(mark) };
         assert!(!super::runs_runtime(pid));
      }

      #[test]
      fn takes_a_wait_pid() {
         let args = |list: &[&str]| {
            list
               .iter()
               .map(std::ffi::OsString::from)
               .collect::<Vec<_>>()
               .into_iter()
               .peekable()
         };
         let mut given = args(&["--wait-pid", "4242", "--uninstall"]);
         assert_eq!(super::wait_pid(&mut given).unwrap(), Some(4242));
         assert_eq!(given.next().as_deref(), Some("--uninstall".as_ref()));
         assert_eq!(super::wait_pid(&mut args(&["--", "x"])).unwrap(), None);
         assert!(super::wait_pid(&mut args(&["--wait-pid", "nope"])).is_err());
         assert!(super::wait_pid(&mut args(&["--wait-pid"])).is_err());
      }

      #[test]
      fn waits_for_a_process_to_exit() {
         let started = std::time::Instant::now();
         super::wait_for_exit(u32::MAX, std::time::Duration::from_secs(15));
         assert!(started.elapsed() < std::time::Duration::from_secs(1));
         let mut child = std::process::Command::new("cmd")
            .args(["/c", "ping -n 2 127.0.0.1 >nul"])
            .spawn()
            .unwrap();
         super::wait_for_exit(child.id(), std::time::Duration::from_secs(15));
         assert!(child.try_wait().unwrap().is_some());
      }

   }
}
