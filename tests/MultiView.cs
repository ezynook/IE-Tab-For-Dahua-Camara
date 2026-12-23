// Compile alongside app/IEViewer.cs with /main:IEViewer.MultiView.
// Run with an isolated, empty application data directory (see tests/run.sh).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace IEViewer
{
    // Replace only the IE/ActiveX boundary. The real WinForms tabs, layout and menus run under Mono.
    public class CameraDocument
    {
        public readonly List<string> Targets = new List<string>();
        public string Result = "requested";
        public int Verifications;
        public object InvokeScript(string method, object[] args)
        {
            string script = (string)args[0];
            if (method != "eval" || !script.Contains("querySelectorAll")) throw new Exception("Invalid script");
            if (script.EndsWith(",true)"))
            {
                Verifications++;
                return "matched";
            }
            Targets.Add(script.EndsWith("(true)") ? "sub" : "main");
            return Result;
        }
    }

    public class WebBrowser : Control
    {
        public static readonly List<string> Requests = new List<string>();
        public static int UrlReads;
        Uri url;
        public Uri Url { get { UrlReads++; return url; } }
        public string DocumentTitle = "WEB SERVICE", StatusText = "";
        public bool CanGoBack, CanGoForward;
        protected object ActiveXInstance { get { return null; } }
        protected virtual void CreateSink() {}
        protected virtual void DetachSink() {}
        public CameraDocument Document = new CameraDocument();
        public event EventHandler<WebBrowserDocumentCompletedEventArgs> DocumentCompleted;
        public void Complete()
        {
            if (DocumentCompleted != null) DocumentCompleted(this, new WebBrowserDocumentCompletedEventArgs(url));
        }
        public event EventHandler Navigated, DocumentTitleChanged;
        public event EventHandler StatusTextChanged;
        public void SetStatus(string text)
        {
            StatusText = text;
            StatusTextChanged(this, EventArgs.Empty);
        }
        public event EventHandler CanGoBackChanged { add {} remove {} }
        public event EventHandler CanGoForwardChanged { add {} remove {} }
        public void GoBack() {}
        public void GoForward() {}
        public void Navigate(string address)
        {
            url = new Uri(address);
            Requests.Add(url.Host);
            Navigated(this, EventArgs.Empty);
            Complete();
        }
        public void ChangeTitle() { DocumentTitleChanged(this, EventArgs.Empty); }
        public override void Refresh() { if (url != null) Navigate(url.AbsoluteUri); }
    }

    class MultiView
    {
        static int failures;
        static void Check(string scenario, object actual, object expected)
        {
            bool ok = object.Equals(actual, expected);
            Console.WriteLine("{0} {1}: {2} (expected {3})", ok ? "PASS" : "FAIL", scenario, actual, expected);
            if (!ok) failures++;
        }

        static string Loaded()
        {
            return string.Join(",", WebBrowser.Requests.OrderBy(x => x));
        }

        static void Invoke(MainForm form, string name, params object[] args)
        {
            typeof(MainForm).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance).Invoke(form, args);
        }

        static void Pump(int milliseconds)
        {
            var start = System.Diagnostics.Stopwatch.StartNew();
            while (start.ElapsedMilliseconds < milliseconds)
            {
                Application.DoEvents();
                System.Threading.Thread.Sleep(10);
            }
        }

        [STAThread]
        static int Main()
        {
            if (File.Exists(Favorites.FilePath)) throw new Exception("Use an empty test profile");
            var saved = new SavedWindow { Layout = "2x2", Cells = new List<int> { 7, 1, 3, 5 } };
            for (int i = 1; i <= 9; i++) saved.Urls.Add("http://cam" + i + "/");
            File.WriteAllLines(Favorites.FilePath, saved.Urls.ToArray());
            using (var form = new MainForm(saved.Urls, "", saved))
            {
                form.Show();
                var grid = form.Controls.OfType<TabGrid>().Single();
                Check("restore only the four assigned cameras", Loaded(), "cam2,cam4,cam6,cam8");
                Check("save pending tabs", form.ToSavedWindow().Urls.Count, 9);
                Check("keep cell order", string.Join(",", form.ToSavedWindow().Cells), "7,1,3,5");
                WebBrowser.Requests.Clear();
                Invoke(form, "RefreshAllTabs");
                Check("bulk refresh skips pending pages", Loaded(), "cam2,cam4,cam6,cam8");
                WebBrowser.Requests.Clear();
                WebBrowser.UrlReads = 0;
                foreach (var tab in grid.SnapshotCells()) tab.Browser.ChangeTitle();
                Check("title updates avoid scanning every camera", WebBrowser.UrlReads <= 4, true);
                var bar = form.Controls.OfType<StatusStrip>().Single();
                var status = bar.Items[0];
                int changes = 0;
                status.TextChanged += delegate { changes++; };
                for (int i = 0; i < 100; i++) grid.SelectedTab.Browser.SetStatus("frame " + i);
                grid.TabPages[1].Browser.SetStatus("other camera");
                var wait = System.Diagnostics.Stopwatch.StartNew();
                while (status.Text != "frame 99" && wait.ElapsedMilliseconds < 1500)
                {
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(10);
                }
                Check("coalesce a burst of live status events", changes, 1);
                Check("show latest active status", status.Text, "frame 99");
                form.OpenOrSwitch(saved.Urls[0]);
                Check("first activation loads one pending tab", Loaded(), "cam1");
                Check("no duplicate tab", grid.TabCount, 9);
                grid.SelectedIndex = 7;
                grid.SelectedIndex = 0;
                Check("keep established connections", Loaded(), "cam1");
                WebBrowser.Requests.Clear();
                grid.SetLayout(ViewLayout.Grid(3,3), true);
                Check("expand loads only remaining cameras", Loaded(), "cam3,cam5,cam7,cam9");
                grid.SetLayout(ViewLayout.Grid(2,2), true);
                Check("report five loaded cameras outside grid", bar.Items[bar.Items.Count - 1].Text.Contains("(5)"), true);
                var hidden = grid.TabPages[8].Browser;
                WebBrowser.Requests.Clear();
                Invoke(form, "SuspendHiddenTabs");
                Check("release hidden page", hidden.IsDisposed, true);
                Check("keep four running", grid.TabPages.Count(t => t.Browser != null), 4);
                Check("suspend without reload", Loaded(), "");
                Check("save suspended tabs", form.ToSavedWindow().Urls.Count, 9);
                Check("hidden count cleared after suspension", bar.Items[bar.Items.Count - 1].Text.Contains("(5)"), false);
                grid.SelectedIndex = 8;
                Check("resume only selected camera", Loaded(), "cam9");
                grid.ToggleMaximize(grid.SelectedTab);
                Invoke(form, "SuspendHiddenTabs");
                Check("maximize preserves other grid cells", grid.SnapshotCells().Count(t => t.Browser != null), 4);
                grid.ToggleMaximize(grid.SelectedTab);
                Check("restore without reloading grid", Loaded(), "cam9");
            }
            WebBrowser.Requests.Clear();
            using (var form = new MainForm(saved.Urls, "http://cam9/", saved))
            {
                form.Show();
                Check("launch URL replaces a cell before any loads", Loaded(), "cam2,cam4,cam6,cam9");
            }
            WebBrowser.Requests.Clear();
            using (var form = new MainForm(saved.Urls, "", null))
            {
                form.Show();
                Check("legacy session starts one camera", Loaded(), "cam1");
                var grid = form.Controls.OfType<TabGrid>().Single();
                grid.SetLayout(ViewLayout.Grid(2, 2), true);
                WebBrowser.Requests.Clear();
                Invoke(form, "CloseOtherTabs", grid.SelectedTab);
                Check("close others without loading discarded tabs", Loaded(), "");
            }
            WebBrowser.Requests.Clear();
            using (var form = new MainForm(saved.Urls, "", saved))
            {
                form.Show();
                var grid = form.Controls.OfType<TabGrid>().Single();
                var zoom = grid.SelectedTab;
                var other = grid.TabPages[1];
                var doc = zoom.Browser.Document;
                other.Browser.Document.Result = "waiting";
                Pump(550);
                Check("sub on restore in grid", string.Join(",", doc.Targets), "sub");
                other.Browser.Document.Result = "matched";
                Pump(1100);
                Check("retry after delayed Live UI", other.Browser.Document.Targets.Count >= 2, true);
                Check("no repeat click after stream request", doc.Targets.Count, 1);
                Check("verify switch without clicking again", doc.Verifications, 1);
                grid.ToggleMaximize(zoom);
                Pump(550);
                Check("maximize changes selected camera", string.Join(",", doc.Targets), "sub,main");
                Check("other cells never promoted", other.Browser.Document.Targets.Contains("main"), false);
                grid.ToggleMaximize(zoom);
                Pump(550);
                Check("unzoom returns to sub", string.Join(",", doc.Targets), "sub,main,sub");
                grid.SetLayout(ViewLayout.Grid(1,1), true);
                Pump(550);
                Check("single cell returns to main", doc.Targets.LastOrDefault(), "main");
                grid.SetLayout(ViewLayout.Grid(2,2), true);
                grid.ToggleMaximize(zoom);
                Pump(550);
                Check("cancel stale switch on quick resize", doc.Targets.LastOrDefault(), "main");
                var menu = form.Controls.OfType<ToolStrip>().Where(t => !(t is StatusStrip)).Single()
                    .Items.OfType<ToolStripDropDownButton>().Last();
                var auto = menu.DropDownItems.OfType<ToolStripMenuItem>().FirstOrDefault(i => i.CheckOnClick);
                Check("stream menu enabled by default", auto != null && auto.Checked, true);
                if (auto != null)
                {
                    auto.PerformClick();
                    int before = doc.Targets.Count;
                    grid.ToggleMaximize(zoom);
                    Pump(550);
                    Check("manual mode leaves cameras alone", doc.Targets.Count, before);
                    Session.Save(new List<SavedWindow> { form.ToSavedWindow() });
                    var state = Session.Load().Single();
                    using (var restored = new MainForm(state.Urls, "", state))
                    {
                        restored.Show();
                        Pump(550);
                        var first = restored.Controls.OfType<TabGrid>().Single().SelectedTab;
                        Check("manual mode survives restart", first.Browser.Document.Targets.Count, 0);
                    }
                    auto.PerformClick();
                    Pump(550);
                    Check("reenable syncs current layout", doc.Targets.LastOrDefault(), "sub");
                }
            }
            using (var form = new MainForm(saved.Urls, "", saved))
            {
                form.Show();
                var grid = form.Controls.OfType<TabGrid>().Single();
                var browser = grid.SelectedTab.Browser;
                browser.Document.Result = "unknown";
                for (int i = 0; i < 40; i++) Invoke(form, "ApplyStreams");
                Check("bounded checks for unknown controls", browser.Document.Targets.Count, 5);
                var bar = form.Controls.OfType<StatusStrip>().Single();
                Check("show manual fallback", bar.Items[bar.Items.Count - 1].Text.Contains("เลือกเอง"), true);
                browser.Document.Result = "matched";
                Message enter = Message.Create(browser.Handle, 0x100, (IntPtr)13, IntPtr.Zero);
                form.PreFilterMessage(ref enter);
                Pump(550);
                Check("try again after AJAX login", browser.Document.Targets.Count, 6);
                browser.DocumentTitle = "Other site";
                browser.Complete();
                Pump(550);
                Check("skip other websites", browser.Document.Targets.Count, 6);
            }
            using (var form = WindowManager.Open(null, new SavedWindow { Layout = "2x2" }, null, ""))
            {
                WebBrowser.Requests.Clear();
                Invoke(form, "OpenAllFavorites");
                Check("open all starts only four cameras", Loaded(), "cam1,cam2,cam3,cam4");
                Check("open all keeps nine tabs", form.ToSavedWindow().Urls.Count, 9);
                File.AppendAllText(Favorites.FilePath, "http://cam10/\n");
                WebBrowser.Requests.Clear();
                Invoke(form, "OpenAllFavorites");
                Check("full grid queues new cameras without displacing a running one", Loaded(), "");
                Check("keep new deferred favorite", form.ToSavedWindow().Urls.Count, 10);
            }
            return failures;
        }
    }
}
