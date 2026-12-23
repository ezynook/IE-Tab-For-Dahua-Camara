// IE Viewer
// A small tabbed browser that uses the Internet Explorer 11 engine (MSHTML / WebBrowser control),
// which still ships with Windows 10 and 11. Legacy web UIs that need ActiveX plug-ins
// (for example Dahua camera / NVR web pages) keep working in it.
//
// Written in C# 5 on purpose, so it can be compiled with the csc.exe that is already part of
// Windows (.NET Framework 4.x) - see build.bat. No extra runtime or SDK is required.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("IE Viewer")]
[assembly: System.Reflection.AssemblyProduct("IE Viewer")]
[assembly: System.Reflection.AssemblyDescription("Browser using the Internet Explorer 11 engine for legacy ActiveX web pages")]
[assembly: System.Reflection.AssemblyVersion("1.2.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.2.0.0")]

namespace IEViewer
{
    static class Program
    {
        internal const string AppName = "IE Viewer";
        internal const string Protocol = "ieview";

        internal static string PipeName
        {
            get { return "IEViewer_" + Environment.UserName; }
        }

        [DllImport("user32.dll")]
        static extern bool AllowSetForegroundWindow(int dwProcessId);

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length == 1 && args[0].Equals("/register", StringComparison.OrdinalIgnoreCase))
            {
                Setup.Register();
                return 0;
            }
            if (args.Length == 1 && args[0].Equals("/unregister", StringComparison.OrdinalIgnoreCase))
            {
                Setup.Unregister();
                return 0;
            }

            bool newWindow = false;
            string url = args.Length > 0 ? Setup.ParseIncoming(string.Join(" ", args), out newWindow) : "";

            bool createdNew;
            using (Mutex mutex = new Mutex(true, "Local\\IEViewer_SingleInstance", out createdNew))
            {
                // Already running: hand the URL to the existing window and quit.
                if (!createdNew && SendToRunningInstance((newWindow && url.Length > 0 ? Setup.NewWindowPrefix : "") + url))
                    return 0;

                Setup.Register();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
                {
                    MessageBox.Show("เกิดข้อผิดพลาด: " + e.Exception.Message, AppName,
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                };
                WindowManager.Run(url, newWindow, createdNew);
            }
            return 0;
        }

        static bool SendToRunningInstance(string url)
        {
            try
            {
                AllowSetForegroundWindow(-1); // ASFW_ANY: let the running window come to the front
                using (NamedPipeClientStream client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out))
                {
                    client.Connect(3000);
                    byte[] data = Encoding.UTF8.GetBytes(url ?? "");
                    client.Write(data, 0, data.Length);
                    client.Flush();
                    client.WaitForPipeDrain();
                }
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    // ------------------------------------------------------------------------------------------
    // Registry setup, URL helpers, settings files
    // ------------------------------------------------------------------------------------------
    static class Setup
    {
        const string EmulationKey = @"Software\Microsoft\Internet Explorer\Main\FeatureControl\FEATURE_BROWSER_EMULATION";
        const string ZoneRangesKey = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings\ZoneMap\Ranges";
        const string TrustedZoneKey = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings\Zones\2";
        const string ZoneBackupKey = @"Software\IEViewer\TrustedZoneBackup";
        const int TrustedSitesZone = 2;

        // ActiveX settings of the Trusted Sites zone that camera plug-ins need
        // (the same ones the user would otherwise set in Internet Options > Custom level).
        // 0 = Enable, 3 = Disable. Only the Trusted Sites zone is touched, never the Internet zone.
        static readonly KeyValuePair<string, int>[] TrustedZoneActiveX = new KeyValuePair<string, int>[]
        {
            new KeyValuePair<string, int>("1001", 0), // Download signed ActiveX controls
            new KeyValuePair<string, int>("1004", 0), // Download unsigned ActiveX controls
            new KeyValuePair<string, int>("1200", 0), // Run ActiveX controls and plug-ins
            new KeyValuePair<string, int>("1201", 0), // Initialize and script ActiveX controls not marked as safe for scripting
            new KeyValuePair<string, int>("1405", 0), // Script ActiveX controls marked safe for scripting
            new KeyValuePair<string, int>("1208", 0), // Allow previously unused ActiveX controls to run without prompt
            new KeyValuePair<string, int>("120B", 3), // Only allow approved domains to use ActiveX without prompt: Disable
            new KeyValuePair<string, int>("2201", 0), // Automatic prompting for ActiveX controls
        };

        internal static string DataDir
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "IEViewer");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        // Per-user registration, no admin rights needed:
        //  1) make the WebBrowser control in this exe behave like real IE11 (default would be IE7 mode)
        //  2) register the ieview: URL protocol used by the Chrome/Edge extension
        //  3) allow ActiveX in the Trusted Sites zone, so no manual Internet Options step is needed
        internal static void Register()
        {
            EnableActiveXInTrustedSites();

            try
            {
                string exe = Application.ExecutablePath;
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(EmulationKey))
                    k.SetValue(Path.GetFileName(exe), 11000, RegistryValueKind.DWord);

                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + Program.Protocol))
                {
                    k.SetValue("", "URL:IE Viewer Protocol");
                    k.SetValue("URL Protocol", "");
                    using (RegistryKey icon = k.CreateSubKey("DefaultIcon"))
                        icon.SetValue("", "\"" + exe + "\",0");
                    using (RegistryKey cmd = k.CreateSubKey(@"shell\open\command"))
                        cmd.SetValue("", "\"" + exe + "\" \"%1\"");
                }
            }
            catch (Exception)
            {
                // Registration problems should never stop the browser from starting.
            }
        }

        internal static void Unregister()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(EmulationKey, true))
                {
                    if (k != null)
                        k.DeleteValue(Path.GetFileName(Application.ExecutablePath), false);
                }
                Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\" + Program.Protocol, false);
            }
            catch (Exception)
            {
            }
            RestoreTrustedSitesSettings();
        }

        // Sets the Trusted Sites zone ActiveX options for the current user (no admin rights needed).
        // The original values are saved once, so uninstall.bat can put them back.
        // Runs on every start, so it also applies to existing installs and re-applies if reset.
        internal static void EnableActiveXInTrustedSites()
        {
            try
            {
                using (RegistryKey zone = Registry.CurrentUser.CreateSubKey(TrustedZoneKey))
                {
                    bool backedUp;
                    using (RegistryKey existing = Registry.CurrentUser.OpenSubKey(ZoneBackupKey))
                        backedUp = existing != null;
                    if (!backedUp)
                    {
                        using (RegistryKey backup = Registry.CurrentUser.CreateSubKey(ZoneBackupKey))
                        {
                            foreach (KeyValuePair<string, int> s in TrustedZoneActiveX)
                            {
                                object old = zone.GetValue(s.Key);
                                if (old is int)
                                    backup.SetValue(s.Key, (int)old, RegistryValueKind.DWord);
                                else
                                    backup.SetValue(s.Key, "", RegistryValueKind.String); // value did not exist
                            }
                        }
                    }

                    foreach (KeyValuePair<string, int> s in TrustedZoneActiveX)
                        zone.SetValue(s.Key, s.Value, RegistryValueKind.DWord);
                }
            }
            catch (Exception)
            {
                // Zone settings may be locked by company Group Policy; the browser still works without them.
            }
        }

        static void RestoreTrustedSitesSettings()
        {
            try
            {
                using (RegistryKey backup = Registry.CurrentUser.OpenSubKey(ZoneBackupKey))
                {
                    if (backup == null)
                        return;
                    using (RegistryKey zone = Registry.CurrentUser.CreateSubKey(TrustedZoneKey))
                    {
                        foreach (string name in backup.GetValueNames())
                        {
                            object old = backup.GetValue(name);
                            if (old is int)
                                zone.SetValue(name, (int)old, RegistryValueKind.DWord);
                            else
                                zone.DeleteValue(name, false);
                        }
                    }
                }
                Registry.CurrentUser.DeleteSubKeyTree(@"Software\IEViewer", false);
            }
            catch (Exception)
            {
            }
        }

        // URL typed by the user in the address bar.
        internal static string NormalizeAddress(string s)
        {
            s = (s ?? "").Trim();
            if (s.Length == 0)
                return "";
            if (s.IndexOf("://", StringComparison.Ordinal) > 0
                || s.StartsWith("about:", StringComparison.OrdinalIgnoreCase)
                || s.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                return s;
            return "http://" + s;
        }

        // "ieview:window:<url>" = open the page in a new window (sent by the Chrome/Edge extension).
        internal const string NewWindowPrefix = "window:";

        internal static string NormalizeIncoming(string s)
        {
            bool newWindow;
            return ParseIncoming(s, out newWindow);
        }

        // URL coming from outside (command line / ieview: link from Chrome or Edge).
        // Only http and https are accepted, so a web page cannot use ieview: to open local files.
        internal static string ParseIncoming(string s, out bool newWindow)
        {
            newWindow = false;
            s = (s ?? "").Trim().Trim('"').Trim();
            if (s.StartsWith(Program.Protocol + ":", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(Program.Protocol.Length + 1);
                if (s.IndexOf("://", StringComparison.Ordinal) < 0)
                {
                    try { s = Uri.UnescapeDataString(s); }
                    catch (Exception) { }
                }
                s = s.TrimStart('/');
            }
            if (s.StartsWith(NewWindowPrefix, StringComparison.OrdinalIgnoreCase))
            {
                newWindow = true;
                s = s.Substring(NewWindowPrefix.Length).TrimStart('/');
                if (s.IndexOf("://", StringComparison.Ordinal) < 0)
                {
                    try { s = Uri.UnescapeDataString(s); }
                    catch (Exception) { }
                }
            }
            s = NormalizeAddress(s);
            Uri u;
            if (s.Length == 0 || !Uri.TryCreate(s, UriKind.Absolute, out u))
                return "";
            if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps)
                return "";
            return u.AbsoluteUri;
        }

        // Adds an IPv4 address to the Trusted Sites zone of the current user (all schemes).
        // Returns false if the address was already listed (its zone is then set to Trusted Sites).
        internal static bool AddTrustedRange(string ip)
        {
            using (RegistryKey ranges = Registry.CurrentUser.CreateSubKey(ZoneRangesKey))
            {
                HashSet<string> names = new HashSet<string>(ranges.GetSubKeyNames(), StringComparer.OrdinalIgnoreCase);
                foreach (string name in names)
                {
                    using (RegistryKey r = ranges.OpenSubKey(name, true))
                    {
                        if (r == null)
                            continue;
                        object v = r.GetValue(":Range");
                        if (v != null && string.Equals(v.ToString(), ip, StringComparison.OrdinalIgnoreCase))
                        {
                            r.SetValue("*", TrustedSitesZone, RegistryValueKind.DWord);
                            return false;
                        }
                    }
                }

                int i = 1;
                while (names.Contains("Range" + i))
                    i++;
                using (RegistryKey r = ranges.CreateSubKey("Range" + i))
                {
                    r.SetValue(":Range", ip, RegistryValueKind.String);
                    r.SetValue("*", TrustedSitesZone, RegistryValueKind.DWord);
                }
                return true;
            }
        }

        internal static void OpenInternetOptionsSecurityTab()
        {
            try
            {
                Process.Start("rundll32.exe", "shell32.dll,Control_RunDLL inetcpl.cpl,,1");
            }
            catch (Exception ex)
            {
                MessageBox.Show("เปิด Internet Options ไม่ได้: " + ex.Message, Program.AppName);
            }
        }
    }

    // Favorites are kept in a plain text file the user can edit: one "Name|URL" per line.
    static class Favorites
    {
        internal static string FilePath
        {
            get { return Path.Combine(Setup.DataDir, "favorites.txt"); }
        }

        static void EnsureFile()
        {
            if (File.Exists(FilePath))
                return;
            File.WriteAllText(FilePath,
                "# รายการโปรดของ IE Viewer  (บรรทัดละ 1 รายการ รูปแบบ  ชื่อ|URL)\r\n" +
                "# รายการแรกจะใช้เป็นหน้าแรก (ปุ่ม Home และตอนเปิดโปรแกรม)\r\n" +
                "# ตัวอย่าง:\r\n" +
                "# กล้องหน้าร้าน|http://192.168.1.108\r\n",
                new UTF8Encoding(true));
        }

        internal static List<KeyValuePair<string, string>> Load()
        {
            List<KeyValuePair<string, string>> list = new List<KeyValuePair<string, string>>();
            try
            {
                EnsureFile();
                foreach (string raw in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#"))
                        continue;
                    int bar = line.IndexOf('|');
                    string name = bar >= 0 ? line.Substring(0, bar).Trim() : "";
                    string url = bar >= 0 ? line.Substring(bar + 1).Trim() : line;
                    if (url.Length == 0)
                        continue;
                    list.Add(new KeyValuePair<string, string>(name.Length > 0 ? name : url, url));
                }
            }
            catch (Exception)
            {
            }
            return list;
        }

        // Identifies a camera: host and port ("192.168.1.108:80"). Empty for non-web addresses.
        internal static string DeviceKey(Uri u)
        {
            if (u == null || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps))
                return "";
            return u.Host.ToLowerInvariant() + ":" + u.Port;
        }

        internal static string DeviceKey(string url)
        {
            Uri u;
            return Uri.TryCreate(Setup.NormalizeAddress(url), UriKind.Absolute, out u) ? DeviceKey(u) : "";
        }

        internal static void Add(string name, string url)
        {
            EnsureFile();
            File.AppendAllText(FilePath, name.Replace("|", " ") + "|" + url + "\r\n", Encoding.UTF8);
        }
    }

    // One window as saved in the session file.
    class SavedWindow
    {
        public Rectangle Bounds = Rectangle.Empty; // empty = let Windows place it
        public bool Maximized;
        public List<string> Urls = new List<string>();
        public string Layout = "1x1";           // ViewLayout.Id
        public List<int> Cells = new List<int>(); // per cell: index into Urls, -1 = empty
        public bool CameraList;
        public bool AutoStream = true;
    }

    // Windows and tabs that were open when the program closed, reopened on the next start.
    // session.txt: a "[window] x,y,width,height,maximized,layout,cells,cameralist,autostream" line, then one URL per line,
    // per window. cells = "0;2;-1": which URL is in each cell of the layout (trailing settings are optional in old files).
    static class Session
    {
        static string FilePath
        {
            get { return Path.Combine(Setup.DataDir, "session.txt"); }
        }

        internal static List<SavedWindow> Load()
        {
            List<SavedWindow> windows = new List<SavedWindow>();
            try
            {
                if (!File.Exists(FilePath))
                    return windows;
                SavedWindow cur = null;
                foreach (string raw in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.StartsWith("[window]", StringComparison.OrdinalIgnoreCase))
                    {
                        cur = new SavedWindow();
                        windows.Add(cur);
                        string[] v = line.Substring(8).Split(',');
                        int x, y, w, h;
                        if (v.Length >= 4 && int.TryParse(v[0].Trim(), out x) && int.TryParse(v[1].Trim(), out y)
                            && int.TryParse(v[2].Trim(), out w) && int.TryParse(v[3].Trim(), out h) && w > 200 && h > 150)
                            cur.Bounds = new Rectangle(x, y, w, h);
                        cur.Maximized = v.Length >= 5 && v[4].Trim() == "1";
                        if (v.Length >= 8)
                        {
                            cur.Layout = v[5].Trim();
                            foreach (string c in v[6].Split(';'))
                            {
                                int index;
                                cur.Cells.Add(int.TryParse(c, out index) ? index : -1);
                            }
                            cur.CameraList = v[7].Trim() == "1";
                            cur.AutoStream = v.Length < 9 || v[8].Trim() != "0";
                        }
                        continue;
                    }
                    string url = Setup.NormalizeIncoming(line); // http/https only
                    if (url.Length == 0)
                        continue;
                    if (cur == null) // file written by an older version: URLs only
                    {
                        cur = new SavedWindow();
                        windows.Add(cur);
                    }
                    cur.Urls.Add(url);
                }
            }
            catch (Exception)
            {
            }
            windows.RemoveAll(delegate(SavedWindow w) { return w.Urls.Count == 0; });
            return windows;
        }

        internal static void Save(List<SavedWindow> windows)
        {
            try
            {
                List<string> lines = new List<string>();
                foreach (SavedWindow w in windows)
                {
                    Rectangle b = w.Bounds;
                    lines.Add("[window] " + b.X + "," + b.Y + "," + b.Width + "," + b.Height + "," + (w.Maximized ? "1" : "0")
                        + "," + w.Layout + "," + string.Join(";", w.Cells) + "," + (w.CameraList ? "1" : "0") + "," + (w.AutoStream ? "1" : "0"));
                    lines.AddRange(w.Urls);
                }
                File.WriteAllLines(FilePath, lines.ToArray(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }
    }

    // ------------------------------------------------------------------------------------------
    // All browser windows of this process: open / arrange / session / messages from Chrome-Edge
    // ------------------------------------------------------------------------------------------
    static class WindowManager
    {
        static readonly List<MainForm> windows = new List<MainForm>();
        static MainForm lastActive;
        static ApplicationContext context;
        static SynchronizationContext ui;
        static bool sessionFinal; // session already saved for an app / Windows shutdown

        internal static void Run(string startUrl, bool newWindow, bool isPrimaryInstance)
        {
            context = new ApplicationContext();

            List<SavedWindow> saved = Session.Load();
            for (int i = 0; i < saved.Count; i++)
                Open(saved[i].Urls, saved[i], null, i == 0 && !newWindow ? startUrl : "");
            if (newWindow && startUrl.Length > 0 && windows.Count > 0)
            {
                MainForm owner;
                if (FindTab(startUrl, out owner) == null)
                {
                    List<string> one = new List<string>();
                    one.Add(startUrl);
                    Open(one, null, windows[windows.Count - 1], "");
                }
            }
            if (windows.Count == 0)
            {
                List<string> first = new List<string>();
                first.Add(startUrl.Length > 0 ? startUrl : MainForm.HomeUrl());
                Open(first, null, null, "");
            }

            ui = SynchronizationContext.Current; // installed by WinForms when the first window was created
            if (isPrimaryInstance)
                StartPipeServer();
            Application.Run(context);
        }

        // Opens a new window. placement = saved position, from = window to cascade from (both optional).
        // urls empty = one blank tab with the cursor in the address box.
        internal static MainForm Open(List<string> urls, SavedWindow placement, MainForm from, string pendingUrl)
        {
            MainForm f = new MainForm(urls, pendingUrl, placement);
            if (placement != null && !placement.Bounds.IsEmpty && IsOnScreen(placement.Bounds))
            {
                f.StartPosition = FormStartPosition.Manual;
                f.Bounds = placement.Bounds;
                if (placement.Maximized)
                    f.WindowState = FormWindowState.Maximized;
            }
            else if (from != null && from.WindowState == FormWindowState.Normal)
            {
                Rectangle area = Screen.FromControl(from).WorkingArea;
                Point p = new Point(from.Left + 32, from.Top + 32);
                if (p.X + 400 > area.Right || p.Y + 300 > area.Bottom)
                    p = area.Location;
                f.StartPosition = FormStartPosition.Manual;
                f.Location = p;
                f.Size = from.Size;
            }
            else if (placement != null && placement.Maximized)
            {
                f.WindowState = FormWindowState.Maximized;
            }

            windows.Add(f);
            f.Activated += delegate { lastActive = f; };
            f.FormClosing += OnWindowClosing;
            f.FormClosed += OnWindowClosed;
            f.Show();
            return f;
        }

        static bool IsOnScreen(Rectangle r)
        {
            foreach (Screen sc in Screen.AllScreens)
            {
                Rectangle i = Rectangle.Intersect(sc.WorkingArea, r);
                if (i.Width >= 200 && i.Height >= 100)
                    return true;
            }
            return false;
        }

        internal static List<MainForm> Windows
        {
            get { return new List<MainForm>(windows); }
        }

        // Closing one of several windows = the user does not want it back, so it is left out of the session.
        // Closing the last window, or Windows shutting down, saves everything that is still open.
        static void OnWindowClosing(object sender, FormClosingEventArgs e)
        {
            if (e.Cancel || sessionFinal)
                return;
            if (e.CloseReason != CloseReason.UserClosing)
            {
                SaveSession(null);
                sessionFinal = true;
            }
            else if (windows.Count == 1)
            {
                SaveSession(null);
            }
        }

        static void OnWindowClosed(object sender, FormClosedEventArgs e)
        {
            MainForm f = (MainForm)sender;
            windows.Remove(f);
            if (lastActive == f)
                lastActive = windows.Count > 0 ? windows[windows.Count - 1] : null;
            if (windows.Count == 0)
            {
                context.ExitThread();
                return;
            }
            if (!sessionFinal && e.CloseReason == CloseReason.UserClosing)
                SaveSession(null);
        }

        static void SaveSession(MainForm skip)
        {
            List<SavedWindow> list = new List<SavedWindow>();
            foreach (MainForm f in windows)
            {
                if (f == skip)
                    continue;
                SavedWindow w = f.ToSavedWindow();
                if (w.Urls.Count > 0)
                    list.Add(w);
            }
            Session.Save(list);
        }

        // Finds the tab showing this camera in any window.
        internal static BrowserTab FindTab(string url, out MainForm owner)
        {
            foreach (MainForm f in windows)
            {
                BrowserTab t = f.FindTabFor(url);
                if (t != null)
                {
                    owner = f;
                    return t;
                }
            }
            owner = null;
            return null;
        }

        // Every favorite camera in its own window, then the windows are arranged over the screens.
        internal static void OpenAllFavoritesInWindows(MainForm from)
        {
            List<KeyValuePair<string, string>> favs = Favorites.Load();
            if (favs.Count == 0)
            {
                MessageBox.Show(from, "ยังไม่มีรายการโปรด\r\nเปิดหน้ากล้องแล้วกด ★ รายการโปรด → เพิ่มหน้านี้ในรายการโปรด ก่อน", Program.AppName);
                return;
            }
            foreach (KeyValuePair<string, string> fav in favs)
            {
                string url = Setup.NormalizeAddress(fav.Value);
                MainForm owner;
                if (FindTab(url, out owner) != null)
                    continue; // already open somewhere
                if (from != null && from.IsEmptyWindow)
                {
                    from.OpenOrSwitch(url);
                    continue;
                }
                List<string> one = new List<string>();
                one.Add(url);
                Open(one, null, null, "");
            }
            Arrange();
        }

        // Spreads the windows over all monitors: windows are shared out between the screens,
        // a screen with one window gets it maximized, a screen with more gets a grid (2 = side by side, 4 = 2x2 ...).
        internal static void Arrange()
        {
            List<MainForm> list = Windows;
            if (list.Count == 0)
                return;
            List<Screen> screens = new List<Screen>(Screen.AllScreens);
            screens.Sort(delegate(Screen a, Screen b)
            {
                int c = a.Bounds.X.CompareTo(b.Bounds.X);
                return c != 0 ? c : a.Bounds.Y.CompareTo(b.Bounds.Y);
            });
            int n = list.Count;
            int used = Math.Min(screens.Count, n);
            int next = 0;
            for (int si = 0; si < used; si++)
            {
                int count = n / used + (si < n % used ? 1 : 0);
                Rectangle area = screens[si].WorkingArea;
                int cols = (int)Math.Ceiling(Math.Sqrt(count));
                int rows = (count + cols - 1) / cols;
                for (int k = 0; k < count; k++)
                {
                    MainForm f = list[next++];
                    f.LeaveFullScreen();
                    f.WindowState = FormWindowState.Normal;
                    int c = k % cols, r = k / cols;
                    int x1 = area.X + area.Width * c / cols, x2 = area.X + area.Width * (c + 1) / cols;
                    int y1 = area.Y + area.Height * r / rows, y2 = area.Y + area.Height * (r + 1) / rows;
                    f.Bounds = new Rectangle(x1, y1, x2 - x1, y2 - y1);
                    if (count == 1)
                        f.WindowState = FormWindowState.Maximized;
                }
            }
        }

        // ---- URLs handed over by Chrome/Edge or a second launch (named pipe) ----

        static void StartPipeServer()
        {
            Thread t = new Thread(PipeLoop);
            t.IsBackground = true;
            t.Name = "IEViewer pipe";
            t.Start();
        }

        static void PipeLoop()
        {
            while (true)
            {
                try
                {
                    using (NamedPipeServerStream server = new NamedPipeServerStream(Program.PipeName, PipeDirection.In, 1))
                    {
                        server.WaitForConnection();
                        string text;
                        using (StreamReader reader = new StreamReader(server, Encoding.UTF8))
                            text = reader.ReadToEnd();
                        if (ui != null)
                            ui.Post(delegate { OpenFromOutside(text); }, null);
                    }
                }
                catch (Exception)
                {
                    Thread.Sleep(1000);
                }
            }
        }

        static void OpenFromOutside(string text)
        {
            MainForm target = lastActive;
            if (target == null || target.IsDisposed)
                target = windows.Count > 0 ? windows[0] : null;
            if (target == null)
                return;

            bool newWindow;
            string url = Setup.ParseIncoming(text, out newWindow);
            if (!newWindow || url.Length == 0)
            {
                target.OpenFromOutside(url);
                return;
            }

            // One window per camera: switch to the camera if it is already open, else give it a new window.
            MainForm owner;
            BrowserTab existing = FindTab(url, out owner);
            if (existing != null)
            {
                owner.ShowTab(existing);
                return;
            }
            if (target.IsEmptyWindow)
            {
                target.OpenFromOutside(url);
                return;
            }
            List<string> one = new List<string>();
            one.Add(url);
            MainForm f = Open(one, null, target, "");
            f.Activate();
        }
    }

    // ------------------------------------------------------------------------------------------
    // WebBrowser with access to NewWindow3 / WindowClosing (needed to open pop-ups as tabs)
    // ------------------------------------------------------------------------------------------
    [ComImport, Guid("34A715A0-6587-11D0-924A-0020AFC7AC4D"),
     InterfaceType(ComInterfaceType.InterfaceIsIDispatch), TypeLibType(TypeLibTypeFlags.FHidden)]
    public interface DWebBrowserEvents2
    {
        [DispId(263)]
        void WindowClosing([In] bool isChildWindow, [In, Out] ref bool cancel);

        [DispId(273)]
        void NewWindow3([In, Out, MarshalAs(UnmanagedType.IDispatch)] ref object ppDisp,
                        [In, Out] ref bool cancel,
                        [In] uint dwFlags,
                        [In, MarshalAs(UnmanagedType.BStr)] string bstrUrlContext,
                        [In, MarshalAs(UnmanagedType.BStr)] string bstrUrl);
    }

    public class NewWindowRequestEventArgs : EventArgs
    {
        public string Url;
        public bool Cancel;
    }

    [ClassInterface(ClassInterfaceType.None)]
    public class WebBrowserEventSink : StandardOleMarshalObject, DWebBrowserEvents2
    {
        readonly ExtendedWebBrowser owner;

        public WebBrowserEventSink(ExtendedWebBrowser owner)
        {
            this.owner = owner;
        }

        public void WindowClosing(bool isChildWindow, ref bool cancel)
        {
            owner.RaiseWindowClosing(ref cancel);
        }

        public void NewWindow3(ref object ppDisp, ref bool cancel, uint dwFlags, string bstrUrlContext, string bstrUrl)
        {
            owner.RaiseNewWindow(bstrUrl, ref cancel);
        }
    }

    public class ExtendedWebBrowser : WebBrowser
    {
        AxHost.ConnectionPointCookie cookie;
        WebBrowserEventSink sink;

        public event EventHandler<NewWindowRequestEventArgs> NewWindowRequested;
        public event EventHandler WindowClosingRequested;

        protected override void CreateSink()
        {
            base.CreateSink();
            try
            {
                sink = new WebBrowserEventSink(this);
                cookie = new AxHost.ConnectionPointCookie(ActiveXInstance, sink, typeof(DWebBrowserEvents2));
            }
            catch (Exception)
            {
                cookie = null;
            }
        }

        protected override void DetachSink()
        {
            if (cookie != null)
            {
                try { cookie.Disconnect(); }
                catch (Exception) { }
                cookie = null;
            }
            base.DetachSink();
        }

        internal void RaiseNewWindow(string url, ref bool cancel)
        {
            EventHandler<NewWindowRequestEventArgs> handler = NewWindowRequested;
            if (handler == null)
                return;
            NewWindowRequestEventArgs e = new NewWindowRequestEventArgs();
            e.Url = url;
            handler(this, e);
            if (e.Cancel)
                cancel = true;
        }

        internal void RaiseWindowClosing(ref bool cancel)
        {
            EventHandler handler = WindowClosingRequested;
            if (handler == null)
                return;
            handler(this, EventArgs.Empty);
            cancel = true;
        }
    }

    class BrowserTab : Panel
    {
        public ExtendedWebBrowser Browser; // null until the tab first enters the grid, or after suspension
        public bool? WantSubStream;
        public bool VerifyStream;
        public int StreamTick; // 0 = idle, positive = waiting for the Live page, -1 = no match
        public readonly CellHeader Header; // only visible while several tabs are on screen
        public string ToolTipText = "";
        public BrowserTab Replaced;        // tab this one took the cell from; comes back when this one closes

        public BrowserTab()
        {
            Text = "แท็บใหม่";
            Header = new CellHeader(this);
            Controls.Add(Header);
        }

        // Last address this program asked the tab to open. Browser.Url only changes once the page
        // starts loading, so this is what tells a tab that is still connecting to a camera from an empty one.
        public string RequestedUrl;

        public bool IsBlank
        {
            get
            {
                Uri u = Browser == null ? null : Browser.Url;
                return (u == null || u.ToString() == "about:blank")
                    && (string.IsNullOrEmpty(RequestedUrl) || RequestedUrl == "about:blank");
            }
        }

        // Address shown in the tab, or the one it is still loading.
        public Uri EffectiveUrl
        {
            get
            {
                Uri u = Browser == null ? null : Browser.Url;
                if (u != null && u.ToString() != "about:blank")
                    return u;
                Uri r;
                return !string.IsNullOrEmpty(RequestedUrl) && Uri.TryCreate(RequestedUrl, UriKind.Absolute, out r) ? r : u;
            }
        }
    }

    // ------------------------------------------------------------------------------------------
    // Multi-view: several tabs on screen at once (like the Dahua SmartPSS live view)
    // ------------------------------------------------------------------------------------------

    // How the page area is divided. Cells are rectangles on a Cols x Rows raster.
    // Id is what the session file stores: "2x2" = plain grid, "1+5" / "1+7" = one big cell plus small ones.
    class ViewLayout
    {
        public readonly string Id;
        public readonly int Cols, Rows;
        public readonly Rectangle[] Cells;

        // Every cell runs its own live video in this one (32-bit) process, so the screen is limited to 3x3.
        public const int MaxSide = 3;

        ViewLayout(string id, int cols, int rows, Rectangle[] cells)
        {
            Id = id;
            Cols = cols;
            Rows = rows;
            Cells = cells;
        }

        public static ViewLayout Grid(int cols, int rows)
        {
            Rectangle[] cells = new Rectangle[cols * rows];
            for (int i = 0; i < cells.Length; i++)
                cells[i] = new Rectangle(i % cols, i / cols, 1, 1);
            return new ViewLayout(cols + "x" + rows, cols, rows, cells);
        }

        // One big cell top-left, small ones down the right side and along the bottom.
        static ViewLayout BigAndSmall(int side)
        {
            List<Rectangle> cells = new List<Rectangle>();
            cells.Add(new Rectangle(0, 0, side - 1, side - 1));
            for (int y = 0; y < side - 1; y++)
                cells.Add(new Rectangle(side - 1, y, 1, 1));
            for (int x = 0; x < side; x++)
                cells.Add(new Rectangle(x, side - 1, 1, 1));
            return new ViewLayout("1+" + (cells.Count - 1), side, side, cells.ToArray());
        }

        public static ViewLayout Parse(string id)
        {
            id = (id ?? "").Trim();
            if (id == "1+5")
                return BigAndSmall(3);
            if (id == "1+7")
                return BigAndSmall(4);
            string[] v = id.Split('x');
            int c, r;
            if (v.Length == 2 && int.TryParse(v[0], out c) && int.TryParse(v[1], out r)
                && c >= 1 && r >= 1)
                return Grid(Math.Min(c, MaxSide), Math.Min(r, MaxSide)); // a bigger saved layout is cut down
            return Grid(1, 1);
        }

        public Rectangle CellBounds(int i, Size area)
        {
            Rectangle c = Cells[i];
            return Rectangle.FromLTRB(area.Width * c.Left / Cols, area.Height * c.Top / Rows,
                area.Width * c.Right / Cols, area.Height * c.Bottom / Rows);
        }
    }

    // Holds every tab of the window and shows as many of them as the layout has cells.
    // A page is only moved / resized / hidden, never given another parent window, so camera plug-ins
    // keep running (and stay logged in) when tabs are dragged around or the layout changes.
    class TabGrid : Control
    {
        const int Gap = 2; // space around a cell; the frame of the active cell is drawn in it

        readonly List<BrowserTab> list = new List<BrowserTab>();
        ViewLayout layout = ViewLayout.Grid(1, 1);
        BrowserTab[] cells = new BrowserTab[1]; // null = empty cell
        int active;                             // the cell that the address bar and F5 act on
        bool maximized;                         // only the active cell is shown, the layout is kept
        bool showHeaders = true;

        public event EventHandler SelectedIndexChanged; // another tab / cell became the active one
        public event EventHandler TabsChanged;          // tabs added, removed, reordered or moved between cells
        public event EventHandler LayoutChanged;

        public TabGrid()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.ContainerControl, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Theme.GridBack;
            Font = new Font("Segoe UI", 9F);
        }

        // ---- tabs, in tab bar order ----

        public IList<BrowserTab> TabPages
        {
            get { return list.AsReadOnly(); }
        }

        public int TabCount
        {
            get { return list.Count; }
        }

        // Null when the active cell is empty.
        public BrowserTab SelectedTab
        {
            get { return cells[active]; }
            set { Select(value); }
        }

        public int SelectedIndex
        {
            get { return cells[active] == null ? -1 : list.IndexOf(cells[active]); }
            set { Select(list[value]); }
        }

        public void Add(BrowserTab tab)
        {
            tab.Visible = false;
            list.Add(tab);
            Controls.Add(tab);
            Raise(TabsChanged);
        }

        // Takes the tab out. A hidden tab fills its cell: the one it had replaced there, else the next in the tab bar.
        public void Remove(BrowserTab tab)
        {
            int index = list.IndexOf(tab);
            if (index < 0)
                return;
            int cell = CellOf(tab);
            list.RemoveAt(index);
            foreach (BrowserTab t in list)
            {
                if (t.Replaced == tab)
                    t.Replaced = null;
            }
            if (cell >= 0)
            {
                BrowserTab next = tab.Replaced;
                if (next == null || !list.Contains(next) || CellOf(next) >= 0)
                    next = NextHidden(index);
                cells[cell] = next;
                if (next == null && cell == active)
                {
                    int filled = Array.FindIndex(cells, delegate(BrowserTab t) { return t != null; });
                    if (filled >= 0)
                        active = filled;
                    else
                        maximized = false;
                }
            }
            Relayout();
            Controls.Remove(tab);
            Raise(TabsChanged);
            Raise(SelectedIndexChanged);
        }

        BrowserTab NextHidden(int from)
        {
            for (int i = 0; i < list.Count; i++)
            {
                BrowserTab t = list[(from + i) % list.Count];
                if (CellOf(t) < 0)
                    return t;
            }
            return null;
        }

        // Tab bar order. index = position between the tabs before the move (0 .. TabCount).
        public void Reorder(BrowserTab tab, int index)
        {
            int old = list.IndexOf(tab);
            if (old < 0)
                return;
            if (index > old)
                index--;
            list.RemoveAt(old);
            list.Insert(Math.Max(0, Math.Min(index, list.Count)), tab);
            Raise(TabsChanged);
        }

        // ---- cells ----

        public ViewLayout CurrentLayout
        {
            get { return layout; }
        }

        public bool IsMulti
        {
            get { return cells.Length > 1; }
        }

        public bool IsMaximized
        {
            get { return maximized; }
        }

        public bool ShowHeaders
        {
            get { return showHeaders; }
            set { showHeaders = value; Relayout(); }
        }

        public int CellOf(BrowserTab tab)
        {
            return tab == null ? -1 : Array.IndexOf(cells, tab);
        }

        public BrowserTab TabInCell(int cell)
        {
            return cells[cell];
        }

        public bool IsFull
        {
            get { return Array.IndexOf(cells, null) < 0; }
        }

        public BrowserTab[] SnapshotCells()
        {
            return (BrowserTab[])cells.Clone();
        }

        public void RestoreCells(BrowserTab[] saved)
        {
            for (int i = 0; i < cells.Length; i++)
            {
                BrowserTab t = i < saved.Length ? saved[i] : null;
                cells[i] = list.Contains(t) && Array.IndexOf(cells, t, 0, i) < 0 ? t : null;
            }
            Relayout();
            Raise(TabsChanged);
            Raise(SelectedIndexChanged);
        }

        // Changes the layout. Tabs on screen keep their order, free cells are filled with the other tabs.
        public void SetLayout(ViewLayout next, bool fill)
        {
            BrowserTab current = SelectedTab;
            List<BrowserTab> keep = new List<BrowserTab>();
            foreach (BrowserTab t in cells)
            {
                if (t != null)
                    keep.Add(t);
            }
            layout = next;
            maximized = false;
            cells = new BrowserTab[next.Cells.Length];
            for (int i = 0; i < cells.Length && i < keep.Count; i++)
                cells[i] = keep[i];
            if (current != null && CellOf(current) < 0)
                cells[cells.Length - 1] = current; // fewer cells than before: never drop the active one
            if (fill)
                FillEmptyCells();
            active = Math.Max(0, CellOf(current));
            Relayout();
            Raise(LayoutChanged);
            Raise(TabsChanged);
            Raise(SelectedIndexChanged);
        }

        void FillEmptyCells()
        {
            for (int i = 0; i < cells.Length; i++)
            {
                if (cells[i] == null)
                    cells[i] = NextHidden(0);
            }
        }

        // Tab 1 in cell 1, tab 2 in cell 2 ...
        public void ArrangeInOrder()
        {
            BrowserTab current = SelectedTab;
            Array.Clear(cells, 0, cells.Length);
            FillEmptyCells();
            active = Math.Max(0, CellOf(current));
            Relayout();
            Raise(TabsChanged);
            Raise(SelectedIndexChanged);
        }

        // Makes a tab the active one. If it is not on screen it takes the active cell when that is empty,
        // else the first empty cell, else it replaces the active tab (which stays open in the tab bar).
        void Select(BrowserTab tab)
        {
            if (tab == null || !list.Contains(tab))
                return;
            int cell = CellOf(tab);
            if (cell < 0)
            {
                cell = active;
                if (cells[cell] != null && !maximized)
                {
                    int empty = Array.IndexOf(cells, null);
                    if (empty >= 0)
                        cell = empty;
                }
            }
            Place(tab, cell);
        }

        // Puts a tab in a cell. If both are on screen they swap places.
        public void Place(BrowserTab tab, int cell)
        {
            int from = CellOf(tab);
            bool moved = from != cell;
            if (moved)
            {
                BrowserTab old = cells[cell];
                cells[cell] = tab;
                if (from >= 0)
                    cells[from] = old;
                else if (old != null)
                    tab.Replaced = old;
            }
            else if (active == cell)
            {
                return;
            }
            active = cell;
            Relayout();
            if (moved)
                Raise(TabsChanged);
            Raise(SelectedIndexChanged);
        }

        // Single view -> two views side by side; the tab on screen goes to the other side.
        // Returns the cell for the dropped tab.
        public int Split(bool left)
        {
            BrowserTab current = SelectedTab;
            SetLayout(ViewLayout.Grid(2, 1), false);
            cells[0] = left ? null : current;
            cells[1] = left ? current : null;
            active = left ? 0 : 1;
            Relayout();
            return active;
        }

        public void FillAfterDrop()
        {
            FillEmptyCells();
            Relayout();
            Raise(TabsChanged);
        }

        // The user clicked inside a page or an empty cell. Does not touch the keyboard focus.
        public void ActivateCell(int cell)
        {
            if (cell < 0 || cell >= cells.Length || cell == active)
                return;
            active = cell;
            RefreshFrames();
            Raise(SelectedIndexChanged);
        }

        public void ToggleMaximize(BrowserTab tab)
        {
            int cell = CellOf(tab);
            if (cell < 0 || !IsMulti)
                return;
            active = cell;
            maximized = !maximized;
            Relayout();
            Raise(SelectedIndexChanged);
        }

        public int CellAt(Point p)
        {
            if (!ClientRectangle.Contains(p))
                return -1;
            if (maximized)
                return active;
            for (int i = 0; i < cells.Length; i++)
            {
                if (layout.CellBounds(i, ClientSize).Contains(p))
                    return i;
            }
            return -1;
        }

        public Rectangle CellRect(int cell)
        {
            return maximized ? ClientRectangle : layout.CellBounds(cell, ClientSize);
        }

        // ---- drawing ----

        void Raise(EventHandler handler)
        {
            if (handler != null)
                handler(this, EventArgs.Empty);
        }

        void Relayout()
        {
            if (Width <= 0 || Height <= 0)
                return; // minimized
            bool hadFocus = ContainsFocus;
            SuspendLayout();
            // Show first, hide after, so the page area never flashes empty.
            for (int i = 0; i < cells.Length; i++)
            {
                BrowserTab t = cells[i];
                if (t == null || (maximized && i != active))
                    continue;
                Rectangle r = CellRect(i);
                if (IsMulti && showHeaders)
                    r.Inflate(-Gap, -Gap);
                t.Header.Visible = IsMulti && showHeaders;
                t.Bounds = new Rectangle(r.X, r.Y, Math.Max(0, r.Width), Math.Max(0, r.Height));
                t.Visible = true;
            }
            // Move the focus before the old page is hidden, else it would jump to the address box.
            if (hadFocus && SelectedTab != null && SelectedTab.Browser != null && !SelectedTab.ContainsFocus)
                SelectedTab.Browser.Focus();
            foreach (BrowserTab t in list)
            {
                int cell = CellOf(t);
                if (cell < 0 || (maximized && cell != active))
                    t.Visible = false;
            }
            ResumeLayout(true);
            RefreshFrames();
        }

        void RefreshFrames()
        {
            for (int i = 0; i < cells.Length; i++)
            {
                if (cells[i] != null)
                    cells[i].Header.SetState(i == active, maximized);
            }
            Invalidate();
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (cells != null)
                Relayout();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            if (!IsMulti)
                return;
            for (int i = 0; i < cells.Length; i++)
            {
                if (maximized && i != active)
                    continue;
                Rectangle r = CellRect(i);
                if (cells[i] == null)
                {
                    using (Pen p = new Pen(Theme.GridLine))
                        g.DrawRectangle(p, r.X + 1, r.Y + 1, r.Width - 3, r.Height - 3);
                    TextRenderer.DrawText(g, "ลากแท็บหรือกล้องมาวางที่นี่", Font, Rectangle.Inflate(r, -8, -8), Theme.GridText,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                }
                if (i == active && showHeaders)
                {
                    using (SolidBrush b = new SolidBrush(Theme.Accent))
                    {
                        g.FillRectangle(b, r.X, r.Y, r.Width, Gap);
                        g.FillRectangle(b, r.X, r.Bottom - Gap, r.Width, Gap);
                        g.FillRectangle(b, r.X, r.Y, Gap, r.Height);
                        g.FillRectangle(b, r.Right - Gap, r.Y, Gap, r.Height);
                    }
                }
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            ActivateCell(CellAt(e.Location)); // only empty cells: pages cover the others
        }
    }

    // Title strip of a page while several are on screen. It is the drag handle: mouse moves over
    // the page itself go to the IE engine and the camera plug-in.
    class CellHeader : Control
    {
        const int ButtonSize = 18;

        readonly BrowserTab tab;
        bool active, maximized;
        int hot; // 0 = none, 1 = maximize, 2 = close
        int pressed;

        public DragSource Drag;
        public event EventHandler ActivateRequested, MaximizeRequested, CloseRequested;
        public event MouseEventHandler MenuRequested;

        public CellHeader(BrowserTab tab)
        {
            this.tab = tab;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            Dock = DockStyle.Top;
            Height = 24;
            Font = new Font("Segoe UI", 9F);
            Visible = false;
            tab.TextChanged += delegate { Invalidate(); };
        }

        public void SetState(bool active, bool maximized)
        {
            if (this.active == active && this.maximized == maximized)
                return;
            this.active = active;
            this.maximized = maximized;
            Invalidate();
        }

        Rectangle ButtonRect(int button)
        {
            return new Rectangle(Width - (3 - button) * (ButtonSize + 3) - 1, (Height - ButtonSize) / 2, ButtonSize, ButtonSize);
        }

        int ButtonAt(Point p)
        {
            return ButtonRect(1).Contains(p) ? 1 : ButtonRect(2).Contains(p) ? 2 : 0;
        }

        public bool IsDragArea(Point p)
        {
            return ButtonAt(p) == 0;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(active ? Theme.Accent : Theme.GridHeader);
            for (int b = 1; b <= 2; b++)
            {
                Rectangle r = ButtonRect(b);
                if (hot == b)
                    Theme.FillRound(g, Color.FromArgb(70, 255, 255, 255), r, 4f);
                Glyphs.Draw(g, b == 2 ? Glyph.Close : maximized ? Glyph.Restore : Glyph.Maximize, r, Color.White, 12f);
            }
            Rectangle text = Rectangle.FromLTRB(8, 0, Math.Max(9, ButtonRect(1).X - 4), Height);
            TextRenderer.DrawText(g, tab.Text, Font, text, Color.White, TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        void SetHot(int value)
        {
            if (hot == value)
                return;
            hot = value;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            SetHot(ButtonAt(e.Location));
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            SetHot(0);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            pressed = e.Button == MouseButtons.Left ? ButtonAt(e.Location) : 0;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (Drag != null && Drag.WasDrag)
                return;
            int button = ButtonAt(e.Location);
            int was = pressed;
            pressed = 0;
            if (!ClientRectangle.Contains(e.Location))
                return;
            if (e.Button == MouseButtons.Right)
            {
                if (MenuRequested != null)
                    MenuRequested(this, e);
            }
            else if (e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && button == 2 && was == 2))
            {
                Raise(CloseRequested);
            }
            else if (e.Button == MouseButtons.Left && button == 1 && was == 1)
            {
                Raise(MaximizeRequested);
            }
            else if (e.Button == MouseButtons.Left && button == 0 && was == 0)
            {
                Raise(ActivateRequested);
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left && ButtonAt(e.Location) == 0)
                Raise(MaximizeRequested);
        }

        void Raise(EventHandler handler)
        {
            if (handler != null)
                handler(this, EventArgs.Empty);
        }
    }

    // ------------------------------------------------------------------------------------------
    // Drag & drop of tabs and cameras
    // ------------------------------------------------------------------------------------------

    // What is being dragged: an open tab, or a camera from the camera list (Tab = null).
    class DragItem
    {
        public BrowserTab Tab;
        public string Url;
        public string Name;
    }

    // Lets a control start a drag. Uses mouse capture, not OLE drag & drop: the IE engine and the
    // camera plug-ins have drop targets of their own and would swallow an OLE drag over a page.
    class DragSource
    {
        readonly Control control;
        readonly Func<Point, DragItem> pick;
        readonly MainForm form;
        Point start;
        Point last; // screen position the drop marker was last shown for
        DragItem item;
        bool dragging;

        // True from the start of a drag until the next mouse press (so the release is not taken for a click).
        public bool WasDrag { get; private set; }

        public DragSource(Control control, MainForm form, Func<Point, DragItem> pick)
        {
            this.control = control;
            this.form = form;
            this.pick = pick;
            control.MouseDown += OnDown;
            control.MouseMove += OnMove;
            control.MouseUp += OnUp;
            control.MouseCaptureChanged += OnCaptureChanged;
        }

        void OnDown(object sender, MouseEventArgs e)
        {
            if (dragging)
            {
                Cancel(); // another button pressed while dragging
                return;
            }
            WasDrag = false;
            start = e.Location;
            item = e.Button == MouseButtons.Left ? pick(e.Location) : null;
        }

        void OnMove(object sender, MouseEventArgs e)
        {
            if (item == null || (e.Button & MouseButtons.Left) == 0)
                return;
            if (!dragging)
            {
                Size d = SystemInformation.DragSize;
                if (Math.Abs(e.X - start.X) <= d.Width && Math.Abs(e.Y - start.Y) <= d.Height)
                    return;
                dragging = true;
                WasDrag = true;
                control.Capture = true;
                form.BeginDrag(this);
            }
            last = control.PointToScreen(e.Location);
            control.Cursor = form.DragTo(item, last) ? Cursors.SizeAll : Cursors.No;
        }

        void OnUp(object sender, MouseEventArgs e)
        {
            if (!dragging || e.Button != MouseButtons.Left)
                return;
            DragItem dropped = item;
            Cancel();
            form.DropItem(dropped, last); // exactly where the marker was
        }

        void OnCaptureChanged(object sender, EventArgs e)
        {
            // Lost to another window (Alt+Tab, a message box). After a normal release OnUp has already run.
            if (dragging && !control.Capture)
                Cancel();
        }

        public void Cancel()
        {
            if (!dragging)
                return;
            dragging = false;
            item = null;
            control.Cursor = Cursors.Default;
            form.EndDrag();
        }
    }

    // Translucent marker over the cell a drag would drop into. A window of its own, because it has to
    // appear on top of the camera plug-in windows. Mouse input goes through it.
    class DropMarker : Form
    {
        string label = "";

        public DropMarker()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Theme.Accent;
            Opacity = 0.55;
            Font = new Font("Segoe UI", 12F, FontStyle.Bold);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x80 | 0x20; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT
                return cp;
            }
        }

        public void ShowAt(Form owner, Rectangle screenBounds, string text)
        {
            if (label != text)
            {
                label = text;
                Invalidate();
            }
            if (Bounds != screenBounds)
                Bounds = screenBounds;
            if (!Visible)
                Show(owner);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            using (Pen p = new Pen(Color.White, 2f))
                e.Graphics.DrawRectangle(p, 3, 3, Width - 7, Height - 7);
            TextRenderer.DrawText(e.Graphics, label, Font, Rectangle.Inflate(ClientRectangle, -10, -10), Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }
    }

    // Camera list on the right (the favorites): drag a camera into a cell, or double-click to open it.
    class CameraPanel : ScrollableControl
    {
        const int HeaderHeight = 30, ItemHeight = 28;

        List<KeyValuePair<string, string>> cameras = new List<KeyValuePair<string, string>>();
        HashSet<string> open = new HashSet<string>();
        int hover = -1;

        public DragSource Drag;
        public event Action<string> OpenRequested;

        public CameraPanel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            Dock = DockStyle.Right;
            Width = 200;
            BackColor = Theme.Toolbar;
            Font = new Font("Segoe UI", 9F);
            AutoScroll = true;
        }

        public void SetCameras(List<KeyValuePair<string, string>> list)
        {
            cameras = list;
            AutoScrollMinSize = new Size(0, HeaderHeight + cameras.Count * ItemHeight + 8);
            hover = -1;
            Invalidate();
        }

        // Device keys of the cameras that are open in this window (shown with a green dot).
        public void SetOpen(HashSet<string> keys)
        {
            if (open.SetEquals(keys))
                return;
            open = keys;
            Invalidate();
        }

        int ItemAt(Point p)
        {
            int y = p.Y - AutoScrollPosition.Y - HeaderHeight;
            int i = y < 0 ? -1 : y / ItemHeight;
            return i < cameras.Count && p.X >= 0 && p.X < ClientSize.Width ? i : -1;
        }

        public DragItem ItemForDrag(Point p)
        {
            int i = ItemAt(p);
            if (i < 0)
                return null;
            DragItem item = new DragItem();
            item.Name = cameras[i].Key;
            item.Url = Setup.NormalizeAddress(cameras[i].Value);
            return item;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine
                | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            int top = AutoScrollPosition.Y, w = ClientSize.Width;
            using (Font bold = new Font(Font, FontStyle.Bold))
                TextRenderer.DrawText(g, "กล้อง", bold, new Rectangle(12, top, w - 16, HeaderHeight), Theme.Ink, flags);
            for (int i = 0; i < cameras.Count; i++)
            {
                Rectangle r = new Rectangle(6, top + HeaderHeight + i * ItemHeight, w - 12, ItemHeight);
                if (i == hover)
                    Theme.FillRound(g, Theme.ButtonHover, Rectangle.Inflate(r, 0, -1), 6f);
                bool isOpen = open.Contains(Favorites.DeviceKey(cameras[i].Value));
                Glyphs.Draw(g, Glyph.Camera, new Rectangle(r.X + 6, r.Y, 18, r.Height), isOpen ? Theme.Online : Theme.InkSecondary, 16f);
                TextRenderer.DrawText(g, cameras[i].Key, Font, Rectangle.FromLTRB(r.X + 30, r.Y, r.Right - 4, r.Bottom), Theme.Ink, flags);
            }
            if (cameras.Count == 0)
                TextRenderer.DrawText(g, "ยังไม่มีกล้อง\r\nเปิดหน้ากล้องแล้วกด ★ → เพิ่มหน้านี้ในรายการโปรด", Font,
                    new Rectangle(12, HeaderHeight + 4, w - 24, 90), Theme.InkSecondary, TextFormatFlags.Left | TextFormatFlags.WordBreak);
            using (Pen p = new Pen(Theme.Hairline))
                g.DrawLine(p, 0, 0, 0, Height);
        }

        void SetHover(int i)
        {
            if (hover == i)
                return;
            hover = i;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            SetHover(ItemAt(e.Location));
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            SetHover(-1);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            DragItem item = e.Button == MouseButtons.Left ? ItemForDrag(e.Location) : null;
            if (item != null && OpenRequested != null)
                OpenRequested(item.Url);
        }
    }

    // Button of the layout bar: a small picture of the layout.
    class LayoutButton : ToolStripButton
    {
        public readonly ViewLayout View;

        public LayoutButton(string id, string tip, EventHandler onClick)
        {
            View = ViewLayout.Parse(id);
            DisplayStyle = ToolStripItemDisplayStyle.None;
            AutoSize = false;
            Size = new Size(34, 26);
            Margin = new Padding(1, 3, 1, 3);
            ToolTipText = tip;
            AccessibleName = tip;
            Click += onClick;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            Rectangle box = new Rectangle((Width - 22) / 2, (Height - 16) / 2, 22, 16);
            Color ink = Checked ? Theme.Accent : Theme.Icon;
            using (Pen p = new Pen(ink))
            {
                g.DrawRectangle(p, box);
                for (int i = 1; i < View.Cells.Length; i++)
                {
                    Rectangle c = View.CellBounds(i, box.Size);
                    c.Offset(box.Location);
                    g.DrawRectangle(p, c);
                }
            }
        }
    }

    // ------------------------------------------------------------------------------------------
    // Main window
    // ------------------------------------------------------------------------------------------
    class MainForm : Form, IMessageFilter
    {
        readonly List<string> initialUrls;
        readonly string pendingUrl;
        readonly SavedWindow saved;

        readonly ToolStrip toolStrip;
        readonly ToolStripButton btnBack, btnForward, btnRefresh, btnHome, btnNewTab;
        readonly AddressBox txtAddress;
        readonly ToolStripDropDownButton ddFavorites, ddMenu;
        readonly TabGrid tabs;
        readonly TabBar tabBar;
        readonly CameraPanel cameraPanel;
        readonly ToolStripButton btnCameraList;
        readonly List<LayoutButton> layoutButtons = new List<LayoutButton>();
        bool cameraListWanted, cameraListChosen; // chosen: the user has shown or hidden it in this window
        DragSource activeDrag;
        DropMarker dropMarker;
        readonly StatusStrip statusStrip;
        readonly ToolStripStatusLabel lblStatus, cameraStatus;
        readonly ToolStripMenuItem autoStream = new ToolStripMenuItem("สลับ Main / Sub Stream อัตโนมัติ");
        readonly System.Windows.Forms.Timer streamTimer = new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer statusTimer = new System.Windows.Forms.Timer();
        int hiddenCameraCount;
        readonly Dictionary<string, string> cameraNames = new Dictionary<string, string>();
        readonly ContextMenuStrip tabMenu;
        BrowserTab tabMenuTarget;
        BrowserTab addressTab; // tab the address box was last filled for
        bool restoringTabs;

        bool fullScreen;
        FormWindowState stateBeforeFullScreen;

        // initialUrls: tabs to open (empty = one blank tab). pendingUrl: opened/selected after them.
        // saved: layout to restore (may be null).
        public MainForm(List<string> initialUrls, string pendingUrl, SavedWindow saved)
        {
            this.initialUrls = initialUrls ?? new List<string>();
            this.pendingUrl = pendingUrl ?? "";
            this.saved = saved;

            Text = Program.AppName;
            Font = new Font("Segoe UI", 9F);
            BackColor = Theme.Toolbar;
            Size = new Size(1280, 820);
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch (Exception) { }

            ToolStripManager.Renderer = Theme.Renderer; // also styles the drop-down and right-click menus

            btnBack = new GlyphButton(Glyph.Back, "ย้อนกลับ (Alt+←)", delegate { if (CurrentTab != null) CurrentTab.Browser.GoBack(); });
            btnForward = new GlyphButton(Glyph.Forward, "ไปข้างหน้า (Alt+→)", delegate { if (CurrentTab != null) CurrentTab.Browser.GoForward(); });
            btnRefresh = new GlyphButton(Glyph.Reload, "โหลดใหม่ (F5)", delegate { RefreshCurrent(); });
            btnHome = new GlyphButton(Glyph.Home, "หน้าแรก (รายการโปรดอันแรก)", delegate { if (CurrentTab != null) Navigate(CurrentTab, HomeUrl()); });

            txtAddress = new AddressBox("พิมพ์ที่อยู่กล้อง เช่น 192.168.1.108");
            txtAddress.ToolTipText = "พิมพ์ที่อยู่ของกล้อง เช่น 192.168.1.108 แล้วกด Enter";
            txtAddress.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    GoToAddress();
                }
            };

            ddFavorites = new GlyphDropDownButton(Glyph.Star, "รายการโปรด");
            ddFavorites.DropDownOpening += delegate { BuildFavoritesMenu(); };
            ddFavorites.DropDownItems.Add("(กำลังโหลด)");

            btnNewTab = new GlyphButton(Glyph.Plus, "แท็บใหม่ (Ctrl+T)", delegate { NewBlankTab(); });

            ddMenu = new GlyphDropDownButton(Glyph.Menu, "เมนู");
            autoStream.CheckOnClick = true;
            autoStream.Checked = saved == null || saved.AutoStream;
            autoStream.CheckedChanged += delegate { ScheduleStreams(); };
            streamTimer.Interval = 300;
            streamTimer.Tick += delegate { ApplyStreams(); };
            BuildMainMenu();

            toolStrip = new ToolStrip();
            toolStrip.Renderer = Theme.Renderer;
            toolStrip.GripStyle = ToolStripGripStyle.Hidden;
            toolStrip.Padding = new Padding(8, 6, 8, 6);
            toolStrip.CanOverflow = false;
            toolStrip.Items.AddRange(new ToolStripItem[] {
                btnBack, btnForward, btnHome, txtAddress, btnRefresh, ddFavorites, btnNewTab, ddMenu });

            tabs = new TabGrid();
            tabs.Dock = DockStyle.Fill;
            tabs.SelectedIndexChanged += delegate
            {
                if (!restoringTabs)
                {
                    LoadVisibleTabs();
                    UpdateChrome();
                }
            };
            tabs.TabsChanged += delegate { UpdateOpenCameras(); };
            tabs.LayoutChanged += delegate { OnLayoutChanged(); };

            cameraPanel = new CameraPanel();
            cameraPanel.Visible = false;
            cameraPanel.OpenRequested += delegate(string url) { OpenOrSwitch(url); };
            cameraPanel.Drag = new DragSource(cameraPanel, this, cameraPanel.ItemForDrag);

            // Safari-style tab bar; wraps onto more rows when many cameras are open.
            tabBar = new TabBar(tabs);
            tabBar.CloseRequested += delegate(object s, TabBarEventArgs e) { CloseTab(e.Page); };
            tabBar.MenuRequested += delegate(object s, TabBarEventArgs e)
            {
                tabMenuTarget = e.Page;
                tabMenu.Show(tabBar, e.Location);
            };
            tabBar.NewTabRequested += delegate { NewBlankTab(); };
            tabBar.Drag = new DragSource(tabBar, this, tabBar.ItemForDrag);

            tabMenu = new ContextMenuStrip();
            tabMenu.Renderer = Theme.Renderer;
            tabMenu.Items.Add("โหลดใหม่", null, delegate { if (tabMenuTarget != null) RefreshTab(tabMenuTarget); });
            tabMenu.Items.Add("ทำสำเนาแท็บ", null, delegate
            {
                Uri u = tabMenuTarget == null ? null : tabMenuTarget.EffectiveUrl;
                if (u != null)
                    NewTab(u.AbsoluteUri, true);
            });
            tabMenu.Items.Add("โหลดใหม่ทุกแท็บ", null, delegate { RefreshAllTabs(); });
            tabMenu.Items.Add("ย้ายไปหน้าต่างใหม่ (ต้องล็อกอินกล้องใหม่)", null, delegate { MoveToNewWindow(tabMenuTarget); });
            tabMenu.Items.Add(new ToolStripSeparator());
            tabMenu.Items.Add("ปิดแท็บ", null, delegate { if (tabMenuTarget != null) CloseTab(tabMenuTarget); });
            tabMenu.Items.Add("ปิดแท็บอื่นทั้งหมด", null, delegate { if (tabMenuTarget != null) CloseOtherTabs(tabMenuTarget); });

            statusStrip = new StatusStrip();
            statusStrip.Renderer = Theme.Renderer;
            statusStrip.SizingGrip = false;
            statusStrip.AutoSize = false;
            statusStrip.Height = 34;
            statusStrip.Padding = new Padding(8, 0, 8, 0);
            lblStatus = new ToolStripStatusLabel();
            lblStatus.Spring = true;
            lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            // Some live pages report changes faster than a user can read the status strip.
            // Sample only the active page, and only while there are pending updates.
            statusTimer.Interval = 250;
            statusTimer.Tick += delegate
            {
                statusTimer.Stop();
                BrowserTab tab = CurrentTab;
                if (tab != null && tab.Browser != null)
                    lblStatus.Text = SafeStatus(tab.Browser);
            };
            statusStrip.ShowItemToolTips = true;
            statusStrip.Items.Add(lblStatus);

            // Layout bar in the middle of the status bar, like SmartPSS.
            AddLayoutButton("1x1", "1 ช่อง");
            AddLayoutButton("2x2", "4 ช่อง");
            AddLayoutButton("1+5", "6 ช่อง (ใหญ่ 1 เล็ก 5)");
            AddLayoutButton("1+7", "8 ช่อง (ใหญ่ 1 เล็ก 7)");
            AddLayoutButton("3x3", "9 ช่อง");
            GlyphDropDownButton ddCustom = new GlyphDropDownButton(Glyph.Pencil, "จัดหน้าจอแบบอื่น");
            ddCustom.DropDownItems.Add(MenuItem("2 ช่อง ซ้าย / ขวา", null, delegate { SetLayout("2x1"); }));
            ddCustom.DropDownItems.Add(MenuItem("2 ช่อง บน / ล่าง", null, delegate { SetLayout("1x2"); }));
            ddCustom.DropDownItems.Add(MenuItem("3 ช่อง เรียงแนวนอน", null, delegate { SetLayout("3x1"); }));
            ddCustom.DropDownItems.Add(MenuItem("6 ช่อง (3 x 2)", null, delegate { SetLayout("3x2"); }));
            ddCustom.DropDownItems.Add(MenuItem("กำหนดเอง…", null, delegate { AskLayout(); }));
            ddCustom.DropDownItems.Add(new ToolStripSeparator());
            ddCustom.DropDownItems.Add(MenuItem("เรียงแท็บลงช่องตามลำดับ", null, delegate { tabs.ArrangeInOrder(); }));
            AddBarItem(ddCustom);
            AddBarItem(new GlyphButton(Glyph.FullScreen, "เต็มจอ (F11)", delegate { ToggleFullScreen(); }));
            btnCameraList = new GlyphButton(Glyph.Camera, "แสดง / ซ่อนรายชื่อกล้อง", delegate
            {
                cameraListChosen = true;
                ShowCameraList(!cameraListWanted);
            });
            AddBarItem(btnCameraList);
            cameraStatus = new ToolStripStatusLabel(); // same width as lblStatus
            cameraStatus.Spring = true;
            cameraStatus.TextAlign = ContentAlignment.MiddleRight;
            cameraStatus.IsLink = true;
            cameraStatus.LinkColor = Theme.InkSecondary;
            cameraStatus.ToolTipText = "ลดภาระเครื่องเมื่อดูหลายกล้อง";
            cameraStatus.Click += delegate { ConfirmSuspendHiddenTabs(); };
            statusStrip.Items.Add(cameraStatus);
            layoutButtons[0].Checked = true;

            // Fill control first, docked bars after it (the last one added ends up outermost).
            Controls.Add(tabs);
            Controls.Add(cameraPanel);
            Controls.Add(tabBar);
            Controls.Add(toolStrip);
            Controls.Add(statusStrip);

            Application.AddMessageFilter(this);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Application.RemoveMessageFilter(this);
                statusTimer.Dispose();
                streamTimer.Dispose();
                if (dropMarker != null)
                    dropMarker.Dispose();
            }
            base.Dispose(disposing);
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            ReadCameraNames(); // favorites may have been edited in Notepad
        }

        // ---------------- several tabs on screen ----------------

        void AddBarItem(ToolStripItem item)
        {
            item.Size = new Size(34, 26);
            item.Margin = new Padding(1, 3, 1, 3);
            statusStrip.Items.Add(item);
        }

        void AddLayoutButton(string id, string tip)
        {
            LayoutButton b = new LayoutButton(id, tip, delegate { SetLayout(id); });
            layoutButtons.Add(b);
            AddBarItem(b);
        }

        void SetLayout(string id)
        {
            tabs.SetLayout(ViewLayout.Parse(id), true);
        }

        void AskLayout()
        {
            string text = InputDialog.Ask(this, "จัดหน้าจอ", "จำนวนช่อง แนวนอน x แนวตั้ง (สูงสุด 3x3) เช่น 3x2:", tabs.CurrentLayout.Cols + "x" + tabs.CurrentLayout.Rows);
            if (text == null)
                return;
            text = text.Trim().ToLowerInvariant().Replace(" ", "").Replace("*", "x").Replace("\u00D7", "x");
            if (ViewLayout.Parse(text).Id != text)
            {
                MessageBox.Show(this, "ใส่เป็นรูปแบบ 3x2 โดยแต่ละด้านไม่เกิน " + ViewLayout.MaxSide, Program.AppName);
                return;
            }
            SetLayout(text);
        }

        void OnLayoutChanged()
        {
            foreach (LayoutButton b in layoutButtons)
                b.Checked = b.View.Id == tabs.CurrentLayout.Id;
            if (tabs.IsMulti && !cameraListChosen && !cameraListWanted)
                ShowCameraList(true); // cameras to drag into the cells
        }

        void ShowCameraList(bool show)
        {
            cameraListWanted = show;
            btnCameraList.Checked = show;
            cameraPanel.Visible = show && !fullScreen;
        }

        // Camera pages can change their document title repeatedly during live view.
        // Keep favorite lookups in memory and only rescan open devices on navigation or grid changes.
        void ReadCameraNames()
        {
            List<KeyValuePair<string, string>> favorites = Favorites.Load();
            cameraNames.Clear();
            foreach (KeyValuePair<string, string> fav in favorites)
            {
                string key = Favorites.DeviceKey(fav.Value);
                if (key.Length > 0 && !cameraNames.ContainsKey(key))
                    cameraNames.Add(key, fav.Key);
            }
            cameraPanel.SetCameras(favorites);
        }

        void UpdateOpenCameras()
        {
            int hidden = 0;
            HashSet<string> keys = new HashSet<string>();
            foreach (BrowserTab tab in tabs.TabPages)
            {
                if (tab.Browser == null)
                    continue;
                string key = Favorites.DeviceKey(tab.EffectiveUrl);
                if (key.Length == 0)
                    continue;
                keys.Add(key);
                if (tabs.CellOf(tab) < 0)
                    hidden++;
            }
            cameraPanel.SetOpen(keys);
            hiddenCameraCount = hidden;
            UpdateCameraStatus();
        }

        void UpdateCameraStatus()
        {
            int manual = Array.FindAll(tabs.SnapshotCells(), t => t != null && t.StreamTick < 0).Length;
            cameraStatus.Text = hiddenCameraCount > 0 ? "พักกล้องนอกตาราง (" + hiddenCameraCount + ")"
                : manual > 0 ? "เลือกเอง " + manual + " ช่อง"
                : tabs.IsMulti ? "ภาพกระตุก? วิธีใช้ Sub Stream" : "";
        }

        void ConfirmSuspendHiddenTabs()
        {
            if (hiddenCameraCount == 0)
            {
                MessageBox.Show(this, "ถ้าโปรแกรมตรวจปุ่มสตรีมไม่ได้ ให้เลือกในหน้า Live ของกล้อง\r\n\r\n"
                    + "หลายช่อง ใช้ Sub Stream 1\r\nขยายช่องเดียว ใช้ Main Stream\r\n"
                    + "ตรวจว่าปุ่มนั้นไม่ได้ถูกเลือกอยู่ก่อนกด เพื่อป้องกันภาพดับ",
                    Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (MessageBox.Show(this, "ปิดหน้าเว็บกล้องนอกตารางและเก็บแท็บไว้หรือไม่?\r\n"
                + "การบันทึกผ่านหน้าเว็บอาจหยุด งานที่ยังไม่บันทึกอาจหาย และอาจต้องล็อกอินใหม่เมื่อเรียกดูอีกครั้ง",
                Program.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                SuspendHiddenTabs();
        }

        void SuspendHiddenTabs()
        {
            // Maximizing a cell is temporary: preserve all other cells in that grid.
            foreach (BrowserTab tab in new List<BrowserTab>(tabs.TabPages))
            {
                if (tab.Browser == null || tabs.CellOf(tab) >= 0)
                    continue;
                Uri url = tab.EffectiveUrl;
                if (Favorites.DeviceKey(url).Length == 0)
                    continue;
                tab.RequestedUrl = url.AbsoluteUri;
                ExtendedWebBrowser old = tab.Browser;
                tab.Browser = null;
                old.Dispose();
                UpdateTabTitle(tab);
            }
            UpdateOpenCameras();
        }

        // Sees every mouse press before the page does: a click inside a page makes its cell the active one.
        public bool PreFilterMessage(ref Message m)
        {
            const int WM_KEYDOWN = 0x100, WM_LBUTTONDOWN = 0x201, WM_RBUTTONDOWN = 0x204, WM_MBUTTONDOWN = 0x207;
            if (m.Msg == WM_KEYDOWN && activeDrag != null && (Keys)(int)m.WParam == Keys.Escape)
            {
                activeDrag.Cancel();
                return true;
            }
            bool mouseDown = m.Msg == WM_LBUTTONDOWN || m.Msg == WM_RBUTTONDOWN || m.Msg == WM_MBUTTONDOWN;
            bool loginInput = m.Msg == WM_LBUTTONDOWN || (m.Msg == WM_KEYDOWN && (Keys)(int)m.WParam == Keys.Enter);
            if ((mouseDown && tabs.IsMulti) || (loginInput && autoStream.Checked))
            {
                Control c = Control.FromChildHandle(m.HWnd);
                if (c is CellHeader)
                    return false; // handles its own clicks (and drags)
                while (c != null && !(c is BrowserTab))
                    c = c.Parent;
                BrowserTab tab = c as BrowserTab;
                if (tab != null && tabs.CellOf(tab) >= 0)
                {
                    if (mouseDown && tabs.IsMulti)
                        tabs.ActivateCell(tabs.CellOf(tab));
                    // Some cameras reveal Live in the same document after an AJAX login.
                    if (loginInput && tab.StreamTick != 0 && tab.WantSubStream != null && !tab.VerifyStream)
                    {
                        tab.StreamTick = 1;
                        streamTimer.Start();
                    }
                }
            }
            return false;
        }

        // ---------------- drag & drop ----------------

        class DropTarget
        {
            public int TabIndex = -1; // position in the tab bar, or
            public int Cell = -1;     // cell of the page area
            public bool Split, Left;  // single view: becomes two views, dropped on the left / right side
        }

        // Where the item would land at this point of the screen, or null.
        DropTarget TargetAt(DragItem item, Point screen)
        {
            DropTarget t = new DropTarget();
            Point p = tabBar.PointToClient(screen);
            if (tabBar.Visible && tabBar.ClientRectangle.Contains(p))
            {
                t.TabIndex = tabBar.InsertIndexAt(p);
                return t;
            }
            p = tabs.PointToClient(screen);
            t.Cell = tabs.CellAt(p);
            if (t.Cell < 0)
                return null;
            BrowserTab shown = tabs.TabInCell(t.Cell);
            if (!tabs.IsMulti && shown != null && !shown.IsBlank)
            {
                if (item.Tab != null && tabs.TabCount < 2)
                    return null; // nothing to put next to it
                t.Split = true;
                t.Left = p.X < tabs.Width / 2;
            }
            return t;
        }

        internal void BeginDrag(DragSource source)
        {
            activeDrag = source;
        }

        // Shows where the item would land. Returns false if it cannot be dropped here.
        internal bool DragTo(DragItem item, Point screen)
        {
            DropTarget t = TargetAt(item, screen);
            tabBar.SetDropIndex(t != null ? t.TabIndex : -1);
            if (t == null || t.Cell < 0)
            {
                if (dropMarker != null)
                    dropMarker.Hide();
                return t != null;
            }
            Rectangle r = tabs.CellRect(t.Cell);
            if (t.Split)
                r = new Rectangle(t.Left ? 0 : tabs.Width / 2, 0, tabs.Width / 2, tabs.Height);
            if (dropMarker == null)
                dropMarker = new DropMarker();
            dropMarker.ShowAt(this, tabs.RectangleToScreen(r), item.Name);
            return true;
        }

        internal void EndDrag()
        {
            activeDrag = null;
            tabBar.SetDropIndex(-1);
            if (dropMarker != null)
                dropMarker.Hide();
        }

        internal void DropItem(DragItem item, Point screen)
        {
            DropTarget t = TargetAt(item, screen);
            if (t == null || (item.Tab != null && !tabs.TabPages.Contains(item.Tab)))
                return; // not a drop area, or the tab was closed meanwhile

            BrowserTab tab = item.Tab;
            if (tab == null)
            {
                tab = FindTabFor(item.Url);
                MainForm owner;
                BrowserTab elsewhere = WindowManager.FindTab(item.Url, out owner);
                if (tab == null && elsewhere != null)
                {
                    owner.ShowTab(elsewhere); // one tab per camera, as when it is picked from the favorites
                    return;
                }
            }

            if (t.TabIndex >= 0)
            {
                if (tab == null)
                    tab = NewTab(item.Url, true);
                tabs.Reorder(tab, t.TabIndex);
                return;
            }

            int cell = t.Split ? tabs.Split(t.Left) : t.Cell;
            BrowserTab there = tabs.TabInCell(cell);
            if (tab != null)
            {
                tabs.Place(tab, cell);
            }
            else if (there != null && there.IsBlank)
            {
                Navigate(there, item.Url);
                tabs.Place(there, cell);
            }
            else
            {
                NewTab(item.Url, true, cell);
            }
            if (t.Split)
            {
                tabs.FillAfterDrop();
                LoadVisibleTabs();
            }
        }

        void BuildMainMenu()
        {
            ToolStripItemCollection m = ddMenu.DropDownItems;
            m.Clear();
            m.Add(MenuItem("แท็บใหม่", "Ctrl+T", delegate { NewBlankTab(); }));
            m.Add(MenuItem("ปิดแท็บ", "Ctrl+W", delegate { if (CurrentTab != null) CloseTab(CurrentTab); }));
            m.Add(MenuItem("โหลดใหม่ทุกแท็บ", "Ctrl+Shift+R", delegate { RefreshAllTabs(); }));
            m.Add(new ToolStripSeparator());
            m.Add(MenuItem("ดู 4 แท็บพร้อมกันในหน้าต่างเดียว", null, delegate { SetLayout("2x2"); }));
            m.Add(MenuItem("ดูทีละแท็บ", null, delegate { SetLayout("1x1"); }));
            m.Add(autoStream);
            m.Add(MenuItem("พักกล้องนอกตาราง…", null, delegate { ConfirmSuspendHiddenTabs(); }));
            m.Add(new ToolStripSeparator());
            m.Add(MenuItem("หน้าต่างใหม่", null, delegate { WindowManager.Open(null, null, this, ""); }));
            m.Add(MenuItem("จัดเรียงหน้าต่างทั้งหมดให้เต็มจอ", null, delegate { WindowManager.Arrange(); }));
            m.Add(new ToolStripSeparator());
            m.Add(MenuItem("เปิดกล้องทุกตัว (แท็บละกล้อง)", null, delegate { OpenAllFavorites(); }));
            m.Add(MenuItem("เปิดกล้องทุกตัว (หน้าต่างละกล้อง)", null, delegate { WindowManager.OpenAllFavoritesInWindows(this); }));
            m.Add(new ToolStripSeparator());
            m.Add(MenuItem("เต็มจอ", "F11", delegate { ToggleFullScreen(); }));
            m.Add(new ToolStripSeparator());
            m.Add(MenuItem("เพิ่มเว็บนี้ใน Trusted Sites (ช่วยให้ plugin กล้องทำงาน)", null, delegate { AddCurrentToTrustedSites(); }));
            m.Add(MenuItem("เปิด Internet Options (ตั้งค่าความปลอดภัย / ActiveX)", null, delegate { Setup.OpenInternetOptionsSecurityTab(); }));
            m.Add(new ToolStripSeparator());
            m.Add(MenuItem("เกี่ยวกับ IE Viewer", null, delegate { ShowAbout(); }));
        }

        static ToolStripMenuItem MenuItem(string text, string shortcut, EventHandler onClick)
        {
            ToolStripMenuItem item = new ToolStripMenuItem(text, null, onClick);
            if (shortcut != null)
                item.ShortcutKeyDisplayString = shortcut;
            return item;
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            ReadCameraNames();
            restoringTabs = true;
            if (saved != null)
            {
                cameraListChosen = saved.CameraList != (saved.Layout != "1x1"); // differs from the default
                ShowCameraList(saved.CameraList);
                SetLayout(saved.Layout);
            }
            foreach (string url in initialUrls)
                NewTab(url, false); // restore positions before starting any camera pages
            if (saved != null && saved.Cells.Count > 0)
            {
                BrowserTab[] cells = new BrowserTab[saved.Cells.Count];
                for (int i = 0; i < cells.Length; i++)
                {
                    int index = saved.Cells[i];
                    cells[i] = index >= 0 && index < tabs.TabCount ? tabs.TabPages[index] : null;
                }
                tabs.RestoreCells(cells);
                tabs.ActivateCell(0);
                if (!tabs.IsMulti && CurrentTab == null && tabs.TabCount > 0)
                    tabs.SelectedIndex = 0; // the tab on screen was a blank one, which is not saved
            }
            else if (tabs.TabCount > 0)
                tabs.ArrangeInOrder();
            if (pendingUrl.Length > 0)
                OpenOrSwitch(pendingUrl);
            restoringTabs = false;
            LoadVisibleTabs();
            UpdateChrome();
            LayoutAddressBox();
            if (tabs.TabCount == 0)
                NewBlankTab();
        }

        // This window as it should be saved in the session file (camera tabs only).
        internal SavedWindow ToSavedWindow()
        {
            SavedWindow w = new SavedWindow();
            List<BrowserTab> savedTabs = new List<BrowserTab>();
            foreach (BrowserTab tab in tabs.TabPages)
            {
                if (!tab.IsBlank && Favorites.DeviceKey(tab.EffectiveUrl).Length > 0)
                {
                    w.Urls.Add(tab.EffectiveUrl.ToString());
                    savedTabs.Add(tab);
                }
            }
            w.Layout = tabs.CurrentLayout.Id;
            foreach (BrowserTab tab in tabs.SnapshotCells())
                w.Cells.Add(savedTabs.IndexOf(tab));
            w.CameraList = cameraListWanted;
            w.AutoStream = autoStream.Checked;
            w.Maximized = fullScreen || WindowState == FormWindowState.Maximized;
            w.Bounds = WindowState == FormWindowState.Normal && !fullScreen ? Bounds : RestoreBounds;
            if (fullScreen && WindowState == FormWindowState.Maximized && stateBeforeFullScreen == FormWindowState.Normal)
                w.Maximized = false;
            return w;
        }

        // Only one blank tab: a camera can be opened here instead of in a new window.
        internal bool IsEmptyWindow
        {
            get { return tabs.TabCount == 0 || (tabs.TabCount == 1 && CurrentTab != null && CurrentTab.IsBlank); }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (toolStrip != null)
                LayoutAddressBox();
        }

        const int AddressMaxWidth = 760;

        // Address field fills the toolbar but, like Safari, stops growing on wide windows and stays centred.
        void LayoutAddressBox()
        {
            int used = 0;
            foreach (ToolStripItem item in toolStrip.Items)
            {
                if (item != txtAddress && item.Available)
                    used += item.Width + item.Margin.Horizontal;
            }
            int side = AddressBox.PadX + 6; // room for the rounded field drawn around the text box
            int width = toolStrip.DisplayRectangle.Width - used - side * 2 - 8;
            int extra = 0;
            if (width > AddressMaxWidth)
            {
                extra = (width - AddressMaxWidth) / 2;
                width = AddressMaxWidth;
            }
            if (width < 120)
                width = 120;
            Padding margin = new Padding(side + extra, 0, side + extra, 0);
            if (txtAddress.Margin != margin)
                txtAddress.Margin = margin;
            if (txtAddress.Width != width)
                txtAddress.Size = new Size(width, txtAddress.Height);
            toolStrip.Invalidate();
        }

        // ---------------- tabs ----------------

        BrowserTab CurrentTab
        {
            get { return tabs.SelectedTab; }
        }

        void LoadVisibleTabs()
        {
            foreach (BrowserTab tab in tabs.SnapshotCells())
            {
                if (tab != null && tab.Browser == null && (!tabs.IsMaximized || tab == CurrentTab))
                    Navigate(tab, tab.RequestedUrl);
            }
            ScheduleStreams();
        }

        // A layout change can arrive during login or a double-click. Only act on the latest
        // visible layout, never on a background tab or merely because another cell got focus.
        void ScheduleStreams()
        {
            bool pending = false;
            foreach (BrowserTab tab in tabs.TabPages)
            {
                bool visible = tabs.CellOf(tab) >= 0 && (!tabs.IsMaximized || tab == CurrentTab);
                if (!autoStream.Checked || !visible || tab.Browser == null || tab.RequestedUrl == "about:blank")
                {
                    tab.WantSubStream = null;
                    tab.StreamTick = 0;
                    continue;
                }
                bool sub = tabs.IsMulti && !tabs.IsMaximized;
                if (tab.WantSubStream != sub)
                {
                    tab.WantSubStream = sub;
                    tab.VerifyStream = false;
                    tab.StreamTick = 1;
                }
                pending |= tab.StreamTick > 0;
            }
            streamTimer.Enabled = pending;
            UpdateCameraStatus();
        }

        static string ReadStreamScript()
        {
            using (Stream stream = typeof(MainForm).Assembly.GetManifestResourceStream("LiveStream.js"))
            using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                return reader.ReadToEnd().Trim();
        }

        static readonly string streamScript = ReadStreamScript();

        void ApplyStreams()
        {
            streamTimer.Stop();
            foreach (BrowserTab tab in tabs.SnapshotCells())
            {
                if (tab == null || tab.StreamTick <= 0 || !autoStream.Checked || tab.Browser == null)
                    continue;
                // Probe at 0.3, 0.9, 2.1, 4.5 and 9.3 seconds, then stop until new input.
                int tick = tab.StreamTick++;
                if (tick != 1 && tick != 3 && tick != 7 && tick != 15 && tick != 31)
                    continue;
                ExtendedWebBrowser browser = tab.Browser;
                bool? target = tab.WantSubStream;
                string result = null;
                bool invoked = false;
                try
                {
                    string title = SafeTitle(browser);
                    if (Favorites.DeviceKey(browser.Url).Length > 0 &&
                        (title.IndexOf("Dahua", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         title.Replace(" ", "").IndexOf("WebService", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        var document = browser.Document;
                        if (document != null)
                        {
                            string script = streamScript + (target == true ? "(true" : "(false")
                                + (tab.VerifyStream ? ",true)" : ")");
                            invoked = true;
                            result = document.InvokeScript("eval", new object[] { script }) as string;
                        }
                    }
                }
                catch (COMException) { } // navigating or logging in
                catch (InvalidOperationException) { }
                catch (UnauthorizedAccessException) { }
                if (browser != tab.Browser || target != tab.WantSubStream)
                    continue;
                if (result == "matched")
                    tab.StreamTick = 0;
                else if (invoked && !tab.VerifyStream && (result == "requested" || result == null))
                {
                    // An interrupted COM call could already have dispatched the click.
                    tab.VerifyStream = true;
                    tab.StreamTick = 1;
                }
                else if (tick >= 31)
                    tab.StreamTick = -1;
            }
            if (!IsDisposed && !Disposing)
                ScheduleStreams();
        }

        void CreateBrowser(BrowserTab tab)
        {
            // Leave ScriptErrorsSuppressed off to preserve login and ActiveX prompts.
            ExtendedWebBrowser wb = new ExtendedWebBrowser();
            tab.Browser = wb;
            wb.Dock = DockStyle.Fill;
            wb.DocumentTitleChanged += delegate { if (tab.Browser == wb) UpdateTabTitle(tab); };
            wb.Navigated += delegate
            {
                if (tab.Browser != wb)
                    return;
                UpdateTabTitle(tab);
                UpdateOpenCameras();
                if (tab == CurrentTab)
                    UpdateChrome();
            };
            wb.DocumentCompleted += delegate(object sender, WebBrowserDocumentCompletedEventArgs e)
            {
                if (tab.Browser != wb || restoringTabs || Disposing || IsDisposed || e.Url != wb.Url)
                    return;
                tab.WantSubStream = null;
                ScheduleStreams();
            };
            wb.StatusTextChanged += delegate
            {
                if (tab != CurrentTab || tab.Browser != wb || Disposing || IsDisposed)
                    return;
                if (tabs.IsMulti)
                    statusTimer.Start();
                else
                    lblStatus.Text = SafeStatus(wb);
            };
            wb.CanGoBackChanged += delegate { if (tab == CurrentTab) UpdateNavButtons(); };
            wb.CanGoForwardChanged += delegate { if (tab == CurrentTab) UpdateNavButtons(); };
            wb.PreviewKeyDown += delegate(object s, PreviewKeyDownEventArgs e)
            {
                // Runs before the IE engine sees the key; actions are posted so we never
                // tear down a browser while it is still processing its own message.
                Keys keys = e.KeyData;
                if (IsAppShortcut(keys, true))
                    BeginInvoke(new Action(delegate { HandleShortcut(keys); }));
            };
            wb.NewWindowRequested += delegate(object s, NewWindowRequestEventArgs e)
            {
                string target = e.Url ?? "";
                if (!target.StartsWith("http:", StringComparison.OrdinalIgnoreCase)
                    && !target.StartsWith("https:", StringComparison.OrdinalIgnoreCase))
                    return; // let the engine handle unusual pop-ups itself
                e.Cancel = true;
                BeginInvoke(new Action(delegate { if (tab.Browser == wb && !tab.IsDisposed) NewTab(target, true); }));
            };
            wb.WindowClosingRequested += delegate
            {
                BeginInvoke(new Action(delegate { if (tab.Browser == wb) CloseTab(tab); }));
            };
            tab.Controls.Add(wb);
            wb.BringToFront(); // header must dock before the fill control
        }

        // A deferred tab starts with an address and label but no IE control or ActiveX instance.
        BrowserTab NewTab(string url, bool select, int cell = -1)
        {
            BrowserTab tab = new BrowserTab();
            tab.RequestedUrl = string.IsNullOrEmpty(url) ? "about:blank" : url;
            UpdateTabTitle(tab);
            tab.Header.ActivateRequested += delegate { tabs.SelectedTab = tab; tab.Browser.Focus(); };
            tab.Header.MaximizeRequested += delegate { tabs.ToggleMaximize(tab); };
            tab.Header.CloseRequested += delegate { BeginInvoke(new Action(delegate { CloseTab(tab); })); };
            tab.Header.MenuRequested += delegate(object s, MouseEventArgs e)
            {
                tabMenuTarget = tab;
                tabMenu.Show(tab.Header, e.Location);
            };
            tab.Header.Drag = new DragSource(tab.Header, this, delegate(Point p)
            {
                if (!tab.Header.IsDragArea(p))
                    return null;
                DragItem item = new DragItem();
                item.Tab = tab;
                item.Name = tab.Text;
                return item;
            });

            tabs.Add(tab);
            if (cell >= 0)
                tabs.Place(tab, cell);
            else if (select)
                tabs.SelectedTab = tab;
            return tab;
        }

        void NewBlankTab()
        {
            NewTab("about:blank", true);
            txtAddress.Focus();
            txtAddress.SelectAll();
        }

        void CloseTab(BrowserTab tab)
        {
            if (tab == null || !tabs.TabPages.Contains(tab))
                return;
            tabs.Remove(tab); // also picks the tab to show instead
            try { if (tab.Browser != null) tab.Browser.Dispose(); }
            catch (Exception) { }
            tab.Dispose();

            if (tabs.TabCount == 0)
                Close();
        }

        void CloseOtherTabs(BrowserTab keep)
        {
            List<BrowserTab> others = new List<BrowserTab>();
            foreach (BrowserTab tab in tabs.TabPages)
            {
                if (tab != keep)
                    others.Add(tab);
            }
            // Remove off-grid tabs first, or each vacated cell loads a page we're about to close.
            others.Sort((a, b) => tabs.CellOf(a).CompareTo(tabs.CellOf(b)));
            foreach (BrowserTab tab in others)
                CloseTab(tab);
        }

        void RefreshAllTabs()
        {
            foreach (BrowserTab tab in tabs.TabPages)
            {
                if (tab.Browser != null && !tab.IsBlank)
                {
                    try { tab.Browser.Refresh(); }
                    catch (Exception) { }
                }
            }
        }

        // Tab that already shows this camera (same host and port), or null.
        internal BrowserTab FindTabFor(string url)
        {
            string key = Favorites.DeviceKey(url);
            if (key.Length == 0)
                return null;
            foreach (BrowserTab tab in tabs.TabPages)
            {
                if (Favorites.DeviceKey(tab.EffectiveUrl) == key)
                    return tab;
            }
            return null;
        }

        // Opens a camera in its own tab, or switches to its tab if it is already open.
        internal void OpenOrSwitch(string url)
        {
            MainForm owner;
            BrowserTab existing = FindTabFor(url);
            if (existing != null)
                tabs.SelectedTab = existing;
            else if ((existing = WindowManager.FindTab(url, out owner)) != null)
                owner.ShowTab(existing);
            else if (CurrentTab != null && CurrentTab.IsBlank)
                Navigate(CurrentTab, url);
            else
                NewTab(url, true);
        }

        void OpenAllFavorites()
        {
            List<KeyValuePair<string, string>> favs = Favorites.Load();
            if (favs.Count == 0)
            {
                MessageBox.Show("ยังไม่มีรายการโปรด\r\nเปิดหน้ากล้องแล้วกด ★ รายการโปรด → เพิ่มหน้านี้ในรายการโปรด ก่อน", Program.AppName);
                return;
            }
            BrowserTab first = null;
            foreach (KeyValuePair<string, string> fav in favs)
            {
                string url = Setup.NormalizeAddress(fav.Value);
                MainForm owner;
                if (WindowManager.FindTab(url, out owner) != null)
                    continue; // already open (in this or another window)
                BrowserTab cur = CurrentTab;
                if (cur != null && cur.IsBlank)
                    Navigate(cur, url);
                else
                    cur = NewTab(url, !tabs.IsFull && !tabs.IsMaximized);
                if (first == null && tabs.CellOf(cur) >= 0)
                    first = cur;
            }
            if (first != null)
                tabs.SelectedTab = first;
        }

        internal void ShowTab(BrowserTab tab)
        {
            if (WindowState == FormWindowState.Minimized)
                WindowState = FormWindowState.Normal;
            tabs.SelectedTab = tab;
            Activate();
        }

        // The page is reloaded in the new window (an ActiveX plug-in cannot be moved between windows).
        void MoveToNewWindow(BrowserTab tab)
        {
            if (tab == null || tab.IsBlank)
                return;
            Uri u = tab.EffectiveUrl;
            if (u == null)
                return;
            List<string> one = new List<string>();
            one.Add(u.ToString());
            WindowManager.Open(one, null, this, ""); // first, so the program never runs out of windows
            CloseTab(tab);
        }

        internal void LeaveFullScreen()
        {
            if (fullScreen)
                ToggleFullScreen();
        }

        void Navigate(BrowserTab tab, string url)
        {
            if (tab == null || string.IsNullOrEmpty(url))
                return;
            tab.RequestedUrl = url;
            if (tab.Browser == null)
                CreateBrowser(tab);
            UpdateOpenCameras();
            try
            {
                tab.Browser.Navigate(url);
            }
            catch (Exception ex)
            {
                MessageBox.Show("เปิดที่อยู่นี้ไม่ได้: " + url + "\r\n" + ex.Message, Program.AppName);
            }
        }

        void GoToAddress()
        {
            string url = Setup.NormalizeAddress(txtAddress.Text);
            if (url.Length == 0)
                return;
            BrowserTab tab = CurrentTab ?? NewTab("about:blank", true);
            Navigate(tab, url);
            tab.Browser.Focus();
        }

        void RefreshTab(BrowserTab tab)
        {
            if (tab.Browser == null)
                tabs.SelectedTab = tab;
            else
                tab.Browser.Refresh();
        }

        void RefreshCurrent()
        {
            if (CurrentTab != null)
                CurrentTab.Browser.Refresh();
        }

        internal static string HomeUrl()
        {
            List<KeyValuePair<string, string>> favs = Favorites.Load();
            return favs.Count > 0 ? Setup.NormalizeAddress(favs[0].Value) : "about:blank";
        }

        // Called (on the UI thread) when Chrome/Edge or a second launch hands us a URL.
        internal void OpenFromOutside(string url)
        {
            url = Setup.NormalizeIncoming(url);
            if (url.Length == 0)
                url = HomeUrl();

            BrowserTab cur = CurrentTab;
            if (cur != null && cur.IsBlank)
                Navigate(cur, url);
            else
                NewTab(url, true);

            if (WindowState == FormWindowState.Minimized)
                WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();
        }

        // ---------------- UI state ----------------

        static string SafeStatus(WebBrowser wb)
        {
            try { return wb.StatusText; }
            catch (Exception) { return ""; }
        }

        static string SafeTitle(WebBrowser wb)
        {
            try { return wb.DocumentTitle ?? ""; }
            catch (Exception) { return ""; }
        }

        // Camera pages usually all have the same title (Dahua: "WEB SERVICE"), so a tab is labelled
        // with the favorite name of the camera, else its IP / host name. The page title goes in the tooltip.
        void UpdateTabTitle(BrowserTab tab)
        {
            string title = tab.Browser == null ? "" : SafeTitle(tab.Browser);
            Uri u = tab.EffectiveUrl;
            string key = Favorites.DeviceKey(u);
            bool isWeb = key.Length > 0;
            string label;
            cameraNames.TryGetValue(key, out label);
            if (string.IsNullOrEmpty(label))
                label = isWeb ? (u.IsDefaultPort ? u.Host : u.Host + ":" + u.Port) : (title.Length > 0 ? title : "แท็บใหม่");
            tab.ToolTipText = isWeb ? label + "\r\n" + title + "\r\n" + u : label;
            tab.Text = label.Length > 28 ? label.Substring(0, 27) + "\u2026" : label;
            if (tab == CurrentTab)
                Text = label + " - " + Program.AppName;
        }

        void UpdateChrome()
        {
            statusTimer.Stop();
            BrowserTab tab = CurrentTab;
            // Never overwrite an address the user is typing, unless they switched to another tab.
            bool mayReplaceAddress = tab != addressTab || !txtAddress.Focused || !txtAddress.TextBox.Modified;
            addressTab = tab;
            if (tab == null)
            {
                // empty cell: an address typed now opens in it
                Text = Program.AppName;
                lblStatus.Text = "";
                if (mayReplaceAddress)
                    txtAddress.Text = "";
                UpdateNavButtons();
                return;
            }
            if (mayReplaceAddress)
            {
                Uri u = tab.Browser.Url;
                txtAddress.Text = (u == null || u.ToString() == "about:blank") ? "" : u.ToString();
            }
            Text = tab.Text.Length > 0 && !tab.IsBlank ? tab.Text + " - " + Program.AppName : Program.AppName;
            lblStatus.Text = SafeStatus(tab.Browser);
            UpdateNavButtons();
        }

        void UpdateNavButtons()
        {
            BrowserTab tab = CurrentTab;
            btnBack.Enabled = tab != null && tab.Browser.CanGoBack;
            btnForward.Enabled = tab != null && tab.Browser.CanGoForward;
        }

        void BuildFavoritesMenu()
        {
            ddFavorites.DropDownItems.Clear();
            List<KeyValuePair<string, string>> favs = Favorites.Load();
            foreach (KeyValuePair<string, string> fav in favs)
            {
                string url = Setup.NormalizeAddress(fav.Value);
                ToolStripMenuItem item = new ToolStripMenuItem(fav.Key);
                item.ToolTipText = url;
                item.Click += delegate { OpenOrSwitch(url); };
                ddFavorites.DropDownItems.Add(item);
            }
            if (favs.Count > 1)
            {
                ddFavorites.DropDownItems.Add(new ToolStripSeparator());
                ddFavorites.DropDownItems.Add("เปิดกล้องทุกตัว (แท็บละกล้อง)", null, delegate { OpenAllFavorites(); });
                ddFavorites.DropDownItems.Add("เปิดกล้องทุกตัว (หน้าต่างละกล้อง)", null, delegate { WindowManager.OpenAllFavoritesInWindows(this); });
            }
            if (favs.Count == 0)
            {
                ToolStripMenuItem empty = new ToolStripMenuItem("(ยังไม่มีรายการโปรด)");
                empty.Enabled = false;
                ddFavorites.DropDownItems.Add(empty);
            }
            ddFavorites.DropDownItems.Add(new ToolStripSeparator());
            ddFavorites.DropDownItems.Add("เพิ่มหน้านี้ในรายการโปรด", null, delegate { AddCurrentToFavorites(); });
            ddFavorites.DropDownItems.Add("แก้ไขรายการโปรด (เปิดด้วย Notepad)", null, delegate
            {
                Favorites.Load(); // makes sure the file exists
                try { Process.Start("notepad.exe", "\"" + Favorites.FilePath + "\""); }
                catch (Exception ex) { MessageBox.Show(ex.Message, Program.AppName); }
            });
        }

        void AddCurrentToFavorites()
        {
            BrowserTab tab = CurrentTab;
            if (tab == null || tab.IsBlank)
            {
                MessageBox.Show("เปิดหน้าเว็บที่ต้องการก่อน แล้วค่อยกดเพิ่มในรายการโปรด", Program.AppName);
                return;
            }
            string url = tab.EffectiveUrl.ToString();
            string name = InputDialog.Ask(this, "ตั้งชื่อรายการโปรด", "ชื่อที่จะแสดง (เช่น กล้องหน้าร้าน):", SafeTitle(tab.Browser));
            if (string.IsNullOrEmpty(name))
                return;
            try
            {
                Favorites.Add(name.Trim(), url);
                ReadCameraNames();
                UpdateTabTitle(tab);
            }
            catch (Exception ex)
            {
                MessageBox.Show("บันทึกไม่สำเร็จ: " + ex.Message, Program.AppName);
            }
        }

        void AddCurrentToTrustedSites()
        {
            BrowserTab tab = CurrentTab;
            Uri u = tab != null ? tab.Browser.Url : null;
            if (u == null || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps))
            {
                MessageBox.Show("เปิดหน้าเว็บของกล้องก่อน แล้วค่อยกดเมนูนี้", Program.AppName);
                return;
            }

            IPAddress ip;
            if (!IPAddress.TryParse(u.Host, out ip) || ip.AddressFamily != AddressFamily.InterNetwork)
            {
                MessageBox.Show(
                    "ที่อยู่ \"" + u.Host + "\" ไม่ใช่ IP จึงเพิ่มอัตโนมัติไม่ได้\r\n\r\n" +
                    "โปรแกรมจะเปิด Internet Options ให้ ไปที่ Trusted sites > Sites แล้วเพิ่ม " +
                    u.Scheme + "://" + u.Host + " เอง",
                    Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                Setup.OpenInternetOptionsSecurityTab();
                return;
            }

            try
            {
                bool added = Setup.AddTrustedRange(u.Host);
                MessageBox.Show(
                    (added ? "เพิ่ม " + u.Host + " ใน Trusted Sites แล้ว" : u.Host + " อยู่ใน Trusted Sites อยู่แล้ว") +
                    "\r\n\r\nกด F5 เพื่อโหลดหน้าใหม่ ถ้า plugin ยังไม่ขึ้น ให้ปิดแล้วเปิด IE Viewer ใหม่",
                    Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("เพิ่มไม่สำเร็จ (อาจถูกล็อกด้วย Group Policy ของบริษัท): " + ex.Message, Program.AppName);
            }
        }

        void ShowAbout()
        {
            MessageBox.Show(
                Program.AppName + " 1.2\r\n\r\n" +
                "เบราว์เซอร์ที่ใช้ engine ของ Internet Explorer 11 ซึ่งยังติดมากับ Windows\r\n" +
                "สำหรับเปิดหน้าเว็บเก่าที่ต้องใช้ ActiveX เช่น กล้อง Dahua\r\n\r\n" +
                "รายการโปรดเก็บไว้ที่:\r\n" + Favorites.FilePath,
                Program.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        void ToggleFullScreen()
        {
            SuspendLayout();
            if (!fullScreen)
            {
                stateBeforeFullScreen = WindowState;
                toolStrip.Visible = false;
                tabBar.Visible = false;
                statusStrip.Visible = false;
                cameraPanel.Visible = false;
                tabs.ShowHeaders = false;
                FormBorderStyle = FormBorderStyle.None;
                if (WindowState == FormWindowState.Maximized)
                    WindowState = FormWindowState.Normal; // needed so Maximized covers the taskbar
                WindowState = FormWindowState.Maximized;
                fullScreen = true;
            }
            else
            {
                FormBorderStyle = FormBorderStyle.Sizable;
                WindowState = stateBeforeFullScreen;
                toolStrip.Visible = true;
                tabBar.Visible = true;
                statusStrip.Visible = true;
                cameraPanel.Visible = cameraListWanted;
                tabs.ShowHeaders = true;
                fullScreen = false;
            }
            ResumeLayout();
            LayoutAddressBox();
        }

        // ---------------- keyboard ----------------

        bool IsAppShortcut(Keys keys, bool fromBrowser)
        {
            if (TabNumberKey(keys) > 0)
                return true;
            switch (keys)
            {
                case Keys.Control | Keys.T:
                case Keys.Control | Keys.W:
                case Keys.Control | Keys.F4:
                case Keys.F6:
                case Keys.Alt | Keys.D:
                case Keys.F11:
                case Keys.Control | Keys.Tab:
                case Keys.Control | Keys.Shift | Keys.Tab:
                case Keys.Control | Keys.Shift | Keys.R:
                    return true;
                case Keys.F5:
                    return !fromBrowser; // the IE engine already refreshes on F5 itself
                case Keys.Escape:
                    return fullScreen;
            }
            return false;
        }

        // Ctrl+1 .. Ctrl+8 = tab 1..8, Ctrl+9 = last tab. Returns 0 for other keys.
        static int TabNumberKey(Keys keys)
        {
            Keys code = keys & Keys.KeyCode;
            if ((keys & Keys.Modifiers) == Keys.Control && code >= Keys.D1 && code <= Keys.D9)
                return code - Keys.D0;
            return 0;
        }

        void HandleShortcut(Keys keys)
        {
            int number = TabNumberKey(keys);
            if (number > 0)
            {
                if (tabs.TabCount > 0)
                    tabs.SelectedIndex = number == 9 ? tabs.TabCount - 1 : Math.Min(number, tabs.TabCount) - 1;
                return;
            }
            switch (keys)
            {
                case Keys.Control | Keys.T:
                    NewBlankTab();
                    break;
                case Keys.Control | Keys.W:
                case Keys.Control | Keys.F4:
                    CloseTab(CurrentTab);
                    break;
                case Keys.F6:
                case Keys.Alt | Keys.D:
                    if (fullScreen)
                        ToggleFullScreen();
                    txtAddress.Focus();
                    txtAddress.SelectAll();
                    break;
                case Keys.F5:
                    RefreshCurrent();
                    break;
                case Keys.F11:
                    ToggleFullScreen();
                    break;
                case Keys.Escape:
                    if (fullScreen)
                        ToggleFullScreen();
                    break;
                case Keys.Control | Keys.Tab:
                    if (tabs.TabCount > 1)
                        tabs.SelectedIndex = (tabs.SelectedIndex + 1) % tabs.TabCount;
                    break;
                case Keys.Control | Keys.Shift | Keys.Tab:
                    if (tabs.TabCount > 1)
                        tabs.SelectedIndex = (tabs.SelectedIndex - 1 + tabs.TabCount) % tabs.TabCount;
                    break;
                case Keys.Control | Keys.Shift | Keys.R:
                    RefreshAllTabs();
                    break;
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            // Keys pressed inside a page are handled by the browser's PreviewKeyDown above.
            Control target = Control.FromChildHandle(msg.HWnd);
            bool fromBrowser = target is WebBrowser;
            if (!fromBrowser && IsAppShortcut(keyData, false))
            {
                HandleShortcut(keyData);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    // Minimal text input dialog.
    static class InputDialog
    {
        public static string Ask(IWin32Window owner, string title, string prompt, string defaultValue)
        {
            using (Form f = new Form())
            {
                f.Text = title;
                f.Font = new Font("Segoe UI", 9F);
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.StartPosition = FormStartPosition.CenterParent;
                f.MinimizeBox = false;
                f.MaximizeBox = false;
                f.ShowInTaskbar = false;
                f.ClientSize = new Size(420, 120);

                Label label = new Label();
                label.Text = prompt;
                label.SetBounds(12, 12, 396, 20);

                TextBox box = new TextBox();
                box.Text = defaultValue ?? "";
                box.SetBounds(12, 36, 396, 24);

                Button ok = new Button();
                ok.Text = "ตกลง";
                ok.DialogResult = DialogResult.OK;
                ok.SetBounds(232, 78, 84, 28);

                Button cancel = new Button();
                cancel.Text = "ยกเลิก";
                cancel.DialogResult = DialogResult.Cancel;
                cancel.SetBounds(324, 78, 84, 28);

                f.Controls.AddRange(new Control[] { label, box, ok, cancel });
                f.AcceptButton = ok;
                f.CancelButton = cancel;

                return f.ShowDialog(owner) == DialogResult.OK ? box.Text : null;
            }
        }
    }

    // ------------------------------------------------------------------------------------------
    // Safari-like look: colours, toolbar/menu renderer, drawn icons, address field and tab bar
    // ------------------------------------------------------------------------------------------
    static class Theme
    {
        public static readonly Color Toolbar = Color.FromArgb(246, 246, 246);
        public static readonly Color TabBar = Color.FromArgb(227, 227, 229);
        public static readonly Color TabHover = Color.FromArgb(214, 214, 217);
        public static readonly Color TabOnScreen = Color.FromArgb(238, 238, 241);
        public static readonly Color TabActive = Color.FromArgb(251, 251, 251);
        public static readonly Color TabSeparator = Color.FromArgb(196, 196, 200);
        public static readonly Color Hairline = Color.FromArgb(206, 206, 209);
        public static readonly Color Field = Color.FromArgb(229, 229, 232);
        public static readonly Color FieldFocused = Color.White;
        public static readonly Color Accent = Color.FromArgb(0, 122, 255);
        public static readonly Color Ink = Color.FromArgb(29, 29, 31);
        public static readonly Color InkSecondary = Color.FromArgb(110, 110, 115);
        public static readonly Color Icon = Color.FromArgb(70, 70, 74);
        public static readonly Color IconDisabled = Color.FromArgb(192, 192, 196);
        public static readonly Color ButtonHover = Color.FromArgb(226, 226, 229);
        public static readonly Color ButtonPressed = Color.FromArgb(210, 210, 214);
        public static readonly Color Menu = Color.FromArgb(252, 252, 252);
        public static readonly Color MenuBorder = Color.FromArgb(198, 198, 202);
        public static readonly Color MenuSeparator = Color.FromArgb(225, 225, 228);

        // several tabs on screen: page area, empty cells, title strips
        public static readonly Color GridBack = Color.FromArgb(58, 63, 74);
        public static readonly Color GridLine = Color.FromArgb(92, 98, 112);
        public static readonly Color GridText = Color.FromArgb(170, 176, 190);
        public static readonly Color GridHeader = Color.FromArgb(82, 88, 102);
        public static readonly Color Online = Color.FromArgb(40, 167, 69);

        public static readonly ToolStripRenderer Renderer = new SafariRenderer();

        public static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            GraphicsPath p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d < 1f)
            {
                p.AddRectangle(r);
                return p;
            }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRound(Graphics g, Color color, RectangleF r, float radius)
        {
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = RoundRect(r, radius))
            using (SolidBrush b = new SolidBrush(color))
                g.FillPath(b, p);
            g.SmoothingMode = old;
        }

        public static void DrawRound(Graphics g, Color color, RectangleF r, float radius)
        {
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = RoundRect(r, radius))
            using (Pen pen = new Pen(color))
                g.DrawPath(pen, p);
            g.SmoothingMode = old;
        }
    }

    enum Glyph { Back, Forward, Reload, Home, Plus, Star, Menu, Close, Pencil, FullScreen, Camera, Maximize, Restore }

    // Line icons drawn with GDI+ (in a 16x16 design box), so they stay crisp without image files.
    static class Glyphs
    {
        public static void Draw(Graphics g, Glyph glyph, Rectangle bounds, Color color, float size)
        {
            GraphicsState state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(bounds.X + (bounds.Width - size) / 2f, bounds.Y + (bounds.Height - size) / 2f);
            g.ScaleTransform(size / 16f, size / 16f);
            using (Pen pen = new Pen(color, 1.6f))
            using (SolidBrush brush = new SolidBrush(color))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                switch (glyph)
                {
                    case Glyph.Back:
                        g.DrawLines(pen, new PointF[] { new PointF(10.5f, 2.5f), new PointF(5f, 8f), new PointF(10.5f, 13.5f) });
                        break;
                    case Glyph.Forward:
                        g.DrawLines(pen, new PointF[] { new PointF(5.5f, 2.5f), new PointF(11f, 8f), new PointF(5.5f, 13.5f) });
                        break;
                    case Glyph.Reload:
                    {
                        g.DrawArc(pen, new RectangleF(2.5f, 2.5f, 11f, 11f), -45f, 300f);
                        // arrow head where the arc ends (255 degrees), pointing clockwise
                        double a = 255 * Math.PI / 180;
                        float ex = 8f + 5.5f * (float)Math.Cos(a), ey = 8f + 5.5f * (float)Math.Sin(a);
                        float tx = -(float)Math.Sin(a), ty = (float)Math.Cos(a);
                        float nx = -ty, ny = tx;
                        g.FillPolygon(brush, new PointF[] {
                            new PointF(ex + tx * 2.8f, ey + ty * 2.8f),
                            new PointF(ex - tx * 0.8f + nx * 2.6f, ey - ty * 0.8f + ny * 2.6f),
                            new PointF(ex - tx * 0.8f - nx * 2.6f, ey - ty * 0.8f - ny * 2.6f) });
                        break;
                    }
                    case Glyph.Home:
                        g.DrawLines(pen, new PointF[] { new PointF(1.8f, 8.2f), new PointF(8f, 2.6f), new PointF(14.2f, 8.2f) });
                        g.DrawLines(pen, new PointF[] { new PointF(3.8f, 6.8f), new PointF(3.8f, 13.5f), new PointF(12.2f, 13.5f), new PointF(12.2f, 6.8f) });
                        g.DrawLines(pen, new PointF[] { new PointF(6.6f, 13.5f), new PointF(6.6f, 10f), new PointF(9.4f, 10f), new PointF(9.4f, 13.5f) });
                        break;
                    case Glyph.Plus:
                        g.DrawLine(pen, 8f, 2.5f, 8f, 13.5f);
                        g.DrawLine(pen, 2.5f, 8f, 13.5f, 8f);
                        break;
                    case Glyph.Star:
                    {
                        PointF[] pts = new PointF[10];
                        for (int i = 0; i < 10; i++)
                        {
                            double ang = (-90 + i * 36) * Math.PI / 180;
                            float r = i % 2 == 0 ? 6.8f : 2.9f;
                            pts[i] = new PointF(8f + r * (float)Math.Cos(ang), 8.6f + r * (float)Math.Sin(ang));
                        }
                        g.DrawPolygon(pen, pts);
                        break;
                    }
                    case Glyph.Menu:
                        g.DrawLine(pen, 2.5f, 4f, 13.5f, 4f);
                        g.DrawLine(pen, 2.5f, 8f, 13.5f, 8f);
                        g.DrawLine(pen, 2.5f, 12f, 13.5f, 12f);
                        break;
                    case Glyph.Close:
                        g.DrawLine(pen, 4.5f, 4.5f, 11.5f, 11.5f);
                        g.DrawLine(pen, 11.5f, 4.5f, 4.5f, 11.5f);
                        break;
                    case Glyph.Pencil:
                        g.DrawPolygon(pen, new PointF[] { new PointF(2.5f, 13.5f), new PointF(3.4f, 10f), new PointF(11f, 2.4f), new PointF(13.6f, 5f), new PointF(6f, 12.6f) });
                        break;
                    case Glyph.FullScreen:
                        g.DrawLines(pen, new PointF[] { new PointF(2.5f, 6f), new PointF(2.5f, 2.5f), new PointF(6f, 2.5f) });
                        g.DrawLines(pen, new PointF[] { new PointF(10f, 2.5f), new PointF(13.5f, 2.5f), new PointF(13.5f, 6f) });
                        g.DrawLines(pen, new PointF[] { new PointF(13.5f, 10f), new PointF(13.5f, 13.5f), new PointF(10f, 13.5f) });
                        g.DrawLines(pen, new PointF[] { new PointF(6f, 13.5f), new PointF(2.5f, 13.5f), new PointF(2.5f, 10f) });
                        break;
                    case Glyph.Camera:
                        g.DrawRectangle(pen, 1.8f, 4.5f, 8.4f, 7f);
                        g.DrawPolygon(pen, new PointF[] { new PointF(10.2f, 7.4f), new PointF(14.2f, 5.2f), new PointF(14.2f, 10.8f), new PointF(10.2f, 8.6f) });
                        break;
                    case Glyph.Maximize:
                        g.DrawRectangle(pen, 3f, 3f, 10f, 10f);
                        break;
                    case Glyph.Restore:
                        g.DrawRectangle(pen, 2.5f, 6f, 7.5f, 7.5f);
                        g.DrawLines(pen, new PointF[] { new PointF(6f, 3f), new PointF(13f, 3f), new PointF(13f, 10f) });
                        break;
                }
            }
            g.Restore(state);
        }
    }

    class GlyphButton : ToolStripButton
    {
        readonly Glyph glyph;

        public GlyphButton(Glyph glyph, string tip, EventHandler onClick)
        {
            this.glyph = glyph;
            DisplayStyle = ToolStripItemDisplayStyle.None;
            AutoSize = false;
            Size = new Size(34, 30);
            Margin = new Padding(1, 0, 1, 0);
            ToolTipText = tip;
            AccessibleName = tip;
            if (onClick != null)
                Click += onClick;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Glyphs.Draw(e.Graphics, glyph, new Rectangle(Point.Empty, Size), Enabled ? Theme.Icon : Theme.IconDisabled, 16f);
        }
    }

    class GlyphDropDownButton : ToolStripDropDownButton
    {
        readonly Glyph glyph;

        public GlyphDropDownButton(Glyph glyph, string tip)
        {
            this.glyph = glyph;
            DisplayStyle = ToolStripItemDisplayStyle.None;
            ShowDropDownArrow = false;
            AutoSize = false;
            Size = new Size(34, 30);
            Margin = new Padding(1, 0, 1, 0);
            ToolTipText = tip;
            AccessibleName = tip;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Glyphs.Draw(e.Graphics, glyph, new Rectangle(Point.Empty, Size), Enabled ? Theme.Icon : Theme.IconDisabled, 16f);
        }
    }

    // Borderless text box; the toolbar renderer draws the rounded "pill" (and focus ring) around it.
    class AddressBox : ToolStripTextBox
    {
        public const int PillHeight = 30;
        public const int PadX = 12;
        const int EM_SETCUEBANNER = 0x1501;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        readonly string cue;
        bool selectAllOnMouseUp;

        public AddressBox(string cue)
        {
            this.cue = cue;
            AutoSize = false;
            BorderStyle = BorderStyle.None;
            Font = new Font("Segoe UI", 10F);
            Margin = new Padding(PadX + 6, 0, PadX + 6, 0);
            TextBox.BackColor = Theme.Field;
            TextBox.ForeColor = Theme.Ink;
            TextBox.HandleCreated += delegate { SetCue(); };
            TextBox.GotFocus += delegate
            {
                // like Safari: a click into the field selects the whole address
                selectAllOnMouseUp = Control.MouseButtons != MouseButtons.None;
                FocusChanged(true);
            };
            TextBox.LostFocus += delegate
            {
                selectAllOnMouseUp = false;
                FocusChanged(false);
            };
            TextBox.MouseUp += delegate
            {
                if (selectAllOnMouseUp && TextBox.SelectionLength == 0)
                    TextBox.SelectAll();
                selectAllOnMouseUp = false;
            };
        }

        public Rectangle PillBounds
        {
            get
            {
                Rectangle b = Bounds;
                return new Rectangle(b.X - PadX, b.Y + (b.Height - PillHeight) / 2, b.Width + PadX * 2, PillHeight);
            }
        }

        void SetCue()
        {
            try { SendMessage(TextBox.Handle, EM_SETCUEBANNER, (IntPtr)1, cue); }
            catch (Exception) { }
        }

        void FocusChanged(bool focused)
        {
            TextBox.BackColor = focused ? Theme.FieldFocused : Theme.Field;
            if (Owner != null)
                Owner.Invalidate();
        }
    }

    class SafariRenderer : ToolStripProfessionalRenderer
    {
        public SafariRenderer()
        {
            RoundedEdges = false;
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            Graphics g = e.Graphics;
            bool menu = e.ToolStrip is ToolStripDropDown;
            using (SolidBrush b = new SolidBrush(menu ? Theme.Menu : Theme.Toolbar))
                g.FillRectangle(b, e.AffectedBounds);
            if (menu)
                return;

            foreach (ToolStripItem item in e.ToolStrip.Items)
            {
                AddressBox box = item as AddressBox;
                if (box == null || !box.Available)
                    continue;
                Rectangle r = box.PillBounds;
                if (box.Focused)
                {
                    Theme.FillRound(g, Color.FromArgb(110, Theme.Accent), RectangleF.Inflate(r, 3f, 3f), 11f);
                    Theme.FillRound(g, Theme.FieldFocused, r, 8f);
                }
                else
                {
                    Theme.FillRound(g, Theme.Field, r, 8f);
                }
            }
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            ToolStrip ts = e.ToolStrip;
            if (ts is ToolStripDropDown)
            {
                using (Pen p = new Pen(Theme.MenuBorder))
                    e.Graphics.DrawRectangle(p, 0, 0, ts.Width - 1, ts.Height - 1);
            }
            else if (ts is StatusStrip)
            {
                using (Pen p = new Pen(Theme.Hairline))
                    e.Graphics.DrawLine(p, 0, 0, ts.Width, 0);
            }
            // main toolbar: no border, the tab bar below it draws the dividing line
        }

        static void DrawButtonState(Graphics g, ToolStripItem item, bool pressed)
        {
            if (!item.Enabled || (!pressed && !item.Selected))
                return;
            Rectangle r = new Rectangle(Point.Empty, item.Size);
            r.Inflate(-1, -1);
            Theme.FillRound(g, pressed ? Theme.ButtonPressed : Theme.ButtonHover, r, 7f);
        }

        protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs e)
        {
            ToolStripButton b = e.Item as ToolStripButton;
            DrawButtonState(e.Graphics, e.Item, b != null && (b.Pressed || b.Checked));
        }

        protected override void OnRenderDropDownButtonBackground(ToolStripItemRenderEventArgs e)
        {
            DrawButtonState(e.Graphics, e.Item, e.Item.Pressed);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            ToolStripItem item = e.Item;
            if (!item.IsOnDropDown)
            {
                DrawButtonState(e.Graphics, item, item.Pressed);
                return;
            }
            if (item.Selected && item.Enabled)
                Theme.FillRound(e.Graphics, Theme.Accent, new Rectangle(4, 1, item.Width - 8, item.Height - 2), 5f);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            ToolStripItem item = e.Item;
            ToolStripMenuItem mi = item as ToolStripMenuItem;
            bool highlighted = item.IsOnDropDown && item.Selected && item.Enabled && mi != null;
            if (!item.Enabled)
                e.TextColor = Theme.IconDisabled;
            else if (highlighted)
                e.TextColor = Color.White;
            else if (mi != null && mi.ShortcutKeyDisplayString != null && e.Text == mi.ShortcutKeyDisplayString)
                e.TextColor = Theme.InkSecondary;
            else if (item.Owner is StatusStrip)
                e.TextColor = Theme.InkSecondary;
            else
                e.TextColor = Theme.Ink;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            ToolStripItem item = e.Item;
            e.ArrowColor = item != null && item.IsOnDropDown && item.Selected && item.Enabled ? Color.White : Theme.InkSecondary;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            ToolStripItem item = e.Item;
            using (Pen p = new Pen(Theme.MenuSeparator))
            {
                if (e.Vertical)
                {
                    int x = item.Width / 2;
                    e.Graphics.DrawLine(p, x, 6, x, item.Height - 6);
                }
                else
                {
                    int y = item.Height / 2;
                    e.Graphics.DrawLine(p, 10, y, item.Width - 10, y);
                }
            }
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }

        protected override void OnRenderStatusStripSizingGrip(ToolStripRenderEventArgs e) { }
    }

    class TabBarEventArgs : EventArgs
    {
        public BrowserTab Page;
        public Point Location;
    }

    // Safari-style tab bar: equal-width rounded tabs, close button on hover, wraps onto more rows
    // when there are many cameras.
    class TabBar : Control
    {
        const int RowHeight = 32, PadX = 8, PadY = 4, MinTabWidth = 130, CloseSize = 18;

        readonly TabGrid tabs;
        readonly ToolTip tip = new ToolTip();
        int hover = -1, pressedClose = -1;
        BrowserTab pressedTab;
        bool hoverClose;
        string tipText;
        int dropIndex = -1; // a dragged tab would be inserted before this tab

        public DragSource Drag;

        public event EventHandler<TabBarEventArgs> CloseRequested;
        public event EventHandler<TabBarEventArgs> MenuRequested;
        public event EventHandler NewTabRequested;

        public TabBar(TabGrid tabs)
        {
            this.tabs = tabs;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            Dock = DockStyle.Top;
            Font = new Font("Segoe UI", 9F);
            Height = DesiredHeight(1);

            tabs.TabsChanged += delegate { SyncHeight(); };
            tabs.ControlAdded += delegate(object s, ControlEventArgs e) { e.Control.TextChanged += OnPageChanged; };
            tabs.ControlRemoved += delegate(object s, ControlEventArgs e) { e.Control.TextChanged -= OnPageChanged; };
            tabs.SelectedIndexChanged += delegate { Invalidate(); };
        }

        static int DesiredHeight(int rows)
        {
            return PadY * 2 + rows * RowHeight;
        }

        void OnPageChanged(object sender, EventArgs e)
        {
            Invalidate();
        }

        public DragItem ItemForDrag(Point p)
        {
            bool onClose;
            int i = HitTest(p, out onClose);
            if (i < 0 || onClose)
                return null;
            DragItem item = new DragItem();
            item.Tab = tabs.TabPages[i];
            item.Name = item.Tab.Text;
            return item;
        }

        // Position between the tabs that is closest to this point (0 .. number of tabs).
        public int InsertIndexAt(Point p)
        {
            int rows;
            List<Rectangle> rs = ComputeRects(out rows);
            int row = Math.Max(0, Math.Min(rows - 1, (p.Y - PadY) / RowHeight));
            int index = 0;
            for (int i = 0; i < rs.Count; i++)
            {
                int r = (rs[i].Y - PadY) / RowHeight;
                if (r < row || (r == row && p.X > rs[i].X + rs[i].Width / 2))
                    index = i + 1;
            }
            return index;
        }

        public void SetDropIndex(int index)
        {
            if (dropIndex == index)
                return;
            dropIndex = index;
            Invalidate();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SyncHeight();
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            SyncHeight();
        }

        void SyncHeight()
        {
            if (IsDisposed)
                return;
            int rows;
            ComputeRects(out rows);
            int h = DesiredHeight(rows);
            if (Height != h)
                Height = h;
            Invalidate();
        }

        List<Rectangle> ComputeRects(out int rows)
        {
            int n = tabs.TabCount;
            List<Rectangle> list = new List<Rectangle>(n);
            int avail = Math.Max(1, Width - PadX * 2);
            int perRow = Math.Max(1, avail / MinTabWidth);
            rows = Math.Max(1, (n + perRow - 1) / perRow);
            int cols = Math.Max(1, Math.Min(n, perRow));
            for (int i = 0; i < n; i++)
            {
                int row = i / perRow, col = i % perRow;
                int x0 = PadX + avail * col / cols;
                int x1 = PadX + avail * (col + 1) / cols;
                list.Add(new Rectangle(x0, PadY + row * RowHeight, x1 - x0, RowHeight));
            }
            return list;
        }

        static Rectangle Body(Rectangle slot)
        {
            return Rectangle.Inflate(slot, -2, -2);
        }

        static Rectangle CloseRect(Rectangle slot)
        {
            Rectangle b = Body(slot);
            return new Rectangle(b.X + 6, b.Y + (b.Height - CloseSize) / 2, CloseSize, CloseSize);
        }

        int HitTest(Point p, out bool onClose)
        {
            onClose = false;
            int rows;
            List<Rectangle> rs = ComputeRects(out rows);
            for (int i = 0; i < rs.Count; i++)
            {
                if (rs[i].Contains(p))
                {
                    onClose = CloseRect(rs[i]).Contains(p);
                    return i;
                }
            }
            return -1;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.TabBar);
            using (Pen line = new Pen(Theme.Hairline))
            {
                g.DrawLine(line, 0, 0, Width, 0);
                g.DrawLine(line, 0, Height - 1, Width, Height - 1);
            }

            int rows;
            List<Rectangle> rs = ComputeRects(out rows);
            int sel = tabs.SelectedIndex;
            TextFormatFlags flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
                | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;

            for (int i = 0; i < rs.Count; i++)
            {
                Rectangle slot = rs[i];
                Rectangle body = Body(slot);
                bool selected = i == sel, hovered = i == hover;

                if (selected)
                {
                    Theme.FillRound(g, Color.FromArgb(22, 0, 0, 0), new RectangleF(body.X, body.Y + 1, body.Width, body.Height), 7f);
                    Theme.FillRound(g, Theme.TabActive, body, 7f);
                    Theme.DrawRound(g, Color.FromArgb(60, 0, 0, 0), new RectangleF(body.X + 0.5f, body.Y + 0.5f, body.Width - 1, body.Height - 1), 7f);
                }
                else if (hovered)
                {
                    Theme.FillRound(g, Theme.TabHover, body, 7f);
                }
                else if (tabs.IsMulti && tabs.CellOf(tabs.TabPages[i]) >= 0)
                {
                    Theme.FillRound(g, Theme.TabOnScreen, body, 7f); // visible in one of the cells
                }

                // thin divider to the next tab in the same row (hidden next to highlighted tabs)
                if (i + 1 < rs.Count && rs[i + 1].Y == slot.Y && !selected && !hovered && i + 1 != sel && i + 1 != hover)
                {
                    using (Pen p = new Pen(Theme.TabSeparator))
                        g.DrawLine(p, slot.Right, slot.Y + 9, slot.Right, slot.Bottom - 9);
                }

                bool showClose = hovered || selected;
                if (showClose)
                {
                    Rectangle c = CloseRect(slot);
                    if (hovered && hoverClose)
                        Theme.FillRound(g, selected ? Theme.ButtonHover : Theme.ButtonPressed, c, 4f);
                    Glyphs.Draw(g, Glyph.Close, c, Theme.InkSecondary, 12f);
                }

                int inset = CloseSize + 10;
                Rectangle text = body.Width > inset * 2 + 24
                    ? Rectangle.FromLTRB(body.X + inset, body.Y, body.Right - inset, body.Bottom)
                    : Rectangle.Inflate(body, -4, 0);
                TextRenderer.DrawText(g, tabs.TabPages[i].Text, Font, text, selected ? Theme.Ink : Theme.InkSecondary, flags);
            }

            if (dropIndex >= 0 && rs.Count > 0)
            {
                Rectangle near = rs[Math.Min(dropIndex, rs.Count - 1)];
                int x = dropIndex < rs.Count ? near.X : near.Right;
                using (SolidBrush b = new SolidBrush(Theme.Accent))
                    g.FillRectangle(b, Math.Max(0, x - 1), near.Y + 2, 3, near.Height - 4);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool onClose;
            int i = HitTest(e.Location, out onClose);
            if (i != hover || onClose != hoverClose)
            {
                hover = i;
                hoverClose = onClose;
                Invalidate();
            }
            string t = null;
            if (i >= 0)
            {
                BrowserTab page = tabs.TabPages[i];
                t = onClose ? "ปิดแท็บ (Ctrl+W)" : (string.IsNullOrEmpty(page.ToolTipText) ? page.Text : page.ToolTipText);
            }
            if (t != tipText)
            {
                tipText = t;
                tip.SetToolTip(this, t);
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover != -1)
            {
                hover = -1;
                hoverClose = false;
                Invalidate();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            pressedClose = -1;
            pressedTab = null;
            if (e.Button != MouseButtons.Left)
                return;
            bool onClose;
            int i = HitTest(e.Location, out onClose);
            if (i < 0)
                return;
            if (onClose)
                pressedClose = i;
            else
                pressedTab = tabs.TabPages[i]; // selected on release, so a tab can be dragged without switching to it
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            bool onClose;
            int i = HitTest(e.Location, out onClose);
            int pressed = pressedClose;
            pressedClose = -1;
            if (i < 0 || (Drag != null && Drag.WasDrag))
                return;
            TabBarEventArgs args = new TabBarEventArgs();
            args.Page = tabs.TabPages[i];
            args.Location = e.Location;
            if ((e.Button == MouseButtons.Left && onClose && pressed == i) || e.Button == MouseButtons.Middle)
            {
                hover = -1;
                if (CloseRequested != null)
                    CloseRequested(this, args);
            }
            else if (e.Button == MouseButtons.Left && args.Page == pressedTab)
            {
                tabs.SelectedTab = args.Page;
            }
            else if (e.Button == MouseButtons.Right)
            {
                if (MenuRequested != null)
                    MenuRequested(this, args);
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            bool onClose;
            if (e.Button == MouseButtons.Left && HitTest(e.Location, out onClose) < 0 && NewTabRequested != null)
                NewTabRequested(this, EventArgs.Empty);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                tip.Dispose();
            base.Dispose(disposing);
        }
    }
}
