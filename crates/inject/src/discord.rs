//! Installs the Discord build that Renuxcord RUST's Updater tab downloaded and
//! unpacked into `%LOCALAPPDATA%\RenuxcordRUST\discord\<version>` (or `manual` for
//! an explicit developer manifest install)
//! (`crates/runtime-desktop/src/discord_update.rs`), while Discord is closed.
//! Normal pinned updates never downgrade a newer Discord; an explicit `manual`
//! install swaps in regardless of version or channel.

use std::{
   fs::{
      self,
      File,
   },
   io::{
      self,
      BufReader,
   },
   path::{
      Component,
      Path,
      PathBuf,
   },
};

/// Unpacks the `files/` of a Discord Phoenix package, a brotli-compressed tar,
/// into `to`, the way the runtime's Discord updater does. Entries that would
/// land outside `to` are skipped.
pub fn unpack(package: &Path, to: &Path) -> io::Result<()> {
   let file = BufReader::new(File::open(package)?);
   let mut archive = tar::Archive::new(brotli_decompressor::Decompressor::new(file, 1 << 16));
   let mut unpacked = 0usize;
   for entry in archive.entries()? {
      let mut entry = entry?;
      if !entry.header().entry_type().is_file() {
         continue;
      }
      let path = entry.path()?.into_owned();
      let Ok(rel) = path.strip_prefix("files") else {
         continue;
      };
      if rel.as_os_str().is_empty()
         || !rel
            .components()
            .all(|part| matches!(part, Component::Normal(_)))
      {
         continue;
      }
      let dest = to.join(rel);
      if let Some(parent) = dest.parent() {
         fs::create_dir_all(parent)?;
      }
      entry.unpack(&dest)?;
      unpacked += 1;
   }
   if unpacked == 0 {
      return Err(io::Error::other("the package holds no files/"));
   }
   Ok(())
}

/// Phoenix's executable names before `discord-packaging.json` named it.
/// Package 2.0.2 renamed build 2498's `Discord.exe` to
/// `DiscordDevelopment.exe`.
const CLIENTS: [&str; 4] = [
   "Discord.exe",
   "DiscordDevelopment.exe",
   "DiscordCanary.exe",
   "DiscordPTB.exe",
];

/// Whether `path` is Phoenix's executable in `app`, by any of its names.
pub fn is_client(app: &Path, path: &Path) -> bool {
   let named = path.file_name().is_some_and(|name| {
      CLIENTS.iter().any(|client| name.eq_ignore_ascii_case(client))
         || client(app)
            .and_then(|exe| exe.file_name().map(|exe| exe.eq_ignore_ascii_case(name)))
            .unwrap_or(false)
   });
   named
      && path
         .parent()
         .is_some_and(|dir| dir.as_os_str().eq_ignore_ascii_case(app.as_os_str()))
}

/// Directory name for a developer-picked manifest build that bypasses the
/// downgrade guard.
const MANUAL: &str = "manual";
const MANUAL_LABEL: &str = "manual.label";

/// Phoenix's executable in `app`: the one its packaging file names, else the
/// higher version of the known names, and the later name on a tie.
pub fn client(app: &Path) -> Option<PathBuf> {
   packaged(app).or_else(|| {
      CLIENTS
         .iter()
         .map(|name| app.join(name))
         .filter(|exe| exe.is_file())
         .max_by_key(|exe| installed(exe))
   })
}

/// Phoenix's executable in `app`. Electron Discord shares its names, in
/// `app-<version>` and as Squirrel's stub beside `Update.exe`, but keeps its
/// media engine under `modules`, while every Phoenix build (2498 and
/// 100825) has `discord_media.exe` beside the executable.
pub fn phoenix(app: &Path) -> Option<PathBuf> {
   let marked = app.join("discord_media.exe").is_file()
      || app.join("discord-packaging.json").is_file();
   if !marked || app.join("Update.exe").exists() {
      return None;
   }
   client(app)
}

/// The folder holding Phoenix's executable in `dir`: its `app` for an install
/// folder like the official installer's, else `dir` itself.
pub fn app_in(dir: &Path) -> Option<PathBuf> {
   let app = dir.join("app");
   if phoenix(&app).is_some() {
      Some(app)
   } else {
      phoenix(dir).map(|_| dir.to_owned())
   }
}

/// Every Phoenix install directly under `local` or `local\Programs` (where
/// `install-discord.sh` puts one), the official installer's first.
pub fn installs(local: &Path) -> Vec<PathBuf> {
   let mut found: Vec<PathBuf> = app_in(&local.join("DiscordPhoenix")).into_iter().collect();
   for root in [local.to_owned(), local.join("Programs")] {
      let Ok(entries) = fs::read_dir(&root) else { continue };
      for entry in entries.flatten() {
         if let Some(app) = app_in(&entry.path())
            && !found.contains(&app)
         {
            found.push(app);
         }
      }
   }
   found
}

/// `exe`'s dotted version, for showing.
pub fn version(exe: &Path) -> Option<String> {
   let parts = installed(exe)?;
   Some(parts.iter().map(ToString::to_string).collect::<Vec<_>>().join("."))
}

/// The executable `discord-packaging.json` names, when it is a file in `app`.
fn packaged(app: &Path) -> Option<PathBuf> {
   let json = fs::read_to_string(app.join("discord-packaging.json")).ok()?;
   let (_, rest) = json.split_once("\"runtime_executable\"")?;
   let name = rest
      .trim_start()
      .strip_prefix(':')?
      .trim_start()
      .strip_prefix('"')?;
   let name = &name[..name.find('"')?];
   // A bare file name, so the packaging file can't point outside `app`.
   let exe = app.join(name);
   (Path::new(name).file_name() == Some(name.as_ref()) && exe.is_file()).then_some(exe)
}

/// Moves the newest staged build into `app` when it is newer than the
/// installed Discord, which must be closed. An explicit developer-staged
/// `manual` directory swaps in regardless of version or channel. A failed move
/// puts every file back.
pub fn apply(home: &Path, app: &Path) -> misstep::Result<()> {
   let dir = home.join("discord");
   let manual = dir.join(MANUAL);
   if manual.is_dir() {
      let old = client(app);
      swap(&manual, app)?;
      if let Some(old) = old
         && client(app).is_some_and(|new| new != old)
      {
         let _ = fs::remove_file(old);
      }
      let _ = fs::remove_dir_all(&manual);
      let _ = fs::remove_file(dir.join(MANUAL_LABEL));
      return Ok(());
   }
   let Some((version, staged)) = newest_staged(&dir) else {
      return Ok(());
   };
   let old = client(app);
   // An unreadable version could be a newer Discord, so it is never replaced.
   if old
      .as_ref()
      .is_none_or(|exe| installed(exe).is_some_and(|installed| installed < version))
   {
      swap(&staged, app)?;
      // A renamed executable leaves the old one, which nothing updates.
      if let Some(old) = old
         && client(app).is_some_and(|new| new != old)
      {
         let _ = fs::remove_file(old);
      }
   }
   let _ = fs::remove_dir_all(&staged);
   Ok(())
}

/// The newest build staged in `dir` and its version. Unpacking writes
/// `<version>.partial`, which doesn't parse.
fn newest_staged(dir: &Path) -> Option<(Vec<u32>, PathBuf)> {
   fs::read_dir(dir)
      .ok()?
      .flatten()
      .filter(|entry| entry.path().is_dir())
      .filter_map(|entry| Some((parts(entry.file_name().to_str()?)?, entry.path())))
      .max_by(|a, b| a.0.cmp(&b.0))
}

fn swap(staged: &Path, app: &Path) -> misstep::Result<()> {
   let mut files = Vec::new();
   walk(staged, Path::new(""), &mut files)?;
   // Each moved file, where it went, and the copy it moved aside.
   let mut moved = Vec::<(PathBuf, PathBuf, Option<PathBuf>)>::new();
   let result = files.iter().try_for_each(|rel| -> io::Result<()> {
      let from = staged.join(rel);
      let dest = app.join(rel);
      if let Some(parent) = dest.parent() {
         fs::create_dir_all(parent)?;
      }
      let old = if dest.is_file() {
         let mut old = dest.clone().into_os_string();
         old.push(".renuxcord-old");
         let old = PathBuf::from(old);
         let _ = fs::remove_file(&old);
         fs::rename(&dest, &old)?;
         Some(old)
      } else {
         None
      };
      if let Err(err) = fs::rename(&from, &dest) {
         if let Some(old) = &old {
            let _ = fs::rename(old, &dest);
         }
         return Err(err);
      }
      moved.push((from, dest, old));
      Ok(())
   });
   if let Err(err) = result {
      let mut stuck = Vec::new();
      for (from, dest, old) in moved.into_iter().rev() {
         let restored = fs::rename(&dest, &from)
            .and_then(|()| old.map_or(Ok(()), |old| fs::rename(old, &dest)));
         if restored.is_err() {
            stuck.push(dest.display().to_string());
         }
      }
      if !stuck.is_empty() {
         misstep::bail!(
            "Renuxcord RUST couldn't install the Discord update ({err}) or put these files back, so \
             reinstall Discord: {}",
            stuck.join(", ")
         );
      }
      misstep::bail!("Renuxcord RUST couldn't install the Discord update: {err}");
   }
   // A helper Discord left running keeps its old copy until it exits.
   for old in moved.into_iter().filter_map(|(_, _, old)| old) {
      let _ = fs::remove_file(old);
   }
   Ok(())
}

/// The files under `dir`, relative to its root.
fn walk(dir: &Path, rel: &Path, files: &mut Vec<PathBuf>) -> io::Result<()> {
   for entry in fs::read_dir(dir.join(rel))? {
      let entry = entry?;
      let path = rel.join(entry.file_name());
      if entry.file_type()?.is_dir() {
         walk(dir, &path, files)?;
      } else {
         files.push(path);
      }
   }
   Ok(())
}

/// A dotted version's numbers, `None` when it is not one.
fn parts(version: &str) -> Option<Vec<u32>> {
   version.split('.').map(|part| part.parse().ok()).collect()
}

/// `exe`'s version, from its version resource's `FileVersion` string.
fn installed(exe: &Path) -> Option<Vec<u32>> {
   crate::version_info::of(exe)
}

#[cfg(test)]
mod tests {
   use super::*;

   #[test]
   fn orders_versions() {
      assert!(parts("0.1.0.2383") < parts("0.1.0.2498"));
      assert!(parts("0.1.1.0") > parts("0.1.0.2498"));
      assert!(parts("2.0.100825") > parts("0.1.0.2498"));
      assert!(parts("2.0.131072") > parts("2.0.100825"));
      assert_eq!(parts("0.1.0.2498.partial"), None);
   }

   #[test]
   fn finds_phoenix_installs_only() {
      let local = std::env::temp_dir().join(format!("renuxcord-installs-{}", std::process::id()));
      let official = local.join(r"DiscordPhoenix\app");
      let script = local.join(r"Programs\Discord Phoenix");
      let squirrel = local.join("Discord");
      let electron = squirrel.join("app-1.0.9200");
      for dir in [&official, &script, &electron.join("resources")] {
         fs::create_dir_all(dir).unwrap();
      }
      for exe in [
         official.join("Discord.exe"),
         official.join("discord_media.exe"),
         script.join("DiscordDevelopment.exe"),
         script.join("discord-packaging.json"),
         squirrel.join("Discord.exe"),
         squirrel.join("Update.exe"),
         electron.join("Discord.exe"),
         electron.join(r"resources\app.asar"),
      ] {
         fs::write(exe, "").unwrap();
      }
      assert_eq!(installs(&local), [official, script]);
      assert_eq!(phoenix(&electron), None);
      assert_eq!(phoenix(&squirrel), None);
      fs::remove_dir_all(local).unwrap();
   }

   #[test]
   fn swaps_in_a_staged_build() {
      let root = std::env::temp_dir().join(format!("renuxcord-swap-{}", std::process::id()));
      let (staged, app) = (root.join("staged"), root.join("app"));
      fs::create_dir_all(staged.join("modules")).unwrap();
      fs::create_dir_all(&app).unwrap();
      fs::write(staged.join("Discord.exe"), "new").unwrap();
      fs::write(staged.join("modules").join("a.dll"), "added").unwrap();
      fs::write(app.join("Discord.exe"), "old").unwrap();
      fs::write(app.join("kept.txt"), "kept").unwrap();
      swap(&staged, &app).unwrap();
      assert_eq!(client(&app), Some(app.join("Discord.exe")));
      assert_eq!(fs::read_to_string(app.join("Discord.exe")).unwrap(), "new");
      assert_eq!(
         fs::read_to_string(app.join("modules").join("a.dll")).unwrap(),
         "added"
      );
      assert_eq!(fs::read_to_string(app.join("kept.txt")).unwrap(), "kept");
      assert!(!app.join("Discord.exe.renuxcord-old").exists());
      fs::remove_dir_all(root).unwrap();
   }

   #[test]
   fn replaces_a_renamed_client() {
      let root = std::env::temp_dir().join(format!("renuxcord-rename-{}", std::process::id()));
      let (home, app) = (root.join("home"), root.join("app"));
      let staged = home.join("discord").join("99.0.0.0");
      fs::create_dir_all(&staged).unwrap();
      fs::create_dir_all(&app).unwrap();
      // kernel32.dll's version resource sits below the staged build's.
      let stand_in = PathBuf::from(std::env::var_os("SystemRoot").unwrap())
         .join("System32")
         .join("kernel32.dll");
      fs::copy(&stand_in, staged.join("DiscordDevelopment.exe")).unwrap();
      fs::copy(&stand_in, app.join("Discord.exe")).unwrap();
      apply(&home, &app).unwrap();
      assert!(!app.join("Discord.exe").exists());
      assert_eq!(client(&app), Some(app.join("DiscordDevelopment.exe")));
      // A later build names its executable.
      fs::write(app.join("DiscordPTB.exe"), "").unwrap();
      fs::write(
         app.join("discord-packaging.json"),
         r#"{"channel": "ptb", "runtime_executable": "DiscordPTB.exe", "version": 1}"#,
      )
      .unwrap();
      assert_eq!(client(&app), Some(app.join("DiscordPTB.exe")));
      fs::write(
         app.join("discord-packaging.json"),
         r#"{"runtime_executable": "..\x.exe"}"#,
      )
      .unwrap();
      assert_eq!(client(&app), Some(app.join("DiscordDevelopment.exe")));
      fs::remove_dir_all(root).unwrap();
   }

   #[test]
   fn manual_build_bypasses_downgrade_guard() {
      let root = std::env::temp_dir().join(format!("renuxcord-manual-{}", std::process::id()));
      let (home, app) = (root.join("home"), root.join("app"));
      let staged = home.join("discord").join(MANUAL);
      fs::create_dir_all(&staged).unwrap();
      fs::create_dir_all(&app).unwrap();
      let stand_in = PathBuf::from(std::env::var_os("SystemRoot").unwrap())
         .join("System32")
         .join("kernel32.dll");
      // Existing exe has a real version resource; staged exe is an empty stub
      // (lower/unreadable version) on another channel, which normal `apply`
      // would refuse.
      fs::copy(&stand_in, app.join("DiscordDevelopment.exe")).unwrap();
      fs::write(staged.join("DiscordCanary.exe"), "canary-build").unwrap();
      fs::write(
         staged.join("discord-packaging.json"),
         r#"{"channel": "canary", "runtime_executable": "DiscordCanary.exe"}"#,
      )
      .unwrap();
      fs::write(home.join("discord").join(MANUAL_LABEL), "canary 2.0.100809").unwrap();

      apply(&home, &app).unwrap();

      assert!(!app.join("DiscordDevelopment.exe").exists());
      assert_eq!(client(&app), Some(app.join("DiscordCanary.exe")));
      assert_eq!(
         fs::read_to_string(app.join("DiscordCanary.exe")).unwrap(),
         "canary-build"
      );
      assert!(!staged.exists());
      assert!(!home.join("discord").join(MANUAL_LABEL).exists());
      fs::remove_dir_all(root).unwrap();
   }
}
