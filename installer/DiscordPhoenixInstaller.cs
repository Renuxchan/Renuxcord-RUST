/*
 * Renuxcord RUST, the Renuxcord mod for Discord Phoenix
 * SPDX-License-Identifier: EUPL-1.2
 */

// DiscordPhoenix-Setup.exe, an unofficial installer for Discord Phoenix alone. It downloads the build
// Renuxcord RUST is tested with from Discord's own servers, checks it against web/discord.json's
// SHA-256, and unpacks it with the Renuxcord RUST launcher it carries for that (Common.cs). A copy of
// it stays in %LOCALAPPDATA%\Programs\Discord Phoenix Setup so Apps & features can uninstall Phoenix.
// C# 5 / .NET Framework 4.x like RenuxcordRustInstaller.cs. Build: installer/build.ps1

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Discord Phoenix Setup (unofficial)")]
[assembly: AssemblyProduct("Renuxcord RUST")]
[assembly: AssemblyCompany("Renuxcord")]
[assembly: AssemblyDescription("Unofficial Discord Phoenix installer from Renuxcord RUST, not made by Discord")]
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

        public const string Name = "Discord Phoenix";
        public const string Title = "Discord Phoenix Setup";
        public const string Site = "https://renuxchan.github.io/Renuxcord-RUST/";
        public const string LogFile = "DiscordPhoenix-Setup.log";
        public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\RenuxcordRUST-DiscordPhoenix";
    }

    static class Core
    {
        // Where the copy of this installer that uninstalls Phoenix lives, outside Phoenix's own folder.
        public static string SetupDir
        {
            get { return Path.Combine(Path.Combine(Files.LocalAppData, "Programs"), "Discord Phoenix Setup"); }
        }

        public static string SetupCopy
        {
            get { return Path.Combine(SetupDir, "DiscordPhoenix-Setup.exe"); }
        }

        static string StartLink
        {
            get { return Path.Combine(Files.StartMenu, Config.Name + ".lnk"); }
        }

        static string DesktopLink
        {
            get { return Path.Combine(Files.Desktop, Config.Name + ".lnk"); }
        }

        static string Self
        {
            get { return Path.GetFullPath(Application.ExecutablePath); }
        }

        // Discord Phoenix installs this installer didn't make, which it leaves alone.
        public static List<string> OtherInstalls()
        {
            return Phoenix.Installs()
                .Where(app => !(Phoenix.InstalledHere && string.Equals(app.TrimEnd(Path.DirectorySeparatorChar), Phoenix.Dir, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }

        public static string Status()
        {
            if (Phoenix.InstalledHere) return "Installed, build " + (Phoenix.InstalledBuild() ?? "unknown") + ", in " + Phoenix.Dir;
            List<string> others = OtherInstalls();
            if (others.Count > 0) return "Already installed at " + string.Join(", ", others);
            return "Not installed";
        }

        public static bool RenuxcordInstalled
        {
            get { return File.Exists(Path.Combine(Path.Combine(Files.LocalAppData, "RenuxcordRUST"), "RenuxcordRUST.exe")); }
        }

        public static void Install(bool desktop, Action<string> log, Action<int> progress)
        {
            List<string> others = OtherInstalls();
            if (others.Count > 0) throw new Exception("Discord Phoenix is already installed at " + string.Join(", ", others));
            if (Phoenix.Running()) throw new Exception("Close Discord Phoenix first, then try again");

            string unpacker = Path.Combine(Path.GetTempPath(), "renuxcord-rust-unpack-" + Process.GetCurrentProcess().Id + ".exe");
            try
            {
                Files.WriteResource("unpacker.exe", unpacker);
                Phoenix.Install(log, progress, unpacker);
            }
            finally
            {
                Files.TryDelete(unpacker);
            }
            string exe = Phoenix.Executable(Phoenix.Dir);
            if (exe == null) throw new Exception("The Discord Phoenix package has no program to start");

            Directory.CreateDirectory(SetupDir);
            if (!string.Equals(Self, SetupCopy, StringComparison.OrdinalIgnoreCase)) File.Copy(Self, SetupCopy, true);
            // With Renuxcord RUST routing Discord's own shortcuts, these start it too, as the launcher would
            // point them on its next start anyway.
            bool through = Renuxcord.Installed && Renuxcord.TakesOver(Renuxcord.Conf);
            string target = through ? Renuxcord.Launcher : exe;
            string workingDir = through ? Renuxcord.Dir : Phoenix.Dir;
            Shortcut.MakeVerified(StartLink, target, "", workingDir, "Discord's new native app", exe);
            if (desktop) Shortcut.MakeVerified(DesktopLink, target, "", workingDir, "Discord's new native app", exe);
            else if (Ours(DesktopLink)) Files.TryDelete(DesktopLink);
            log(desktop ? "Added Start menu and desktop shortcuts" : "Added a Start menu shortcut");
            Register(exe);
            log("Added Discord Phoenix to Apps & features");
        }

        static void Register(string exe)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(Config.UninstallKey))
            {
                key.SetValue("DisplayName", "Discord Phoenix (installed by Renuxcord RUST)");
                key.SetValue("DisplayVersion", PhoenixPin.Version);
                key.SetValue("Publisher", "Renuxcord");
                key.SetValue("DisplayIcon", exe);
                key.SetValue("InstallLocation", Phoenix.Dir);
                key.SetValue("UninstallString", "\"" + SetupCopy + "\" --uninstall");
                key.SetValue("QuietUninstallString", "\"" + SetupCopy + "\" --uninstall --quiet");
                key.SetValue("URLInfoAbout", Config.Site);
                key.SetValue("HelpLink", "https://github.com/" + Config.Repo);
                key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                key.SetValue("EstimatedSize", (int)(Files.Size(Phoenix.Dir) / 1024), RegistryValueKind.DWord);
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
        }

        // Through Renuxcord RUST when it is installed, which also offers to restart a Discord running without it.
        public static void Start(Action<string> log)
        {
            string exe = Renuxcord.Installed ? Renuxcord.Launcher : Phoenix.Executable(Phoenix.Dir);
            if (exe == null) return;
            log(Renuxcord.Installed ? "Starting Discord Phoenix with Renuxcord RUST..." : "Starting Discord Phoenix...");
            var start = new ProcessStartInfo(exe);
            start.UseShellExecute = false;
            start.WorkingDirectory = Renuxcord.Installed ? Renuxcord.Dir : Phoenix.Dir;
            Process.Start(start);
        }

        // This installer's "Discord Phoenix" shortcuts start Phoenix, or Renuxcord RUST once it routes them.
        static bool Ours(string link)
        {
            if (Shortcut.PointsInto(link, Phoenix.Dir)) return true;
            string target = Shortcut.Target(link);
            return target != null && string.Equals(target, Renuxcord.Launcher, StringComparison.OrdinalIgnoreCase);
        }

        // Removes the Phoenix this installer made, its shortcuts and Apps & features entry, and says
        // whether there was one. Discord's login and settings live elsewhere
        // (%LOCALAPPDATA%\DiscordPhoenix) and stay.
        public static bool Uninstall(Action<string> log)
        {
            if (Phoenix.Running()) throw new Exception("Close Discord Phoenix first, then try again");
            foreach (string link in new[] { StartLink, DesktopLink })
            {
                if (Ours(link)) Files.TryDelete(link);
            }
            bool ours = File.Exists(Path.Combine(Phoenix.Dir, Phoenix.Marker));
            if (ours)
            {
                log("Removing " + Phoenix.Dir);
                Directory.Delete(Phoenix.Dir, true);
            }
            else if (Directory.Exists(Phoenix.Dir))
            {
                log(Phoenix.Dir + " wasn't installed by this installer, so it stays");
            }
            Files.TryDeleteDir(Phoenix.Dir + ".new");
            Files.TryDeleteDir(Phoenix.Dir + ".old");
            Registry.CurrentUser.DeleteSubKeyTree(Config.UninstallKey, false);
            if (Self.StartsWith(SetupDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) DeleteLater(SetupDir);
            else Files.TryDeleteDir(SetupDir);
            log(ours ? "Discord Phoenix is uninstalled. Your Discord login and settings stay." : "There was no Discord Phoenix from this installer to remove.");
            return ours;
        }

        // A running program can't delete its own file or folder, so cmd removes it once this exits.
        public static void DeleteLater(string path)
        {
            string remove = Directory.Exists(path) ? "rmdir /s /q" : "del /f /q";
            var start = new ProcessStartInfo("cmd.exe", "/d /c ping -n 3 127.0.0.1 >nul & " + remove + " \"" + path + "\"");
            start.UseShellExecute = false;
            start.CreateNoWindow = true;
            try { Process.Start(start); }
            catch (Exception) { }
        }

        // Apps & features runs the copy in SetupDir, which can't remove its own folder, so that copy
        // starts another from %TEMP% that waits for it to exit and does the work.
        public static bool HandOver(string[] args)
        {
            if (!Self.StartsWith(SetupDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
            int pid = Process.GetCurrentProcess().Id;
            string copy = Path.Combine(Path.GetTempPath(), "renuxcord-rust-phoenix-uninstall-" + pid + ".exe");
            File.Copy(Self, copy, true);
            string passed = string.Join(" ", args.Where(arg => arg == "--uninstall" || arg == "--quiet").ToArray());
            var start = new ProcessStartInfo(copy, passed + " --wait-pid " + pid);
            start.UseShellExecute = false;
            Process.Start(start);
            return true;
        }
    }

    class MainForm : Form
    {
        readonly Label statusLabel;
        readonly CheckBox desktopBox;
        readonly CheckBox startBox;
        readonly Button installButton;
        readonly Button uninstallButton;
        readonly Button renuxcordButton;
        readonly TextBox logBox;
        readonly ProgressBar bar;

        public MainForm()
        {
            Text = Config.Title + " (unofficial)";
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96F, 96F);
            ClientSize = new Size(640, 572);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text1;
            Font = new Font("Segoe UI", 10f);
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

            var header = new Panel { Location = new Point(0, 0), Size = new Size(640, 112) };
            header.Paint += delegate (object sender, PaintEventArgs e)
            {
                Theme.PaintHeader(e.Graphics, 640, "Discord Phoenix", "Setup", "Unofficial installer from Renuxcord RUST, not made by Discord");
            };

            var statusTitle = Theme.Caption("DISCORD PHOENIX", new Point(28, 128));
            statusLabel = new Label { AutoSize = true, Location = new Point(28, 148), ForeColor = Theme.Text1, MaximumSize = new Size(584, 0) };

            string about = string.Format(
                "Installs Discord Phoenix {0}, Discord's new native app, straight from Discord's own servers ({1:0} MB) "
                + "after checking it against its SHA-256. Discord only lets accounts in its Phoenix alpha past the start "
                + "screen. Renuxcord RUST opens it for everyone.",
                PhoenixPin.Version, Phoenix.Megabytes);
            var aboutLabel = new LinkLabel
            {
                Text = about,
                AutoSize = true,
                MaximumSize = new Size(584, 0),
                Location = new Point(28, 180),
                ForeColor = Theme.Muted,
                LinkColor = Theme.Accent,
                ActiveLinkColor = Theme.Text1
            };
            aboutLabel.LinkArea = new LinkArea(about.IndexOf("Renuxcord RUST opens", StringComparison.Ordinal), "Renuxcord RUST".Length);
            aboutLabel.LinkClicked += delegate { Process.Start(Config.Site); };

            desktopBox = new CheckBox { Text = "Desktop shortcut", Checked = true, AutoSize = true, Location = new Point(28, 252), ForeColor = Theme.Text1 };
            startBox = new CheckBox
            {
                Text = Renuxcord.Installed ? "Start Discord Phoenix with Renuxcord RUST when done" : "Start Discord Phoenix when done",
                Checked = true,
                AutoSize = true,
                Location = new Point(200, 252),
                ForeColor = Theme.Text1
            };

            installButton = Theme.MakeButton("Install", Theme.Accent, new Point(28, 288), 190);
            installButton.ForeColor = Theme.Ink;
            uninstallButton = Theme.MakeButton("Uninstall", Theme.Surface, new Point(228, 288), 150);
            renuxcordButton = Theme.MakeButton("Get Renuxcord RUST", Theme.Surface, new Point(388, 288), 224);

            bar = new ProgressBar { Style = ProgressBarStyle.Marquee, Location = new Point(28, 340), Size = new Size(584, 4), Visible = false };
            logBox = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Location = new Point(28, 352),
                Size = new Size(584, 170),
                BackColor = Theme.Surface,
                ForeColor = Theme.Text1,
                BorderStyle = BorderStyle.None,
                Font = new Font("Consolas", 9.5f)
            };
            var footer = new LinkLabel
            {
                Text = "Free and open source (EUPL-1.2). github.com/" + Config.Repo,
                AutoSize = true,
                Location = new Point(28, 538),
                Font = new Font("Segoe UI", 8.5f),
                ForeColor = Theme.Muted,
                LinkColor = Theme.Accent,
                ActiveLinkColor = Theme.Text1
            };
            footer.LinkArea = new LinkArea(footer.Text.IndexOf("github.com", StringComparison.Ordinal), ("github.com/" + Config.Repo).Length);
            footer.LinkClicked += delegate { Process.Start("https://github.com/" + Config.Repo); };

            Controls.AddRange(new Control[]
            {
                header, statusTitle, statusLabel, aboutLabel, desktopBox, startBox,
                installButton, uninstallButton, renuxcordButton, bar, logBox, footer
            });

            installButton.Click += delegate { Run(true); };
            uninstallButton.Click += delegate
            {
                string question = "Uninstall Discord Phoenix? Your Discord login and settings stay.";
                if (Core.RenuxcordInstalled) question += "\n\nRenuxcord RUST runs on Discord Phoenix, so it won't start until Discord Phoenix is installed again.";
                if (MessageBox.Show(this, question, Config.Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) Run(false);
            };
            renuxcordButton.Click += delegate { Process.Start(Config.Site); };

            RefreshStatus();
            Log("This unofficial installer gets Discord Phoenix " + PhoenixPin.Version + " from Discord's own servers. It's free and open source, from Renuxcord RUST " + Config.Version + ".");
        }

        void RefreshStatus()
        {
            bool ours = Phoenix.InstalledHere;
            bool others = Core.OtherInstalls().Count > 0;
            statusLabel.Text = Core.Status();
            statusLabel.ForeColor = ours || others ? Theme.Text1 : Theme.Accent;
            installButton.Text = ours ? "Reinstall" : "Install";
            installButton.Enabled = !others;
            uninstallButton.Enabled = ours;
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
            uninstallButton.Enabled = !busy;
            desktopBox.Enabled = !busy;
            startBox.Enabled = !busy;
            bar.Style = ProgressBarStyle.Marquee;
            bar.Visible = busy;
        }

        void Run(bool install)
        {
            bool desktop = desktopBox.Checked;
            bool start = startBox.Checked;
            SetBusy(true);

            var worker = new Thread(delegate ()
            {
                try
                {
                    if (install)
                    {
                        Core.Install(desktop, Log, ShowProgress);
                        Log("Done. Discord Phoenix " + PhoenixPin.Version + " is installed.");
                        if (start) Core.Start(Log);
                        else Log("Start it from the \"Discord Phoenix\" shortcut.");
                    }
                    else
                    {
                        Core.Uninstall(Log);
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
            RemoveUninstallerCopies();
            if (args.Contains("--uninstall")) return RunUninstall(args);
            if (args.Contains("--install") || args.Contains("--status")) return RunCli(args);

            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
            return 0;
        }

        // --install [--no-desktop] [--start] | --status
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
                    log("Discord Phoenix: " + Core.Status());
                }
                else if (Core.OtherInstalls().Count > 0 || Phoenix.InstalledHere)
                {
                    log("Discord Phoenix: " + Core.Status() + ". Nothing to do.");
                }
                else
                {
                    Core.Install(!args.Contains("--no-desktop"), log, null);
                    log("Discord Phoenix " + PhoenixPin.Version + " installed.");
                    if (args.Contains("--start")) Core.Start(log);
                }
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Error: " + ex.Message);
                return 1;
            }
        }

        // --uninstall [--quiet], from Apps & features or a terminal. Without a terminal and --quiet it
        // asks first and reports in a message box.
        static int RunUninstall(string[] args)
        {
            bool console = AttachConsole(-1);
            bool quiet = args.Contains("--quiet");
            int waitPid = 0;
            int at = Array.IndexOf(args, "--wait-pid");
            if (at >= 0 && at + 1 < args.Length) int.TryParse(args[at + 1], out waitPid);
            if (waitPid == 0 && Core.HandOver(args)) return 0;
            if (waitPid > 0)
            {
                try { Process.GetProcessById(waitPid).WaitForExit(30000); }
                catch (Exception) { }
            }

            bool dialogs = !console && !quiet;
            if (dialogs) Application.EnableVisualStyles();
            Action<string> log = delegate (string line)
            {
                if (console) Console.WriteLine(line);
                Files.AppendLog(Config.LogFile, line);
            };
            if (console) Console.WriteLine();
            try
            {
                if (dialogs)
                {
                    string question = "Uninstall Discord Phoenix? Your Discord login and settings stay.";
                    if (Core.RenuxcordInstalled) question += "\n\nRenuxcord RUST runs on Discord Phoenix, so it won't start until Discord Phoenix is installed again.";
                    if (MessageBox.Show(question, Config.Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 1;
                }
                bool removed = Core.Uninstall(log);
                if (dialogs)
                {
                    MessageBox.Show(
                        removed ? "Discord Phoenix is uninstalled." : "There was no Discord Phoenix from this installer to remove.",
                        Config.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                return 0;
            }
            catch (Exception ex)
            {
                if (dialogs) MessageBox.Show(ex.Message, Config.Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
                else Console.Error.WriteLine("Error: " + ex.Message);
                return 1;
            }
            finally
            {
                // The copy HandOver started deletes itself once it exits.
                if (waitPid > 0) Core.DeleteLater(Path.GetFullPath(Application.ExecutablePath));
            }
        }

        // Copies a finished uninstall left in %TEMP% when cmd couldn't remove them.
        static void RemoveUninstallerCopies()
        {
            string self = Path.GetFullPath(Application.ExecutablePath);
            try
            {
                foreach (string copy in Directory.GetFiles(Path.GetTempPath(), "renuxcord-rust-phoenix-uninstall-*.exe"))
                {
                    if (!string.Equals(Path.GetFullPath(copy), self, StringComparison.OrdinalIgnoreCase)) Files.TryDelete(copy);
                }
            }
            catch (Exception) { }
        }
    }
}
