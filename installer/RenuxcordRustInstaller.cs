/*
 * Renuxcord RUST, a security-hardened fork of Sunbird for Discord Phoenix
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
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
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

        // The launcher, the runtime and `sunbird.exe --uninstall` all look here, so the folder keeps
        // upstream Sunbird's name.
        public static string InstallDir
        {
            get { return Path.Combine(LocalAppData, "Sunbird"); }
        }

        public static string Launcher
        {
            get { return Path.Combine(InstallDir, "sunbird.exe"); }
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

        public static void Install(bool desktop, Action<string> log)
        {
            Directory.CreateDirectory(InstallDir);
            log("Installing to " + InstallDir);
            WriteResource("sunbird.exe", Launcher, log);
            WriteResource("phoenix.dll", Loader, log);
            WriteResource("renuxcord-rust.ico", IconPath, log);
            // An upstream Sunbird install may have left its loader version, which nothing reads now.
            TryDelete(Path.Combine(InstallDir, "version.txt"));
            RemoveUninstallerCopies();
            Shortcuts(desktop, log);
            Register(log);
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
            foreach (string legacy in new[] { "Sunbird", "Renux Rust Discord" })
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
            ClientSize = new Size(640, 560);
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

            desktopBox = new CheckBox { Text = "Desktop shortcut", Checked = true, AutoSize = true, Location = new Point(28, 234), ForeColor = Text1 };
            startBox = new CheckBox { Text = "Start Discord with Renuxcord RUST when done", Checked = true, AutoSize = true, Location = new Point(200, 234), ForeColor = Text1 };

            installButton = MakeButton("Install", Accent, new Point(28, 270), 190);
            installButton.ForeColor = Ink;
            uninstallButton = MakeButton("Uninstall", Surface, new Point(228, 270), 150);
            folderButton = MakeButton("Open install folder", Surface, new Point(388, 270), 224);

            bar = new ProgressBar { Style = ProgressBarStyle.Marquee, Location = new Point(28, 322), Size = new Size(584, 4), Visible = false };
            logBox = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Location = new Point(28, 334),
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
                Location = new Point(28, 526),
                Font = new Font("Segoe UI", 8.5f),
                ForeColor = Muted,
                LinkColor = Accent,
                ActiveLinkColor = Text1
            };
            footer.LinkArea = new LinkArea(footer.Text.IndexOf("github.com", StringComparison.Ordinal), ("github.com/" + Config.Repo).Length);
            footer.LinkClicked += delegate { Process.Start("https://github.com/" + Config.Repo); };

            Controls.AddRange(new Control[]
            {
                header, phoenixTitle, phoenixLabel, installedTitle, installedLabel, desktopBox, startBox,
                installButton, uninstallButton, folderButton, bar, logBox, footer
            });

            installButton.Click += delegate { Run(true); };
            uninstallButton.Click += delegate { Run(false); };
            folderButton.Click += delegate
            {
                if (Directory.Exists(Core.InstallDir)) Process.Start("explorer.exe", Core.InstallDir);
            };

            RefreshStatus();
            Log("Ready to install " + Config.Name + " " + Config.Version + ". Nothing is downloaded: everything it installs is inside this setup.");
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
            phoenixLabel.Text = installs.Count == 0
                ? "Not found. Install Discord Phoenix first; Renuxcord RUST runs on it, not on regular Discord."
                : "Found at " + string.Join(", ", installs);
            phoenixLabel.ForeColor = installs.Count == 0 ? Accent : Text1;

            string version = Core.InstalledVersion();
            installedLabel.Text = Core.IsInstalled
                ? "Installed" + (version != null ? ", version " + version : "") + " in " + Core.InstallDir
                : "Not installed";
            installButton.Text = Core.IsInstalled ? "Update / Repair" : "Install";
            uninstallButton.Enabled = Core.IsInstalled;
            folderButton.Enabled = Directory.Exists(Core.InstallDir);
            startBox.Enabled = installs.Count > 0;
            if (installs.Count == 0) startBox.Checked = false;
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

        void SetBusy(bool busy)
        {
            installButton.Enabled = !busy;
            uninstallButton.Enabled = !busy && Core.IsInstalled;
            desktopBox.Enabled = !busy;
            bar.Visible = busy;
        }

        void Run(bool install)
        {
            bool desktop = desktopBox.Checked;
            bool start = startBox.Checked && startBox.Enabled;
            SetBusy(true);

            var worker = new Thread(delegate ()
            {
                try
                {
                    if (install)
                    {
                        Core.Install(desktop, Log);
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

        // --install [--no-desktop] [--start] | --uninstall | --status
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
                    Core.Install(!args.Contains("--no-desktop"), log);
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
