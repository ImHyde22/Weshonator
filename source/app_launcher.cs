// Weshonator 3000
// ----------------
// 1. Opens the app page (app.html, embedded) in an Edge/Chrome "app mode" window.
// 2. Stays in the system tray and watches souldew's runs folder: every NEW Volt White 2 Redux run
//    gets its special encounters randomized in this player's ROM, right after souldew built it
//    (and recorded its SHA-1, so the partner check between players still passes).
// Built by build_app.py with the C# compiler that ships with Windows (.NET Framework 4, C# 5).
//
// Command line:  (none)        open the window + start the tray watcher (or just open the window if running)
//                --background  start the tray watcher only (used by "Start with Windows")
//                --patch FILE  randomize one ROM file in place (writes FILE.weshonator-spoiler.txt), then exit
//                --update-now  check GitHub and install a newer version without asking (no tray), then exit
//                --updated     (internal) started by the updater: wait for the old copy to close
// Environment (testing): WESHONATOR_HOME = settings folder, WESHONATOR_RUNS = souldew runs folder,
//                        WESHONATOR_UPDATE_URL = release info URL instead of GitHub's
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

static class Program
{
    public const string Name = "Weshonator 3000";
    public static Mutex Mutex;

    // let a newly installed copy take over the tray
    public static void ReleaseTray()
    {
        try { if (Mutex != null) { Mutex.ReleaseMutex(); Mutex.Dispose(); Mutex = null; } } catch { }
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            if (args.Length >= 2 && args[0] == "--patch")
            {
                string msg;
                bool ok = Patcher.PatchFile(args[1], Settings.Load(), out msg);
                Log.Write("--patch " + args[1] + ": " + msg);
                return ok ? 0 : 1;
            }
            if (args.Length >= 3 && args[0] == "--rom-check")       // testing: what the ROMs tab would change (writes nothing)
            {
                string msg;
                bool ok = RomPatcher.Patch(args[1], true, true, true, true, out msg);
                File.WriteAllText(args[2], (ok ? "OK " : "FAIL ") + msg, new UTF8Encoding(false));
                return ok ? 0 : 1;
            }
            if (args.Length >= 3 && args[0] == "--rom-patch")       // testing: patch a copy
            {
                string msg;
                bool ok = RomPatcher.Patch(args[1], true, true, true, false, out msg);
                File.WriteAllText(args[2], (ok ? "OK " : "FAIL ") + msg, new UTF8Encoding(false));
                return ok ? 0 : 1;
            }
            if (args.Length >= 3 && args[0] == "--dex")             // testing: write a game's Pokédex data as JSON
            {
                try
                {
                    Dictionary<string, object> d = DexReader.Extract(args[1]);
                    File.WriteAllText(args[2], new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(d), new UTF8Encoding(false));
                    return 0;
                }
                catch (Exception e) { File.WriteAllText(args[2], "ERROR " + e); return 1; }
            }
            Updater.CleanUpOld();
            if (args.Contains("--update-now"))
            {
                try
                {
                    string msg;
                    bool ok = Updater.UpdateNow(out msg);
                    Log.Write("--update-now: " + msg);
                    return ok ? 0 : 1;
                }
                catch (Exception e) { Log.Write("--update-now failed: " + e.Message); return 1; }
            }
            bool background = args.Contains("--background");
            bool created;
            // one tray per settings folder (a test copy with WESHONATOR_HOME doesn't clash with the real one)
            Mutex = new Mutex(true, "Weshonator3000.Tray." + Paths.Home.ToLowerInvariant().GetHashCode(), out created);
            if (!created && args.Contains("--updated"))
            {
                try { created = Mutex.WaitOne(15000); } catch (AbandonedMutexException) { created = true; }
            }
            if (!created)
            {
                if (!background) Window.Open();
                return 0;
            }
            Updater.CleanUpOld();                      // the old copy has closed by now
            Sync.Start();
            if (!background) Window.Open();
            Application.EnableVisualStyles();
            Application.Run(new TrayApp(args.Contains("--updated")));
            Sync.Stop();
            GC.KeepAlive(Mutex);
            return 0;
        }
        catch (Exception e)
        {
            Log.Write("fatal: " + e);
            MessageBox.Show("Weshonator 3000 ran into a problem:\n\n" + e.Message, Name,
                            MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}

// ------------------------------------------------------------------------------------------------
static class Paths
{
    public static string Home
    {
        get
        {
            string h = Environment.GetEnvironmentVariable("WESHONATOR_HOME");
            if (string.IsNullOrEmpty(h))
                h = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Weshonator3000");
            Directory.CreateDirectory(h);
            return h;
        }
    }
    public static string SoulLink
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SoulLink Studio"); }
    }
    public static string Runs
    {
        get
        {
            string r = Environment.GetEnvironmentVariable("WESHONATOR_RUNS");
            return string.IsNullOrEmpty(r) ? Path.Combine(SoulLink, "runs") : r;
        }
    }
}

static class Log
{
    public static void Write(string line)
    {
        try
        {
            string p = Path.Combine(Paths.Home, "log.txt");
            if (File.Exists(p) && new FileInfo(p).Length > 1000000) File.Delete(p);
            File.AppendAllText(p, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + line + Environment.NewLine);
        }
        catch { }
    }
}

// ------------------------------------------------------------------------------------------------
class Settings
{
    public bool AutoPatch = true;
    public DateTime EnabledAtUtc = DateTime.UtcNow;      // runs built before this are never touched
    public HashSet<string> Kinds = new HashSet<string>(new[] { "legendary", "static", "starter", "gift", "egg" });
    public bool FastEggs = true;
    public bool StarterScreen = true;
    public bool RareCandies = false;
    public bool MaxFriendship = false;
    // ROMs tab: every other souldew game (B/W, B2/W2, X/Y, S/M, US/UM)
    public bool RomFriendship = false;
    public bool RomFastEggs = false;
    public bool RomRareCandies = false;                  // Gen 5 only (B/W, B2/W2)
    public DateTime RomEnabledAtUtc = DateTime.UtcNow;   // their runs built before this are never touched
    public bool RomAny { get { return RomFriendship || RomFastEggs || RomRareCandies; } }
    public void SetRom(bool friendship, bool eggs, bool candies)
    {
        if (!RomAny && (friendship || eggs || candies)) RomEnabledAtUtc = DateTime.UtcNow;    // switched on: only runs from now on
        RomFriendship = friendship; RomFastEggs = eggs; RomRareCandies = candies;
    }

    static string File_ { get { return Path.Combine(Paths.Home, "settings.ini"); } }

    static readonly object Lock = new object();     // tray menu, scanner and the app window (Sync) share the file

    public static Settings Load()
    {
        lock (Lock) return LoadUnlocked();
    }

    static Settings LoadUnlocked()
    {
        Settings s = new Settings();
        if (!File.Exists(File_)) { s.Save(); return s; }
        foreach (string line in File.ReadAllLines(File_))
        {
            int eq = line.IndexOf('=');
            if (eq < 0) continue;
            string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
            if (k == "autopatch") s.AutoPatch = v == "1";
            else if (k == "enabled_at") s.EnabledAtUtc = DateTime.Parse(v, null, System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime();
            else if (k == "kinds") s.Kinds = new HashSet<string>(v.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries));
            else if (k == "fast_eggs") s.FastEggs = v == "1";
            else if (k == "starter_screen") s.StarterScreen = v == "1";
            else if (k == "rare_candies") s.RareCandies = v == "1";
            else if (k == "max_friendship") s.MaxFriendship = v == "1";
            else if (k == "rom_friendship") s.RomFriendship = v == "1";
            else if (k == "rom_fast_eggs") s.RomFastEggs = v == "1";
            else if (k == "rom_rare_candies") s.RomRareCandies = v == "1";
            else if (k == "rom_enabled_at") s.RomEnabledAtUtc = DateTime.Parse(v, null, System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime();
        }
        return s;
    }

    public void Save()
    {
        lock (Lock) File.WriteAllLines(File_, new[] {
            "autopatch=" + (AutoPatch ? "1" : "0"),
            "enabled_at=" + EnabledAtUtc.ToString("o"),
            "kinds=" + string.Join(",", Kinds),
            "fast_eggs=" + (FastEggs ? "1" : "0"),
            "starter_screen=" + (StarterScreen ? "1" : "0"),
            "rare_candies=" + (RareCandies ? "1" : "0"),
            "max_friendship=" + (MaxFriendship ? "1" : "0"),
            "rom_friendship=" + (RomFriendship ? "1" : "0"),
            "rom_fast_eggs=" + (RomFastEggs ? "1" : "0"),
            "rom_rare_candies=" + (RomRareCandies ? "1" : "0"),
            "rom_enabled_at=" + RomEnabledAtUtc.ToString("o") });
    }
}

// ------------------------------------------------------------------------------------------------
static class Window
{
    public static void Open()
    {
        string page = Path.Combine(Paths.Home, "app.html");
        string html;
        using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.html"))
        using (StreamReader r = new StreamReader(s, Encoding.UTF8))
            html = r.ReadToEnd();
        // tells the page how to reach the tray, so its checkboxes and the tray menu stay in sync
        File.WriteAllText(page, html.Replace("/*SYNC*/null", Sync.PageInfo()), new UTF8Encoding(false));
        string url = new Uri(page).AbsoluteUri;
        string browser = FindBrowser("msedge.exe", @"Microsoft\Edge\Application\msedge.exe")
                      ?? FindBrowser("chrome.exe", @"Google\Chrome\Application\chrome.exe");
        if (browser == null)
        {
            Process.Start(new ProcessStartInfo(page) { UseShellExecute = true });
            return;
        }
        string args = "--app=\"" + url + "\" --user-data-dir=\"" + Path.Combine(Paths.Home, "profile") + "\" " +
                      "--window-size=1320,900 --no-first-run --no-default-browser-check --disable-sync --disable-extensions";
        Process.Start(new ProcessStartInfo(browser, args) { UseShellExecute = false });
    }

    static string FindBrowser(string exe, string relative)
    {
        foreach (RegistryKey root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using (RegistryKey k = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exe))
            {
                string p = k == null ? null : k.GetValue("") as string;
                if (!string.IsNullOrEmpty(p) && File.Exists(p.Trim('"'))) return p.Trim('"');
            }
        }
        foreach (string b in new[] { Environment.GetEnvironmentVariable("ProgramFiles(x86)"),
                                     Environment.GetEnvironmentVariable("ProgramFiles"),
                                     Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) })
            if (!string.IsNullOrEmpty(b) && File.Exists(Path.Combine(b, relative))) return Path.Combine(b, relative);
        return null;
    }
}

// ------------------------------------------------------------------------------------------------
// Tiny HTTP endpoint on 127.0.0.1 (random port + secret token, written to sync.txt) so the app window can read
// and change the same settings.ini the tray menu uses:  GET /settings?t=TOKEN   GET /set?t=TOKEN&legendary=1&...
// plus the Pokédex tab:  GET /runs?t=TOKEN (my souldew runs)  /dex?t=TOKEN&run=ID (that run's game data)
//                        /party?t=TOKEN[&run=ID] (live team)
static class Sync
{
    static TcpListener listener;
    static string token;
    static string File_ { get { return Path.Combine(Paths.Home, "sync.txt"); } }
    static readonly string[] Kinds = { "legendary", "static", "starter", "gift", "egg" };

    public static void Start()
    {
        try
        {
            byte[] b = new byte[16];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
            token = BitConverter.ToString(b).Replace("-", "").ToLowerInvariant();
            listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            File.WriteAllText(File_, ((IPEndPoint)listener.LocalEndpoint).Port + " " + token);
            new Thread(Loop) { IsBackground = true }.Start();
        }
        catch (Exception e) { Log.Write("sync start failed: " + e.Message); }
    }

    public static void Stop()
    {
        try
        {
            if (listener != null) listener.Stop();
            // an updated copy may already have written its own sync.txt
            if (token != null && File.Exists(File_) && File.ReadAllText(File_).Contains(token)) File.Delete(File_);
        }
        catch { }
    }

    // {"port":..,"token":".."} for the page, or null when no tray is running
    public static string PageInfo()
    {
        try
        {
            string[] p = File.ReadAllText(File_).Trim().Split(' ');
            if (p.Length == 2 && p[1].All(Uri.IsHexDigit))
                return "{\"port\":" + int.Parse(p[0]) + ",\"token\":\"" + p[1] + "\"}";
        }
        catch { }
        return "null";
    }

    static void Loop()
    {
        while (true)
        {
            TcpClient c;
            try { c = listener.AcceptTcpClient(); } catch { return; }
            ThreadPool.QueueUserWorkItem(delegate { Handle(c); });
        }
    }

    static void Handle(TcpClient c)
    {
        try
        {
            using (c)
            {
                c.ReceiveTimeout = 3000; c.SendTimeout = 3000;
                NetworkStream ns = c.GetStream();
                StreamReader reader = new StreamReader(ns, Encoding.ASCII);
                string request = reader.ReadLine() ?? "";
                string h;
                while (!string.IsNullOrEmpty(h = reader.ReadLine())) { }
                int status = 404; string body = "{}";
                string[] parts = request.Split(' ');
                if (parts.Length >= 2 && parts[0] == "GET")
                {
                    string target = parts[1]; int q = target.IndexOf('?');
                    string path = q < 0 ? target : target.Substring(0, q);
                    Dictionary<string, string> args = new Dictionary<string, string>();
                    if (q >= 0)
                        foreach (string kv in target.Substring(q + 1).Split('&'))
                        {
                            int eq = kv.IndexOf('=');
                            if (eq > 0) args[kv.Substring(0, eq)] = Uri.UnescapeDataString(kv.Substring(eq + 1));
                        }
                    string t;
                    if (!args.TryGetValue("t", out t) || t != token) status = 403;
                    else if (path == "/settings") { status = 200; body = Json(Settings.Load()); }
                    else if (path == "/party")
                    {
                        string run; args.TryGetValue("run", out run);
                        string p = Watcher.LiveParty(run); status = 200; body = p ?? "{}";
                    }
                    else if (path == "/runs") { status = 200; body = Watcher.RunList(); }
                    else if (path == "/pc")
                    {
                        string run; args.TryGetValue("run", out run);
                        status = 200; body = Watcher.RunPc(run ?? "");
                    }
                    else if (path == "/roster")
                    {
                        string run; args.TryGetValue("run", out run);
                        status = 200; body = Watcher.RunRoster(run ?? "");
                    }
                    else if (path == "/shops")
                    {
                        string run; args.TryGetValue("run", out run);
                        status = 200; body = Watcher.RunShops(run ?? "");
                    }
                    else if (path == "/dex")
                    {
                        string run; args.TryGetValue("run", out run);
                        status = 200; body = Watcher.RunDex(run ?? "");
                    }
                    else if (path == "/set")
                    {
                        Settings s = Settings.Load();
                        string v;
                        foreach (string k in Kinds)
                            if (args.TryGetValue(k, out v)) { if (v == "1") s.Kinds.Add(k); else s.Kinds.Remove(k); }
                        if (args.TryGetValue("fast_eggs", out v)) s.FastEggs = v == "1";
                        if (args.TryGetValue("starter_screen", out v)) s.StarterScreen = v == "1";
                        if (args.TryGetValue("rare_candies", out v)) s.RareCandies = v == "1";
                        if (args.TryGetValue("max_friendship", out v)) s.MaxFriendship = v == "1";
                        bool rf = s.RomFriendship, re = s.RomFastEggs, rc = s.RomRareCandies;
                        if (args.TryGetValue("rom_friendship", out v)) rf = v == "1";
                        if (args.TryGetValue("rom_fast_eggs", out v)) re = v == "1";
                        if (args.TryGetValue("rom_rare_candies", out v)) rc = v == "1";
                        s.SetRom(rf, re, rc);
                        s.Save();
                        status = 200; body = Json(s);
                    }
                }
                byte[] data = Encoding.UTF8.GetBytes(body);
                byte[] head = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + (status == 200 ? " OK" : " Error") +
                    "\r\nContent-Type: application/json; charset=utf-8\r\nAccess-Control-Allow-Origin: *\r\nCache-Control: no-store" +
                    "\r\nContent-Length: " + data.Length + "\r\nConnection: close\r\n\r\n");
                ns.Write(head, 0, head.Length);
                ns.Write(data, 0, data.Length);
            }
        }
        catch (Exception e) { Log.Write("sync request failed: " + e.Message); }
    }

    static string Json(Settings s)
    {
        List<string> f = new List<string>();
        foreach (string k in Kinds) f.Add("\"" + k + "\":" + (s.Kinds.Contains(k) ? "true" : "false"));
        f.Add("\"fast_eggs\":" + (s.FastEggs ? "true" : "false"));
        f.Add("\"starter_screen\":" + (s.StarterScreen ? "true" : "false"));
        f.Add("\"rare_candies\":" + (s.RareCandies ? "true" : "false"));
        f.Add("\"max_friendship\":" + (s.MaxFriendship ? "true" : "false"));
        f.Add("\"rom_friendship\":" + (s.RomFriendship ? "true" : "false"));
        f.Add("\"rom_fast_eggs\":" + (s.RomFastEggs ? "true" : "false"));
        f.Add("\"rom_rare_candies\":" + (s.RomRareCandies ? "true" : "false"));
        return "{" + string.Join(",", f) + "}";
    }
}

// ------------------------------------------------------------------------------------------------
// Tray icon + menu; scans souldew runs every few seconds on a worker thread.
class TrayApp : ApplicationContext
{
    readonly NotifyIcon icon = new NotifyIcon();
    readonly Control ui = new Control();
    readonly System.Threading.Timer timer;
    int scanning = 0;
    Settings settings = Settings.Load();
    ToolStripMenuItem autoItem, startupItem;
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    readonly System.Threading.Timer updateTimer;
    Updater.Release offered;                 // newer release we told the user about
    int checking = 0;

    public TrayApp(bool justUpdated)
    {
        ui.CreateControl();
        icon.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        icon.Text = Program.Name + " v" + AppInfo.Version;
        icon.Visible = true;
        icon.DoubleClick += delegate { Window.Open(); };
        icon.BalloonTipClicked += delegate { if (offered != null) AskAndInstall(offered); };

        ContextMenuStrip menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem(Program.Name + "  v" + AppInfo.Version) { Enabled = false });
        menu.Items.Add("Open Weshonator 3000", null, delegate { Window.Open(); }).Font =
            new Font(menu.Font, FontStyle.Bold);
        menu.Items.Add("Check for updates", null, delegate { CheckForUpdates(true); });
        menu.Items.Add(new ToolStripSeparator());
        autoItem = new ToolStripMenuItem("Auto-randomize new souldew VW2 runs");
        autoItem.Checked = settings.AutoPatch;
        autoItem.Click += delegate { ToggleAuto(); };
        menu.Items.Add(autoItem);

        // settings.ini is shared with the app window (via Sync), so re-read it whenever the menu opens
        ToolStripMenuItem what = new ToolStripMenuItem("What to randomize");
        AddOption(what, "Legendary encounters", "legendary");
        AddOption(what, "Static battles", "static");
        AddOption(what, "Starters", "starter");
        AddOption(what, "Gift Pokémon", "gift");
        AddOption(what, "Gift eggs", "egg");
        what.DropDownItems.Add(new ToolStripSeparator());
        AddToggle(what, "Fast-hatching eggs", s => s.FastEggs, (s, v) => s.FastEggs = v);
        AddToggle(what, "New starters on the selection screen", s => s.StarterScreen, (s, v) => s.StarterScreen = v);
        what.DropDownItems.Add(new ToolStripSeparator());
        AddToggle(what, "999 Rare Candies after the starter", s => s.RareCandies, (s, v) => s.RareCandies = v);
        AddToggle(what, "Max friendship for every Pokémon", s => s.MaxFriendship, (s, v) => s.MaxFriendship = v);
        menu.Items.Add(what);
        ToolStripMenuItem others = new ToolStripMenuItem("Other games (B/W, B2/W2, X/Y, S/M, US/UM)");
        AddToggle(others, "Max friendship for every Pokémon", s => s.RomFriendship, (s, v) => s.SetRom(v, s.RomFastEggs, s.RomRareCandies));
        AddToggle(others, "Fast-hatching eggs", s => s.RomFastEggs, (s, v) => s.SetRom(s.RomFriendship, v, s.RomRareCandies));
        AddToggle(others, "999 Rare Candies after the starter (B/W, B2/W2)", s => s.RomRareCandies, (s, v) => s.SetRom(s.RomFriendship, s.RomFastEggs, v));
        menu.Items.Add(others);
        menu.Opening += delegate { RefreshChecks(); };
        what.DropDownOpening += delegate { RefreshChecks(); };
        others.DropDownOpening += delegate { RefreshChecks(); };

        menu.Items.Add("Open souldew runs folder", null, delegate {
            if (Directory.Exists(Paths.Runs)) Process.Start("explorer.exe", "\"" + Paths.Runs + "\"");
        });
        startupItem = new ToolStripMenuItem("Start with Windows") { Checked = StartsWithWindows() };
        startupItem.Click += delegate { SetStartWithWindows(!startupItem.Checked); startupItem.Checked = StartsWithWindows(); };
        menu.Items.Add(startupItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, delegate { icon.Visible = false; ExitThread(); });
        icon.ContextMenuStrip = menu;

        Log.Write("tray started v" + AppInfo.Version + "; auto-patch " + (settings.AutoPatch ? "on" : "off") + ", runs folder " + Paths.Runs);
        if (justUpdated)
            Notify("Weshonator 3000 updated", "You're now on version " + AppInfo.Version + ".");
        else if (settings.AutoPatch)
            Notify("Weshonator 3000 is watching souldew",
                   "New Volt White 2 Redux runs get their special encounters randomized automatically.");
        timer = new System.Threading.Timer(delegate { Scan(); }, null, 2000, 3000);
        updateTimer = new System.Threading.Timer(delegate { CheckForUpdates(false); }, null, 15000, 6 * 3600 * 1000);
    }

    // manual: always report the result; automatic: only tell about a new version (once per version)
    void CheckForUpdates(bool manual)
    {
        if (Interlocked.Exchange(ref checking, 1) == 1) return;
        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                Updater.Release r = Updater.Latest();
                if (r != null && Updater.IsNewer(r.Version))
                {
                    bool already = offered != null && offered.Version == r.Version;
                    offered = r;
                    if (manual) ui.BeginInvoke((MethodInvoker)delegate { AskAndInstall(r); });
                    else if (!already) Notify("Weshonator 3000 v" + r.Version + " is available", "Click here to update.");
                }
                else if (manual) Notify("You're up to date", "Weshonator 3000 v" + AppInfo.Version + " is the newest version.");
            }
            catch (Exception e)
            {
                Log.Write("update check failed: " + e.Message);
                if (manual) Notify("Couldn't check for updates", e.Message);
            }
            finally { Interlocked.Exchange(ref checking, 0); }
        });
    }

    void AskAndInstall(Updater.Release r)
    {
        string notes = string.IsNullOrEmpty(r.Notes) ? "" : "\n\nWhat's new:\n" + Updater.ShortNotes(r.Notes);
        if (MessageBox.Show("Weshonator 3000 v" + r.Version + " is available (you have v" + AppInfo.Version + ")." + notes +
                            "\n\nUpdate now? It takes a few seconds and restarts Weshonator.", Program.Name,
                            MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes) return;
        try
        {
            Updater.Install(r);                       // downloads, verifies, swaps the .exe
            icon.Visible = false;
            Program.ReleaseTray();
            Updater.StartNew();
            ExitThread();
        }
        catch (Exception e)
        {
            Log.Write("update failed: " + e);
            MessageBox.Show("The update didn't work:\n\n" + e.Message + "\n\nYour current version keeps working.",
                            Program.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    readonly List<Action> refreshers = new List<Action>();

    void AddOption(ToolStripMenuItem parent, string label, string kind)
    {
        AddToggle(parent, label, s => s.Kinds.Contains(kind),
                  (s, v) => { if (v) s.Kinds.Add(kind); else s.Kinds.Remove(kind); });
    }

    void AddToggle(ToolStripMenuItem parent, string label, Func<Settings, bool> get, Action<Settings, bool> set)
    {
        ToolStripMenuItem item = new ToolStripMenuItem(label) { Checked = get(settings) };
        item.Click += delegate {
            settings = Settings.Load();                 // pick up changes made in the app window
            set(settings, !get(settings));
            settings.Save();
            item.Checked = get(settings);
        };
        refreshers.Add(delegate { item.Checked = get(settings); });
        parent.DropDownItems.Add(item);
    }

    void RefreshChecks()
    {
        try { settings = Settings.Load(); } catch (Exception e) { Log.Write("settings reload failed: " + e.Message); return; }
        autoItem.Checked = settings.AutoPatch;
        foreach (Action r in refreshers) r();
    }

    void ToggleAuto()
    {
        settings = Settings.Load();
        settings.AutoPatch = !settings.AutoPatch;
        if (settings.AutoPatch) settings.EnabledAtUtc = DateTime.UtcNow;   // only runs from now on
        settings.Save();
        autoItem.Checked = settings.AutoPatch;
        Notify(settings.AutoPatch ? "Auto-randomize is on" : "Auto-randomize is off",
               settings.AutoPatch ? "New souldew Volt White 2 Redux runs will be randomized." : "souldew runs are left as they are.");
    }

    bool StartsWithWindows()
    {
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
            return k != null && k.GetValue(Program.Name) != null;
    }

    void SetStartWithWindows(bool on)
    {
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (on) k.SetValue(Program.Name, "\"" + Application.ExecutablePath + "\" --background");
            else if (k.GetValue(Program.Name) != null) k.DeleteValue(Program.Name);
        }
    }

    void Notify(string title, string text)
    {
        ui.BeginInvoke((MethodInvoker)delegate { icon.ShowBalloonTip(5000, title, text, ToolTipIcon.Info); });
    }

    void Scan()
    {
        if (Interlocked.Exchange(ref scanning, 1) == 1) return;
        try
        {
            Settings s = Settings.Load();
            settings.Kinds = s.Kinds; settings.FastEggs = s.FastEggs; settings.StarterScreen = s.StarterScreen;
            settings.RareCandies = s.RareCandies; settings.MaxFriendship = s.MaxFriendship;
            Watcher.TrackVisits();                                 // places you've been, for the Pokédex's shops
            if (s.RomAny)
                foreach (string result in Watcher.ScanOtherRuns(s))
                    Notify("souldew ROM patched", result);
            if (!settings.AutoPatch) return;
            foreach (string result in Watcher.ScanRuns(settings))
                Notify("souldew run randomized", result);
        }
        catch (Exception e) { Log.Write("scan error: " + e.Message); }
        finally { Interlocked.Exchange(ref scanning, 0); }
    }
}

// ------------------------------------------------------------------------------------------------
// Updates from GitHub Releases (AppInfo.Repo). A release needs a tag like "v1.2.0", one .exe asset and its
// SHA-256 (GitHub's asset digest, or a "SHA-256: <hex>" line in the release text). The new .exe is downloaded
// next to this one, verified, then swapped in (a running .exe can be renamed); the old copy is deleted next start.
static class Updater
{
    public class Release { public string Version, Url, Sha256, Notes; }

    static string InfoUrl
    {
        get
        {
            string u = Environment.GetEnvironmentVariable("WESHONATOR_UPDATE_URL");
            return string.IsNullOrEmpty(u) ? "https://api.github.com/repos/" + AppInfo.Repo + "/releases/latest" : u;
        }
    }

    static WebClient Client()
    {
        ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;      // TLS 1.2
        WebClient wc = new WebClient();
        wc.Headers[HttpRequestHeader.UserAgent] = "Weshonator3000/" + AppInfo.Version;
        wc.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
        return wc;
    }

    public static Release Latest()
    {
        string json;
        using (WebClient wc = Client()) json = wc.DownloadString(InfoUrl);
        Dictionary<string, object> j = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
        object tag, body, assets;
        if (!j.TryGetValue("tag_name", out tag) || !(tag is string)) return null;
        Release r = new Release { Version = ((string)tag).TrimStart('v', 'V'),
                                  Notes = j.TryGetValue("body", out body) ? body as string : "" };
        if (j.TryGetValue("assets", out assets) && assets is ArrayList)
            foreach (object o in (ArrayList)assets)
            {
                Dictionary<string, object> a = o as Dictionary<string, object>;
                object name, url, digest;
                if (a == null || !a.TryGetValue("name", out name) || !((string)name).EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                if (a.TryGetValue("browser_download_url", out url)) r.Url = url as string;
                if (a.TryGetValue("digest", out digest) && digest is string && ((string)digest).StartsWith("sha256:"))
                    r.Sha256 = ((string)digest).Substring(7);
                break;
            }
        if (r.Sha256 == null && r.Notes != null)
        {
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(r.Notes, @"SHA-?256:\s*([0-9a-fA-F]{64})");
            if (m.Success) r.Sha256 = m.Groups[1].Value;
        }
        return r.Url == null ? null : r;
    }

    public static bool IsNewer(string v)
    {
        Version a, b;
        return Version.TryParse(v, out a) && Version.TryParse(AppInfo.Version, out b) && a > b;
    }

    public static string ShortNotes(string notes)
    {
        string n = System.Text.RegularExpressions.Regex.Replace(notes, @"(?im)^.*SHA-?256:.*$", "").Trim();
        return n.Length > 500 ? n.Substring(0, 500) + "…" : n;
    }

    public static void Install(Release r)
    {
        if (string.IsNullOrEmpty(r.Sha256)) throw new InvalidDataException("the release has no SHA-256 fingerprint, so it can't be verified");
        string exe = Application.ExecutablePath, tmp = exe + ".new", old = exe + ".old";
        if (File.Exists(tmp)) File.Delete(tmp);
        using (WebClient wc = Client())
        {
            wc.Headers[HttpRequestHeader.Accept] = "application/octet-stream";
            wc.DownloadFile(r.Url, tmp);
        }
        byte[] data = File.ReadAllBytes(tmp);
        string hash;
        using (SHA256 h = SHA256.Create()) hash = BitConverter.ToString(h.ComputeHash(data)).Replace("-", "");
        if (!string.Equals(hash, r.Sha256, StringComparison.OrdinalIgnoreCase) || data.Length < 2 || data[0] != 'M' || data[1] != 'Z')
        {
            File.Delete(tmp);
            throw new InvalidDataException("the download doesn't match the release's fingerprint – not installed");
        }
        if (File.Exists(old)) File.Delete(old);
        File.Move(exe, old);
        try { File.Move(tmp, exe); }
        catch { File.Move(old, exe); throw; }
        Log.Write("installed v" + r.Version + " (was v" + AppInfo.Version + ")");
    }

    public static void StartNew()
    {
        Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--background --updated") { UseShellExecute = false });
    }

    public static bool UpdateNow(out string message)
    {
        Release r = Latest();
        if (r == null || !IsNewer(r.Version)) { message = "up to date (v" + AppInfo.Version + ")"; return true; }
        Install(r);
        message = "installed v" + r.Version;
        return true;
    }

    public static void CleanUpOld()
    {
        try { string old = Application.ExecutablePath + ".old"; if (File.Exists(old)) File.Delete(old); } catch { }
    }
}

// ------------------------------------------------------------------------------------------------
// Finds souldew VW2 ROMs that are ready to patch.
static class Watcher
{
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
    static readonly Dictionary<string, string> skipped = new Dictionary<string, string>();   // rom -> reason key

    static string DoneFile { get { return Path.Combine(Paths.Home, "patched.txt"); } }

    static HashSet<string> Done()
    {
        return File.Exists(DoneFile) ? new HashSet<string>(File.ReadAllLines(DoneFile)) : new HashSet<string>();
    }

    public static List<string> ScanRuns(Settings settings)
    {
        List<string> results = new List<string>();
        if (!Directory.Exists(Paths.Runs)) return results;
        HashSet<string> done = Done();
        string installId = ReadText(Path.Combine(Paths.SoulLink, "install-id.txt"));

        foreach (string dir in Directory.GetDirectories(Paths.Runs))
        {
            string runJson = Path.Combine(dir, "run.json");
            if (!File.Exists(runJson) || File.GetLastWriteTimeUtc(runJson) < settings.EnabledAtUtc.AddMinutes(-1)) continue;
            Dictionary<string, object> run;
            try { run = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(runJson)); }
            catch { continue; }                                    // being written: try again next scan
            Dictionary<string, object> outputs = Get(run, "outputs") as Dictionary<string, object>;
            if (outputs == null) continue;

            string mySlot = MySlot(dir, installId);
            foreach (KeyValuePair<string, object> kv in outputs)
            {
                if (mySlot != null && kv.Key != mySlot) continue;  // only this player's ROM
                Dictionary<string, object> o = kv.Value as Dictionary<string, object>;
                string rom = Get(o, "rom") as string, sha1 = Get(o, "sha1") as string, builtAt = Get(o, "builtAt") as string;
                if (rom == null || sha1 == null || !rom.EndsWith(".nds", StringComparison.OrdinalIgnoreCase)) continue;
                DateTime built;
                if (builtAt == null || !DateTime.TryParse(builtAt, null, System.Globalization.DateTimeStyles.RoundtripKind, out built)) continue;
                if (built.ToUniversalTime() < settings.EnabledAtUtc) continue;       // made before auto-patch was on
                string path = Path.Combine(dir, rom);
                string key = path + "|" + sha1.ToLowerInvariant();
                if (done.Contains(key) || !File.Exists(path)) continue;
                FileInfo fi = new FileInfo(path);
                if ((DateTime.UtcNow - fi.LastWriteTimeUtc).TotalSeconds < 3) continue;   // still being written
                string stamp = key + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
                string prev;
                if (skipped.TryGetValue(path, out prev) && prev == stamp) continue;       // already looked at as-is

                string fileSha1 = Sha1(path);
                if (fileSha1 != sha1.ToLowerInvariant())
                {
                    skipped[path] = stamp;
                    Log.Write("skip " + path + ": file differs from souldew's recorded SHA-1");
                    continue;
                }
                string msg;
                bool ok = Patcher.PatchFile(path, settings, out msg);
                if (ok)
                {
                    File.AppendAllText(DoneFile, key + Environment.NewLine);
                    results.Add(Path.GetFileName(path) + " – " + msg);
                }
                else skipped[path] = stamp;
                Log.Write((ok ? "patched " : "not patched ") + path + ": " + msg);
            }
        }
        return results;
    }

    // ---- ROMs tab: max friendship / fast eggs for every other game, right after souldew builds the ROM ----
    static string RomDoneFile { get { return Path.Combine(Paths.Home, "patched-roms.txt"); } }

    public static List<string> ScanOtherRuns(Settings settings)
    {
        List<string> results = new List<string>();
        if (!Directory.Exists(Paths.Runs)) return results;
        HashSet<string> done = File.Exists(RomDoneFile) ? new HashSet<string>(File.ReadAllLines(RomDoneFile)) : new HashSet<string>();
        string installId = ReadText(Path.Combine(Paths.SoulLink, "install-id.txt"));
        foreach (string dir in Directory.GetDirectories(Paths.Runs))
        {
            string runJson = Path.Combine(dir, "run.json");
            if (!File.Exists(runJson) || File.GetLastWriteTimeUtc(runJson) < settings.RomEnabledAtUtc.AddMinutes(-1)) continue;
            Dictionary<string, object> run;
            try { run = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(runJson)); }
            catch { continue; }
            Dictionary<string, object> game = Get(run, "game") as Dictionary<string, object>;
            string gameId = Get(game, "id") as string, hack = Get(game, "hackId") as string;
            if (gameId == null || !GameNames.ContainsKey(gameId) || hack == "volt-white-2-redux") continue;   // VW2 has its own tab
            Dictionary<string, object> outputs = Get(run, "outputs") as Dictionary<string, object>;
            if (outputs == null) continue;
            string mySlot = MySlot(dir, installId);
            foreach (KeyValuePair<string, object> kv in outputs)
            {
                if (mySlot != null && kv.Key != mySlot) continue;
                Dictionary<string, object> o = kv.Value as Dictionary<string, object>;
                string rom = Get(o, "rom") as string, sha1 = Get(o, "sha1") as string, builtAt = Get(o, "builtAt") as string;
                if (rom == null || sha1 == null) continue;
                if (!rom.EndsWith(".nds", StringComparison.OrdinalIgnoreCase) && !settings.RomFriendship && !settings.RomFastEggs) continue;
                DateTime built;
                if (builtAt == null || !DateTime.TryParse(builtAt, null, System.Globalization.DateTimeStyles.RoundtripKind, out built)) continue;
                if (built.ToUniversalTime() < settings.RomEnabledAtUtc) continue;
                string path = Path.Combine(dir, rom);
                string key = path + "|" + sha1.ToLowerInvariant();
                if (done.Contains(key) || !File.Exists(path)) continue;
                FileInfo fi = new FileInfo(path);
                if ((DateTime.UtcNow - fi.LastWriteTimeUtc).TotalSeconds < 3) continue;
                string stamp = "rom|" + key + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
                string prev;
                if (skipped.TryGetValue(path, out prev) && prev == stamp) continue;
                if (Sha1(path) != sha1.ToLowerInvariant())
                {
                    skipped[path] = stamp;
                    Log.Write("skip " + path + ": file differs from souldew's recorded SHA-1");
                    continue;
                }
                string msg;
                bool ok = RomPatcher.Patch(path, settings.RomFriendship, settings.RomFastEggs, settings.RomRareCandies, false, out msg);
                if (ok)
                {
                    File.AppendAllText(RomDoneFile, key + Environment.NewLine);
                    results.Add(Path.GetFileName(path) + " – " + msg);
                }
                else skipped[path] = stamp;
                Log.Write((ok ? "patched " : "not patched ") + path + ": " + msg);
            }
        }
        return results;
    }

    // ---- runs for the Pokédex tab --------------------------------------------------------------
    static readonly Dictionary<string, string> GameNames = new Dictionary<string, string> {
        { "pokemon-black", "Black" }, { "pokemon-white", "White" }, { "pokemon-black-2", "Black 2" },
        { "pokemon-white-2", "White 2" }, { "pokemon-x", "X" }, { "pokemon-y", "Y" }, { "pokemon-sun", "Sun" },
        { "pokemon-moon", "Moon" }, { "pokemon-ultra-sun", "Ultra Sun" }, { "pokemon-ultra-moon", "Ultra Moon" } };

    class RunInfo { public string Id, Dir, Name, Game, Slot, Rom, Log; public DateTime Active; }

    // this player's runs of a game the Pokédex can read, most recently played first
    static List<RunInfo> Runs()
    {
        List<RunInfo> list = new List<RunInfo>();
        if (!Directory.Exists(Paths.Runs)) return list;
        string installId = ReadText(Path.Combine(Paths.SoulLink, "install-id.txt"));
        foreach (string dir in Directory.GetDirectories(Paths.Runs))
        {
            try
            {
                string runJson = Path.Combine(dir, "run.json");
                if (!File.Exists(runJson)) continue;
                Dictionary<string, object> run = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(runJson));
                Dictionary<string, object> game = Get(run, "game") as Dictionary<string, object>;
                string gameId = Get(game, "id") as string, hack = Get(game, "hackId") as string;
                if (gameId == null || !GameNames.ContainsKey(gameId)) continue;
                Dictionary<string, object> outputs = Get(run, "outputs") as Dictionary<string, object>;
                if (outputs == null || outputs.Count == 0) continue;
                string slot = MySlot(dir, installId);
                if (slot == null && outputs.Count == 1) slot = outputs.Keys.First();
                Dictionary<string, object> mine = slot == null ? null : Get(outputs, slot) as Dictionary<string, object>;
                string rom = Get(mine, "rom") as string;
                if (rom == null || !File.Exists(Path.Combine(dir, rom))) continue;
                string doc = Path.Combine(dir, "doc.json");
                string log = Get(mine, "log") as string;
                list.Add(new RunInfo {
                    Id = Path.GetFileName(dir), Dir = dir, Slot = slot, Rom = Path.Combine(dir, rom),
                    Log = log == null ? null : Path.Combine(dir, log),
                    Name = (Get(run, "name") as string) ?? Path.GetFileName(dir),
                    Game = hack == "volt-white-2-redux" ? "Volt White 2 Redux" : "Pokémon " + GameNames[gameId],
                    Active = File.Exists(doc) ? File.GetLastWriteTimeUtc(doc) : File.GetLastWriteTimeUtc(runJson) });
            }
            catch { }                                              // half-written run: skip
        }
        return list.OrderByDescending(r => r.Active).ToList();
    }

    public static string RunList()
    {
        return Json.Serialize(Runs().Select(r => new Dictionary<string, object> {
            { "id", r.Id }, { "name", r.Name }, { "game", r.Game } }).ToList());
    }

    // ---- shops: what the randomizer put in each shop (spoiler log) + the places this player has been ----
    // souldew only keeps the current place ("where:<slot>"), so the tray writes every new place it sees to
    // visited\<run>.txt while you play; encounter areas ("area:…") count as visited too.
    static DateTime lastTrack = DateTime.MinValue;

    public static void TrackVisits()
    {
        if ((DateTime.UtcNow - lastTrack).TotalSeconds < 10) return;
        lastTrack = DateTime.UtcNow;
        foreach (RunInfo r in Runs().Where(x => (DateTime.UtcNow - x.Active).TotalHours < 2))
        {
            try
            {
                Dictionary<string, object> doc = ReadDoc(r.Dir);
                if (doc == null) continue;
                Dictionary<string, object> where = Get(Get(doc, "where:" + r.Slot) as Dictionary<string, object>, "v") as Dictionary<string, object>;
                string place = Get(where, "name") as string;
                if (string.IsNullOrEmpty(place)) continue;
                string file = VisitedFile(r.Id);
                HashSet<string> seen = new HashSet<string>(File.Exists(file) ? File.ReadAllLines(file, Encoding.UTF8) : new string[0]);
                if (seen.Add(place)) File.AppendAllText(file, place + Environment.NewLine, Encoding.UTF8);
            }
            catch (Exception e) { Log.Write("visit tracking: " + e.Message); }
        }
    }

    static string VisitedFile(string runId)
    {
        string dir = Path.Combine(Paths.Home, "visited");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, runId + ".txt");
    }

    static Dictionary<string, object> ReadDoc(string dir)
    {
        string p = Path.Combine(dir, "doc.json");
        if (!File.Exists(p)) return null;
        using (FileStream f = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (StreamReader rd = new StreamReader(f, Encoding.UTF8))
            return Json.Deserialize<Dictionary<string, object>>(rd.ReadToEnd());
    }

    public static string RunShops(string id)
    {
        RunInfo r = Runs().FirstOrDefault(x => x.Id == id);
        if (r == null) return Json.Serialize(new Dictionary<string, object> { { "error", "run not found" } });
        // shops from the spoiler log: "--Shops--", then blocks of "<shop name>" + "- <item>" lines
        List<object> shops = new List<object>();
        if (r.Log != null && File.Exists(r.Log))
        {
            string text = File.ReadAllText(r.Log, Encoding.UTF8);
            int at = text.IndexOf("--Shops--", StringComparison.Ordinal);
            if (at >= 0)
            {
                string name = null; List<string> items = null;
                foreach (string raw in text.Substring(at + 9).Split('\n'))
                {
                    string line = raw.TrimEnd('\r');
                    if (line.StartsWith("--")) break;
                    if (line.StartsWith("- ")) { if (items != null) items.Add(line.Substring(2).Trim()); continue; }
                    if (line.Trim().Length == 0) continue;
                    if (name != null && items.Count > 0) shops.Add(new object[] { name, items });
                    name = line.Trim(); items = new List<string>();
                }
                if (name != null && items.Count > 0) shops.Add(new object[] { name, items });
            }
        }
        // places: tracked visits + encounter areas + where you are now
        HashSet<string> places = new HashSet<string>();
        string vf = VisitedFile(r.Id);
        if (File.Exists(vf)) foreach (string l in File.ReadAllLines(vf, Encoding.UTF8)) if (l.Trim().Length > 0) places.Add(l.Trim());
        try
        {
            Dictionary<string, object> doc = ReadDoc(r.Dir);
            if (doc != null)
                foreach (KeyValuePair<string, object> kv in doc)
                {
                    Dictionary<string, object> v = Get(kv.Value as Dictionary<string, object>, "v") as Dictionary<string, object>;
                    string n = Get(v, "name") as string;
                    if (n != null && (kv.Key.StartsWith("area:") || kv.Key == "where:" + r.Slot)) places.Add(n);
                }
        }
        catch { }
        return Json.Serialize(new Dictionary<string, object> {
            { "shops", shops }, { "places", places.ToList() }, { "log", r.Log != null && File.Exists(r.Log) } });
    }

    // ---- roster for the team builder: every Pokémon this player caught in the run, still alive ----
    // souldew doesn't keep the PC boxes, but it records each catch ("enc:<area>:<slot>", outcome "caught"),
    // evolutions ("evolve" feed per slot + area) and deaths ("death" feed per area – the pair died).
    public static string RunRoster(string id)
    {
        RunInfo r = Runs().FirstOrDefault(x => x.Id == id);
        if (r == null) return Json.Serialize(new Dictionary<string, object> { { "error", "run not found" } });
        Dictionary<string, object> doc = ReadDoc(r.Dir);
        List<object> list = new List<object>();
        if (doc == null) return Json.Serialize(new Dictionary<string, object> { { "roster", list } });
        HashSet<string> deadAreas = new HashSet<string>();
        List<Dictionary<string, object>> evolves = new List<Dictionary<string, object>>();
        Dictionary<string, string> areaNames = new Dictionary<string, string>();
        foreach (KeyValuePair<string, object> kv in doc)
        {
            Dictionary<string, object> v = Get(kv.Value as Dictionary<string, object>, "v") as Dictionary<string, object>;
            if (v == null) continue;
            if (kv.Key.StartsWith("area:")) areaNames[kv.Key.Substring(5)] = Get(v, "name") as string;
            if (!kv.Key.StartsWith("feed:")) continue;
            string type = Get(v, "type") as string, area = Get(v, "area") as string;
            if (type == "death" && area != null) deadAreas.Add(area);
            if (type == "evolve" && Get(v, "slot") as string == r.Slot) evolves.Add(v);
        }
        foreach (KeyValuePair<string, object> kv in doc)
        {
            string[] parts = kv.Key.Split(':');
            if (parts.Length != 3 || parts[0] != "enc" || parts[2] != r.Slot) continue;
            Dictionary<string, object> v = Get(kv.Value as Dictionary<string, object>, "v") as Dictionary<string, object>;
            if (v == null || Get(v, "outcome") as string != "caught" || !(Get(v, "species") is int)) continue;
            string area = parts[1];
            int species = (int)Get(v, "species");
            long latest = 0;                                       // newest evolution of the catch from this area
            foreach (Dictionary<string, object> e in evolves)
            {
                if (Get(e, "area") as string != area) continue;
                long at = Convert.ToInt64(Get(e, "at") ?? 0L);
                Dictionary<string, object> to = Get(Get(Get(e, "msg") as Dictionary<string, object>, "vars") as Dictionary<string, object>, "to") as Dictionary<string, object>;
                if (at >= latest && Get(to, "species") is int) { latest = at; species = (int)Get(to, "species"); }
            }
            string an;
            areaNames.TryGetValue(area, out an);
            list.Add(new Dictionary<string, object> {
                { "key", Get(v, "key") }, { "area", area }, { "place", an ?? (area == "starter" ? "Starter" : area) },
                { "species", species }, { "nick", Get(v, "nickname") }, { "level", Get(v, "level") },
                { "form", Get(v, "form") }, { "dead", deadAreas.Contains(area) } });
        }
        return Json.Serialize(new Dictionary<string, object> { { "roster", list } });
    }

    // PC boxes from the run's in-game save (souldew doesn't keep them) – as of the last in-game save
    public static string RunPc(string id)
    {
        RunInfo r = Runs().FirstOrDefault(x => x.Id == id);
        if (r == null) return Json.Serialize(new Dictionary<string, object> { { "error", "run not found" } });
        try
        {
            string save = SaveReader.FindSave(r.Dir, r.Id, r.Slot, r.Rom);
            if (save == null) return Json.Serialize(new Dictionary<string, object> { { "error", "no save yet – save in the game once" } });
            return Json.Serialize(new Dictionary<string, object> {
                { "saved", File.GetLastWriteTime(save).ToString("yyyy-MM-dd HH:mm") }, { "boxes", SaveReader.ReadBoxes(save) } });
        }
        catch (Exception e)
        {
            Log.Write("pc for " + id + " failed: " + e.Message);
            return Json.Serialize(new Dictionary<string, object> { { "error", e.Message } });
        }
    }

    public static string RunDex(string id)
    {
        RunInfo r = Runs().FirstOrDefault(x => x.Id == id);
        if (r == null) return Json.Serialize(new Dictionary<string, object> { { "error", "run not found" } });
        try { return DexReader.ForRom(r.Rom, r.Game); }
        catch (Exception e)
        {
            Log.Write("dex for " + r.Rom + " failed: " + e);
            return Json.Serialize(new Dictionary<string, object> { { "error", e.Message } });
        }
    }

    // Live team for the app's Pokédex tab: souldew keeps it in doc.json under "live:<my slot>" (and the current
    // area under "where:<my slot>"). Uses the given run, else the run whose doc.json changed last. JSON or null.
    public static string LiveParty(string runId)
    {
        if (!Directory.Exists(Paths.Runs)) return null;
        string installId = ReadText(Path.Combine(Paths.SoulLink, "install-id.txt"));
        foreach (string dir in Directory.GetDirectories(Paths.Runs)
                     .Where(d => File.Exists(Path.Combine(d, "doc.json")))
                     .Where(d => string.IsNullOrEmpty(runId) || Path.GetFileName(d) == runId)
                     .OrderByDescending(d => File.GetLastWriteTimeUtc(Path.Combine(d, "doc.json"))))
        {
            string slot = MySlot(dir, installId) ?? OnlySlot(dir);
            if (slot == null) continue;
            try
            {
                string text;
                using (FileStream f = new FileStream(Path.Combine(dir, "doc.json"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (StreamReader r = new StreamReader(f, Encoding.UTF8))
                    text = r.ReadToEnd();
                Dictionary<string, object> doc = Json.Deserialize<Dictionary<string, object>>(text);
                Dictionary<string, object> live = Get(Get(doc, "live:" + slot) as Dictionary<string, object>, "v") as Dictionary<string, object>;
                Dictionary<string, object> where = Get(Get(doc, "where:" + slot) as Dictionary<string, object>, "v") as Dictionary<string, object>;
                string runName = null;
                try
                {
                    Dictionary<string, object> run = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(Path.Combine(dir, "run.json")));
                    runName = Get(run, "name") as string;
                }
                catch { }
                return Json.Serialize(new Dictionary<string, object> {
                    { "run", runName }, { "location", Get(where, "name") },
                    { "party", Get(live, "party") }, { "at", Get(live, "at") },
                    // the battle souldew sees right now: { kind: "wild"|"trainer", species, level } (none outside battles)
                    { "fight", Get(where, "fight") }, { "whereAt", Get(where, "at") } });
            }
            catch { return null; }                                 // being written: the page asks again soon
        }
        return null;
    }

    // a run with a single player (no me.json needed)
    static string OnlySlot(string dir)
    {
        try
        {
            Dictionary<string, object> run = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(Path.Combine(dir, "run.json")));
            Dictionary<string, object> outputs = Get(run, "outputs") as Dictionary<string, object>;
            return outputs != null && outputs.Count == 1 ? outputs.Keys.First() : null;
        }
        catch { return null; }
    }

    // souldew's me.json says which seat this install plays: { "installs": { "<install-id>": { "slot": "p1" } } }
    static string MySlot(string dir, string installId)
    {
        try
        {
            string me = Path.Combine(dir, "me.json");
            if (installId == null || !File.Exists(me)) return null;
            Dictionary<string, object> j = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(me));
            Dictionary<string, object> installs = Get(j, "installs") as Dictionary<string, object>;
            Dictionary<string, object> mine = installs == null ? null : Get(installs, installId.Trim()) as Dictionary<string, object>;
            return mine == null ? null : Get(mine, "slot") as string;
        }
        catch { return null; }
    }

    static object Get(Dictionary<string, object> d, string k)
    {
        object v;
        return d != null && d.TryGetValue(k, out v) ? v : null;
    }

    static string ReadText(string p) { try { return File.Exists(p) ? File.ReadAllText(p).Trim() : null; } catch { return null; } }

    static string Sha1(string path)
    {
        using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (SHA1 h = SHA1.Create())
            return BitConverter.ToString(h.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
    }
}

// ------------------------------------------------------------------------------------------------
// The randomizer itself (same rules as the app page): legendary slots -> random legendary/mythical,
// everything else -> random species from all 649 with no repeats, never the original species.
static class Patcher
{
    class Enc { public string Name, Kind, Group; public List<int[]> Offsets = new List<int[]>(); }
    static List<Enc> encounters;
    static List<string> names;
    static List<int> legendary;
    static readonly string[] Starters = { "Snivy", "Tepig", "Oshawott" };
    const int StarterOverlayFile = 316, EggCycles = 0x13, FastEggCycles = 0;

    static void LoadData()
    {
        if (encounters != null) return;
        string text;
        using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("data.json"))
        using (StreamReader r = new StreamReader(s, Encoding.UTF8))
            text = r.ReadToEnd();
        Dictionary<string, object> d = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Dictionary<string, object>>(text);
        encounters = new List<Enc>();
        foreach (Dictionary<string, object> e in (ArrayList)d["encounters"])
        {
            Enc enc = new Enc { Name = (string)e["name"], Kind = (string)e["kind"], Group = e["group"] as string };
            foreach (ArrayList o in (ArrayList)e["offsets"])
                enc.Offsets.Add(new[] { Convert.ToInt32(o[0]), Convert.ToInt32(o[1]), Convert.ToInt32(o[2]) });
            encounters.Add(enc);
        }
        names = ((ArrayList)d["names"]).Cast<object>().Select(x => (string)x).ToList();
        legendary = ((ArrayList)d["legendary"]).Cast<object>().Select(x => Convert.ToInt32(x)).ToList();
    }

    public static bool PatchFile(string path, Settings settings, out string message)
    {
        LoadData();
        byte[] rom;
        using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            rom = new byte[f.Length];
            int read = 0;
            while (read < rom.Length) { int n = f.Read(rom, read, rom.Length - read); if (n <= 0) break; read += n; }
        }
        Nds nds;
        int[] scripts;
        try { nds = new Nds(rom); scripts = nds.NarcMembers("a/0/5/6"); }
        catch { message = "not a Volt White 2 Redux ROM"; return false; }

        // resolve + check every offset
        Dictionary<Enc, List<int[]>> where = new Dictionary<Enc, List<int[]>>();   // [romOffset, originalSpecies]
        foreach (Enc e in encounters)
        {
            List<int[]> list = new List<int[]>();
            foreach (int[] o in e.Offsets)
            {
                if (o[0] >= scripts.Length / 2) { message = "not the expected Volt White 2 Redux version"; return false; }
                int off = scripts[2 * o[0]] + o[1];
                if (off + 2 > rom.Length || U16(rom, off) != o[2])
                {
                    message = "special encounters already changed or a different Redux version (" + e.Name + ")";
                    return false;
                }
                list.Add(new[] { off, o[2] });
            }
            where[e] = list;
        }

        List<Enc> chosen = encounters.Where(e => settings.Kinds.Contains(e.Kind)).ToList();
        Random rng = new Random(Guid.NewGuid().GetHashCode());
        Dictionary<string, int> picks = Pick(chosen, where, rng);
        Dictionary<int, byte[]> changes = new Dictionary<int, byte[]>();
        foreach (Enc e in chosen)
            foreach (int[] w in where[e])
                changes[w[0]] = new[] { (byte)(picks[e.Name] & 0xFF), (byte)(picks[e.Name] >> 8) };

        List<string> notes = new List<string>();
        if (settings.Kinds.Contains("egg") && settings.FastEggs)
        {
            int[] personal = nds.NarcMembers("a/0/1/6");
            foreach (Enc e in chosen.Where(x => x.Kind == "egg"))
                changes[personal[2 * picks[e.Name]] + EggCycles] = new[] { (byte)FastEggCycles };
            notes.Add("Gift eggs hatch within a few steps.");
        }
        if (settings.Kinds.Contains("starter") && settings.StarterScreen)
        {
            int[] newStarters = Starters.Select(n => picks[n]).ToArray();
            KeyValuePair<int, byte[]>? sc = StarterScreen(rom, nds, newStarters);
            Dictionary<int, byte[]> gfx = StarterGraphics(rom, nds, newStarters);
            if (sc.HasValue && gfx != null)
            {
                changes[sc.Value.Key] = sc.Value.Value;
                foreach (KeyValuePair<int, byte[]> g in gfx) changes[g.Key] = g.Value;
                notes.Add("Starter selection screen shows the new starters (names, cries and pictures).");
            }
            else notes.Add("Couldn't update the starter selection screen.");
        }

        if (settings.MaxFriendship)
        {
            // base friendship (byte 0x14) of every species/form entry -> 255
            int[] personal = nds.NarcMembers("a/0/1/6");
            for (int i = 1; i < personal.Length / 2; i++)
                if (personal[2 * i + 1] - personal[2 * i] == 0x4C) changes[personal[2 * i] + 0x14] = new byte[] { 255 };
            notes.Add("Every Pokemon starts with max friendship when caught or received.");
        }

        if (settings.RareCandies)
        {
            // works on the ROM with all changes applied; adds the moved script archive (at the end) + header bytes
            foreach (KeyValuePair<int, byte[]> c in changes) Array.Copy(c.Value, 0, rom, c.Key, c.Value.Length);
            Dictionary<int, byte[]> gift = ItemGift.Build(rom, 50, 999);
            if (gift != null)
            {
                foreach (KeyValuePair<int, byte[]> g in gift) changes[g.Key] = g.Value;
                notes.Add("999 Rare Candies right after receiving your starter.");
            }
            else notes.Add("Couldn't add the Rare Candies.");
        }

        // write only the changed bytes, in place (the moved script archive may extend the file)
        using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
            foreach (KeyValuePair<int, byte[]> c in changes.OrderBy(x => x.Key))
            {
                if (c.Key > f.Length)
                {
                    f.Position = f.Length;
                    byte[] fill = Enumerable.Repeat((byte)0xFF, (int)(c.Key - f.Length)).ToArray();
                    f.Write(fill, 0, fill.Length);
                }
                f.Position = c.Key;
                f.Write(c.Value, 0, c.Value.Length);
            }

        StringBuilder sp = new StringBuilder();
        sp.AppendLine("Weshonator 3000 – Volt White 2 Redux special encounters for " + Path.GetFileName(path));
        sp.AppendLine("Randomized: " + string.Join(", ", settings.Kinds.OrderBy(x => x)));
        foreach (string n in notes) sp.AppendLine(n);
        sp.AppendLine();
        foreach (Enc e in chosen)
            sp.AppendLine(e.Kind.PadRight(10) + " " + e.Name.PadRight(28) + " -> " + names[picks[e.Name]] +
                          (string.IsNullOrEmpty(e.Group) ? "" : "  [" + e.Group + "]"));
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(path),
                          Path.GetFileNameWithoutExtension(path) + " - Weshonator spoiler.txt"), sp.ToString(), Encoding.UTF8);

        message = chosen.Count + " special encounters randomized";
        return true;
    }

    static Dictionary<string, int> Pick(List<Enc> chosen, Dictionary<Enc, List<int[]>> where, Random rng)
    {
        List<int> others = Enumerable.Range(1, names.Count - 1).ToList();
        for (int i = others.Count - 1; i > 0; i--) { int j = rng.Next(i + 1); int t = others[i]; others[i] = others[j]; others[j] = t; }
        HashSet<int> used = new HashSet<int>();
        Dictionary<string, int> picks = new Dictionary<string, int>();
        foreach (Enc e in chosen)
        {
            HashSet<int> orig = new HashSet<int>(where[e].Select(w => w[1]));
            if (e.Kind == "legendary")
            {
                List<int> pool = legendary.Where(s => !orig.Contains(s)).ToList();
                picks[e.Name] = pool[rng.Next(pool.Count)];
            }
            else
            {
                int sp = others.First(s => !used.Contains(s) && !orig.Contains(s));
                used.Add(sp);
                picks[e.Name] = sp;
            }
        }
        return picks;
    }

    // The selection screen's Snivy/Tepig/Oshawott table lies as literal bytes in the compressed overlay;
    // replace in place only if decompressing proves nothing else changes.
    static KeyValuePair<int, byte[]>? StarterScreen(byte[] rom, Nds nds, int[] starters)
    {
        int s = nds.FatStart(StarterOverlayFile), e = nds.FatEnd(StarterOverlayFile);
        byte[] raw = new byte[e - s];
        Array.Copy(rom, s, raw, 0, raw.Length);
        byte[] old = { 0xEF, 0x01, 0xF2, 0x01, 0xF5, 0x01 };
        byte[] table = new byte[6];
        for (int i = 0; i < 3; i++) { table[2 * i] = (byte)(starters[i] & 0xFF); table[2 * i + 1] = (byte)(starters[i] >> 8); }
        int pos = Find(raw, old);
        if (pos < 0) return null;
        byte[] before = Blz.Decompress(raw);
        int at = Find(before, old);
        if (at < 0) return null;
        byte[] patched = (byte[])raw.Clone();
        Array.Copy(table, 0, patched, pos, 6);
        byte[] after = Blz.Decompress(patched);
        byte[] expected = (byte[])before.Clone();
        Array.Copy(table, 0, expected, at, 6);
        if (!after.SequenceEqual(expected)) return null;
        return new KeyValuePair<int, byte[]>(s + pos, table);
    }

    // Starter screen pictures + colours (a/2/0/2): files 12-14 pictures, 0/2/4 palettes, 1/3/5 darkened palettes.
    // Copies each new starter's front picture (a/0/0/4, file species*20) and colours (species*20+18), in place.
    static Dictionary<int, byte[]> StarterGraphics(byte[] rom, Nds nds, int[] starters)
    {
        int[] pokes = nds.NarcMembers("a/0/0/4"), screen = nds.NarcMembers("a/2/0/2");
        Dictionary<int, byte[]> changes = new Dictionary<int, byte[]>();
        for (int slot = 0; slot < 3; slot++)
        {
            int sp = starters[slot];
            int ps = pokes[2 * (sp * 20)], pe = pokes[2 * (sp * 20) + 1];
            int cs = pokes[2 * (sp * 20 + 18)], ce = pokes[2 * (sp * 20 + 18) + 1];
            byte[] packed = new byte[pe - ps];
            Array.Copy(rom, ps, packed, 0, packed.Length);
            byte[] pic = Lz.Decompress(packed);
            int tPic = screen[2 * (12 + slot)], tPicEnd = screen[2 * (12 + slot) + 1];
            int tPal = screen[2 * (2 * slot)], tPalEnd = screen[2 * (2 * slot) + 1];
            int tDark = screen[2 * (2 * slot + 1)], tDarkEnd = screen[2 * (2 * slot + 1) + 1];
            if (pic.Length != 4656 || Encoding.ASCII.GetString(pic, 0, 4) != "RGCN" || tPicEnd - tPic != 4656 ||
                Encoding.ASCII.GetString(rom, cs, 4) != "RLCN" || ce - cs < 0x28 + 32 ||
                tPalEnd - tPal != 552 || tDarkEnd - tDark != 552) return null;
            byte[] pixels = new byte[0x1200];
            Array.Copy(pic, 0x30, pixels, 0, pixels.Length);
            changes[tPic + 0x30] = pixels;
            byte[] normal = new byte[30], dark = new byte[30];
            for (int i = 1; i < 16; i++)
            {
                int c = U16(rom, cs + 0x28 + 2 * i), dc = Darken(c);
                normal[2 * i - 2] = (byte)(c & 0xFF); normal[2 * i - 1] = (byte)(c >> 8);
                dark[2 * i - 2] = (byte)(dc & 0xFF); dark[2 * i - 1] = (byte)(dc >> 8);
            }
            foreach (int[] t in new[] { new[] { tPal, 0 }, new[] { tDark, 1 } })
            {
                changes[t[0] + 0x28 + 2] = t[1] == 0 ? normal : dark;
                int row1 = t[0] + 0x28 + 32;
                bool used = false;
                for (int i = 0; i < 32; i++) if (rom[row1 + i] != 0) used = true;
                if (used) changes[row1 + 2] = normal;
            }
        }
        return changes;
    }

    static int Darken(int c)
    {
        Func<int, int> ch = v => (v * 10 + 32) / 80;
        return ch(c & 31) | (ch((c >> 5) & 31) << 5) | (ch((c >> 10) & 31) << 10);
    }

    static int Find(byte[] hay, byte[] needle)
    {
        for (int i = 0; i + needle.Length <= hay.Length; i++)
        {
            int k = 0;
            while (k < needle.Length && hay[i + k] == needle[k]) k++;
            if (k == needle.Length) return i;
        }
        return -1;
    }

    public static int U16(byte[] b, int o) { return b[o] | (b[o + 1] << 8); }
}

// ------------------------------------------------------------------------------------------------
// Nintendo DS file system (FNT + FAT) and NARC archives.
class Nds
{
    readonly byte[] b;
    readonly int fntOff, fatOff;
    readonly Dictionary<string, int> paths = new Dictionary<string, int>();

    public Nds(byte[] rom)
    {
        b = rom;
        fntOff = (int)U32(0x40);
        fatOff = (int)U32(0x48);
        Walk(0xF000, "", 0);
    }

    uint U32(int o) { return (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24)); }
    int U16(int o) { return b[o] | (b[o + 1] << 8); }

    void Walk(int dirId, string prefix, int depth)
    {
        if (depth > 32) throw new InvalidDataException("bad file table");
        int entry = fntOff + (dirId & 0xFFF) * 8;
        int pos = fntOff + (int)U32(entry), fileId = U16(entry + 4);
        while (true)
        {
            int len = b[pos++];
            if (len == 0) break;
            string name = Encoding.ASCII.GetString(b, pos, len & 0x7F);
            pos += len & 0x7F;
            if ((len & 0x80) != 0) { int sub = U16(pos); pos += 2; Walk(sub, prefix + name + "/", depth + 1); }
            else paths[prefix + name] = fileId++;
        }
    }

    public int FileId(string path) { return paths[path]; }

    public int MaxFatEnd()
    {
        int fatSize = (int)U32(0x4C), max = 0;
        for (int i = 0; i < fatSize / 8; i++) max = Math.Max(max, FatEnd(i));
        return max;
    }

    public int FatStart(int id) { return (int)U32(fatOff + 8 * id); }
    public int FatEnd(int id) { return (int)U32(fatOff + 8 * id + 4); }

    // [start0, end0, start1, end1, ...] absolute ROM offsets of every member
    public int[] NarcMembers(string path)
    {
        int start = FatStart(paths[path]);
        if (Encoding.ASCII.GetString(b, start, 4) != "NARC") throw new InvalidDataException("not a NARC");
        int pos = start + U16(start + 0x0C);
        int btafSize = (int)U32(pos + 4), count = U16(pos + 8);
        int[] m = new int[2 * count];
        int gmifPos = pos + btafSize;
        gmifPos += (int)U32(gmifPos + 4);
        int data = gmifPos + 8;
        for (int i = 0; i < count; i++)
        {
            m[2 * i] = data + (int)U32(pos + 12 + 8 * i);
            m[2 * i + 1] = data + (int)U32(pos + 16 + 8 * i);
        }
        return m;
    }
}

// ------------------------------------------------------------------------------------------------
// Give items right after the starter: the 6-byte "set var 0x8025 = 0" in script 854 @0x621 becomes a jump
// to code appended to that script (original instruction, give item via std 0x0AF5, jump back). The script
// archive grows, so it is rebuilt and placed after the last file; FAT entry, used size and header CRC updated.
// Returns the writes to make (offset -> bytes), or null if the script doesn't look as expected.
static class ItemGift
{
    static void Put16(List<byte> l, int v) { l.Add((byte)(v & 0xFF)); l.Add((byte)((v >> 8) & 0xFF)); }
    static void Put32(List<byte> l, int v) { l.AddRange(BitConverter.GetBytes(v)); }

    // Volt White 2 Redux: Bianca's starter script 854, "set var 0x8025 = 0" at 0x621
    public static Dictionary<int, byte[]> Build(byte[] rom, int item, int amount)
    {
        return Build(rom, "a/0/5/6", 854, 0x621, item, amount);
    }

    // Other Gen 5 games: the starter script gives the chosen Pokémon with 0x010C/0x010E (species in a variable V)
    // and right after clears V ("28 00 V 00 00") – that instruction is the hook.
    // Black/White: script 782 of a/0/5/7; Black 2/White 2: script 854 of a/0/5/6.
    public static Dictionary<int, byte[]> BuildForGame(byte[] rom, int item, int amount, out string why)
    {
        string code = Encoding.ASCII.GetString(rom, 0x0C, 3);
        string narc = code == "IRA" || code == "IRB" ? "a/0/5/7" : code == "IRE" || code == "IRD" ? "a/0/5/6" : null;
        int script = narc == "a/0/5/7" ? 782 : 854;
        why = null;
        if (narc == null) { why = "not Black/White or Black 2/White 2"; return null; }
        int[] m;
        try { m = new Nds(rom).NarcMembers(narc); } catch { why = "no script archive"; return null; }
        if (m.Length / 2 <= script) { why = "unexpected script archive"; return null; }
        int s = m[2 * script], e = m[2 * script + 1], hook = -1;
        for (int k = s; k + 10 <= e && hook < 0; k++)
        {
            if (rom[k + 1] != 0x01 || (rom[k] != 0x0C && rom[k] != 0x0E) || rom[k + 3] != 0x80 || rom[k + 5] != 0x80) continue;
            int v = rom[k + 4];                                // species variable (low byte, 0x80xx)
            for (int j = k + 6; j + 6 <= e && j < k + 30; j++)
                if (rom[j] == 0x28 && rom[j + 1] == 0 && rom[j + 2] == v && rom[j + 3] == 0x80 && rom[j + 4] == 0 && rom[j + 5] == 0)
                { hook = j - s; break; }
        }
        if (hook < 0) { why = "starter script not found"; return null; }
        Dictionary<int, byte[]> w = Build(rom, narc, script, hook, item, amount);
        if (w == null) why = "no room in the ROM";
        return w;
    }

    static Dictionary<int, byte[]> Build(byte[] rom, string narcPath, int Script, int Hook, int item, int amount)
    {
        Nds nds = new Nds(rom);
        int fid = nds.FileId(narcPath);
        int start = nds.FatStart(fid), end = nds.FatEnd(fid);
        byte[] narc = new byte[end - start];
        Array.Copy(rom, start, narc, 0, narc.Length);
        int[] m = new Nds(rom).NarcMembers(narcPath);
        List<byte[]> blobs = new List<byte[]>();
        for (int i = 0; i < m.Length / 2; i++)
        {
            byte[] b = new byte[m[2 * i + 1] - m[2 * i]];
            Array.Copy(rom, m[2 * i], b, 0, b.Length);
            blobs.Add(b);
        }
        byte[] script = blobs[Script];
        if (Hook + 6 > script.Length || script[Hook] != 0x28 || script[Hook + 1] != 0 || script[Hook + 3] != 0x80 ||
            script[Hook + 4] != 0 || script[Hook + 5] != 0) return null;           // "set var 0x80xx = 0"
        byte[] HookBytes = script.Skip(Hook).Take(6).ToArray();

        int codeAt = script.Length;
        List<byte> body = new List<byte>(HookBytes);
        body.AddRange(new byte[] { 0x09, 0x00, 0x00, 0x80, 0x09, 0x00, 0x01, 0x80, 0x2A, 0x00, 0x00, 0x80 });
        Put16(body, item);
        body.AddRange(new byte[] { 0x2A, 0x00, 0x01, 0x80 });
        Put16(body, amount);
        body.AddRange(new byte[] { 0x1C, 0x00, 0xF5, 0x0A, 0x0A, 0x00, 0x01, 0x80, 0x0A, 0x00, 0x00, 0x80, 0x1E, 0x00 });
        Put32(body, (Hook + 6) - (codeAt + body.Count + 4));
        List<byte> ns = new List<byte>(script);
        ns.AddRange(body);
        byte[] jump = new byte[6];
        jump[0] = 0x1E;
        Array.Copy(BitConverter.GetBytes(codeAt - (Hook + 6)), 0, jump, 2, 4);
        for (int i = 0; i < 6; i++) ns[Hook + i] = jump[i];
        blobs[Script] = ns.ToArray();

        byte[] newNarc = RebuildNarc(narc, blobs);
        int used = Math.Max(nds.MaxFatEnd(), BitConverter.ToInt32(rom, 0x80));
        int newStart = (used + 0x1FF) & ~0x1FF, newEnd = newStart + newNarc.Length;
        if ((long)newEnd > (128L * 1024) << rom[0x14]) return null;

        Dictionary<int, byte[]> w = new Dictionary<int, byte[]>();
        w[newStart] = newNarc;
        int fat = BitConverter.ToInt32(rom, 0x48);
        List<byte> entry = new List<byte>(); Put32(entry, newStart); Put32(entry, newEnd);
        w[fat + 8 * fid] = entry.ToArray();
        byte[] header = new byte[0x15E];
        Array.Copy(rom, header, header.Length);
        Array.Copy(BitConverter.GetBytes(Math.Max(BitConverter.ToInt32(rom, 0x80), newEnd)), 0, header, 0x80, 4);
        if (fat + 8 * fid < 0x15E) throw new InvalidDataException("unexpected FAT position");
        w[0x80] = header.Skip(0x80).Take(4).ToArray();
        int crc = Crc16(header);
        w[0x15E] = new[] { (byte)(crc & 0xFF), (byte)(crc >> 8) };
        return w;
    }

    static byte[] RebuildNarc(byte[] narc, List<byte[]> members)
    {
        int btafSize = BitConverter.ToInt32(narc, 0x14), btnf = 0x10 + btafSize;
        int btnfLen = BitConverter.ToInt32(narc, btnf + 4);
        List<byte> data = new List<byte>();
        List<int[]> entries = new List<int[]>();
        foreach (byte[] mb in members)
        {
            entries.Add(new[] { data.Count, data.Count + mb.Length });
            data.AddRange(mb);
            while (data.Count % 4 != 0) data.Add(0xFF);
        }
        List<byte> body = new List<byte>(Encoding.ASCII.GetBytes("BTAF"));
        Put32(body, 12 + 8 * members.Count);
        Put16(body, members.Count); Put16(body, 0);
        foreach (int[] e in entries) { Put32(body, e[0]); Put32(body, e[1]); }
        for (int i = 0; i < btnfLen; i++) body.Add(narc[btnf + i]);
        body.AddRange(Encoding.ASCII.GetBytes("GMIF"));
        Put32(body, 8 + data.Count);
        body.AddRange(data);
        List<byte> out_ = new List<byte>();
        for (int i = 0; i < 8; i++) out_.Add(narc[i]);
        Put32(out_, 0x10 + body.Count);
        for (int i = 12; i < 16; i++) out_.Add(narc[i]);
        out_.AddRange(body);
        return out_.ToArray();
    }

    static int Crc16(byte[] b)
    {
        int crc = 0xFFFF;
        foreach (byte x in b)
        {
            crc ^= x;
            for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xA001 : crc >> 1;
        }
        return crc;
    }
}

// Nintendo LZ10 / LZ11 decompression (Pokemon graphics archive)
static class Lz
{
    public static byte[] Decompress(byte[] d)
    {
        int kind = d[0], size = d[1] | (d[2] << 8) | (d[3] << 16), pos = 4;
        if (size == 0) { size = BitConverter.ToInt32(d, 4); pos = 8; }
        if (kind != 0x10 && kind != 0x11) return (byte[])d.Clone();
        byte[] o = new byte[size];
        int n = 0;
        while (n < size)
        {
            int flags = d[pos++];
            for (int bit = 0; bit < 8 && n < size; bit++)
            {
                if ((flags & (0x80 >> bit)) == 0) { o[n++] = d[pos++]; continue; }
                int b0 = d[pos], len, disp;
                if (kind == 0x10) { len = (b0 >> 4) + 3; disp = (((b0 & 0xF) << 8) | d[pos + 1]) + 1; pos += 2; }
                else if ((b0 >> 4) == 0) { len = (((b0 & 0xF) << 4) | (d[pos + 1] >> 4)) + 0x11; disp = (((d[pos + 1] & 0xF) << 8) | d[pos + 2]) + 1; pos += 3; }
                else if ((b0 >> 4) == 1) { len = (((b0 & 0xF) << 12) | (d[pos + 1] << 4) | (d[pos + 2] >> 4)) + 0x111; disp = (((d[pos + 2] & 0xF) << 8) | d[pos + 3]) + 1; pos += 4; }
                else { len = (b0 >> 4) + 1; disp = (((b0 & 0xF) << 8) | d[pos + 1]) + 1; pos += 2; }
                for (int k = 0; k < len && n < size; k++, n++) o[n] = o[n - disp];
            }
        }
        return o;
    }
}

static class Blz
{
    public static byte[] Decompress(byte[] data)
    {
        int n = data.Length;
        uint endInfo = BitConverter.ToUInt32(data, n - 8);
        int incLen = BitConverter.ToInt32(data, n - 4);
        if (incLen == 0) return (byte[])data.Clone();
        int headerLen = (int)(endInfo >> 24), encLen = (int)(endInfo & 0xFFFFFF);
        byte[] o = new byte[n + incLen];
        Array.Copy(data, o, n);
        int src = n - headerLen, dst = o.Length, stop = n - encLen;
        while (src > stop)
        {
            int flags = o[--src];
            for (int i = 0; i < 8; i++)
            {
                if (src <= stop) break;
                if ((flags & 0x80) != 0)
                {
                    int b1 = o[--src], b2 = o[--src];
                    int disp = (((b1 & 0xF) << 8) | b2) + 3;
                    for (int k = (b1 >> 4) + 3; k > 0; k--) { dst--; o[dst] = o[dst + disp]; }
                }
                else o[--dst] = o[--src];
                flags = (flags << 1) & 0xFF;
            }
        }
        return o;
    }
}
