using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Startup Controller")]
[assembly: AssemblyDescription("Safely manage Windows startup apps and services")]
[assembly: AssemblyProduct("Startup Controller")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace StartupController
{
    class StartupEntry
    {
        public string Name;
        public string Command;
        public string Publisher;
        public string Location;
        public bool Enabled;
        public bool IsFolder;
        public RegistryHive Hive;
        public string RunKey;
        public string ValueName;
        public string ApprovedKey;
        public string FilePath;
    }

    class ServiceEntry
    {
        public string Name;
        public string DisplayName;
        public string Description;
        public string Status;
        public string StartType;
        public string Publisher;
        public int StartValue;
        public bool Delayed;
        public bool Protected;
    }

    static class StartupCatalog
    {
        static readonly byte[] DisabledBytes = new byte[]
        {
            0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00
        };

        static readonly Dictionary<string, string> publisherCache =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static List<StartupEntry> Load()
        {
            List<StartupEntry> list = new List<StartupEntry>();

            AddRunKey(list, RegistryHive.CurrentUser, RegistryView.Registry64,
                @"Software\Microsoft\Windows\CurrentVersion\Run",
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run",
                "User (HKCU)");

            AddRunKey(list, RegistryHive.LocalMachine, RegistryView.Registry64,
                @"Software\Microsoft\Windows\CurrentVersion\Run",
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run",
                "All users (HKLM)");

            AddRunKey(list, RegistryHive.LocalMachine, RegistryView.Registry64,
                @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32",
                "All users (32-bit)");

            AddFolder(list,
                Environment.GetFolderPath(Environment.SpecialFolder.Startup),
                "User startup folder");

            AddFolder(list,
                Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
                "Common startup folder");

            list.Sort(delegate(StartupEntry a, StartupEntry b)
            {
                return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
            });
            return list;
        }

        static void AddRunKey(List<StartupEntry> list, RegistryHive hive, RegistryView view,
                              string runPath, string approvedPath, string label)
        {
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (RegistryKey run = baseKey.OpenSubKey(runPath))
                {
                    if (run == null) return;
                    foreach (string name in run.GetValueNames())
                    {
                        string command = run.GetValue(name) as string;
                        if (string.IsNullOrEmpty(command)) continue;

                        list.Add(new StartupEntry
                        {
                            Name = name,
                            Command = command,
                            Publisher = PublisherFor(command),
                            Location = label,
                            Enabled = IsApprovedEnabled(hive, view, approvedPath, name),
                            IsFolder = false,
                            Hive = hive,
                            RunKey = runPath,
                            ValueName = name,
                            ApprovedKey = approvedPath
                        });
                    }
                }
            }
            catch (Exception)
            {
            }
        }

        static void AddFolder(List<StartupEntry> list, string folder, string label)
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;

            foreach (string path in Directory.GetFiles(folder))
            {
                string file = Path.GetFileName(path);
                if (string.Equals(file, "desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;

                bool enabled = !file.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
                string shown = enabled ? file : file.Substring(0, file.Length - ".disabled".Length);

                list.Add(new StartupEntry
                {
                    Name = Path.GetFileNameWithoutExtension(shown),
                    Command = path,
                    Publisher = "Shortcut",
                    Location = label,
                    Enabled = enabled,
                    IsFolder = true,
                    FilePath = path
                });
            }
        }

        static bool IsApprovedEnabled(RegistryHive hive, RegistryView view,
                                      string approvedPath, string name)
        {
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (RegistryKey key = baseKey.OpenSubKey(approvedPath))
                {
                    if (key == null) return true;
                    byte[] data = key.GetValue(name) as byte[];
                    if (data == null || data.Length == 0) return true;
                    return (data[0] & 1) == 0;
                }
            }
            catch (Exception)
            {
                return true;
            }
        }

        public static void SetEnabled(StartupEntry entry, bool enabled)
        {
            if (entry.Enabled == enabled) return;

            if (entry.IsFolder)
            {
                if (enabled)
                {
                    string original = entry.FilePath.Substring(0, entry.FilePath.Length - ".disabled".Length);
                    File.Move(entry.FilePath, UniquePath(original));
                }
                else
                {
                    File.Move(entry.FilePath, UniquePath(entry.FilePath + ".disabled"));
                }
                return;
            }

            using (RegistryKey baseKey = RegistryKey.OpenBaseKey(entry.Hive, RegistryView.Registry64))
            using (RegistryKey key = baseKey.CreateSubKey(entry.ApprovedKey))
            {
                if (key == null) throw new InvalidOperationException("Could not open the startup approval key.");
                if (enabled) key.DeleteValue(entry.ValueName, false);
                else key.SetValue(entry.ValueName, DisabledBytes, RegistryValueKind.Binary);
            }
            entry.Enabled = enabled;
        }

        public static void Remove(StartupEntry entry)
        {
            if (entry.IsFolder)
            {
                File.Delete(entry.FilePath);
                return;
            }

            using (RegistryKey baseKey = RegistryKey.OpenBaseKey(entry.Hive, RegistryView.Registry64))
            {
                using (RegistryKey run = baseKey.OpenSubKey(entry.RunKey, true))
                {
                    if (run != null) run.DeleteValue(entry.ValueName, false);
                }

                try
                {
                    using (RegistryKey approved = baseKey.OpenSubKey(entry.ApprovedKey, true))
                    {
                        if (approved != null) approved.DeleteValue(entry.ValueName, false);
                    }
                }
                catch (Exception)
                {
                }
            }
        }

        static string UniquePath(string path)
        {
            if (!File.Exists(path)) return path;

            string dir = Path.GetDirectoryName(path);
            string name = Path.GetFileName(path);
            for (int i = 2; i < 1000; i++)
            {
                string candidate = Path.Combine(dir, name + " (" + i + ")");
                if (!File.Exists(candidate)) return candidate;
            }
            throw new IOException("Could not find a free file name for " + name);
        }

        public static string PublisherFor(string command)
        {
            string exe = ExtractExecutable(command);
            if (exe == null) return "";

            string cached;
            if (publisherCache.TryGetValue(exe, out cached)) return cached;

            string company = "";
            try
            {
                FileVersionInfo info = FileVersionInfo.GetVersionInfo(exe);
                company = info.CompanyName;
            }
            catch (Exception)
            {
            }

            publisherCache[exe] = company ?? "";
            return publisherCache[exe];
        }

        static string ExtractExecutable(string command)
        {
            if (string.IsNullOrEmpty(command)) return null;
            string text = Environment.ExpandEnvironmentVariables(command).Trim();

            if (text.StartsWith("\""))
            {
                int end = text.IndexOf('"', 1);
                if (end > 1) text = text.Substring(1, end - 1);
                else text = text.Trim('"');
            }
            else if (!File.Exists(text))
            {
                int exe = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (exe >= 0) text = text.Substring(0, exe + 4);
                else
                {
                    int space = text.IndexOf(' ');
                    if (space > 0) text = text.Substring(0, space);
                }
            }

            if (text.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
            {
                string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                text = Path.Combine(windows,
                    text.Substring(@"\SystemRoot\".Length));
            }

            if (File.Exists(text)) return text;

            try
            {
                string system = Environment.GetFolderPath(Environment.SpecialFolder.System);
                string candidate = Path.Combine(system, Path.GetFileName(text));
                if (File.Exists(candidate)) return candidate;
            }
            catch (Exception)
            {
            }

            return null;
        }
    }

    static class ServiceCatalog
    {
        static readonly HashSet<string> Protected = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase)
        {
            "RpcSs", "DcomLaunch", "RpcEptMapper", "LSM", "Power", "PlugPlay",
            "gpsvc", "Winmgmt", "EventLog", "Schedule", "ProfSvc", "UserManager",
            "BrokerInfrastructure", "SystemEventsBroker", "CoreMessagingRegistrar",
            "StateRepository", "Themes", "AudioSrv", "AudioEndpointBuilder",
            "CryptSvc", "BFE", "mpssvc", "WinDefend", "SecurityHealthService",
            "wscsvc", "SENSE", "nsi", "Dhcp", "Dnscache", "NlaSvc", "netprofm",
            "LanmanWorkstation", "LanmanServer", "WlanSvc", "Wcmsvc", "TermService",
            "UmRdpService", "SessionEnv", "TrustedInstaller", "sppsvc", "wuauserv",
            "TimeBrokerSvc", "TokenBroker", "ShellHWDetection", "AppInfo", "AppXSvc",
            "ClipSVC", "InstallService", "LicenseManager", "TabletInputService",
            "camsvc", "CDPSvc", "DusmSvc", "NetSetupSvc", "DeviceInstall", "DsmSvc",
            "NcbService", "WpnService", "WpnUserService", "OneSyncSvc",
            "PimIndexMaintenanceSvc", "UnistoreSvc", "UserDataSvc", "Winlogon"
        };

        public static readonly string[] JunkServices = new string[]
        {
            "DiagTrack", "dmwappushservice", "WerSvc", "MapsBroker", "RetailDemo",
            "PhoneSvc", "WpcMonSvc", "XblAuthManager", "XblGameSave", "XboxGipSvc",
            "XboxNetApiSvc", "Fax", "RemoteRegistry", "wisvc"
        };

        public static List<ServiceEntry> Load()
        {
            List<ServiceEntry> list = new List<ServiceEntry>();
            ServiceController[] services = ServiceController.GetServices();

            foreach (ServiceController sc in services)
            {
                try
                {
                    ServiceEntry entry = new ServiceEntry();
                    entry.Name = sc.ServiceName;
                    entry.DisplayName = sc.DisplayName;
                    entry.Status = StatusText(sc.Status);

                    string keyPath = @"SYSTEM\CurrentControlSet\Services\" + entry.Name;
                    using (RegistryKey key = Registry.LocalMachine.OpenSubKey(keyPath))
                    {
                        if (key != null)
                        {
                            object start = key.GetValue("Start");
                            entry.StartValue = start is int ? (int)start : 3;

                            object delayed = key.GetValue("DelayedAutostart");
                            entry.Delayed = delayed is int && (int)delayed != 0;

                            entry.Description = key.GetValue("Description") as string;
                            entry.Publisher = StartupCatalog.PublisherFor(
                                key.GetValue("ImagePath") as string);
                        }
                        else
                        {
                            entry.StartValue = 3;
                        }
                    }

                    entry.StartType = StartText(entry.StartValue, entry.Delayed);
                    entry.Protected = Protected.Contains(entry.Name) ||
                        entry.Name.StartsWith("Rpc", StringComparison.OrdinalIgnoreCase) ||
                        entry.Name.StartsWith("Dcom", StringComparison.OrdinalIgnoreCase) ||
                        entry.StartValue <= 1;

                    list.Add(entry);
                }
                catch (Exception)
                {
                }
                finally
                {
                    sc.Dispose();
                }
            }

            list.Sort(delegate(ServiceEntry a, ServiceEntry b)
            {
                return string.Compare(a.DisplayName, b.DisplayName,
                    StringComparison.CurrentCultureIgnoreCase);
            });
            return list;
        }

        static string StatusText(ServiceControllerStatus status)
        {
            switch (status)
            {
                case ServiceControllerStatus.Running: return "Running";
                case ServiceControllerStatus.Stopped: return "Stopped";
                case ServiceControllerStatus.StartPending: return "Starting";
                case ServiceControllerStatus.StopPending: return "Stopping";
                case ServiceControllerStatus.Paused: return "Paused";
                case ServiceControllerStatus.PausePending: return "Pausing";
                case ServiceControllerStatus.ContinuePending: return "Continuing";
                default: return status.ToString();
            }
        }

        static string StartText(int start, bool delayed)
        {
            switch (start)
            {
                case 0: return "Boot";
                case 1: return "System";
                case 2: return delayed ? "Automatic (Delayed)" : "Automatic";
                case 3: return "Manual";
                case 4: return "Disabled";
                default: return "Unknown";
            }
        }

        public static void SetStartType(ServiceEntry entry, int start)
        {
            if (entry.Protected || Protected.Contains(entry.Name))
                throw new InvalidOperationException("This is a protected Windows service.");

            string keyPath = @"SYSTEM\CurrentControlSet\Services\" + entry.Name;
            using (RegistryKey key = Registry.LocalMachine.OpenSubKey(keyPath, true))
            {
                if (key == null)
                    throw new InvalidOperationException("Could not open the service registry key. Run as administrator.");
                key.SetValue("Start", start, RegistryValueKind.DWord);
                if (start != 2)
                {
                    try { key.DeleteValue("DelayedAutostart", false); }
                    catch (Exception) { }
                }
            }
        }

        public static void Start(string name)
        {
            if (Protected.Contains(name))
                throw new InvalidOperationException("This is a protected Windows service.");

            using (ServiceController sc = new ServiceController(name))
            {
                if (sc.Status != ServiceControllerStatus.Running)
                {
                    sc.Start();
                    sc.WaitForStatus(ServiceControllerStatus.Running,
                        TimeSpan.FromSeconds(20));
                }
            }
        }

        public static void Stop(string name)
        {
            if (Protected.Contains(name))
                throw new InvalidOperationException("This is a protected Windows service.");

            using (ServiceController sc = new ServiceController(name))
            {
                if (sc.Status != ServiceControllerStatus.Stopped)
                {
                    sc.Stop();
                    sc.WaitForStatus(ServiceControllerStatus.Stopped,
                        TimeSpan.FromSeconds(20));
                }
            }
        }
    }

    static class Ui
    {
        public static Color Bg = Color.FromArgb(22, 22, 26);
        public static Color Panel = Color.FromArgb(30, 31, 38);
        public static Color Text = Color.FromArgb(235, 235, 240);
        public static Color Muted = Color.FromArgb(145, 148, 162);
        public static Color Accent = Color.FromArgb(77, 163, 255);
        public static Color Border = Color.FromArgb(62, 64, 78);

        public static Button MakeButton(string text, int width, int height)
        {
            Button b = new Button();
            b.Text = text;
            b.Size = new Size(width, height);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = Ui.Border;
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(48, 50, 62);
            b.FlatAppearance.MouseDownBackColor = Color.FromArgb(38, 40, 50);
            b.BackColor = Color.FromArgb(34, 35, 44);
            b.ForeColor = Ui.Text;
            b.EnabledChanged += delegate
            {
                b.ForeColor = b.Enabled ? Ui.Text : Color.FromArgb(100, 102, 112);
                b.BackColor = b.Enabled
                    ? Color.FromArgb(34, 35, 44)
                    : Color.FromArgb(27, 28, 34);
            };
            b.Cursor = Cursors.Hand;
            b.UseVisualStyleBackColor = false;
            return b;
        }

        public static void StyleTab(Button b, bool active)
        {
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = active ? Ui.Accent : Ui.Border;
            b.FlatAppearance.MouseOverBackColor = active
                ? Color.FromArgb(38, 62, 96)
                : Color.FromArgb(48, 50, 62);
            b.BackColor = active ? Color.FromArgb(30, 52, 84) : Color.FromArgb(34, 35, 44);
            b.ForeColor = Ui.Text;
            b.Cursor = Cursors.Hand;
            b.UseVisualStyleBackColor = false;
        }

        public static ListView MakeList(int x, int y, int w, int h)
        {
            ListView lv = new ListView();
            lv.Location = new Point(x, y);
            lv.Size = new Size(w, h);
            lv.View = View.Details;
            lv.FullRowSelect = true;
            lv.MultiSelect = true;
            lv.HideSelection = false;
            lv.BorderStyle = BorderStyle.None;
            lv.BackColor = Color.FromArgb(28, 29, 36);
            lv.ForeColor = Text;
            lv.Font = new Font("Segoe UI", 9f);
            lv.HeaderStyle = ColumnHeaderStyle.None;
            return lv;
        }
    }

    class MainForm : Form
    {
        List<StartupEntry> startupItems = new List<StartupEntry>();
        List<ServiceEntry> serviceItems = new List<ServiceEntry>();

        TextBox search;
        ListView lvStartup;
        ListView lvServices;
        Panel listHeader;
        Panel startupActions;
        Panel serviceActions;
        Button tabStartup;
        Button tabServices;
        Button btnElevate;
        Label adminLabel;
        Label countLabel;
        Label statusLabel;
        ComboBox startType;
        Button btnStart;
        Button btnStop;
        Button btnApply;
        bool showingStartup = true;
        bool admin;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hWnd, string subApp, string subId);

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        [DllImport("user32.dll")]
        static extern bool GetClientRect(IntPtr hWnd, out NativeRect rect);

        [DllImport("user32.dll")]
        static extern int GetWindowLong(IntPtr hWnd, int index);

        [DllImport("user32.dll")]
        static extern bool ShowScrollBar(IntPtr hWnd, int bar, bool show);

        [StructLayout(LayoutKind.Sequential)]
        struct NativeRect { public int Left, Top, Right, Bottom; }

        const int EM_SETCUEBANNER = 0x1501;

        public MainForm()
        {
            AutoScaleMode = AutoScaleMode.None;
            Text = "Startup Controller";
            ClientSize = new Size(940, 636);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Ui.Bg;
            ForeColor = Ui.Text;
            Font = new Font("Segoe UI", 9f);
            DoubleBuffered = true;
            Icon = SystemIcons.Shield;

            admin = IsAdministrator();

            Label title = new Label();
            title.Text = "Startup Controller";
            title.Font = new Font("Segoe UI", 18f, FontStyle.Bold);
            title.ForeColor = Color.White;
            title.AutoSize = true;
            title.Location = new Point(22, 14);
            Controls.Add(title);

            Label sub = new Label();
            sub.Text = "Manage startup apps and services. Protected Windows services are locked.";
            sub.ForeColor = Ui.Muted;
            sub.AutoSize = true;
            sub.Location = new Point(24, 50);
            Controls.Add(sub);

            search = new TextBox();
            search.Location = new Point(24, 86);
            search.Size = new Size(558, 28);
            search.BorderStyle = BorderStyle.FixedSingle;
            search.BackColor = Color.FromArgb(34, 35, 44);
            search.ForeColor = Ui.Text;
            search.Font = new Font("Segoe UI", 10f);
            search.TextChanged += delegate { ApplyFilter(); };
            Controls.Add(search);

            Button refresh = Ui.MakeButton("Refresh", 92, 30);
            refresh.Location = new Point(596, 85);
            refresh.Click += delegate { RefreshAll(); };
            Controls.Add(refresh);

            adminLabel = new Label();
            adminLabel.AutoSize = false;
            adminLabel.Location = new Point(700, 88);
            adminLabel.Size = new Size(216, 24);
            adminLabel.TextAlign = ContentAlignment.MiddleRight;
            adminLabel.Text = admin ? "Administrator mode" : "Limited mode";
            adminLabel.ForeColor = admin
                ? Color.FromArgb(110, 200, 140)
                : Color.FromArgb(230, 170, 90);
            Controls.Add(adminLabel);

            btnElevate = Ui.MakeButton("Restart as administrator", 176, 30);
            btnElevate.Location = new Point(740, 124);
            btnElevate.Click += delegate { Elevate(); };
            btnElevate.Visible = !admin;
            Controls.Add(btnElevate);

            tabStartup = Ui.MakeButton("Startup apps", 160, 34);
            tabStartup.Location = new Point(24, 126);
            tabStartup.Click += delegate { ShowTab(true); };
            Controls.Add(tabStartup);

            tabServices = Ui.MakeButton("Services", 130, 34);
            tabServices.Location = new Point(190, 126);
            tabServices.Click += delegate { ShowTab(false); };
            Controls.Add(tabServices);

            countLabel = new Label();
            countLabel.AutoSize = false;
            countLabel.Location = new Point(340, 132);
            countLabel.Size = new Size(380, 22);
            countLabel.TextAlign = ContentAlignment.MiddleRight;
            countLabel.ForeColor = Ui.Muted;
            Controls.Add(countLabel);

            listHeader = new Panel();
            listHeader.Location = new Point(24, 174);
            listHeader.Size = new Size(892, 30);
            listHeader.BackColor = Color.FromArgb(24, 25, 31);
            listHeader.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
            listHeader.Paint += ListHeader_Paint;
            Controls.Add(listHeader);

            lvStartup = Ui.MakeList(24, 204, 892, 300);
            lvStartup.Columns.Add("Name", 180);
            lvStartup.Columns.Add("Status", 85);
            lvStartup.Columns.Add("Publisher", 135);
            lvStartup.Columns.Add("Location", 120);
            lvStartup.Columns.Add("Command", 350);
            lvStartup.SelectedIndexChanged += delegate { UpdateStartupSelection(); };
            lvStartup.Resize += delegate { FitLastColumn(lvStartup); };
            Controls.Add(lvStartup);

            lvServices = Ui.MakeList(24, 204, 892, 300);
            lvServices.MultiSelect = false;
            lvServices.Columns.Add("Service", 155);
            lvServices.Columns.Add("Display name", 200);
            lvServices.Columns.Add("Status", 90);
            lvServices.Columns.Add("Startup", 150);
            lvServices.Columns.Add("Safety", 90);
            lvServices.Columns.Add("Publisher", 185);
            lvServices.SelectedIndexChanged += delegate { UpdateServiceSelection(); };
            lvServices.Resize += delegate { FitLastColumn(lvServices); };
            lvServices.VisibleChanged += delegate
            {
                if (lvServices.Visible) FitLastColumn(lvServices);
            };
            Controls.Add(lvServices);

            startupActions = new Panel();
            startupActions.Location = new Point(24, 514);
            startupActions.Size = new Size(892, 44);
            startupActions.BackColor = Ui.Bg;
            Controls.Add(startupActions);

            Button enable = Ui.MakeButton("Enable", 96, 34);
            enable.Location = new Point(0, 5);
            enable.Click += delegate { SetSelectedStartup(true); };
            startupActions.Controls.Add(enable);

            Button disable = Ui.MakeButton("Disable", 96, 34);
            disable.Location = new Point(104, 5);
            disable.Click += delegate { SetSelectedStartup(false); };
            startupActions.Controls.Add(disable);

            Button remove = Ui.MakeButton("Remove", 96, 34);
            remove.Location = new Point(208, 5);
            remove.Click += delegate { RemoveSelectedStartup(); };
            startupActions.Controls.Add(remove);

            Button bulk = Ui.MakeButton("Disable third-party", 200, 34);
            bulk.Location = new Point(312, 5);
            bulk.Click += delegate { DisableThirdParty(); };
            startupActions.Controls.Add(bulk);

            serviceActions = new Panel();
            serviceActions.Location = new Point(24, 514);
            serviceActions.Size = new Size(892, 44);
            serviceActions.BackColor = Ui.Bg;
            Controls.Add(serviceActions);

            btnStart = Ui.MakeButton("Start", 84, 34);
            btnStart.Location = new Point(0, 5);
            btnStart.Click += delegate { StartSelectedService(); };
            serviceActions.Controls.Add(btnStart);

            btnStop = Ui.MakeButton("Stop", 84, 34);
            btnStop.Location = new Point(92, 5);
            btnStop.Click += delegate { StopSelectedService(); };
            serviceActions.Controls.Add(btnStop);

            startType = new ComboBox();
            startType.DropDownStyle = ComboBoxStyle.DropDownList;
            startType.Location = new Point(184, 8);
            startType.Size = new Size(150, 28);
            startType.FlatStyle = FlatStyle.Flat;
            startType.BackColor = Color.FromArgb(34, 35, 44);
            startType.ForeColor = Ui.Text;
            startType.Items.AddRange(new object[] { "Startup type", "Automatic", "Manual", "Disabled" });
            startType.SelectedIndex = 0;
            serviceActions.Controls.Add(startType);

            btnApply = Ui.MakeButton("Apply", 76, 34);
            btnApply.Location = new Point(342, 5);
            btnApply.Click += delegate { ApplyStartType(); };
            serviceActions.Controls.Add(btnApply);

            Button junk = Ui.MakeButton("Disable junk services", 190, 34);
            junk.Location = new Point(426, 5);
            junk.Enabled = admin;
            junk.Click += delegate { DisableJunkServices(); };
            serviceActions.Controls.Add(junk);

            statusLabel = new Label();
            statusLabel.AutoSize = false;
            statusLabel.Location = new Point(24, 570);
            statusLabel.Size = new Size(892, 54);
            statusLabel.ForeColor = Ui.Muted;
            statusLabel.Text = "";
            Controls.Add(statusLabel);

            ShowTab(true);
            RefreshAll();
        }

        static bool IsAdministrator()
        {
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    WindowsPrincipal principal = new WindowsPrincipal(identity);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        void Elevate()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath);
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                Process.Start(psi);
                Application.Exit();
            }
            catch (Exception)
            {
            }
        }

        void ShowTab(bool startup)
        {
            showingStartup = startup;
            lvStartup.Visible = startup;
            lvServices.Visible = !startup;
            startupActions.Visible = startup;
            serviceActions.Visible = !startup;
            Ui.StyleTab(tabStartup, startup);
            Ui.StyleTab(tabServices, !startup);
            if (startup) FitLastColumn(lvStartup);
            else FitLastColumn(lvServices);
            listHeader.Invalidate();
            UpdateCounts();
            if (startup) UpdateStartupSelection();
            else UpdateServiceSelection();
        }

        void RefreshAll()
        {
            Cursor previous = Cursor;
            Cursor = Cursors.WaitCursor;
            try
            {
                startupItems = StartupCatalog.Load();
                serviceItems = ServiceCatalog.Load();
                ApplyFilter();
            }
            finally
            {
                Cursor = previous;
            }
        }

        void ListHeader_Paint(object sender, PaintEventArgs e)
        {
            ListView lv = showingStartup ? lvStartup : lvServices;

            e.Graphics.Clear(Color.FromArgb(24, 25, 31));

            int x = 0;
            using (Pen line = new Pen(Ui.Border))
            {
                foreach (ColumnHeader column in lv.Columns)
                {
                    int width = column.Width;
                    Rectangle textBounds = new Rectangle(x + 7, 0,
                        Math.Max(0, width - 12), listHeader.Height - 1);

                    TextRenderer.DrawText(e.Graphics, column.Text, listHeader.Font,
                        textBounds, Color.FromArgb(200, 203, 215),
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                    if (x + width < listHeader.Width)
                        e.Graphics.DrawLine(line, x + width - 1, 7,
                            x + width - 1, listHeader.Height - 8);

                    x += width;
                }

                e.Graphics.DrawLine(line, 0, listHeader.Height - 1,
                    listHeader.Width, listHeader.Height - 1);
            }
        }

        void FitLastColumn(ListView lv)
        {
            if (lv.Columns.Count == 0) return;

            int used = 0;
            for (int i = 0; i < lv.Columns.Count - 1; i++)
                used += lv.Columns[i].Width;

            NativeRect rect;
            int available = lv.ClientSize.Width;
            if (GetClientRect(lv.Handle, out rect))
                available = rect.Right - rect.Left;

            int width = available - used;
            if ((GetWindowLong(lv.Handle, -16) & 0x00200000) != 0)
                width -= 2;
            if (width < 80) width = 80;
            if (lv.Columns[lv.Columns.Count - 1].Width != width)
                lv.Columns[lv.Columns.Count - 1].Width = width;

            ShowScrollBar(lv.Handle, 0, false);

            if (listHeader != null) listHeader.Invalidate();
        }

        void ApplyFilter()
        {
            string query = search.Text.Trim();

            lvStartup.BeginUpdate();
            lvStartup.Items.Clear();
            foreach (StartupEntry entry in startupItems)
            {
                if (!MatchesStartup(entry, query)) continue;
                ListViewItem item = new ListViewItem(entry.Name);
                item.SubItems.Add(entry.Enabled ? "Enabled" : "Disabled");
                item.SubItems.Add(string.IsNullOrEmpty(entry.Publisher) ? "-" : entry.Publisher);
                item.SubItems.Add(entry.Location);
                item.SubItems.Add(entry.Command);
                item.Tag = entry;
                item.ForeColor = entry.Enabled ? Ui.Text : Color.FromArgb(135, 138, 150);
                lvStartup.Items.Add(item);
            }
            lvStartup.EndUpdate();
            FitLastColumn(lvStartup);

            lvServices.BeginUpdate();
            lvServices.Items.Clear();
            foreach (ServiceEntry entry in serviceItems)
            {
                if (!MatchesService(entry, query)) continue;
                ListViewItem item = new ListViewItem(entry.Name);
                item.SubItems.Add(entry.DisplayName);
                item.SubItems.Add(entry.Status);
                item.SubItems.Add(entry.StartType);
                item.SubItems.Add(entry.Protected ? "Protected" : "Safe");
                item.SubItems.Add(string.IsNullOrEmpty(entry.Publisher) ? "-" : entry.Publisher);
                item.Tag = entry;
                if (entry.Protected) item.ForeColor = Color.FromArgb(225, 165, 120);
                else item.ForeColor = Ui.Text;
                lvServices.Items.Add(item);
            }
            lvServices.EndUpdate();
            FitLastColumn(lvServices);

            UpdateCounts();

            if (statusLabel == null) return;
            if (showingStartup)
            {
                if (lvStartup.SelectedItems.Count == 0)
                    statusLabel.Text = "Select startup items, then use Enable, Disable or Remove.";
            }
            else if (lvServices.SelectedItems.Count == 0)
            {
                statusLabel.Text = "Select a service to change its startup type or start/stop it.";
            }
        }

        static bool MatchesStartup(StartupEntry entry, string query)
        {
            if (query.Length == 0) return true;
            return Contains(entry.Name, query) || Contains(entry.Command, query) ||
                   Contains(entry.Publisher, query) || Contains(entry.Location, query);
        }

        static bool MatchesService(ServiceEntry entry, string query)
        {
            if (query.Length == 0) return true;
            return Contains(entry.Name, query) || Contains(entry.DisplayName, query) ||
                   Contains(entry.Publisher, query) || Contains(entry.StartType, query) ||
                   Contains(entry.Status, query);
        }

        static bool Contains(string text, string query)
        {
            return !string.IsNullOrEmpty(text) &&
                text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        void UpdateCounts()
        {
            bool filtered = search.Text.Trim().Length > 0;

            if (showingStartup)
            {
                int enabled = 0;
                foreach (ListViewItem item in lvStartup.Items)
                {
                    StartupEntry entry = item.Tag as StartupEntry;
                    if (entry != null && entry.Enabled) enabled++;
                }

                countLabel.Text = filtered
                    ? "Showing " + lvStartup.Items.Count + " of " +
                      startupItems.Count + " startup items - " + enabled + " enabled"
                    : startupItems.Count + " startup items - " + enabled + " enabled";
            }
            else
            {
                int running = 0;
                foreach (ListViewItem item in lvServices.Items)
                {
                    ServiceEntry entry = item.Tag as ServiceEntry;
                    if (entry != null && entry.Status == "Running") running++;
                }

                countLabel.Text = filtered
                    ? "Showing " + lvServices.Items.Count + " of " +
                      serviceItems.Count + " services - " + running + " running"
                    : serviceItems.Count + " services - " + running + " running";
            }
        }

        void UpdateStartupSelection()
        {
            int count = lvStartup.SelectedItems.Count;
            if (count == 0)
            {
                statusLabel.Text = "Select startup items, then use Enable, Disable or Remove.";
                return;
            }

            if (count == 1)
            {
                StartupEntry entry = (StartupEntry)lvStartup.SelectedItems[0].Tag;
                statusLabel.Text = entry.Name + ": " + entry.Command;
            }
            else
            {
                statusLabel.Text = count + " startup items selected.";
            }
        }

        List<StartupEntry> SelectedStartup()
        {
            List<StartupEntry> list = new List<StartupEntry>();
            foreach (ListViewItem item in lvStartup.SelectedItems)
                list.Add((StartupEntry)item.Tag);
            return list;
        }

        void SetSelectedStartup(bool enable)
        {
            List<StartupEntry> selected = SelectedStartup();
            if (selected.Count == 0)
            {
                MessageBox.Show("Select one or more startup items first.",
                    "Startup Controller", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (selected.Count > 1)
            {
                string action = enable ? "Enable " : "Disable ";
                if (MessageBox.Show(action + selected.Count + " selected startup entries?",
                    "Startup Controller", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question) != DialogResult.Yes)
                    return;
            }

            int changed = 0;
            StringBuilder errors = new StringBuilder();
            foreach (StartupEntry entry in selected)
            {
                try
                {
                    StartupCatalog.SetEnabled(entry, enable);
                    changed++;
                }
                catch (Exception ex)
                {
                    errors.AppendLine(entry.Name + ": " + ex.Message);
                }
            }

            RefreshAll();
            if (errors.Length > 0)
            {
                MessageBox.Show("Some items could not be changed:\n\n" + errors,
                    "Startup Controller", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else
            {
                statusLabel.Text = changed + " startup item(s) " +
                    (enable ? "enabled." : "disabled.");
            }
        }

        void RemoveSelectedStartup()
        {
            List<StartupEntry> selected = SelectedStartup();
            if (selected.Count == 0)
            {
                MessageBox.Show("Select one or more startup items first.",
                    "Startup Controller", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string message = "Remove " + selected.Count +
                " startup entry/entries?\n\nThis deletes the startup entry, not the app itself.";
            if (selected.Count <= 8)
            {
                StringBuilder names = new StringBuilder();
                foreach (StartupEntry entry in selected)
                    names.AppendLine("- " + entry.Name);
                message += "\n\n" + names;
            }

            if (MessageBox.Show(message, "Remove startup entries",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            StringBuilder errors = new StringBuilder();
            int removed = 0;
            foreach (StartupEntry entry in selected)
            {
                try
                {
                    StartupCatalog.Remove(entry);
                    removed++;
                }
                catch (Exception ex)
                {
                    errors.AppendLine(entry.Name + ": " + ex.Message);
                }
            }

            RefreshAll();
            if (errors.Length > 0)
            {
                MessageBox.Show("Some entries could not be removed:\n\n" + errors,
                    "Startup Controller", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else
            {
                statusLabel.Text = removed + " startup entry/entries removed.";
            }
        }

        void DisableThirdParty()
        {
            List<StartupEntry> targets = new List<StartupEntry>();
            foreach (StartupEntry entry in startupItems)
            {
                if (!entry.Enabled) continue;
                if (string.IsNullOrEmpty(entry.Publisher)) continue;
                if (entry.Publisher.IndexOf("Microsoft", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (entry.Publisher.IndexOf("Windows", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (LooksLikeSecurity(entry.Publisher)) continue;
                targets.Add(entry);
            }

            if (targets.Count == 0)
            {
                MessageBox.Show("No third-party startup entries were found.",
                    "Startup Controller", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            StringBuilder names = new StringBuilder();
            int shown = 0;
            foreach (StartupEntry entry in targets)
            {
                if (shown++ >= 12) { names.AppendLine("..."); break; }
                names.AppendLine("- " + entry.Name);
            }

            string message = "Disable " + targets.Count + " third-party startup item(s)?\n\n" +
                names + "\nSecurity software is skipped. You can re-enable anything here later.";
            if (MessageBox.Show(message, "Disable third-party startup",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            StringBuilder errors = new StringBuilder();
            int changed = 0;
            foreach (StartupEntry entry in targets)
            {
                try
                {
                    StartupCatalog.SetEnabled(entry, false);
                    changed++;
                }
                catch (Exception ex)
                {
                    errors.AppendLine(entry.Name + ": " + ex.Message);
                }
            }

            RefreshAll();
            statusLabel.Text = changed + " third-party startup item(s) disabled.";
            if (errors.Length > 0)
            {
                MessageBox.Show("Some items could not be disabled:\n\n" + errors,
                    "Startup Controller", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        static bool LooksLikeSecurity(string publisher)
        {
            string[] keys = new string[]
            {
                "kaspersky", "eset", "avast", "avg", "bitdefender", "malwarebytes",
                "norton", "mcafee", "sophos", "trend micro", "webroot", "f-secure",
                "g data", "comodo", "avira", "dr.web", "crowdstrike", "sentinelone",
                "carbon black", "360"
            };

            foreach (string key in keys)
                if (publisher.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            return false;
        }

        void UpdateServiceSelection()
        {
            bool canOperate = admin && lvServices.SelectedItems.Count == 1;
            if (lvServices.SelectedItems.Count != 1)
            {
                btnStart.Enabled = false;
                btnStop.Enabled = false;
                btnApply.Enabled = false;
                startType.Enabled = false;
                startType.ForeColor = Color.FromArgb(100, 102, 112);
                startType.SelectedIndex = 0;
                statusLabel.Text = "Select a service to change its startup type or start/stop it.";
                return;
            }

            ServiceEntry entry = (ServiceEntry)lvServices.SelectedItems[0].Tag;
            bool allowed = canOperate && !entry.Protected;
            startType.Enabled = allowed;
            startType.ForeColor = allowed ? Ui.Text : Color.FromArgb(100, 102, 112);
            btnApply.Enabled = allowed;
            btnStart.Enabled = allowed && entry.Status != "Running";
            btnStop.Enabled = allowed && entry.Status == "Running";

            if (entry.StartValue == 2) startType.SelectedIndex = 1;
            else if (entry.StartValue == 3) startType.SelectedIndex = 2;
            else if (entry.StartValue == 4) startType.SelectedIndex = 3;
            else startType.SelectedIndex = 0;

            if (entry.Protected)
            {
                statusLabel.Text = entry.DisplayName +
                    " is a protected Windows service and cannot be changed here.";
            }
            else if (!admin)
            {
                statusLabel.Text = "Restart as administrator to change services. " +
                    entry.DisplayName + " - " + entry.Status + ".";
            }
            else
            {
                statusLabel.Text = entry.DisplayName + " - " + entry.Status +
                    " - " + entry.StartType +
                    (string.IsNullOrEmpty(entry.Description) ? "" : " - " + entry.Description);
            }
        }

        ServiceEntry SelectedService()
        {
            if (lvServices.SelectedItems.Count != 1) return null;
            return (ServiceEntry)lvServices.SelectedItems[0].Tag;
        }

        void ApplyStartType()
        {
            ServiceEntry entry = SelectedService();
            if (entry == null) return;
            if (entry.Protected)
            {
                MessageBox.Show("This is a protected Windows service.",
                    "Startup Controller", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (startType.SelectedIndex <= 0) return;

            int start = startType.SelectedIndex == 1 ? 2
                      : startType.SelectedIndex == 2 ? 3 : 4;
            string text = start == 2 ? "Automatic" : start == 3 ? "Manual" : "Disabled";

            if (start == 4 &&
                MessageBox.Show("Disable service \"" + entry.DisplayName + "\"?\n\n" +
                    "It will also be stopped if it is running.",
                    "Disable service", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            try
            {
                ServiceCatalog.SetStartType(entry, start);
                if (start == 4 && entry.Status == "Running")
                {
                    try { ServiceCatalog.Stop(entry.Name); }
                    catch (Exception) { }
                }
                RefreshAll();
                statusLabel.Text = entry.DisplayName + " is now set to " + text + ".";
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not change the service:\n\n" + ex.Message,
                    "Startup Controller", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void StartSelectedService()
        {
            ServiceEntry entry = SelectedService();
            if (entry == null || entry.Protected) return;
            try
            {
                ServiceCatalog.Start(entry.Name);
                RefreshAll();
                statusLabel.Text = entry.DisplayName + " started.";
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not start the service:\n\n" + ex.Message,
                    "Startup Controller", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void StopSelectedService()
        {
            ServiceEntry entry = SelectedService();
            if (entry == null || entry.Protected) return;
            try
            {
                ServiceCatalog.Stop(entry.Name);
                RefreshAll();
                statusLabel.Text = entry.DisplayName + " stopped.";
            }
            catch (Exception ex)
            {
                MessageBox.Show("Could not stop the service:\n\n" + ex.Message,
                    "Startup Controller", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void DisableJunkServices()
        {
            List<ServiceEntry> targets = new List<ServiceEntry>();
            foreach (string name in ServiceCatalog.JunkServices)
            {
                foreach (ServiceEntry entry in serviceItems)
                {
                    if (!string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (entry.Protected || entry.StartValue == 4) break;
                    targets.Add(entry);
                    break;
                }
            }

            if (targets.Count == 0)
            {
                MessageBox.Show("No junk services were found, or they are already disabled.",
                    "Startup Controller", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            StringBuilder names = new StringBuilder();
            foreach (ServiceEntry entry in targets)
                names.AppendLine("- " + entry.DisplayName);

            if (MessageBox.Show("Disable " + targets.Count + " optional service(s)?\n\n" +
                names + "\nThese are telemetry, Xbox, fax and similar extras. " +
                "You can set them back to Manual or Automatic here.",
                "Disable junk services", MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) != DialogResult.Yes)
                return;

            StringBuilder errors = new StringBuilder();
            int changed = 0;
            foreach (ServiceEntry entry in targets)
            {
                try
                {
                    ServiceCatalog.SetStartType(entry, 4);
                    if (entry.Status == "Running")
                    {
                        try { ServiceCatalog.Stop(entry.Name); }
                        catch (Exception) { }
                    }
                    changed++;
                }
                catch (Exception ex)
                {
                    errors.AppendLine(entry.Name + ": " + ex.Message);
                }
            }

            RefreshAll();
            statusLabel.Text = changed + " optional service(s) disabled.";
            if (errors.Length > 0)
            {
                MessageBox.Show("Some services could not be changed:\n\n" + errors,
                    "Startup Controller", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            FitLastColumn(lvStartup);
            FitLastColumn(lvServices);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SendMessage(search.Handle, EM_SETCUEBANNER, (IntPtr)1,
                "Search startup apps and services...");
            SetWindowTheme(lvStartup.Handle, "DarkMode_Explorer", null);
            SetWindowTheme(lvServices.Handle, "DarkMode_Explorer", null);
            SetWindowTheme(startType.Handle, "DarkMode_Explorer", null);

            int dark = 1;
            DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
            DwmSetWindowAttribute(Handle, 19, ref dark, sizeof(int));
        }
    }

    static class Program
    {
        [STAThread]
        static void Main()
        {
            try { SetProcessDPIAware(); }
            catch (Exception) { }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }

        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();
    }
}
