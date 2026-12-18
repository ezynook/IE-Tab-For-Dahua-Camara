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

        // Favorite name of the camera shown in this tab, or null.
        internal static string NameFor(Uri u)
        {
            string key = DeviceKey(u);
            if (key.Length == 0)
                return null;
            foreach (KeyValuePair<string, string> fav in Load())
            {
                if (DeviceKey(fav.Value) == key)
                    return fav.Key;
            }
            return null;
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
    }

    // Windows and tabs that were open when the program closed, reopened on the next start.
    // session.txt: a "[window] x,y,width,height,maximized" line, then one URL per line, per window.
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
                    lines.Add("[window] " + b.X + "," + b.Y + "," + b.Width + "," + b.Height + "," + (w.Maximized ? "1" : "0"));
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
            MainForm f = new MainForm(urls, pendingUrl);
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

    class BrowserTab : TabPage
    {
        public readonly ExtendedWebBrowser Browser;

        public BrowserTab()
        {
            Text = "แท็บใหม่";
            Browser = new ExtendedWebBrowser();
            Browser.Dock = DockStyle.Fill;
            // Note: ScriptErrorsSuppressed is left off on purpose - it would also hide the
            // camera login prompt and the ActiveX install/security prompts.
            Controls.Add(Browser);
        }

        // Last address this program asked the tab to open. Browser.Url only changes once the page
        // starts loading, so this is what tells a tab that is still connecting to a camera from an empty one.
        public string RequestedUrl;

        public bool IsBlank
        {
            get
            {
                Uri u = Browser.Url;
                return (u == null || u.ToString() == "about:blank")
                    && (string.IsNullOrEmpty(RequestedUrl) || RequestedUrl == "about:blank");
            }
        }

        // Address shown in the tab, or the one it is still loading.
        public Uri EffectiveUrl
        {
            get
            {
                Uri u = Browser.Url;
                if (u != null && u.ToString() != "about:blank")
                    return u;
                Uri r;
                return !string.IsNullOrEmpty(RequestedUrl) && Uri.TryCreate(RequestedUrl, UriKind.Absolute, out r) ? r : u;
            }
        }
    }

    // ------------------------------------------------------------------------------------------
    // Main window
    // ------------------------------------------------------------------------------------------
    class MainForm : Form
    {
        readonly List<string> initialUrls;
        readonly string pendingUrl;

        readonly ToolStrip toolStrip;
        readonly ToolStripButton btnBack, btnForward, btnRefresh, btnHome, btnNewTab;
        readonly AddressBox txtAddress;
        readonly ToolStripDropDownButton ddFavorites, ddMenu;
        readonly TabControl tabs;
        readonly TabBar tabBar;
        readonly StatusStrip statusStrip;
        readonly ToolStripStatusLabel lblStatus;
        readonly ContextMenuStrip tabMenu;
        BrowserTab tabMenuTarget;

        bool fullScreen;
        FormWindowState stateBeforeFullScreen;

        // initialUrls: tabs to open (empty = one blank tab). pendingUrl: opened/selected after them.
        public MainForm(List<string> initialUrls, string pendingUrl)
        {
            this.initialUrls = initialUrls ?? new List<string>();
            this.pendingUrl = pendingUrl ?? "";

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
            BuildMainMenu();

            toolStrip = new ToolStrip();
            toolStrip.Renderer = Theme.Renderer;
            toolStrip.GripStyle = ToolStripGripStyle.Hidden;
            toolStrip.Padding = new Padding(8, 6, 8, 6);
            toolStrip.CanOverflow = false;
            toolStrip.Items.AddRange(new ToolStripItem[] {
                btnBack, btnForward, btnHome, txtAddress, btnRefresh, ddFavorites, btnNewTab, ddMenu });

            tabs = new TablessTabControl();
            tabs.Dock = DockStyle.Fill;
            tabs.SelectedIndexChanged += delegate { UpdateChrome(); };

            // Safari-style tab bar; wraps onto more rows when many cameras are open.
            tabBar = new TabBar(tabs);
            tabBar.CloseRequested += delegate(object s, TabBarEventArgs e) { CloseTab(e.Page as BrowserTab); };
            tabBar.MenuRequested += delegate(object s, TabBarEventArgs e)
            {
                tabMenuTarget = e.Page as BrowserTab;
                tabMenu.Show(tabBar, e.Location);
            };
            tabBar.NewTabRequested += delegate { NewBlankTab(); };

            tabMenu = new ContextMenuStrip();
            tabMenu.Renderer = Theme.Renderer;
            tabMenu.Items.Add("โหลดใหม่", null, delegate { if (tabMenuTarget != null) tabMenuTarget.Browser.Refresh(); });
            tabMenu.Items.Add("ทำสำเนาแท็บ", null, delegate
            {
                if (tabMenuTarget != null && tabMenuTarget.Browser.Url != null)
                    NewTab(tabMenuTarget.Browser.Url.ToString(), true);
            });
            tabMenu.Items.Add("โหลดใหม่ทุกแท็บ", null, delegate { RefreshAllTabs(); });
            tabMenu.Items.Add("ย้ายไปหน้าต่างใหม่ (ต้องล็อกอินกล้องใหม่)", null, delegate { MoveToNewWindow(tabMenuTarget); });
            tabMenu.Items.Add(new ToolStripSeparator());
            tabMenu.Items.Add("ปิดแท็บ", null, delegate { if (tabMenuTarget != null) CloseTab(tabMenuTarget); });
            tabMenu.Items.Add("ปิดแท็บอื่นทั้งหมด", null, delegate { if (tabMenuTarget != null) CloseOtherTabs(tabMenuTarget); });

            statusStrip = new StatusStrip();
            statusStrip.Renderer = Theme.Renderer;
            statusStrip.SizingGrip = false;
            statusStrip.Padding = new Padding(8, 0, 8, 0);
            lblStatus = new ToolStripStatusLabel();
            lblStatus.Spring = true;
            lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            statusStrip.Items.Add(lblStatus);

            // Fill control first, docked bars after it (the last one added ends up outermost).
            Controls.Add(tabs);
            Controls.Add(tabBar);
            Controls.Add(toolStrip);
            Controls.Add(statusStrip);
        }

        void BuildMainMenu()
        {
            ToolStripItemCollection m = ddMenu.DropDownItems;
            m.Clear();
            m.Add(MenuItem("แท็บใหม่", "Ctrl+T", delegate { NewBlankTab(); }));
            m.Add(MenuItem("ปิดแท็บ", "Ctrl+W", delegate { if (CurrentTab != null) CloseTab(CurrentTab); }));
            m.Add(MenuItem("โหลดใหม่ทุกแท็บ", "Ctrl+Shift+R", delegate { RefreshAllTabs(); }));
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
            foreach (string url in initialUrls)
                NewTab(url, true); // select each once so its browser is created and starts loading
            if (pendingUrl.Length > 0)
                OpenOrSwitch(pendingUrl);
            else if (tabs.TabCount > 0)
                tabs.SelectedIndex = 0;
            LayoutAddressBox();
            if (tabs.TabCount == 0)
                NewBlankTab();
        }

        // This window as it should be saved in the session file (camera tabs only).
        internal SavedWindow ToSavedWindow()
        {
            SavedWindow w = new SavedWindow();
            foreach (TabPage page in tabs.TabPages)
            {
                BrowserTab tab = page as BrowserTab;
                if (tab != null && !tab.IsBlank && Favorites.DeviceKey(tab.EffectiveUrl).Length > 0)
                    w.Urls.Add(tab.EffectiveUrl.ToString());
            }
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
            get { return tabs.SelectedTab as BrowserTab; }
        }

        BrowserTab NewTab(string url, bool select)
        {
            BrowserTab tab = new BrowserTab();
            ExtendedWebBrowser wb = tab.Browser;

            wb.DocumentTitleChanged += delegate { UpdateTabTitle(tab); };
            wb.Navigated += delegate { UpdateTabTitle(tab); if (tab == CurrentTab) UpdateChrome(); };
            wb.StatusTextChanged += delegate { if (tab == CurrentTab) lblStatus.Text = SafeStatus(wb); };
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
                BeginInvoke(new Action(delegate { NewTab(target, true); }));
            };
            wb.WindowClosingRequested += delegate
            {
                BeginInvoke(new Action(delegate { CloseTab(tab); }));
            };

            tabs.TabPages.Add(tab);
            if (select)
                tabs.SelectedTab = tab;
            Navigate(tab, string.IsNullOrEmpty(url) ? "about:blank" : url);
            UpdateChrome();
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
            int index = tabs.TabPages.IndexOf(tab);
            tabs.TabPages.Remove(tab);
            try { tab.Browser.Dispose(); }
            catch (Exception) { }
            tab.Dispose();

            if (tabs.TabPages.Count == 0)
            {
                Close();
                return;
            }
            tabs.SelectedIndex = Math.Min(index, tabs.TabPages.Count - 1);
            UpdateChrome();
        }

        void CloseOtherTabs(BrowserTab keep)
        {
            List<BrowserTab> others = new List<BrowserTab>();
            foreach (TabPage page in tabs.TabPages)
            {
                BrowserTab tab = page as BrowserTab;
                if (tab != null && tab != keep)
                    others.Add(tab);
            }
            foreach (BrowserTab tab in others)
                CloseTab(tab);
        }

        void RefreshAllTabs()
        {
            foreach (TabPage page in tabs.TabPages)
            {
                BrowserTab tab = page as BrowserTab;
                if (tab != null && !tab.IsBlank)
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
            foreach (TabPage page in tabs.TabPages)
            {
                BrowserTab tab = page as BrowserTab;
                if (tab != null && Favorites.DeviceKey(tab.EffectiveUrl) == key)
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
                    cur = NewTab(url, true);
                if (first == null)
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
            string title = SafeTitle(tab.Browser);
            Uri u = tab.Browser.Url;
            bool isWeb = Favorites.DeviceKey(u).Length > 0;
            string label = isWeb ? Favorites.NameFor(u) : null;
            if (string.IsNullOrEmpty(label))
                label = isWeb ? (u.IsDefaultPort ? u.Host : u.Host + ":" + u.Port) : (title.Length > 0 ? title : "แท็บใหม่");
            tab.ToolTipText = isWeb ? label + "\r\n" + title + "\r\n" + u : label;
            tab.Text = label.Length > 28 ? label.Substring(0, 27) + "\u2026" : label;
            if (tab == CurrentTab)
                Text = label + " - " + Program.AppName;
        }

        void UpdateChrome()
        {
            BrowserTab tab = CurrentTab;
            if (tab == null)
            {
                Text = Program.AppName;
                return;
            }
            if (!txtAddress.Focused)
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

    enum Glyph { Back, Forward, Reload, Home, Plus, Star, Menu, Close }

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

    // TabControl without its own tab headers: it still owns the pages and the selection,
    // the TabBar below draws the tabs.
    class TablessTabControl : TabControl
    {
        const int TCM_ADJUSTRECT = 0x1328;

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == TCM_ADJUSTRECT && !DesignMode)
            {
                m.Result = (IntPtr)1; // page area = whole control
                return;
            }
            base.WndProc(ref m);
        }
    }

    class TabBarEventArgs : EventArgs
    {
        public TabPage Page;
        public Point Location;
    }

    // Safari-style tab bar: equal-width rounded tabs, close button on hover, wraps onto more rows
    // when there are many cameras.
    class TabBar : Control
    {
        const int RowHeight = 32, PadX = 8, PadY = 4, MinTabWidth = 130, CloseSize = 18;

        readonly TabControl tabs;
        readonly ToolTip tip = new ToolTip();
        int hover = -1, pressedClose = -1;
        bool hoverClose;
        string tipText;

        public event EventHandler<TabBarEventArgs> CloseRequested;
        public event EventHandler<TabBarEventArgs> MenuRequested;
        public event EventHandler NewTabRequested;

        public TabBar(TabControl tabs)
        {
            this.tabs = tabs;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            Dock = DockStyle.Top;
            Font = new Font("Segoe UI", 9F);
            Height = DesiredHeight(1);

            // The page collection is only up to date after these events, so the layout is redone later.
            tabs.ControlAdded += delegate(object s, ControlEventArgs e) { e.Control.TextChanged += OnPageChanged; QueueSync(); };
            tabs.ControlRemoved += delegate(object s, ControlEventArgs e) { e.Control.TextChanged -= OnPageChanged; QueueSync(); };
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

        void QueueSync()
        {
            if (IsHandleCreated)
                BeginInvoke(new Action(SyncHeight));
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
                TabPage page = tabs.TabPages[i];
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
            if (e.Button != MouseButtons.Left)
                return;
            bool onClose;
            int i = HitTest(e.Location, out onClose);
            if (i < 0)
                return;
            if (onClose)
                pressedClose = i;
            else if (tabs.SelectedIndex != i)
                tabs.SelectedIndex = i;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            bool onClose;
            int i = HitTest(e.Location, out onClose);
            int pressed = pressedClose;
            pressedClose = -1;
            if (i < 0)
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
