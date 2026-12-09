/*
 * Renuxcord RUST, the Renuxcord mod for Discord Phoenix
 * SPDX-License-Identifier: EUPL-1.2
 */

// What both Windows installers share: the Discord Phoenix pin and how Phoenix is found, downloaded,
// checked and unpacked, shortcuts, file helpers and the window style. build.ps1 compiles it into
// RenuxcordRUST-Setup.exe and DiscordPhoenix-Setup.exe.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace RenuxcordRust.Installer
{
    // The Discord Phoenix build this release is tested with (web/discord.json), straight from Discord's
    // own download servers. build.ps1 swaps these.
    static class PhoenixPin
    {
        public const string Version = "PHOENIX_VERSION";
        public const string Url = "PHOENIX_URL";
        public const string Sha256 = "PHOENIX_SHA256";
        public const long Size = PHOENIX_SIZE;
    }

    static class Phoenix
    {
        static readonly string[] Clients = { "Discord.exe", "DiscordDevelopment.exe", "DiscordCanary.exe", "DiscordPTB.exe" };

        // Where both installers put Discord Phoenix. The launcher finds installs under
        // %LOCALAPPDATA%\Programs by itself.
        public static string Dir
        {
            get { return Path.Combine(Path.Combine(Files.LocalAppData, "Programs"), "Discord Phoenix"); }
        }

        // Marks a folder these installers (or scripts/install-discord.sh) made, the only kind they
        // replace or remove. It holds the Phoenix build.
        public const string Marker = ".install-discord";

        public static double Megabytes
        {
            get { return PhoenixPin.Size / 1048576.0; }
        }

        public static bool InstalledHere
        {
            get { return File.Exists(Path.Combine(Dir, Marker)) && IsPhoenix(Dir); }
        }

        public static string InstalledBuild()
        {
            try { return File.ReadAllText(Path.Combine(Dir, Marker)).Trim(); }
            catch (Exception) { return null; }
        }

        // Same test as crates/inject/src/discord.rs: Phoenix keeps discord_media.exe or
        // discord-packaging.json beside its executable, and only Electron Discord has Update.exe.
        public static bool IsPhoenix(string app)
        {
            if (!Directory.Exists(app)) return false;
            bool marked = File.Exists(Path.Combine(app, "discord_media.exe"))
                || File.Exists(Path.Combine(app, "discord-packaging.json"));
            if (!marked || File.Exists(Path.Combine(app, "Update.exe"))) return false;
            return Executable(app) != null;
        }

        // The executable discord-packaging.json names, or Phoenix's executable by an older name.
        public static string Executable(string app)
        {
            string packaged = PackagedClient(app);
            if (packaged != null) return packaged;
            foreach (string name in Clients)
            {
                string exe = Path.Combine(app, name);
                if (File.Exists(exe)) return exe;
            }
            return null;
        }

        // Whether `path` is Phoenix's executable in `app`, by any of its names, like
        // crates/inject/src/discord.rs's `is_client`.
        public static bool IsClient(string app, string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string name = Path.GetFileName(path);
            string exe = Executable(app);
            bool named = Clients.Any(client => string.Equals(client, name, StringComparison.OrdinalIgnoreCase))
                || (exe != null && string.Equals(Path.GetFileName(exe), name, StringComparison.OrdinalIgnoreCase));
            string dir = Path.GetDirectoryName(path);
            return named && dir != null
                && string.Equals(dir.TrimEnd(Path.DirectorySeparatorChar), app.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
        }

        static string PackagedClient(string app)
        {
            string json = Path.Combine(app, "discord-packaging.json");
            if (!File.Exists(json)) return null;
            Match m = Regex.Match(File.ReadAllText(json), "\"runtime_executable\"\\s*:\\s*\"([^\"]+)\"");
            if (!m.Success) return null;
            string name = m.Groups[1].Value;
            string exe = Path.Combine(app, name);
            return Path.GetFileName(name) == name && File.Exists(exe) ? exe : null;
        }

        public static List<string> Installs()
        {
            var found = new List<string>();
            Action<string> consider = delegate (string dir)
            {
                foreach (string app in new[] { Path.Combine(dir, "app"), dir })
                {
                    if (IsPhoenix(app) && !found.Contains(app, StringComparer.OrdinalIgnoreCase))
                    {
                        found.Add(app);
                        return;
                    }
                }
            };
            consider(Path.Combine(Files.LocalAppData, "DiscordPhoenix"));
            foreach (string root in new[] { Files.LocalAppData, Path.Combine(Files.LocalAppData, "Programs") })
            {
                string[] dirs;
                try { dirs = Directory.GetDirectories(root); }
                catch (Exception) { continue; }
                foreach (string dir in dirs) consider(dir);
            }
            return found;
        }

        // Whether a Discord Phoenix started from Dir is running, which holds its files open.
        public static bool Running()
        {
            string dir = Dir + Path.DirectorySeparatorChar;
            foreach (Process process in Process.GetProcesses())
            {
                try
                {
                    if (process.MainModule.FileName.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) return true;
                }
                catch (Exception) { }
                finally { process.Dispose(); }
            }
            return false;
        }

        // Downloads the pinned Discord Phoenix package from Discord's servers, checks its size and
        // SHA-256, and unpacks it into Dir through `unpacker --unpack-discord`, a Renuxcord RUST
        // launcher. A folder these installers didn't make is left alone.
        public static void Install(Action<string> log, Action<int> progress, string unpacker)
        {
            var url = new Uri(PhoenixPin.Url);
            if (url.Scheme != Uri.UriSchemeHttps || !url.Host.EndsWith(".dl2.discordapp.net", StringComparison.OrdinalIgnoreCase))
                throw new Exception("The Discord Phoenix download isn't on Discord's servers (" + url.Host + ")");
            if (Directory.Exists(Dir)
                && Directory.EnumerateFileSystemEntries(Dir).Any()
                && !File.Exists(Path.Combine(Dir, Marker)))
                throw new Exception(Dir + " has files this installer didn't put there, so it won't touch it");

            string package = Path.Combine(Path.GetTempPath(), "renuxcord-rust-phoenix-" + Process.GetCurrentProcess().Id + ".distro");
            string staging = Dir + ".new";
            string old = Dir + ".old";
            try
            {
                Download(url, package, log, progress);
                log("Checking the download against its SHA-256...");
                Verify(package);
                Files.TryDeleteDir(staging);
                log("Unpacking Discord Phoenix...");
                Unpack(unpacker, package, staging);
                File.WriteAllText(Path.Combine(staging, Marker), PhoenixPin.Version + Environment.NewLine);
                Files.TryDeleteDir(old);
                if (Directory.Exists(Dir)) Directory.Move(Dir, old);
                Directory.Move(staging, Dir);
                Files.TryDeleteDir(old);
                log("Installed Discord Phoenix " + PhoenixPin.Version + " in " + Dir);
            }
            finally
            {
                Files.TryDelete(package);
                Files.TryDeleteDir(staging);
            }
        }

        static void Download(Uri url, string dest, Action<string> log, Action<int> progress)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "RenuxcordRUST-Setup";
            request.Timeout = 30000;
            request.ReadWriteTimeout = 60000;
            log(string.Format("Downloading Discord Phoenix {0} from Discord ({1:0} MB)...", PhoenixPin.Version, Megabytes));
            using (var response = (HttpWebResponse)request.GetResponse())
            using (Stream body = response.GetResponseStream())
            using (FileStream file = File.Create(dest))
            {
                var buffer = new byte[1 << 16];
                long done = 0;
                int shown = -1;
                int read;
                while ((read = body.Read(buffer, 0, buffer.Length)) > 0)
                {
                    done += read;
                    if (done > PhoenixPin.Size) throw new Exception("The Discord Phoenix download is bigger than the pinned package");
                    file.Write(buffer, 0, read);
                    int percent = (int)(done * 100 / PhoenixPin.Size);
                    if (percent == shown) continue;
                    shown = percent;
                    if (progress != null) progress(percent);
                    if (percent % 10 == 0) log(string.Format("  {0}% ({1:0} MB)", percent, done / 1048576.0));
                }
            }
        }

        static void Verify(string package)
        {
            if (new FileInfo(package).Length != PhoenixPin.Size)
                throw new Exception("The Discord Phoenix download was cut off, so it wasn't installed");
            using (SHA256 sha = SHA256.Create())
            using (FileStream file = File.OpenRead(package))
            {
                string hex = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").ToLowerInvariant();
                if (hex != PhoenixPin.Sha256.ToLowerInvariant())
                    throw new Exception("The Discord Phoenix download doesn't match its SHA-256, so it wasn't installed");
            }
        }

        // The package is a brotli-compressed tar, which .NET Framework can't read, so a Renuxcord RUST
        // launcher unpacks it with the same code its Discord updater uses.
        static void Unpack(string unpacker, string package, string to)
        {
            var start = new ProcessStartInfo(unpacker, "--unpack-discord \"" + package + "\" \"" + to + "\"");
            start.UseShellExecute = false;
            start.CreateNoWindow = true;
            start.RedirectStandardError = true;
            using (Process process = Process.Start(start))
            {
                string error = process.StandardError.ReadToEnd();
                process.WaitForExit();
                if (process.ExitCode != 0) throw new Exception("Unpacking Discord Phoenix failed: " + error.Trim());
            }
        }
    }

    // Renuxcord RUST as it is installed, which the Discord Phoenix installer starts and links through.
    static class Renuxcord
    {
        public static string Dir
        {
            get { return Path.Combine(Files.LocalAppData, "RenuxcordRUST"); }
        }

        public static string Launcher
        {
            get { return Path.Combine(Dir, "RenuxcordRUST.exe"); }
        }

        public static bool Installed
        {
            get { return File.Exists(Launcher); }
        }

        // launcher.conf in the runtime's home, which its settings write (crates/runtime-desktop/src/config.rs).
        public static string Conf
        {
            get { return Path.Combine(Path.Combine(Path.Combine(Files.LocalAppData, "DiscordPhoenix"), "renuxcord-rust"), "launcher.conf"); }
        }

        // Settings > Renuxcord RUST > "Route Discord's shortcuts and links here": the launcher points
        // Discord Phoenix's own shortcuts at itself on every start, and the runtime keeps Phoenix's
        // discord:// links and start-at-login entry on it.
        public static bool TakesOver(string conf)
        {
            try
            {
                return File.ReadAllLines(conf).Any(line => Key(line) == "take_over_discord" && line.Substring(line.IndexOf('=') + 1).Trim() == "true");
            }
            catch (Exception)
            {
                return false;
            }
        }

        // Turns that setting on, keeping every other line of `conf`, through a file moved into place so a
        // crash never leaves half of it.
        public static void TakeOver(string conf)
        {
            List<string> lines = File.Exists(conf)
                ? File.ReadAllLines(conf).Where(line => Key(line) != "take_over_discord").ToList()
                : new List<string>();
            lines.Add("take_over_discord=true");
            Directory.CreateDirectory(Path.GetDirectoryName(conf));
            string fresh = conf + ".setup";
            File.WriteAllText(fresh, string.Join("\n", lines) + "\n");
            Files.TryDelete(conf);
            File.Move(fresh, conf);
        }

        static string Key(string line)
        {
            int at = line.IndexOf('=');
            return at > 0 ? line.Substring(0, at).Trim() : null;
        }
    }

    static class Files
    {
        public static string LocalAppData
        {
            get { return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); }
        }

        public static string StartMenu
        {
            get { return Environment.GetFolderPath(Environment.SpecialFolder.Programs); }
        }

        public static string Desktop
        {
            get { return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory); }
        }

        public static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (Exception) { }
        }

        public static void TryDeleteDir(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, true); }
            catch (Exception) { }
        }

        public static long Size(string dir)
        {
            try { return new DirectoryInfo(dir).GetFiles("*", SearchOption.AllDirectories).Sum(f => f.Length); }
            catch (Exception) { return 0; }
        }

        // Adds `line` to %TEMP%\<name>, which keeps what each run did for a bug report.
        public static void AppendLog(string name, string line)
        {
            try
            {
                File.AppendAllText(Path.Combine(Path.GetTempPath(), name),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + line + Environment.NewLine);
            }
            catch (Exception) { }
        }

        // Writes the resource `name` that build.ps1 embedded to `dest`.
        public static void WriteResource(string name, string dest)
        {
            using (Stream source = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if (source == null) throw new Exception(name + " is missing from this installer");
                using (FileStream file = File.Create(dest))
                    source.CopyTo(file);
            }
        }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    class ShellLink
    {
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, IntPtr data, int flags);
        void GetIDList(out IntPtr idList);
        void SetIDList(IntPtr idList);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int max);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int max);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int max);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int show);
        void SetShowCmd(int show);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int max, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, int reserved);
        void Resolve(IntPtr window, int flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    static class Shortcut
    {
        // Shortcuts are made through the shell's COM objects, so this runs on an STA thread.
        public static void Make(string path, string target, string args, string workingDir, string description, string icon)
        {
            var link = (IShellLinkW)new ShellLink();
            try
            {
                link.SetPath(target);
                link.SetArguments(args);
                link.SetWorkingDirectory(workingDir);
                link.SetDescription(description);
                link.SetIconLocation(icon, 0);
                ((IPersistFile)link).Save(path, true);
            }
            finally
            {
                Marshal.ReleaseComObject(link);
            }
        }

        // Makes the shortcut in place of whatever was at `path` and reads it back. Windows' Start menu
        // can hold a shortcut open for a moment, so a busy file is tried again before this gives up.
        public static void MakeVerified(string path, string target, string args, string workingDir, string description, string icon)
        {
            Exception last = null;
            for (int attempt = 0; attempt < 5; attempt++)
            {
                if (attempt > 0) Thread.Sleep(400);
                try
                {
                    if (File.Exists(path)) File.Delete(path);
                    Make(path, target, args, workingDir, description, icon);
                    string made = Target(path);
                    if (made != null && string.Equals(made, target, StringComparison.OrdinalIgnoreCase)) return;
                    last = new Exception("it starts " + (string.IsNullOrEmpty(made) ? "nothing" : made));
                }
                catch (Exception ex)
                {
                    last = ex;
                }
            }
            throw new Exception("Couldn't write the shortcut " + path + " (" + last.Message + ")");
        }

        // What the shortcut at `path` starts, or null when it can't be read.
        public static string Target(string path)
        {
            if (!File.Exists(path)) return null;
            var link = (IShellLinkW)new ShellLink();
            try
            {
                ((IPersistFile)link).Load(path, 0);
                var target = new StringBuilder(1024);
                link.GetPath(target, target.Capacity, IntPtr.Zero, 0);
                return target.ToString();
            }
            catch (Exception)
            {
                return null;
            }
            finally
            {
                Marshal.ReleaseComObject(link);
            }
        }

        // The folders crates/inject/src/shortcuts.rs reads: the Start menu, the Desktop and the taskbar's pins.
        public static List<string> Folders()
        {
            return new List<string>
            {
                Files.StartMenu,
                Files.Desktop,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar")
            };
        }

        static List<string> In(IEnumerable<string> folders)
        {
            var links = new List<string>();
            foreach (string folder in folders)
            {
                try { links.AddRange(Directory.GetFiles(folder, "*.lnk")); }
                catch (Exception) { }
            }
            return links;
        }

        // Points every shortcut in `folders` whose path and target `matches` at `target`, keeping the icon
        // it showed, like crates/inject/src/shortcuts.rs's `retarget`. Returns how many it changed.
        public static int Retarget(IEnumerable<string> folders, Func<string, string, bool> matches, string target)
        {
            int changed = 0;
            foreach (string path in In(folders))
            {
                var link = (IShellLinkW)new ShellLink();
                try
                {
                    var file = (IPersistFile)link;
                    // STGM_READWRITE, so it saves back to the same file.
                    file.Load(path, 2);
                    var current = new StringBuilder(1024);
                    link.GetPath(current, current.Capacity, IntPtr.Zero, 0);
                    if (!matches(path, current.ToString())) continue;
                    var icon = new StringBuilder(1024);
                    int index;
                    link.GetIconLocation(icon, icon.Capacity, out index);
                    link.SetPath(target);
                    // Without an icon of its own a shortcut shows its target's.
                    if (icon.Length == 0) link.SetIconLocation(current.ToString(), 0);
                    file.Save(null, true);
                    changed++;
                }
                catch (Exception) { }
                finally
                {
                    Marshal.ReleaseComObject(link);
                }
            }
            return changed;
        }

        // Deletes every shortcut in `folders` whose path and target `matches`. Returns how many it removed.
        public static int Remove(IEnumerable<string> folders, Func<string, string, bool> matches)
        {
            int removed = 0;
            foreach (string path in In(folders))
            {
                string target = Target(path);
                if (target == null || !matches(path, target)) continue;
                try
                {
                    File.Delete(path);
                    removed++;
                }
                catch (Exception) { }
            }
            return removed;
        }

        // Whether the shortcut at `path` starts something inside `dir`, so a same-named shortcut
        // someone else made is never removed.
        public static bool PointsInto(string path, string dir)
        {
            if (!File.Exists(path)) return false;
            var link = (IShellLinkW)new ShellLink();
            try
            {
                ((IPersistFile)link).Load(path, 0);
                var target = new StringBuilder(1024);
                link.GetPath(target, target.Capacity, IntPtr.Zero, 0);
                return target.ToString().StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                Marshal.ReleaseComObject(link);
            }
        }
    }

    static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(12, 12, 13);
        public static readonly Color Surface = Color.FromArgb(23, 23, 26);
        public static readonly Color Accent = Color.FromArgb(255, 90, 44);
        public static readonly Color Ink = Color.FromArgb(12, 12, 13);
        public static readonly Color Text1 = Color.FromArgb(242, 240, 235);
        public static readonly Color Muted = Color.FromArgb(154, 151, 143);

        public static Label Caption(string text, Point location)
        {
            return new Label { Text = text, ForeColor = Muted, AutoSize = true, Location = location, Font = new Font("Segoe UI Semibold", 8.5f) };
        }

        public static Button MakeButton(string text, Color bg, Point location, int width)
        {
            var b = new Button
            {
                Text = text,
                Location = location,
                Size = new Size(width, 40),
                FlatStyle = FlatStyle.Flat,
                BackColor = bg,
                ForeColor = Color.White,
                Cursor = Cursors.Hand,
                Font = new Font("Segoe UI Semibold", 10f)
            };
            b.FlatAppearance.BorderSize = 0;
            return b;
        }

        // Renuxcord's orange R, then `title` with `accent` after it in orange, `subtitle` under them, and
        // a line along the bottom.
        public static void PaintHeader(Graphics g, int width, string title, string accent, string subtitle)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            using (var brush = new SolidBrush(Bg))
                g.FillRectangle(brush, 0, 0, width, 112);
            using (var line = new Pen(Color.FromArgb(44, 44, 49)))
                g.DrawLine(line, 28, 111, width - 28, 111);

            var logo = new Rectangle(28, 26, 60, 60);
            using (GraphicsPath path = RoundedRect(logo, 16))
            using (var brush = new SolidBrush(Accent))
                g.FillPath(brush, path);
            using (var f = new Font("Segoe UI Black", 26f, FontStyle.Bold))
            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (var ink = new SolidBrush(Ink))
                g.DrawString("R", f, ink, logo, fmt);

            using (var f = new Font("Segoe UI Semibold", 24f))
            using (var text = new SolidBrush(Text1))
            using (var orange = new SolidBrush(Accent))
            {
                g.DrawString(title, f, text, 100, 22);
                float titleWidth = g.MeasureString(title, f).Width;
                g.DrawString(accent, f, orange, 100 + titleWidth - 8, 22);
            }
            using (var f = new Font("Segoe UI", 10f))
            using (var muted = new SolidBrush(Muted))
                g.DrawString(subtitle, f, muted, 104, 66);
        }

        public static GraphicsPath RoundedRect(Rectangle r, int radius)
        {
            var path = new GraphicsPath();
            int d = radius * 2;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
