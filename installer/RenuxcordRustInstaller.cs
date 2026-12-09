/*
 * Renuxcord RUST, the Renuxcord mod for Discord Phoenix
 * SPDX-License-Identifier: EUPL-1.2
 */

// Windows installer for Renuxcord RUST. C# 5 / .NET Framework 4.x so it builds with the csc.exe that
// ships with Windows. The launcher and phoenix.dll it installs are embedded when it is built, and the
// only download is Discord Phoenix, when asked for (Common.cs). Build: installer/build.ps1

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
        // Starts Discord past the access gate without plugins. "(access gate only)" before, which read
        // like the normal way in.
        public const string TroubleshootingName = "Renuxcord RUST (troubleshooting, no plugins)";
        public const string LogFile = "RenuxcordRUST-Setup.log";
        public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\RenuxcordRUST";
    }

    static class Core
    {
        // The launcher, the runtime and `RenuxcordRUST.exe --uninstall` all look here.
        public static string InstallDir
        {
            get { return Path.Combine(Files.LocalAppData, "RenuxcordRUST"); }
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

        public static void Install(bool desktop, bool phoenix, bool takeOver, Action<string> log, Action<int> progress)
        {
            log("Renuxcord RUST " + Config.Version + " setup, from " + Application.ExecutablePath);
            RemoveOlderInstall(log);
            Directory.CreateDirectory(InstallDir);
            log("Installing to " + InstallDir);
            WriteResource("RenuxcordRUST.exe", Launcher, log);
            WriteResource("phoenix.dll", Loader, log);
            WriteResource("renuxcord-rust.ico", IconPath, log);
            // Unpacking goes through the launcher just written, so this comes after it.
            if (phoenix) Phoenix.Install(log, progress, Launcher);
            // An older install may have left a loader version file, which nothing reads now.
            Files.TryDelete(Path.Combine(InstallDir, "version.txt"));
            RemoveUninstallerCopies();
            Shortcuts(desktop, log);
            if (takeOver) RouteDiscordShortcuts(log);
            Register(log);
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
                || !string.Equals(Path.GetDirectoryName(dir), Files.LocalAppData.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
                || !File.Exists(Path.Combine(dir, "phoenix.dll")))
                return;
            log("Removing the older version in " + dir);
            // Shortcuts that start it would start the old version, and keep Windows reading its files.
            int stale = Shortcut.Remove(Shortcut.Folders(), (path, target) =>
                target.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
            if (stale > 0) log("Removed " + stale + " shortcut(s) that started it");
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
            string error = null;
            for (int attempt = 0; attempt < 5 && Directory.Exists(dir); attempt++)
            {
                if (attempt > 0) Thread.Sleep(500);
                try { Directory.Delete(dir, true); }
                catch (Exception ex) { error = ex.Message; }
            }
            if (Directory.Exists(dir)) log("Couldn't remove " + dir + " (" + error + "). Quit Discord, then delete that folder.");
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

        // The same names crates/inject/src/shortcuts.rs uses, so `--uninstall` removes them. Each is
        // written in place of what was there and read back, so none keeps starting an older launcher.
        static void Shortcuts(bool desktop, Action<string> log)
        {
            foreach (string legacy in new[] { "Renux Rust Discord", "Renux Rust Discord (access gate only)", "Renuxcord RUST (access gate only)" })
                Files.TryDelete(Path.Combine(Files.StartMenu, legacy + ".lnk"));
            Files.TryDelete(Path.Combine(Files.Desktop, "Renux Rust Discord.lnk"));
            MakeShortcut(Path.Combine(Files.StartMenu, Config.Name + ".lnk"), "", "Discord with " + Config.Name);
            MakeShortcut(
                Path.Combine(Files.StartMenu, Config.TroubleshootingName + ".lnk"),
                "--no-runtime",
                "Discord past the access gate, without plugins, for troubleshooting");
            string onDesktop = Path.Combine(Files.Desktop, Config.Name + ".lnk");
            if (desktop) MakeShortcut(onDesktop, "", "Discord with " + Config.Name);
            else Files.TryDelete(onDesktop);
            log(desktop ? "Added Start menu and desktop shortcuts" : "Added Start menu shortcuts");
        }


        static void MakeShortcut(string path, string args, string description)
        {
            Shortcut.MakeVerified(path, Launcher, args, InstallDir, description, IconPath);
        }

        // Turns on "Route Discord's shortcuts and links here" and points Discord Phoenix's own shortcuts at
        // the launcher now, so they start it with Renuxcord RUST before Discord ever runs. The launcher
        // keeps them routed on every start and points them back when it uninstalls. Only the install the
        // launcher starts counts, so with several this waits for the launcher's pick.
        static void RouteDiscordShortcuts(Action<string> log)
        {
            Renuxcord.TakeOver(Renuxcord.Conf);
            List<string> installs = Phoenix.Installs();
            string app = SavedApp() ?? (installs.Count == 1 ? installs[0] : null);
            int routed = app == null ? 0 : Shortcut.Retarget(Shortcut.Folders(), (path, target) =>
                !IsOurs(path) && Phoenix.IsClient(app, target), Launcher);
            log(routed > 0
                ? "Discord Phoenix's own shortcuts now open Renuxcord RUST (" + routed + ")"
                : "Discord Phoenix's own shortcuts will open Renuxcord RUST");
        }

        // discord.txt, the Discord install the launcher starts, while it still holds Phoenix.
        static string SavedApp()
        {
            try
            {
                string app = File.ReadAllText(Path.Combine(InstallDir, "discord.txt")).Trim();
                return Phoenix.IsPhoenix(app) ? app : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        static bool IsOurs(string path)
        {
            string name = Path.GetFileName(path);
            return name.StartsWith("Renuxcord RUST", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("Renux Rust Discord", StringComparison.OrdinalIgnoreCase);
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
                    Files.TryDelete(copy);
            }
            catch (Exception) { }
        }
    }

    class MainForm : Form
    {
        static readonly Color Bg = Theme.Bg;
        static readonly Color Surface = Theme.Surface;
        static readonly Color Accent = Theme.Accent;
        static readonly Color Ink = Theme.Ink;
        static readonly Color Text1 = Theme.Text1;
        static readonly Color Muted = Theme.Muted;

        readonly Label phoenixLabel;
        readonly Label installedLabel;
        readonly CheckBox phoenixBox;
        readonly CheckBox desktopBox;
        readonly CheckBox startBox;
        readonly CheckBox routeBox;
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
            ClientSize = new Size(640, 618);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            BackColor = Bg;
            ForeColor = Text1;
            Font = new Font("Segoe UI", 10f);
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

            var header = new Panel { Location = new Point(0, 0), Size = new Size(640, 112) };
            header.Paint += PaintHeader;

            var phoenixTitle = Theme.Caption("DISCORD PHOENIX", new Point(28, 128));
            phoenixLabel = new Label { AutoSize = true, Location = new Point(28, 148), ForeColor = Text1, MaximumSize = new Size(584, 0) };
            var installedTitle = Theme.Caption("RENUXCORD RUST", new Point(28, 180));
            installedLabel = new Label { AutoSize = true, Location = new Point(28, 200), ForeColor = Text1 };

            phoenixBox = new CheckBox
            {
                Text = string.Format("Install Discord Phoenix {0} too (a {1:0} MB download from Discord)", PhoenixPin.Version, Phoenix.Megabytes),
                Checked = true,
                AutoSize = true,
                Location = new Point(28, 232),
                ForeColor = Text1
            };
            desktopBox = new CheckBox { Text = "Desktop shortcut", Checked = true, AutoSize = true, Location = new Point(28, 260), ForeColor = Text1 };
            startBox = new CheckBox { Text = "Start Discord with Renuxcord RUST when done", Checked = true, AutoSize = true, Location = new Point(200, 260), ForeColor = Text1 };
            routeBox = new CheckBox
            {
                Text = "Open Discord Phoenix's own shortcuts with Renuxcord RUST too",
                Checked = true,
                AutoSize = true,
                Location = new Point(28, 288),
                ForeColor = Text1
            };

            installButton = Theme.MakeButton("Install", Accent, new Point(28, 324), 190);
            installButton.ForeColor = Ink;
            uninstallButton = Theme.MakeButton("Uninstall", Surface, new Point(228, 324), 150);
            folderButton = Theme.MakeButton("Open install folder", Surface, new Point(388, 324), 224);

            bar = new ProgressBar { Style = ProgressBarStyle.Marquee, Location = new Point(28, 376), Size = new Size(584, 4), Visible = false };
            logBox = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Location = new Point(28, 388),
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
                Location = new Point(28, 584),
                Font = new Font("Segoe UI", 8.5f),
                ForeColor = Muted,
                LinkColor = Accent,
                ActiveLinkColor = Text1
            };
            footer.LinkArea = new LinkArea(footer.Text.IndexOf("github.com", StringComparison.Ordinal), ("github.com/" + Config.Repo).Length);
            footer.LinkClicked += delegate { Process.Start("https://github.com/" + Config.Repo); };

            Controls.AddRange(new Control[]
            {
                header, phoenixTitle, phoenixLabel, installedTitle, installedLabel, phoenixBox, desktopBox, startBox, routeBox,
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

        void PaintHeader(object sender, PaintEventArgs e)
        {
            Theme.PaintHeader(e.Graphics, 640, "Renuxcord", "RUST", "Plugins and fixes for Discord Phoenix, Discord's new native app");
        }

        void RefreshStatus()
        {
            List<string> installs = Phoenix.Installs();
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
            Files.AppendLog(Config.LogFile, line);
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
            routeBox.Enabled = !busy;
            bar.Style = ProgressBarStyle.Marquee;
            bar.Visible = busy;
        }

        void Run(bool install)
        {
            bool desktop = desktopBox.Checked;
            bool phoenix = phoenixBox.Visible && phoenixBox.Checked;
            bool start = startBox.Checked && startBox.Enabled;
            bool takeOver = routeBox.Checked;
            SetBusy(true);

            var worker = new Thread(delegate ()
            {
                try
                {
                    if (install)
                    {
                        Core.Install(desktop, phoenix, takeOver, Log, ShowProgress);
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

        // --install [--with-discord] [--no-desktop] [--no-take-over] [--start] | --uninstall | --status
        static int RunCli(string[] args)
        {
            AttachConsole(-1);
            Action<string> log = delegate (string line)
            {
                Console.WriteLine(line);
                Files.AppendLog(Config.LogFile, line);
            };
            Console.WriteLine();

            try
            {
                if (args.Contains("--status"))
                {
                    List<string> installs = Phoenix.Installs();
                    log("Discord Phoenix: " + (installs.Count == 0 ? "not found" : string.Join(", ", installs)));
                    log(Config.Name + ": " + (Core.IsInstalled ? "installed, version " + Core.InstalledVersion() : "not installed"));
                }
                else if (args.Contains("--install"))
                {
                    bool phoenix = args.Contains("--with-discord") && Phoenix.Installs().Count == 0;
                    Core.Install(!args.Contains("--no-desktop"), phoenix, !args.Contains("--no-take-over"), log, null);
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
                Files.AppendLog(Config.LogFile, "Error: " + ex.Message);
                return 1;
            }
        }
    }
}
