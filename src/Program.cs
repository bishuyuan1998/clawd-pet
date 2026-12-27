using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace ClawdPet
{
    internal sealed class PetConfig
    {
        private static readonly string ConfigDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ClawdPet");
        private static readonly string ConfigPath = Path.Combine(ConfigDir, "config.json");

        public double AnchorRight = double.NaN;
        public double AnchorBottom = double.NaN;
        public bool FollowClaude = true;
        public string StatusUrl = "";

        public static PetConfig Load()
        {
            var cfg = new PetConfig();
            try
            {
                if (File.Exists(ConfigPath))
                {
                    var js = new JavaScriptSerializer();
                    var d = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(ConfigPath, Encoding.UTF8));
                    if (d != null)
                    {
                        if (d.ContainsKey("right") && d["right"] != null)
                            double.TryParse(d["right"].ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out cfg.AnchorRight);
                        if (d.ContainsKey("bottom") && d["bottom"] != null)
                            double.TryParse(d["bottom"].ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out cfg.AnchorBottom);
                        if (d.ContainsKey("followClaude") && d["followClaude"] != null)
                            cfg.FollowClaude = Convert.ToBoolean(d["followClaude"]);
                        if (d.ContainsKey("statusUrl") && d["statusUrl"] != null)
                            cfg.StatusUrl = d["statusUrl"].ToString().Trim();
                    }
                }
            }
            catch { }
            return cfg;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(ConfigDir);
                var payload = new Dictionary<string, object>
                {
                    { "right", double.IsNaN(AnchorRight) ? (object)null : Math.Round(AnchorRight, 1) },
                    { "bottom", double.IsNaN(AnchorBottom) ? (object)null : Math.Round(AnchorBottom, 1) },
                    { "followClaude", FollowClaude },
                    { "statusUrl", StatusUrl ?? "" }
                };
                var js = new JavaScriptSerializer();
                File.WriteAllText(ConfigPath, js.Serialize(payload), new UTF8Encoding(false));
            }
            catch { }
        }
    }

    public static class Program
    {
        private const string RunRegKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunRegName = "ClawdPet";

        private static Mutex _singleInstanceMutex;
        private static PetConfig _config;
        private static ClawdPetWindow _petWindow;
        private static Forms.NotifyIcon _trayIcon;
        private static Forms.ToolStripMenuItem _miFollow;
        private static Forms.ToolStripMenuItem _miStartup;
        private static DispatcherTimer _lifecycleTimer;

        private static bool _watcherInit = false;
        private static bool _claudeWasActive = false;
        private static bool _dismissedForSession = false;
        private static int _claudeGoneTicks = 0;

        [STAThread]
        public static void Main(string[] args)
        {
            bool createdNew;
            _singleInstanceMutex = new Mutex(true, @"Local\ClawdPet_SingleInstance_v1", out createdNew);
            if (!createdNew)
                return;

            try
            {
                _config = PetConfig.Load();
                string cliStatusUrl = ParseStatusUrlArg(args);
                string envStatusUrl = Environment.GetEnvironmentVariable("CLAWD_PET_STATUS_URL") ?? "";
                string effectiveStatusUrl = !string.IsNullOrEmpty(cliStatusUrl)
                    ? cliStatusUrl
                    : (!string.IsNullOrEmpty(envStatusUrl) ? envStatusUrl : _config.StatusUrl);

                var app = new Application();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;

                var monitor = new SessionMonitor(effectiveStatusUrl);
                _petWindow = new ClawdPetWindow(_config, monitor, () =>
                {
                    _dismissedForSession = true;
                });

                SetupTray(app);

                _lifecycleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1600) };
                _lifecycleTimer.Tick += (s, e) => SyncWithClaude();
                _lifecycleTimer.Start();
                SyncWithClaude();

                app.SessionEnding += (s, e) => CleanShutdown(app);
                app.Run();
            }
            finally
            {
                try { _singleInstanceMutex.ReleaseMutex(); } catch { }
                try { _singleInstanceMutex.Dispose(); } catch { }
            }
        }

        private static string ParseStatusUrlArg(string[] args)
        {
            if (args == null) return "";
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--status-url", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    return args[i + 1].Trim();
                if (args[i].StartsWith("--status-url=", StringComparison.OrdinalIgnoreCase))
                    return args[i].Substring("--status-url=".Length).Trim();
            }
            return "";
        }

        private static void SetupTray(Application app)
        {
            _trayIcon = new Forms.NotifyIcon
            {
                Icon = CreatePixelClawdTrayIcon(),
                Text = "Clawd Pet",
                Visible = true
            };
            _trayIcon.DoubleClick += (s, e) => app.Dispatcher.Invoke(TogglePetVisible);

            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Show / Hide Clawd", null, (s, e) => app.Dispatcher.Invoke(TogglePetVisible));
            menu.Items.Add("Open Claude", null, (s, e) => app.Dispatcher.Invoke(ClawdPetWindow.FocusClaudeWindow));
            menu.Items.Add("Reset Position", null, (s, e) => app.Dispatcher.Invoke(() => _petWindow.ResetPosition()));
            menu.Items.Add(new Forms.ToolStripSeparator());

            _miFollow = new Forms.ToolStripMenuItem("Follow Claude Lifecycle")
            {
                Checked = _config.FollowClaude,
                CheckOnClick = false
            };
            _miFollow.Click += (s, e) => app.Dispatcher.Invoke(() =>
            {
                _config.FollowClaude = !_config.FollowClaude;
                _miFollow.Checked = _config.FollowClaude;
                _config.Save();
                if (!_config.FollowClaude)
                {
                    _dismissedForSession = false;
                    _petWindow.ShowPet();
                }
                else
                {
                    SyncWithClaude();
                }
            });
            menu.Items.Add(_miFollow);

            _miStartup = new Forms.ToolStripMenuItem("Start with Windows")
            {
                Checked = IsStartupEnabled(),
                CheckOnClick = false
            };
            _miStartup.Click += (s, e) => app.Dispatcher.Invoke(() =>
            {
                bool next = !IsStartupEnabled();
                SetStartupEnabled(next);
                _miStartup.Checked = IsStartupEnabled();
            });
            menu.Items.Add(_miStartup);

            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Quit", null, (s, e) => app.Dispatcher.Invoke(() => CleanShutdown(app)));

            _trayIcon.ContextMenuStrip = menu;
        }

        private static void TogglePetVisible()
        {
            if (_petWindow.IsVisible)
            {
                _dismissedForSession = true;
                _petWindow.HidePet();
            }
            else
            {
                _dismissedForSession = false;
                _petWindow.ShowPet();
            }
        }

        private static void SyncWithClaude()
        {
            if (!_config.FollowClaude)
            {
                if (!_dismissedForSession && !_petWindow.IsVisible)
                    _petWindow.ShowPet();
                return;
            }

            bool claudeActive = ClawdPetWindow.FindClaudeMainWindow() != IntPtr.Zero;

            if (!_watcherInit)
            {
                _watcherInit = true;
                _claudeWasActive = claudeActive;
                if (claudeActive && !_dismissedForSession)
                    _petWindow.ShowPet();
                return;
            }

            if (claudeActive)
            {
                _claudeGoneTicks = 0;
                if (!_claudeWasActive)
                {
                    _claudeWasActive = true;
                    _dismissedForSession = false;
                    _petWindow.ShowPet();
                }
                else if (!_dismissedForSession && !_petWindow.IsVisible)
                {
                    _petWindow.ShowPet();
                }
            }
            else if (_claudeWasActive)
            {
                _claudeGoneTicks++;
                if (_claudeGoneTicks >= 2)
                {
                    _claudeWasActive = false;
                    _claudeGoneTicks = 0;
                    _dismissedForSession = false;
                    _petWindow.HidePet();
                }
            }
        }

        private static bool IsStartupEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunRegKey, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(RunRegName);
                    return val != null && !string.IsNullOrWhiteSpace(val.ToString());
                }
            }
            catch { return false; }
        }

        private static void SetStartupEnabled(bool enable)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunRegKey, true))
                {
                    if (key == null) return;
                    if (enable)
                    {
                        string exe = Assembly.GetExecutingAssembly().Location;
                        key.SetValue(RunRegName, "\"" + exe + "\"");
                    }
                    else
                    {
                        key.DeleteValue(RunRegName, false);
                    }
                }
            }
            catch { }
        }

        private static Drawing.Icon CreatePixelClawdTrayIcon()
        {
            // Render crisp 1:1 12x8 pixel Clawd onto a 32x32 icon programmatically (zero external .ico needed)
            using (var bmp = new Drawing.Bitmap(32, 32))
            using (var g = Drawing.Graphics.FromImage(bmp))
            {
                g.Clear(Drawing.Color.Transparent);
                using (var coral = new Drawing.SolidBrush(Drawing.Color.FromArgb(0xD8, 0x76, 0x56)))
                using (var eye = new Drawing.SolidBrush(Drawing.Color.Black))
                {
                    int px = 2;
                    int ox = 4;
                    int oy = 8;
                    g.FillRectangle(coral, ox + 2 * px, oy + 0 * px, 8 * px, 6 * px);
                    g.FillRectangle(coral, ox + 0 * px, oy + 2 * px, 2 * px, 2 * px);
                    g.FillRectangle(coral, ox + 10 * px, oy + 2 * px, 2 * px, 2 * px);
                    g.FillRectangle(eye, ox + 3 * px, oy + 1 * px, 1 * px, 1 * px);
                    g.FillRectangle(eye, ox + 8 * px, oy + 1 * px, 1 * px, 1 * px);
                    g.FillRectangle(coral, ox + 2 * px, oy + 6 * px, 1 * px, 2 * px);
                    g.FillRectangle(coral, ox + 4 * px, oy + 6 * px, 1 * px, 2 * px);
                    g.FillRectangle(coral, ox + 7 * px, oy + 6 * px, 1 * px, 2 * px);
                    g.FillRectangle(coral, ox + 9 * px, oy + 6 * px, 1 * px, 2 * px);
                }

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (var tmp = Drawing.Icon.FromHandle(hIcon))
                    {
                        return (Drawing.Icon)tmp.Clone();
                    }
                }
                finally
                {
                    NativeMethods.DestroyIcon(hIcon);
                }
            }
        }

        private static void CleanShutdown(Application app)
        {
            try { if (_lifecycleTimer != null) _lifecycleTimer.Stop(); } catch { }
            try { if (_petWindow != null) _petWindow.ForceClose(); } catch { }
            try
            {
                if (_trayIcon != null)
                {
                    _trayIcon.Visible = false;
                    _trayIcon.Dispose();
                    _trayIcon = null;
                }
            }
            catch { }
            try { app.Shutdown(); } catch { }
        }
    }
}
