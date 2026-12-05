// Weshonator 3000 – the app's own window: the page (app.html) inside WebView2 (the Edge engine that ships with Windows),
// with the game drawn natively on top of it by the emulator process (a child window it parents to this one).
// The WebView2 libraries are packed into the .exe and loaded from memory; without the WebView2 runtime the app falls
// back to an Edge / Chrome app window like before.
// Built with app_launcher.cs (C# 5, .NET Framework 4).
using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

// loads the packed WebView2 libraries (kept apart from AppForm so nothing touches them before the resolver is in place)
static class Embedded
{
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr LoadLibrary(string path);
    static bool installed;

    public static void Install()
    {
        if (installed) return;
        installed = true;
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
        {
            string name = new AssemblyName(e.Name).Name;
            string res = name == "Microsoft.Web.WebView2.Core" ? "wv2.core.dll" : name == "Microsoft.Web.WebView2.WinForms" ? "wv2.winforms.dll" : null;
            if (res == null) return null;
            using (Stream st = Assembly.GetExecutingAssembly().GetManifestResourceStream(res))
            {
                if (st == null) return null;
                byte[] b = new byte[st.Length];
                st.Read(b, 0, b.Length);
                return Assembly.Load(b);
            }
        };
    }

    // the native loader has to be a file: <Weshonator>\webview2\<size>\WebView2Loader.dll, loaded once by full path
    static bool loaderLoaded;
    public static void LoadLoader()
    {
        if (loaderLoaded) return;
        using (Stream st = Assembly.GetExecutingAssembly().GetManifestResourceStream("wv2.loader.dll"))
        {
            if (st == null) throw new FileNotFoundException("WebView2Loader isn't packed into this build");
            byte[] b = new byte[st.Length];
            st.Read(b, 0, b.Length);
            string dir = Path.Combine(Paths.Home, "webview2", b.Length.ToString());
            string f = Path.Combine(dir, "WebView2Loader.dll");
            Directory.CreateDirectory(dir);
            if (!File.Exists(f) || new FileInfo(f).Length != b.Length) File.WriteAllBytes(f, b);
            if (LoadLibrary(f) == IntPtr.Zero) throw new InvalidOperationException("couldn't load WebView2Loader (" + Marshal.GetLastWin32Error() + ")");
        }
        loaderLoaded = true;
    }
}

// the tray's side: one window, opened / brought to the front from the tray menu, a second start, or the page
static class AppHost
{
    static Control invoker;
    static AppForm form;
    public static bool Broken;                       // WebView2 failed once: use the browser window for the rest of this run

    public static void Init() { invoker = new Control(); invoker.CreateControl(); }   // on the tray's UI thread
    public static bool WindowOpen { get { AppForm f = form; return f != null && !f.IsDisposed; } }         // friends see me online while it is

    public static void OnUi(Action a)
    {
        if (invoker == null || !invoker.IsHandleCreated) return;
        if (invoker.InvokeRequired) invoker.BeginInvoke(a); else a();
    }

    // false: no WebView2 here – the caller opens the browser window instead
    public static bool Open(string url)
    {
        if (Broken || invoker == null) return false;
        if (invoker.InvokeRequired) { invoker.BeginInvoke(new Action(() => { if (!Open(url)) Window.OpenBrowser(url); })); return true; }
        try
        {
            if (form != null && !form.IsDisposed) { form.Bring(); return true; }
            if (!AppForm.RuntimeThere()) { Log.Write("WebView2 runtime not found – using the browser window"); Broken = true; return false; }
            form = new AppForm(url);
            form.FormClosed += delegate { form = null; };
            form.Show();
            return true;
        }
        catch (Exception e) { Log.Write("own window failed: " + e); Broken = true; return false; }
    }
}

class AppForm : Form
{
    [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
    readonly WebView2 web;
    int barColor = 0x29211C;                                    // COLORREF (0x00BBGGRR) of the title bar; the page sends its theme's

    // Windows 11: the title bar in the page's colours (dark mode for the buttons, caption + text colour)
    void PaintBar()
    {
        try
        {
            int dark = 1, text = 0xF1EEEC;
            DwmSetWindowAttribute(Handle, 20, ref dark, 4);
            DwmSetWindowAttribute(Handle, 35, ref barColor, 4);
            DwmSetWindowAttribute(Handle, 36, ref text, 4);
        }
        catch { }
    }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); PaintBar(); }
    readonly string url;
    FormWindowState beforeFull; FormBorderStyle borderBeforeFull; bool full;
    bool borderless; Rectangle beforeBorderless; bool maxBeforeBorderless;

    public static bool RuntimeThere()
    {
        Embedded.LoadLoader();
        return RuntimeVersion() != null;
    }
    static string RuntimeVersion()
    {
        try { return CoreWebView2Environment.GetAvailableBrowserVersionString(); } catch { return null; }
    }

    public AppForm(string url)
    {
        this.url = url;
        Text = Program.Name;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        BackColor = Color.FromArgb(16, 16, 18);
        StartPosition = FormStartPosition.Manual;
        Rectangle wa = Screen.PrimaryScreen.WorkingArea;
        float k = Program.DpiScale();
        Size sz = new Size(Math.Min((int)(1320 * k), wa.Width - 40), Math.Min((int)(900 * k), wa.Height - 40));
        Bounds = new Rectangle(wa.X + (wa.Width - sz.Width) / 2, wa.Y + (wa.Height - sz.Height) / 2, sz.Width, sz.Height);
        bool max = false;
        try
        {   // where it was last time
            string[] p = File.ReadAllText(PlaceFile).Split(' ');
            Rectangle r = new Rectangle(int.Parse(p[0]), int.Parse(p[1]), int.Parse(p[2]), int.Parse(p[3]));
            if (r.Width >= 400 && r.Height >= 300 && Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(new Rectangle(r.X + 40, r.Y + 10, r.Width - 80, 40))))
                Bounds = r;
            max = p.Skip(4).Contains("max");
            borderless = p.Skip(4).Contains("borderless");
        }
        catch { }
        if (max) WindowState = FormWindowState.Maximized;
        MinimumSize = new Size(640, 420);
        web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = BackColor };
        Controls.Add(web);
        Load += delegate { if (borderless) { borderless = false; Borderless(true); } Start(); };
        Activated += delegate { if (web.CoreWebView2 != null) web.Focus(); };
    }

    static string PlaceFile { get { return Path.Combine(Paths.Home, "window.txt"); } }

    public void Bring()
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Show(); Activate(); SetForegroundWindow(Handle);
    }

    async void Start()
    {
        try
        {
            string udf = Path.Combine(Paths.Home, "webview");
            MoveStorage(udf);
            CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, udf, null);
            await web.EnsureCoreWebView2Async(env);
            CoreWebView2 cw = web.CoreWebView2;
            cw.Settings.IsStatusBarEnabled = false;
            cw.Settings.IsPasswordAutosaveEnabled = false;
            cw.Settings.IsGeneralAutofillEnabled = false;
            // the page tells the game which window to draw into
            await cw.AddScriptToExecuteOnDocumentCreatedAsync("window.weshHost = " + Handle.ToInt64() + ";");
            cw.NewWindowRequested += (s, e) => { e.Handled = true; External(e.Uri); };
            cw.NavigationStarting += (s, e) =>
            {   // links to websites open in the normal browser, the app stays the app
                if (e.Uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase) || e.Uri.StartsWith("about:") || e.Uri.StartsWith("data:")) return;
                e.Cancel = true; External(e.Uri);
            };
            cw.DocumentTitleChanged += delegate { Text = string.IsNullOrEmpty(cw.DocumentTitle) || cw.DocumentTitle.StartsWith("file:") ? Program.Name : cw.DocumentTitle; };
            cw.ContainsFullScreenElementChanged += delegate { Full(cw.ContainsFullScreenElement); };
            cw.WebMessageReceived += (s, e) =>
            {   // "titlebar:#rrggbb" when the theme changes; "window:…" for the borderless mode and its own buttons
                string m = null;
                try { m = e.TryGetWebMessageAsString(); } catch { }
                if (m == "window:borderless:1" || m == "window:borderless:0") { Borderless(m.EndsWith("1")); return; }
                if (m == "window:borderless:toggle") { Borderless(!borderless); return; }
                if (m == "window:min") { WindowState = FormWindowState.Minimized; return; }
                if (m == "window:close") { Close(); return; }
                if (m == "window:state") { Tell(); return; }
                if (m == null || !m.StartsWith("titlebar:#") || m.Length != 16) return;
                int rgb;
                if (!int.TryParse(m.Substring(10), System.Globalization.NumberStyles.HexNumber, null, out rgb)) return;
                barColor = ((rgb & 0xFF) << 16) | (rgb & 0xFF00) | ((rgb >> 16) & 0xFF);
                PaintBar();
            };
            cw.ProcessFailed += (s, e) => Log.Write("page process failed: " + e.ProcessFailedKind);
            cw.Navigate(url);
            Log.Write("own window: WebView2 " + env.BrowserVersionString);
        }
        catch (Exception e)
        {
            Log.Write("WebView2 failed – using the browser window: " + e);
            AppHost.Broken = true;
            Close();
            Window.OpenBrowser(url);
        }
    }

    static void External(string uri)
    {
        if (uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true }); } catch { }
    }

    // borderless window: no frame and no title bar, filling the monitor's work area – a window, not full screen: the taskbar
    // stays (an auto-hidden one still pops up on the mouse, so the window keeps 1 px free at the bottom: a window covering
    // the whole monitor counts as full screen for Windows and the taskbar wouldn't come up). Kept for next time. The page
    // shows its own – and ✕ then (and F11 switches).
    void Borderless(bool on)
    {
        if (on == borderless) { Tell(); return; }
        borderless = on;
        if (!full)
        {
            if (on)
            {
                maxBeforeBorderless = WindowState == FormWindowState.Maximized;
                beforeBorderless = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                Screen sc = Screen.FromControl(this);
                Rectangle scr = sc.WorkingArea;
                if (scr == sc.Bounds) scr.Height -= 1;
                WindowState = FormWindowState.Normal;
                FormBorderStyle = FormBorderStyle.None;
                Bounds = scr;
            }
            else
            {
                FormBorderStyle = FormBorderStyle.Sizable;
                if (beforeBorderless.Width >= 400) Bounds = beforeBorderless;
                else { Rectangle wa = Screen.FromControl(this).WorkingArea; Bounds = new Rectangle(wa.X + 40, wa.Y + 40, wa.Width - 80, wa.Height - 80); }
                if (maxBeforeBorderless) WindowState = FormWindowState.Maximized;
                PaintBar();
            }
        }
        else borderBeforeFull = on ? FormBorderStyle.None : FormBorderStyle.Sizable;
        Tell();
    }
    void Tell()
    {
        try { if (web.CoreWebView2 != null) web.CoreWebView2.PostWebMessageAsString("window:borderless:" + (borderless ? 1 : 0)); } catch { }
    }

    // the page's full screen (⛶): the window goes borderless over the whole screen
    void Full(bool on)
    {
        if (on == full) return;
        full = on;
        if (on)
        {
            beforeFull = WindowState; borderBeforeFull = FormBorderStyle;
            FormBorderStyle = FormBorderStyle.None;
            if (WindowState == FormWindowState.Maximized) WindowState = FormWindowState.Normal;
            WindowState = FormWindowState.Maximized;
        }
        else
        {
            FormBorderStyle = borderBeforeFull;
            WindowState = FormWindowState.Normal;
            if (beforeFull == FormWindowState.Maximized) WindowState = FormWindowState.Maximized;
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        try
        {
            if (!full)
            {
                Rectangle r = borderless ? beforeBorderless : WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                bool max = borderless ? maxBeforeBorderless : WindowState == FormWindowState.Maximized;
                if (r.Width < 400) r = Bounds;
                File.WriteAllText(PlaceFile, r.X + " " + r.Y + " " + r.Width + " " + r.Height + (max ? " max" : "") + (borderless ? " borderless" : ""));
            }
        }
        catch { }
        base.OnFormClosing(e);
    }
    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        try { web.Dispose(); } catch { }
    }

    // the browser window kept its settings (theme, choices) in <Weshonator>\profile: copied over once
    static void MoveStorage(string udf)
    {
        string to = Path.Combine(udf, "EBWebView", "Default", "Local Storage");
        string from = Path.Combine(Paths.Home, "profile", "Default", "Local Storage");
        if (Directory.Exists(to) || !Directory.Exists(from)) return;
        try
        {
            foreach (string f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            {
                if (Path.GetFileName(f) == "LOCK") continue;
                string t = Path.Combine(to, f.Substring(from.Length).TrimStart('\\'));
                Directory.CreateDirectory(Path.GetDirectoryName(t));
                try { File.Copy(f, t, true); } catch (Exception e) { Log.Write("settings copy: " + e.Message); }
            }
            Log.Write("copied the page settings from the browser profile");
        }
        catch (Exception e) { Log.Write("settings copy failed: " + e.Message); }
    }
}
