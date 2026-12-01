using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace NineRouter.Launcher
{
    internal static class Program
    {
        // ---- Win32 Job Object: child (and its grandchildren, e.g. the MITM server) die with the launcher. ----
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string lpName);

        [DllImport("kernel32.dll")]
        private static extern bool SetInformationJobObject(IntPtr hJob, JobObjectInfoType infoType, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

        [DllImport("kernel32.dll")]
        internal static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        private enum JobObjectInfoType { ExtendedLimitInformation = 9 }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;

        [STAThread]
        private static void Main()
        {
            bool createdNew;
            using (var singleInstance = new Mutex(true, @"Local\9Router.Launcher", out createdNew))
            {
                if (!createdNew)
                {
                    MessageBox.Show("9Router laeuft bereits.", "9Router", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                IntPtr job = CreateJobObject(IntPtr.Zero, null);
                if (job != IntPtr.Zero)
                {
                    var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                    info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
                    int length = Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
                    IntPtr buffer = Marshal.AllocHGlobal(length);
                    try
                    {
                        Marshal.StructureToPtr(info, buffer, false);
                        SetInformationJobObject(job, JobObjectInfoType.ExtendedLimitInformation, buffer, (uint)length);
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(buffer);
                    }
                }

                try
                {
                    var context = new TrayApplicationContext(job);
                    Application.Run(context);
                }
                finally
                {
                    if (job != IntPtr.Zero) CloseHandle(job);
                }
            }
        }

    }

    internal class LauncherConfig
    {
        public int Port = 20128;
        public string Host = "127.0.0.1";
        public bool AutoStart = false;
    }

    internal class TrayApplicationContext : ApplicationContext
    {
        private static readonly string DataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "9router");
        private static readonly string LogDir = Path.Combine(DataDir, "logs");
        private static readonly string LogPath = Path.Combine(LogDir, "server.log");
        private static readonly string ConfigPath = Path.Combine(DataDir, "launcher.json");
        private static readonly string BaseDir = AppDomain.CurrentDomain.BaseDirectory;
        private static readonly string NodeExe = Path.Combine(BaseDir, "node.exe");
        private static readonly string AppDir = Path.Combine(BaseDir, "app");
        private static readonly string ServerEntry = Path.Combine(AppDir, "custom-server.js");
        private static readonly string PackageJson = Path.Combine(AppDir, "package.json");

        private readonly IntPtr _job;
        private readonly LauncherConfig _config;
        private readonly TrayIcon _tray;
        private readonly object _logLock = new object();
        private Process _server;
        private WebViewWindow _window;
        private int _restarts;
        private int _maxRestarts = 2;
        private DateTime _lastStart = DateTime.MinValue;
        private const int RestartResetMs = 30000;

        public TrayApplicationContext(IntPtr job)
        {
            _job = job;
            Directory.CreateDirectory(DataDir);
            Directory.CreateDirectory(LogDir);
            _config = LoadConfig();

            _tray = new TrayIcon();
            _tray.OpenDashboard += (s, e) => OpenDashboard();
            _tray.ToggleAutoStart += (s, e) => ToggleAutoStart();
            _tray.ExitRequested += (s, e) => ExitApp();

            StartServer();
            _tray.SetState(true, "9Router");
            CheckForUpdateAsync();
        }

        private static LauncherConfig LoadConfig()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    var json = File.ReadAllText(ConfigPath);
                    var ser = new JavaScriptSerializer();
                    var config = ser.Deserialize<LauncherConfig>(json);
                    if (config != null)
                    {
                        if (config.Port <= 0 || config.Port > 65535) config.Port = 20128;
                        if (string.IsNullOrEmpty(config.Host)) config.Host = "127.0.0.1";
                        return config;
                    }
                }
            }
            catch (Exception ex)
            {
                Log("config load failed: " + ex.Message);
            }
            return new LauncherConfig();
        }

        private void SaveConfig()
        {
            try
            {
                var ser = new JavaScriptSerializer();
                File.WriteAllText(ConfigPath, ser.Serialize(_config));
            }
            catch (Exception ex)
            {
                Log("config save failed: " + ex.Message);
            }
        }

        private void StartServer()
        {
            if (!File.Exists(NodeExe))
            {
                Log("node.exe not found at " + NodeExe);
                _tray.ShowError("node.exe fehlt", "Die Installation ist unvollstaendig.");
                return;
            }
            if (!File.Exists(ServerEntry))
            {
                Log("server entry not found at " + ServerEntry);
                _tray.ShowError("Server fehlt", "app/custom-server.js fehlt.");
                return;
            }

            int cap = 2048;
            int parsed;
            if (int.TryParse(Environment.GetEnvironmentVariable("NINEROUTER_MAX_OLD_SPACE"), out parsed) && parsed > 0)
            {
                cap = parsed;
            }

            var psi = new ProcessStartInfo();
            psi.FileName = NodeExe;
            psi.WorkingDirectory = AppDir;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.Arguments = "--optimize-for-size --max-old-space-size=" + cap + " \"" + ServerEntry + "\"";

            string baseUrl = "http://" + _config.Host + ":" + _config.Port;
            psi.EnvironmentVariables["NODE_ENV"] = "production";
            psi.EnvironmentVariables["PORT"] = _config.Port.ToString();
            psi.EnvironmentVariables["HOSTNAME"] = _config.Host;
            psi.EnvironmentVariables["NEXT_TELEMETRY_DISABLED"] = "1";
            psi.EnvironmentVariables["DATA_DIR"] = DataDir;
            psi.EnvironmentVariables["NEXT_PUBLIC_BASE_URL"] = baseUrl;
            psi.EnvironmentVariables["BASE_URL"] = baseUrl;

            _server = new Process();
            _server.StartInfo = psi;
            _server.EnableRaisingEvents = true;
            _server.OutputDataReceived += (s, e) => { if (e.Data != null) Log(e.Data); };
            _server.ErrorDataReceived += (s, e) => { if (e.Data != null) Log(e.Data); };
            _server.Exited += (s, e) => OnServerExited();

            try
            {
                _server.Start();
                if (_job != IntPtr.Zero)
                {
                    Program.AssignProcessToJobObject(_job, _server.Handle.DangerousGetHandle());
                }
                _server.BeginOutputReadLine();
                _server.BeginErrorReadLine();
                _lastStart = DateTime.Now;
                Log("server started (pid " + _server.Id + ") on " + baseUrl);
            }
            catch (Exception ex)
            {
                Log("server start failed: " + ex.Message);
                _tray.ShowError("Serverstart fehlgeschlagen", ex.Message);
            }
        }

        private void OnServerExited()
        {
            if (_server == null) return;
            int code = -1;
            try { code = _server.ExitCode; } catch { }
            Log("server exited (code " + code + ")");

            if (ExitRequestedFlag) return;

            bool aliveLongEnough = (DateTime.Now - _lastStart).TotalMilliseconds >= RestartResetMs;
            if (aliveLongEnough) _restarts = 0;

            if (_restarts >= _maxRestarts)
            {
                _restarts = 0;
                _tray.ShowError("Server abgestuerzt", "9Router startet den Server neu.");
            }
            else
            {
                _restarts++;
            }

            ThreadPool.QueueUserWorkItem(delegate
            {
                Thread.Sleep(1000);
                if (!ExitRequestedFlag) StartServer();
            });
        }

        private volatile bool ExitRequestedFlag;

        private void OpenDashboard()
        {
            if (_window != null && !_window.IsDisposed)
            {
                _window.Activate();
                return;
            }
            string url = "http://" + _config.Host + ":" + _config.Port + "/dashboard";
            _window = new WebViewWindow(url);
            _window.FormClosed += (s, e) => { _window = null; };
            _window.Show();
        }

        private void ToggleAutoStart()
        {
            _config.AutoStart = !_config.AutoStart;
            ApplyAutoStart(_config.AutoStart);
            SaveConfig();
            _tray.SetAutoStart(_config.AutoStart);
        }

        private static void ApplyAutoStart(bool enable)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (key == null) return;
                    if (enable)
                    {
                        string exe = Environment.ProcessPath;
                        key.SetValue("9Router", "\"" + exe + "\" --tray");
                    }
                    else
                    {
                        key.DeleteValue("9Router", false);
                    }
                }
            }
            catch (Exception ex)
            {
                Log("autostart update failed: " + ex.Message);
            }
        }

        private void ExitApp()
        {
            ExitRequestedFlag = true;
            try
            {
                if (_server != null && !_server.HasExited)
                {
                    _server.Kill();
                    _server.WaitForExit(3000);
                }
            }
            catch (Exception ex)
            {
                Log("server kill failed: " + ex.Message);
            }
            try { _tray.Dispose(); } catch { }
            ExitThread();
        }

        private async void CheckForUpdateAsync()
        {
            try
            {
                string current = ReadCurrentVersion();
                if (string.IsNullOrEmpty(current)) return;

                using (var http = new HttpClient())
                {
                    http.Timeout = TimeSpan.FromSeconds(4);
                    string json = await http.GetStringAsync(
                        "https://api.github.com/repos/jahdaganj00ki-eng/9RouterWin/releases/latest");
                    var ser = new JavaScriptSerializer();
                    var data = ser.Deserialize<Dictionary<string, object>>(json);
                    object tagObj;
                    if (data != null && data.TryGetValue("tag_name", out tagObj))
                    {
                        string latest = (tagObj as string) ?? "";
                        latest = latest.TrimStart('v');
                        if (IsNewer(latest, current))
                        {
                            _tray.ShowUpdate(latest);
                        }
                    }
                }
            }
            catch
            {
                // Offline / API error: ignore, non-blocking.
            }
        }

        private static string ReadCurrentVersion()
        {
            try
            {
                if (!File.Exists(PackageJson)) return null;
                var ser = new JavaScriptSerializer();
                var data = ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(PackageJson));
                object v;
                if (data != null && data.TryGetValue("version", out v)) return v as string;
            }
            catch { }
            return null;
        }

        private static bool IsNewer(string latest, string current)
        {
            Version a;
            Version b;
            if (Version.TryParse(latest, out a) && Version.TryParse(current, out b))
            {
                return a.CompareTo(b) > 0;
            }
            return !string.Equals(latest, current, StringComparison.OrdinalIgnoreCase);
        }

        private void Log(string message)
        {
            try
            {
                lock (_logLock)
                {
                    File.AppendAllText(LogPath,
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + message + Environment.NewLine);
                }
            }
            catch { }
        }
    }
}