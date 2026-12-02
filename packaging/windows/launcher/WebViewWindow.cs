using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Web.WebView2.WinForms;

namespace NineRouter.Launcher
{
    internal class WebViewWindow : Form
    {
        private readonly WebView2 _web;

        public WebViewWindow(string url)
        {
            Text = "9Router";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Width = 1200;
            Height = 820;
            StartPosition = FormStartPosition.CenterScreen;

            _web = new WebView2();
            _web.Dock = DockStyle.Fill;
            Controls.Add(_web);

            Load += async (s, e) =>
            {
                try
                {
                    await _web.EnsureCoreWebView2Async();
                    _web.CoreWebView2.Navigate(url);
                }
                catch (Exception ex)
                {
                    Fallback(url, ex);
                }
            };
        }

        private void Fallback(string url, Exception ex)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch
            {
                MessageBox.Show("Dashboard konnte nicht geoeffnet werden: " + ex.Message,
                    "9Router", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            Close();
        }
    }
}