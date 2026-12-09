/*
 * Renuxcord RUST, the Renuxcord mod for Discord Phoenix
 * SPDX-License-Identifier: EUPL-1.2
 */

// Windows installer for Renuxcord RUST. C# 5 / .NET Framework 4.x so it builds with the csc.exe that
// ships with Windows. The launcher and phoenix.dll it installs are embedded when it is built, so it
// installs offline and never downloads anything. Build: installer/build.ps1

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
using Microsoft.Win32;

[assembly: AssemblyTitle("Renuxcord RUST Setup")]
[assembly: AssemblyProduct("Renuxcord RUST")]
[assembly: AssemblyCompany("Renuxcord")]
[assembly: AssemblyDescription("Installs Renuxcord RUST, a client mod for Discord Phoenix")]
[assembly: AssemblyCopyright("EUPL-1.2")]
[assembly: AssemblyVersion("RENUXCORD_RUST_VERSION_NUMBER")]
[assembly: AssemblyFileVersion("RENUXCORD_RUST_VERSION_NUMBER")]
[assembly: AssemblyInformationalVersion("RENUXCORD_RUST_VERSION")]

namespace RenuxcordRust.Installer
{
    static class Config
    {
        // build.ps1 swaps these
        public const string Version = "RENUXCORD_RUST_VERSION";
        public const string Repo = "RENUXCORD_RUST_REPO";

        public const string Name = "Renuxcord RUST";
        public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\RenuxcordRUST";

        // The Discord Phoenix build this release is tested with (web/discord.json), straight from
        // Discord's own download servers. build.ps1 swaps these too.
        public const string PhoenixVersion = "PHOENIX_VERSION";
        public const string PhoenixUrl = "PHOENIX_URL";
        public const string PhoenixSha256 = "PHOENIX_SHA256";
        public const long PhoenixSize = PHOENIX_SIZE;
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

    static class Core
    {
        static readonly string[] Clients = { "Discord.exe", "DiscordDevelopment.exe", "DiscordCanary.exe", "DiscordPTB.exe" };

        public static string LocalAppData
        {
            get { return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); }
        }

        // The launcher, the runtime and `RenuxcordRUST.exe --uninstall` all look here.
        public static string InstallDir
        {
            get { return Path.Combine(LocalAppData, "RenuxcordRUST"); }
        }

        public static string Launcher
        {
            get { return Path.Combine(InstallDir, "RenuxcordRUST.exe"); }
        }

        public static string Loader
        {
            get { return Path.Combine(InstallDir, "phoenix.dll"); }
        }

        public static string IconPath
        {
            get { return Path.Combine(InstallDir, "renuxcord-rust.ico"); }
        }

        public static bool IsInstalled
        {
            get { return File.Exists(Launcher) && File.Exists(Loader); }
        }

        public static string InstalledVersion()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(Config.UninstallKey))
                return key == null ? null : key.GetValue("DisplayVersion") as string;
        }

        // Same test as crates/inject/src/discord.rs: Phoenix keeps discord_media.exe or
        // discord-packaging.json beside its executable, and only Electron Discord has Update.exe.
        static bool IsPhoenix(string app)
        {
            if (!Directory.Exists(app)) return false;
            bool marked = File.Exists(Path.Combine(app, "discord_media.exe"))
                || File.Exists(Path.Combine(app, "discord-packaging.json"));
            if (!marked || File.Exists(Path.Combine(app, "Update.exe"))) return false;
            return Clients.Any(name => File.Exists(Path.Combine(app, name))) || PackagedClient(app) != null;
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

        public static List<string> PhoenixInstalls()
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
            consider(Path.Combine(LocalAppData, "DiscordPhoenix"));
            foreach (string root in new[] { LocalAppData, Path.Combine(LocalAppData, "Programs") })
            {
                string[] dirs;
                try { dirs = Directory.GetDirectories(root); }
                catch (Exception) { continue; }
                foreach (string dir in dirs) consider(dir);
            }
            return found;
        }

        // Where this installer puts Discord Phoenix. The launcher finds installs under
        // %LOCALAPPDATA%\Programs by itself.
        public static string PhoenixDir
        {
            get { return Path.Combine(Path.Combine(LocalAppData, "Programs"), "Discord Phoenix"); }
        }

        const string PhoenixMarker = ".install-discord";

        public static double PhoenixMegabytes
        {
            get { return Config.PhoenixSize / 1048576.0; }
        }

        public static void Install(bool desktop, bool phoenix, Action<string> log, Action<int> progress)
        {
            RemoveOlderInstall(log);
            Directory.CreateDirectory(InstallDir);
            log("Installing to " + InstallDir);
            WriteResource("RenuxcordRUST.exe", Launcher, log);
            WriteResource("phoenix.dll", Loader, log);
            WriteResource("renuxcord-rust.ico", IconPath, log);
            // Unpacking goes through the launcher just written, so this comes after it.
            if (phoenix) InstallPhoenix(log, progress);
            // An older install may have left a loader version file, which nothing reads now.
            TryDelete(Path.Combine(InstallDir, "version.txt"));
            RemoveUninstallerCopies();
            Shortcuts(desktop, log);
            Register(log);
        }

        // Downloads the pinned Discord Phoenix package from Discord's servers, checks its size and
        // SHA-256, and unpacks it into PhoenixDir. A folder this installer didn't make is left alone.
        static void InstallPhoenix(Action<string> log, Action<int> progress)
        {
            var url = new Uri(Config.PhoenixUrl);
            if (url.Scheme != Uri.UriSchemeHttps || !url.Host.EndsWith(".dl2.discordapp.net", StringComparison.OrdinalIgnoreCase))
                throw new Exception("The Discord Phoenix download isn't on Discord's servers (" + url.Host + ")");
            if (Directory.Exists(PhoenixDir)
                && Directory.EnumerateFileSystemEntries(PhoenixDir).Any()
                && !File.Exists(Path.Combine(PhoenixDir, PhoenixMarker)))
                throw new Exception(PhoenixDir + " has files this installer didn't put there, so it won't touch it");

            string package = Path.Combine(Path.GetTempPath(), "renuxcord-rust-phoenix-" + Process.GetCurrentProcess().Id + ".distro");
            string staging = PhoenixDir + ".new";
            string old = PhoenixDir + ".old";
            try
            {
                Download(url, package, log, progress);
                log("Checking the download against its SHA-256...");
                Verify(package);
                TryDeleteDir(staging);
                log("Unpacking Discord Phoenix...");
                Unpack(package, staging);
                File.WriteAllText(Path.Combine(staging, PhoenixMarker), Config.PhoenixVersion + Environment.NewLine);
                TryDeleteDir(old);
                if (Directory.Exists(PhoenixDir)) Directory.Move(PhoenixDir, old);
                Directory.Move(staging, PhoenixDir);
                TryDeleteDir(old);
                log("Installed Discord Phoenix " + Config.PhoenixVersion + " in " + PhoenixDir);
            }
            finally
            {
                TryDelete(package);
                TryDeleteDir(staging);
            }
        }

        static void Download(Uri url, string dest, Action<string> log, Action<int> progress)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "RenuxcordRUST-Setup";
            request.Timeout = 30000;
            request.ReadWriteTimeout = 60000;
            log(string.Format("Downloading Discord Phoenix {0} from Discord ({1:0} MB)...", Config.PhoenixVersion, PhoenixMegabytes));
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
                    if (done > Config.PhoenixSize) throw new Exception("The Discord Phoenix download is bigger than the pinned package");
                    file.Write(buffer, 0, read);
                    int percent = (int)(done * 100 / Config.PhoenixSize);
                    if (percent == shown) continue;
                    shown = percent;
                    if (progress != null) progress(percent);
                    if (percent % 10 == 0) log(string.Format("  {0}% ({1:0} MB)", percent, done / 1048576.0));
                }
            }
        }

        static void Verify(string package)
        {
            if (new FileInfo(package).Length != Config.PhoenixSize)
                throw new Exception("The Discord Phoenix download was cut off, so it wasn't installed");
            using (SHA256 sha = SHA256.Create())
            using (FileStream file = File.OpenRead(package))
            {
                string hex = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").ToLowerInvariant();
                if (hex != Config.PhoenixSha256.ToLowerInvariant())
                    throw new Exception("The Discord Phoenix download doesn't match its SHA-256, so it wasn't installed");
            }
        }

        // The package is a brotli-compressed tar, which .NET Framework can't read, so the launcher
        // unpacks it with the same code its Discord updater uses.
        static void Unpack(string package, string to)
        {
            var start = new ProcessStartInfo(Launcher, "--unpack-discord \"" + package + "\" \"" + to + "\"");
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

        // A version that used another folder name, which its uninstall entry records, is removed first,
        // with its start-at-login entry, so its launcher doesn't linger. Only a folder directly in
        // %LOCALAPPDATA% holding a phoenix.dll counts, so a bad entry can't point this anywhere else.
        static void RemoveOlderInstall(Action<string> log)
        {
            string location;
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(Config.UninstallKey))
                location = key == null ? null : key.GetValue("InstallLocation") as string;
            if (string.IsNullOrEmpty(location)) return;
            string dir;
            try { dir = Path.GetFullPath(location).TrimEnd(Path.DirectorySeparatorChar); }
            catch (Exception) { return; }
            if (string.Equals(dir, InstallDir, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetDirectoryName(dir), LocalAppData.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
                || !File.Exists(Path.Combine(dir, "phoenix.dll")))
                return;
            log("Removing the older version in " + dir);
            using (RegistryKey run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
            {
                if (run != null)
                {
                    foreach (string name in run.GetValueNames())
                    {
                        string command = run.GetValue(name) as string;
                        if (command != null && command.IndexOf(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) >= 0)
                            run.DeleteValue(name, false);
                    }
                }
            }
            TryDeleteDir(dir);
        }

        static void TryDeleteDir(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, true); }
            catch (Exception) { }
        }

        static void WriteResource(string name, string dest, Action<string> log)
        {
            using (Stream source = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if (source == null) throw new Exception(name + " is missing from this installer");
                string fresh = dest + ".new";
                using (FileStream file = File.Create(fresh))
                    source.CopyTo(file);
                Replace(dest, fresh);
            }
            log("Wrote " + Path.GetFileName(dest));
        }

        // A running launcher, or a phoenix.dll a running Discord has loaded, can be renamed but not
        // overwritten, so the old copy moves aside. The launcher removes it on a later start.
        static void Replace(string dest, string fresh)
        {
            if (File.Exists(dest))
            {
                try { File.Delete(dest); }
                catch (IOException) { MoveAside(dest); }
                catch (UnauthorizedAccessException) { MoveAside(dest); }
            }
            File.Move(fresh, dest);
        }

        static void MoveAside(string path)
        {
            string old = path + ".old";
            int n = 2;
            while (File.Exists(old))
            {
                try { File.Delete(old); }
                catch (Exception) { old = path + ".old" + n++; }
            }
            File.Move(path, old);
        }

        static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (Exception) { }
        }

        static string StartMenu
        {
            get { return Environment.GetFolderPath(Environment.SpecialFolder.Programs); }
        }

        static string Desktop
        {
            get { return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory); }
        }

        // The same names crates/inject/src/shortcuts.rs uses, so `--uninstall` removes them.
        static void Shortcuts(bool desktop, Action<string> log)
        {
            foreach (string legacy in new[] { "Renux Rust Discord" })
            {
                TryDelete(Path.Combine(StartMenu, legacy + ".lnk"));
                TryDelete(Path.Combine(StartMenu, legacy + " (access gate only).lnk"));
                TryDelete(Path.Combine(Desktop, legacy + ".lnk"));
            }
            MakeShortcut(Path.Combine(StartMenu, Config.Name + ".lnk"), "", "Discord with " + Config.Name);
            MakeShortcut(
                Path.Combine(StartMenu, Config.Name + " (access gate only).lnk"),
                "--no-runtime",
                "Discord past the access gate, without plugins");
            string onDesktop = Path.Combine(Desktop, Config.Name + ".lnk");
            if (desktop) MakeShortcut(onDesktop, "", "Discord with " + Config.Name);
            else TryDelete(onDesktop);
            log(desktop ? "Added Start menu and desktop shortcuts" : "Added Start menu shortcuts");
        }

        static void MakeShortcut(string path, string args, string description)
        {
            var link = (IShellLinkW)new ShellLink();
            try
            {
                link.SetPath(Launcher);
                link.SetArguments(args);
                link.SetWorkingDirectory(InstallDir);
                link.SetDescription(description);
                link.SetIconLocation(IconPath, 0);
                ((IPersistFile)link).Save(path, true);
            }
            finally
            {
                Marshal.ReleaseComObject(link);
            }
        }

        static void Register(Action<string> log)
        {
            long bytes = new DirectoryInfo(InstallDir).GetFiles().Sum(f => f.Length);
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(Config.UninstallKey))
            {
                key.SetValue("DisplayName", Config.Name);
                key.SetValue("DisplayVersion", Config.Version);
                key.SetValue("Publisher", "Renuxcord");
                key.SetValue("DisplayIcon", IconPath);
                key.SetValue("InstallLocation", InstallDir);
                key.SetValue("UninstallString", "\"" + Launcher + "\" --uninstall");
                key.SetValue("QuietUninstallString", "\"" + Launcher + "\" --uninstall --quiet");
                key.SetValue("URLInfoAbout", "https://github.com/" + Config.Repo);
                key.SetValue("HelpLink", "https://github.com/" + Config.Repo);
                key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                key.SetValue("EstimatedSize", (int)(bytes / 1024), RegistryValueKind.DWord);
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
            log("Added " + Config.Name + " to Apps & features");
        }

        public static void Start(Action<string> log)
        {
            log("Starting Discord with " + Config.Name + "...");
            var start = new ProcessStartInfo(Launcher);
            start.UseShellExecute = false;
            start.WorkingDirectory = InstallDir;
            Process.Start(start);
        }

        // The launcher's own --uninstall removes the shortcuts, the Apps & features entry and the folder,
        // and puts back any Discord shortcut it had taken over. --quiet leaves reporting to this installer.
        public static bool Uninstall(Action<string> log)
        {
            if (!File.Exists(Launcher)) throw new Exception(Config.Name + " isn't installed");
            log("Running the uninstaller...");
            var start = new ProcessStartInfo(Launcher, "--uninstall --quiet");
            start.UseShellExecute = false;
            Process.Start(start).WaitForExit();
            for (int i = 0; i < 120 && Directory.Exists(InstallDir); i++) Thread.Sleep(500);
            bool removed = !Directory.Exists(InstallDir);
            // Let the copy the launcher hands over to finish, then remove it too.
            Thread.Sleep(1000);
            RemoveUninstallerCopies();
            return removed;
        }

        // The launcher can't delete its own running file, so --uninstall runs from a copy in %TEMP%,
        // which can't delete itself either. Whatever copies are left get removed here.
        public static void RemoveUninstallerCopies()
        {
            try
            {
                foreach (string copy in Directory.GetFiles(Path.GetTempPath(), "renuxcord-rust-uninstall-*.exe"))
                    TryDelete(copy);
            }
            catch (Exception) { }
        }
    }

    class MainForm : Form
    {
        static readonly Color Bg = Color.FromArgb(12, 12, 13);
        static readonly Color Surface = Color.FromArgb(23, 23, 26);
        static readonly Color Accent = Color.FromArgb(255, 90, 44);
        static readonly Color Ink = Color.FromArgb(12, 12, 13);
        static readonly Color Text1 = Color.FromArgb(242, 240, 235);
        static readonly Color Muted = Color.FromArgb(154, 151, 143);

        readonly Label phoenixLabel;
        readonly Label installedLabel;
        readonly CheckBox phoenixBox;
        readonly CheckBox desktopBox;
        readonly CheckBox startBox;
        readonly Button installButton;
        readonly Button uninstallButton;
        readonly Button folderButton;
        readonly TextBox logBox;
        readonly ProgressBar bar;

        public MainForm()
        {
            Text = Config.Name + " Setup";
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96F, 96F);
            ClientSize = new Size(640, 590);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            BackColor = Bg;
            ForeColor = Text1;
            Font = new Font("Segoe UI", 10f);
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

            var header = new Panel { Location = new Point(0, 0), Size = new Size(640, 112) };
            header.Paint += PaintHeader;

            var phoenixTitle = Caption("DISCORD PHOENIX", new Point(28, 128));
            phoenixLabel = new Label { AutoSize = true, Location = new Point(28, 148), ForeColor = Text1, MaximumSize = new Size(584, 0) };
            var installedTitle = Caption("RENUXCORD RUST", new Point(28, 180));
            installedLabel = new Label { AutoSize = true, Location = new Point(28, 200), ForeColor = Text1 };

            phoenixBox = new CheckBox
            {
                Text = string.Format("Install Discord Phoenix {0} too (a {1:0} MB download from Discord)", Config.PhoenixVersion, Core.PhoenixMegabytes),
                Checked = true,
                AutoSize = true,
                Location = new Point(28, 232),
                ForeColor = Text1
            };
            desktopBox = new CheckBox { Text = "Desktop shortcut", Checked = true, AutoSize = true, Location = new Point(28, 260), ForeColor = Text1 };
            startBox = new CheckBox { Text = "Start Discord with Renuxcord RUST when done", Checked = true, AutoSize = true, Location = new Point(200, 260), ForeColor = Text1 };

            installButton = MakeButton("Install", Accent, new Point(28, 296), 190);
            installButton.ForeColor = Ink;
            uninstallButton = MakeButton("Uninstall", Surface, new Point(228, 296), 150);
            folderButton = MakeButton("Open install folder", Surface, new Point(388, 296), 224);

            bar = new ProgressBar { Style = ProgressBarStyle.Marquee, Location = new Point(28, 348), Size = new Size(584, 4), Visible = false };
            logBox = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Location = new Point(28, 360),
                Size = new Size(584, 178),
                BackColor = Surface,
                ForeColor = Text1,
                BorderStyle = BorderStyle.None,
                Font = new Font("Consolas", 9.5f)
            };
            var footer = new LinkLabel
            {
                Text = "Free and open source (EUPL-1.2). github.com/" + Config.Repo,
                AutoSize = true,
                Location = new Point(28, 556),
                Font = new Font("Segoe UI", 8.5f),
                ForeColor = Muted,
                LinkColor = Accent,
                ActiveLinkColor = Text1
            };
            footer.LinkArea = new LinkArea(footer.Text.IndexOf("github.com", StringComparison.Ordinal), ("github.com/" + Config.Repo).Length);
            footer.LinkClicked += delegate { Process.Start("https://github.com/" + Config.Repo); };

            Controls.AddRange(new Control[]
            {
                header, phoenixTitle, phoenixLabel, installedTitle, installedLabel, phoenixBox, desktopBox, startBox,
                installButton, uninstallButton, folderButton, bar, logBox, footer
            });

            phoenixBox.CheckedChanged += delegate { RefreshStatus(); };
            installButton.Click += delegate { Run(true); };
            uninstallButton.Click += delegate { Run(false); };
            folderButton.Click += delegate
            {
                if (Directory.Exists(Core.InstallDir)) Process.Start("explorer.exe", Core.InstallDir);
            };

            RefreshStatus();
            Log("Ready to install " + Config.Name + " " + Config.Version + ". Everything it installs is inside this setup, except Discord Phoenix, which comes from Discord's own servers and is checked against its SHA-256.");
        }

        static Label Caption(string text, Point location)
        {
            return new Label { Text = text, ForeColor = Muted, AutoSize = true, Location = location, Font = new Font("Segoe UI Semibold", 8.5f) };
        }

        void PaintHeader(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            using (var brush = new SolidBrush(Bg))
                g.FillRectangle(brush, 0, 0, 640, 112);
            using (var line = new Pen(Color.FromArgb(44, 44, 49)))
                g.DrawLine(line, 28, 111, 612, 111);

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
            using (var accent = new SolidBrush(Accent))
            {
                g.DrawString("Renuxcord", f, text, 100, 22);
                float width = g.MeasureString("Renuxcord", f).Width;
                g.DrawString("RUST", f, accent, 100 + width - 8, 22);
            }
            using (var f = new Font("Segoe UI", 10f))
            using (var muted = new SolidBrush(Muted))
                g.DrawString("Plugins and fixes for Discord Phoenix, Discord's new native app", f, muted, 104, 66);
        }

        static GraphicsPath RoundedRect(Rectangle r, int radius)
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

        static Button MakeButton(string text, Color bg, Point location, int width)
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

        void RefreshStatus()
        {
            List<string> installs = Core.PhoenixInstalls();
            bool found = installs.Count > 0;
            phoenixLabel.Text = found
                ? "Found at " + string.Join(", ", installs)
                : "Not installed yet. Renuxcord RUST runs on Discord Phoenix, not on regular Discord.";
            phoenixLabel.ForeColor = found ? Text1 : Accent;
            phoenixBox.Visible = !found;
            bool willHavePhoenix = found || phoenixBox.Checked;

            string version = Core.InstalledVersion();
            installedLabel.Text = Core.IsInstalled
                ? "Installed" + (version != null ? ", version " + version : "") + " in " + Core.InstallDir
                : "Not installed";
            installButton.Text = Core.IsInstalled ? "Update / Repair" : "Install";
            uninstallButton.Enabled = Core.IsInstalled;
            folderButton.Enabled = Directory.Exists(Core.InstallDir);
            startBox.Enabled = willHavePhoenix;
            if (!willHavePhoenix) startBox.Checked = false;
        }

        void Log(string line)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action<string>(Log), line);
                return;
            }
            logBox.AppendText(line + Environment.NewLine);
        }

        void ShowProgress(int percent)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action<int>(ShowProgress), percent);
                return;
            }
            bar.Style = ProgressBarStyle.Continuous;
            bar.Value = Math.Max(0, Math.Min(100, percent));
        }

        void SetBusy(bool busy)
        {
            installButton.Enabled = !busy;
            uninstallButton.Enabled = !busy && Core.IsInstalled;
            desktopBox.Enabled = !busy;
            phoenixBox.Enabled = !busy;
            bar.Style = ProgressBarStyle.Marquee;
            bar.Visible = busy;
        }

        void Run(bool install)
        {
            bool desktop = desktopBox.Checked;
            bool phoenix = phoenixBox.Visible && phoenixBox.Checked;
            bool start = startBox.Checked && startBox.Enabled;
            SetBusy(true);

            var worker = new Thread(delegate ()
            {
                try
                {
                    if (install)
                    {
                        Core.Install(desktop, phoenix, Log, ShowProgress);
                        Log("Done. " + Config.Name + " " + Config.Version + " is installed.");
                        if (start) Core.Start(Log);
                        else Log("Start it from the \"" + Config.Name + "\" shortcut.");
                    }
                    else
                    {
                        Log(Core.Uninstall(Log)
                            ? "Done. " + Config.Name + " is uninstalled. Discord itself was not changed."
                            : "Some files are still in use. Quit Discord, then delete " + Core.InstallDir + ".");
                    }
                }
                catch (Exception ex)
                {
                    Log("Error: " + ex.Message);
                }
                finally
                {
                    BeginInvoke(new Action(delegate
                    {
                        SetBusy(false);
                        RefreshStatus();
                    }));
                }
            });
            // The shortcuts are made through the shell's COM objects, which want an STA thread.
            worker.SetApartmentState(ApartmentState.STA);
            worker.IsBackground = true;
            worker.Start();
        }
    }

    static class Program
    {
        [DllImport("kernel32.dll")]
        static extern bool AttachConsole(int processId);

        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Contains("--install") || args.Contains("--uninstall") || args.Contains("--status"))
                return RunCli(args);

            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
            return 0;
        }

        // --install [--with-discord] [--no-desktop] [--start] | --uninstall | --status
        static int RunCli(string[] args)
        {
            AttachConsole(-1);
            Action<string> log = Console.WriteLine;
            Console.WriteLine();

            try
            {
                if (args.Contains("--status"))
                {
                    List<string> installs = Core.PhoenixInstalls();
                    log("Discord Phoenix: " + (installs.Count == 0 ? "not found" : string.Join(", ", installs)));
                    log(Config.Name + ": " + (Core.IsInstalled ? "installed, version " + Core.InstalledVersion() : "not installed"));
                }
                else if (args.Contains("--install"))
                {
                    bool phoenix = args.Contains("--with-discord") && Core.PhoenixInstalls().Count == 0;
                    Core.Install(!args.Contains("--no-desktop"), phoenix, log, null);
                    log(Config.Name + " " + Config.Version + " installed.");
                    if (args.Contains("--start")) Core.Start(log);
                }
                else
                {
                    if (!Core.Uninstall(log)) throw new Exception("Some files are still in use. Quit Discord and try again.");
                    log(Config.Name + " removed.");
                }
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Error: " + ex.Message);
                return 1;
            }
        }
    }
}
