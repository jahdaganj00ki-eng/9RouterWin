using System;
using System.Drawing;
using System.Windows.Forms;

namespace NineRouter.Launcher
{
    internal class TrayIcon : IDisposable
    {
        private readonly NotifyIcon _icon;
        private readonly ContextMenuStrip _menu;
        private readonly ToolStripMenuItem _autoStartItem;

        public event EventHandler OpenDashboard;
        public event EventHandler ToggleAutoStart;
        public event EventHandler ExitRequested;

        public TrayIcon()
        {
            _menu = new ContextMenuStrip();

            var openItem = new ToolStripMenuItem("Dashboard oeffnen");
            openItem.Click += (s, e) => { if (OpenDashboard != null) OpenDashboard(s, e); };
            _menu.Items.Add(openItem);

            _menu.Items.Add(new ToolStripSeparator());

            _autoStartItem = new ToolStripMenuItem("Beim Start ausfuehren");
            _autoStartItem.Click += (s, e) => { if (ToggleAutoStart != null) ToggleAutoStart(s, e); };
            _menu.Items.Add(_autoStartItem);

            _menu.Items.Add(new ToolStripSeparator());

            var exitItem = new ToolStripMenuItem("Beenden");
            exitItem.Click += (s, e) => { if (ExitRequested != null) ExitRequested(s, e); };
            _menu.Items.Add(exitItem);

            _icon = new NotifyIcon();
            _icon.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            _icon.ContextMenuStrip = _menu;
            _icon.DoubleClick += (s, e) => { if (OpenDashboard != null) OpenDashboard(s, e); };
            // Non-interactive sessions (e.g. CI) may not have a shell; never fail hard.
            try { _icon.Visible = true; } catch { }
        }

        public void SetState(bool running, string text)
        {
            try { _icon.Text = text; _icon.Visible = true; } catch { }
        }

        public void SetAutoStart(bool enabled)
        {
            try { _autoStartItem.Checked = enabled; } catch { }
        }

        public void ShowError(string title, string message)
        {
            try { _icon.ShowBalloonTip(4000, title, message, ToolTipIcon.Error); } catch { }
        }

        public void ShowUpdate(string version)
        {
            try
            {
                _icon.ShowBalloonTip(4000, "Update verfuegbar",
                    "9Router v" + version + " ist verfuegbar. Bitte manuell installieren.", ToolTipIcon.Info);
            }
            catch { }
        }

        public void Dispose()
        {
            try { _icon.Visible = false; } catch { }
            try { _icon.Dispose(); } catch { }
            try { _menu.Dispose(); } catch { }
        }
    }
}