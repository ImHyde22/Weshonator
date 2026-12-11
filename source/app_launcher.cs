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
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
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

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    // sharp on scaled screens (laptops at 125 % / 150 %): without this Windows draws the app at 100 % and stretches it
    static void DpiAware()
    {
        try { if (SetProcessDpiAwarenessContext(new IntPtr(-4))) return; } catch { }      // per monitor v2 (Windows 10 1703+)
        try { SetProcessDPIAware(); } catch { }
    }
    // how much the screen is scaled (1 = 100 %, 1.5 = 150 %)
    public static float DpiScale()
    {
        try { using (System.Drawing.Graphics g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero)) return Math.Max(1f, g.DpiX / 96f); } catch { return 1f; }
    }

    [STAThread]                                        // must stay right above Main: WebView2 needs this thread mode
    static int Main(string[] args)
    {
        // Started from inside another app's package (e.g. a tool running in the Claude app): Windows would quietly redirect
        // everything Weshonator writes to %LOCALAPPDATA% into that app's private copy – profile, friends, runs and saves would
        // seem to vanish the next time Weshonator starts normally. So start again outside it (through WMI) and leave.
        bool trayStart = args.Length == 0 || args[0] == "--background" || !args[0].StartsWith("--");
        if (trayStart && !args.Contains("--relaunched") && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WESHONATOR_HOME"))
            && PackageGuard.Redirected())
        {
            if (PackageGuard.Relaunch(args)) return 0;
            Log.Write("warning: this copy runs inside another app's package – its files may land in that app's private folder");
        }
        DpiAware();
        Embedded.Install();                            // the packed WebView2 libraries
        try
        {
            if (args.Length >= 2 && args[0] == "--patch")
            {
                string msg;
                bool ok = Patcher.PatchFile(args[1], Settings.Load(), out msg);
                Log.Write("--patch " + args[1] + ": " + msg);
                return ok ? 0 : 1;
            }
            if (args.Length >= 2 && args[0] == "--play") return EmuWindow.Play(args[1]);   // the game window (own process)
            if (args.Length >= 4 && args[0] == "--embed") return EmuWindow.Embed(args[1], int.Parse(args[2]), args[3], args.Length >= 5 ? args[4] : null);   // the game for the app page
            if (args.Length >= 3 && args[0] == "--partner-sim")    // testing: play the partner of an invite code
            {
                string msg;
                try { msg = SoulLink.PartnerSim(args[1], args.Length > 3 && args[3] == "cleanup"); } catch (Exception e) { msg = "FAIL " + e; }
                File.WriteAllText(args[2], msg, new UTF8Encoding(false));
                return 0;
            }
            if (args.Length >= 2 && args[0] == "--relay-test")     // testing: SoulLink relays + encryption
            {
                string msg;
                try { msg = SoulLink.RelayTest(); } catch (Exception e) { msg = "FAIL " + e; }
                File.WriteAllText(args[1], msg, new UTF8Encoding(false));
                return 0;
            }
            if (args.Length >= 4 && args[0] == "--live-test")       // testing: what the live reader sees after N frames
            {
                string msg;
                try { msg = EmuWindow.LiveTest(args[1], int.Parse(args[2]), args[3]); } catch (Exception e) { msg = "FAIL " + e; }
                File.WriteAllText(args[3] + ".txt", msg, new UTF8Encoding(false));
                return 0;
            }
            if (args.Length >= 4 && args[0] == "--play-test")       // testing: run N frames headless, save the last frame
            {
                string msg;
                try { msg = EmuWindow.Test(args[1], int.Parse(args[2]), args[3]); } catch (Exception e) { msg = "FAIL " + e; }
                File.WriteAllText(args[3] + ".txt", msg, new UTF8Encoding(false));
                return 0;
            }
            if (args.Length >= 3 && args[0] == "--options-test")    // testing: Battle style Set + Text speed Fast into a save copy
            {
                string msg;
                try { msg = "OK " + (SaveEditor.SetOptions7(args[1], true, true) ?? "null"); } catch (Exception e) { msg = "FAIL " + e; }
                File.WriteAllText(args[2], msg, new UTF8Encoding(false));
                return 0;
            }
            if (args.Length >= 3 && args[0] == "--coop-texts")       // testing: the co-op waiting lines into a ROM copy (rom, out)
            {
                string msg;
                try { msg = Bb2Randomizer.CoopWaitText(args[1]); } catch (Exception e) { msg = "FAIL " + e; }
                File.WriteAllText(args[2], msg, new UTF8Encoding(false));
                return 0;
            }
            if (args.Length >= 5 && args[0] == "--take-files")       // testing: files of one ROM into another (rom, donor, "a/0/1/6,…", out)
            {
                string msg;
                try { msg = Bb2Randomizer.TakeFiles(args[1], args[2], args[3].Split(',')); } catch (Exception e) { msg = "FAIL " + e; }
                File.WriteAllText(args[4], msg, new UTF8Encoding(false));
                return 0;
            }
            if (args.Length >= 5 && args[0] == "--coop-doubles")     // testing: co-op story doubles in a ROM copy (rom, ids "a,b", seed, out)
            {
                string msg;
                try { msg = Bb2Randomizer.CoopStoryDoubles(args[1], args[2].Split(',').Select(int.Parse), long.Parse(args[3])); } catch (Exception e) { msg = "FAIL " + e; }
                File.WriteAllText(args[4], msg, new UTF8Encoding(false));
                return 0;
            }
            if (args.Length >= 3 && args[0] == "--test-doubles")    // testing: every trainer a double battle, in a ROM copy (in place)
            {
                string msg;
                try { msg = Bb2Randomizer.TestAllDoubles(args[1]); } catch (Exception e) { msg = "FAIL " + e; }
                File.WriteAllText(args[2], msg, new UTF8Encoding(false));
                return 0;
            }
            if (args.Length >= 3 && args[0] == "--save-test")       // testing: save editor round trip (writes nothing)
            {
                string msg;
                try { msg = "OK " + SaveEditor.SelfTest(args[1], args.Length >= 4 ? args[3] : null); } catch (Exception e) { msg = "FAIL " + e; }
                File.WriteAllText(args[2], msg, new UTF8Encoding(false));
                return 0;
            }
            if (args.Length >= 4 && args[0] == "--save-apply")      // testing: apply edits (JSON file) to a save copy
            {
                string msg;
                try { msg = "OK " + SaveEditor.Apply(args[1], new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Dictionary<string, object>>(File.ReadAllText(args[2])), args.Length >= 5 ? args[4] : null); }
                catch (Exception e) { msg = "FAIL " + e; }
                File.WriteAllText(args[3], msg, new UTF8Encoding(false));
                return 0;
            }
            if (args.Length >= 3 && args[0] == "--save-load")       // testing: what the editor reads, as JSON
            {
                try { File.WriteAllText(args[2], new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(SaveEditor.Load(args[1], args.Length >= 4 ? args[3] : null)), new UTF8Encoding(false)); }
                catch (Exception e) { File.WriteAllText(args[2], "FAIL " + e); }
                return 0;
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
                if (!background && !Window.AskTray()) Window.Open(true);
                return 0;
            }
            Updater.CleanUpOld();                      // the old copy has closed by now
            new Thread(() => { try { Watcher.CleanUpLeftovers(); } catch (Exception e) { Log.Write("clean-up failed: " + e.Message); } }) { IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start();
            Sync.Start();
            Application.EnableVisualStyles();
            AppHost.Init();
            if (!background) Window.Open();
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
// is this process running in an app package's context (its AppData writes are redirected)? Then restart outside it.
static class PackageGuard
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetCurrentPackageFullName(ref int length, StringBuilder name);
    static bool InPackage()
    {
        try { int len = 0; return GetCurrentPackageFullName(ref len, null) != 15700; }   // 15700 = APPMODEL_ERROR_NO_PACKAGE
        catch { return false; }                                                         // older Windows: no packages
    }
    // the sure test: make a new file in the home folder and look whether Windows put it into some package's private copy instead
    static bool WritesRedirected()
    {
        string name = ".probe-" + Guid.NewGuid().ToString("N"), probe = Path.Combine(Paths.Home, name);
        try
        {
            File.WriteAllText(probe, "probe");
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string packages = Path.Combine(local, "Packages");
            if (!Directory.Exists(packages)) return false;
            foreach (string p in Directory.GetDirectories(packages))
                if (File.Exists(Path.Combine(p, "LocalCache", "Local", "Weshonator3000", name))) return true;
            return false;
        }
        catch { return false; }
        finally { try { File.Delete(probe); } catch { } }
    }
    public static bool Redirected() { return InPackage() || WritesRedirected(); }
    public static bool Relaunch(string[] args)
    {
        try
        {
            string cmd = "\"" + Application.ExecutablePath + "\"" + string.Concat(args.Select(a => " \"" + a.Replace("\"", "") + "\"")) + " --relaunched";
            using (System.Management.ManagementClass pc = new System.Management.ManagementClass("Win32_Process"))
            {
                object[] inArgs = { cmd, Path.GetDirectoryName(Application.ExecutablePath), null, null };
                object rc = pc.InvokeMethod("Create", inArgs);
                return Convert.ToInt32(rc) == 0;
            }
        }
        catch { return false; }                                                         // then just run here
    }
}

static class Paths
{
    // Saving a file so a crash or power cut leaves either the old file or the new one, never a cut-off one: the new
    // content goes to "<file>.tmp" (flushed to the disk), then replaces the file in one step. The file is never missing.
    public static void WriteSafe(string path, string text) { WriteSafe(path, new UTF8Encoding(false).GetBytes(text)); }
    public static void WriteSafe(string path, byte[] data)
    {
        string tmp = path + ".tmp";
        using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        { fs.Write(data, 0, data.Length); fs.Flush(true); }
        if (!File.Exists(path)) { File.Move(tmp, path); return; }
        for (int i = 0; ; i++)
            try { File.Replace(tmp, path, null, true); return; }
            catch (IOException) { if (i >= 4) break; System.Threading.Thread.Sleep(40); }       // someone is reading it this moment
            catch (UnauthorizedAccessException) { break; }                                        // read-only file etc.
        File.Copy(tmp, path, true); File.Delete(tmp);                                             // the old way, if replacing can't work here
    }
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
    // Weshonator's own runs: <Home>\runs\<id>\ with run.json (souldew's shape: name, game, outputs.p1.rom) + the ROM + its .sav
    public static string OwnRuns
    {
        get { string r = Path.Combine(Home, "runs"); Directory.CreateDirectory(r); return r; }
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
            if (File.Exists(p) && new FileInfo(p).Length > 1000000) { string old = Path.Combine(Paths.Home, "log.old.txt"); File.Delete(old); File.Move(p, old); }   // the one before stays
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
            else if (k == "enabled_at") { DateTime d; if (DateTime.TryParse(v, null, System.Globalization.DateTimeStyles.RoundtripKind, out d)) s.EnabledAtUtc = d.ToUniversalTime(); }
            else if (k == "kinds") s.Kinds = new HashSet<string>(v.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries));
            else if (k == "fast_eggs") s.FastEggs = v == "1";
            else if (k == "starter_screen") s.StarterScreen = v == "1";
            else if (k == "rare_candies") s.RareCandies = v == "1";
            else if (k == "max_friendship") s.MaxFriendship = v == "1";
            else if (k == "rom_friendship") s.RomFriendship = v == "1";
            else if (k == "rom_fast_eggs") s.RomFastEggs = v == "1";
            else if (k == "rom_rare_candies") s.RomRareCandies = v == "1";
            else if (k == "rom_enabled_at") { DateTime d; if (DateTime.TryParse(v, null, System.Globalization.DateTimeStyles.RoundtripKind, out d)) s.RomEnabledAtUtc = d.ToUniversalTime(); }
        }
        return s;
    }

    public void Save()
    {
        lock (Lock) Paths.WriteSafe(File_, string.Join(Environment.NewLine, new[] {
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
            "rom_enabled_at=" + RomEnabledAtUtc.ToString("o") }) + Environment.NewLine);
    }
}

// ------------------------------------------------------------------------------------------------
static class Window
{
    public static void Open() { Open(false); }
    public static void Open(bool browserOnly)
    {
        string page = Path.Combine(Paths.Home, "app.html");
        string html;
        using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.html"))
        using (StreamReader r = new StreamReader(s, Encoding.UTF8))
            html = r.ReadToEnd();
        // tells the page how to reach the tray, so its checkboxes and the tray menu stay in sync
        File.WriteAllText(page, html.Replace("/*SYNC*/null", Sync.PageInfo()), new UTF8Encoding(false));
        string url = new Uri(page).AbsoluteUri;
        if (!browserOnly && AppHost.Open(url)) return;             // the app's own window (WebView2)
        OpenBrowser(url);
    }

    // a second start: the running tray brings its window to the front (older trays don't know /show)
    public static bool AskTray()
    {
        try
        {
            string[] p = File.ReadAllText(Path.Combine(Paths.Home, "sync.txt")).Trim().Split(' ');
            HttpWebRequest r = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + p[0] + "/show?t=" + p[1]);
            r.Timeout = 3000; r.Proxy = null;
            using (HttpWebResponse resp = (HttpWebResponse)r.GetResponse()) return resp.StatusCode == HttpStatusCode.OK;
        }
        catch { return false; }
    }

    public static void OpenBrowser(string url)
    {
        string page = new Uri(url).LocalPath;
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

    static bool SafeName(string s) { return !string.IsNullOrEmpty(s) && s.Length <= 100 && s.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && s != "." && s != ".."; }
    static void Loop()
    {
        while (true)
        {
            TcpClient c;
            try { c = listener.AcceptTcpClient(); }
            catch (ObjectDisposedException) { return; }                  // stopped
            catch (InvalidOperationException) { return; }
            catch (Exception e) { Log.Write("tray server: accept failed (" + e.Message + "), going on"); System.Threading.Thread.Sleep(100); continue; }   // one bad client doesn't end the server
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
                string h; int contentLength = 0;
                while (!string.IsNullOrEmpty(h = reader.ReadLine()))
                    if (h.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) int.TryParse(h.Substring(15).Trim(), out contentLength);
                string postBody = "";
                if (contentLength > 0 && contentLength < 8 * 1024 * 1024)
                {   // the page sends ASCII-only JSON (non-ASCII escaped as \uXXXX)
                    char[] buf = new char[contentLength]; int got = 0;
                    c.ReceiveTimeout = 10000;
                    while (got < contentLength) { int r = reader.Read(buf, got, contentLength - got); if (r <= 0) break; got += r; }
                    postBody = new string(buf, 0, got);
                }
                int status = 404; string body = "{}"; byte[] bin = null;
                string[] parts = request.Split(' ');
                if (parts.Length >= 2 && (parts[0] == "GET" || parts[0] == "POST"))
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
                    string t, runArg;
                    // a run is a folder name: nothing that leads out of the runs folder (..\, a full path)
                    bool badRun = (args.TryGetValue("run", out runArg) && !SafeName(runArg)) ||
                                  (path == "/friends/linkrun" && args.TryGetValue("a", out runArg) && !SafeName(runArg));
                    if (!args.TryGetValue("t", out t) || t != token) status = 403;
                    else if (badRun) { status = 400; body = "{\"error\":\"bad run\"}"; }
                    else if (path == "/settings") { status = 200; body = Json(Settings.Load()); }
                    else if (path == "/show") { status = 200; AppHost.OnUi(() => Window.Open()); }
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
                    else if (path == "/play")
                    {
                        string run; args.TryGetValue("run", out run);
                        status = 200; body = Watcher.PlayRun(run ?? "");
                    }
                    else if (path == "/playfile") { status = 200; body = Watcher.PlayFile(); }
                    else if (path == "/restart") { status = 200; body = Watcher.RestartGame(); }
                    else if (path == "/newrun")
                    {
                        string name, kind, lib, intro, opts; args.TryGetValue("name", out name); args.TryGetValue("kind", out kind); args.TryGetValue("lib", out lib); args.TryGetValue("introId", out intro);
                        args.TryGetValue("opts", out opts);
                        status = 200; body = Watcher.NewRun(name, kind, lib, intro, null, opts);
                    }
                    else if (path == "/library") { status = 200; body = Watcher.Library(); }
                    else if (path == "/library/add") { status = 200; body = Watcher.LibraryAdd(); }
                    else if (path == "/library/remove")
                    {
                        string id; args.TryGetValue("id", out id);
                        status = 200; body = Watcher.LibraryRemove(id ?? "");
                    }
                    else if (path == "/run/art")
                    {
                        string run; args.TryGetValue("run", out run);
                        bin = Watcher.RunArt(run ?? "");
                        status = bin != null ? 200 : 404;
                    }
                    else if (path == "/sprite")                              // a Pokédex sprite: saved, or fetched now and saved (DexReader.SpriteGet)
                    {
                        string n, st; args.TryGetValue("n", out n); args.TryGetValue("s", out st);
                        if (st == "3d") DexReader.SpriteStart("3d");                  // the whole 3D set, once it's wanted
                        bin = DexReader.SpriteGet(n, st);
                        status = bin != null ? 200 : 404;
                    }
                    else if (path == "/library/art")
                    {
                        string id; args.TryGetValue("id", out id);
                        bin = Watcher.LibraryArt(id);
                        status = bin != null ? 200 : 404;
                    }
                    else if (path == "/rando/new" && parts[0] == "POST") { status = 200; body = Watcher.RandoNew(postBody); }
                    else if (path == "/store/get" || (path == "/store/set" && parts[0] == "POST"))
                    {   // the page's own small JSON files (presets, profile…) in Home\store, so they don't live only in the browser storage
                        string k; args.TryGetValue("k", out k);
                        status = 200;
                        if (string.IsNullOrEmpty(k) || !System.Text.RegularExpressions.Regex.IsMatch(k, "^[a-z0-9-]{1,40}$")) body = "{\"error\":\"bad key\"}";
                        else
                        {
                            string f = Path.Combine(Paths.Home, "store", k + ".json");
                            try
                            {
                                if (path == "/store/get") body = File.Exists(f) ? File.ReadAllText(f, Encoding.UTF8) : "null";
                                else { Directory.CreateDirectory(Path.GetDirectoryName(f)); Paths.WriteSafe(f, postBody ?? "null"); body = "{\"ok\":true}"; }
                            }
                            catch (Exception e) { body = new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "error", e.Message } }); }
                        }
                    }
                    else if (path.StartsWith("/rando/"))
                    {
                        string run, seed; args.TryGetValue("run", out run); args.TryGetValue("seed", out seed);
                        status = 200;
                        if (path == "/rando/status") body = Watcher.RandoStatus(run ?? "");
                        else if (path == "/rando/again") body = Watcher.RandoAgain(run ?? "");
                        else if (path == "/rando/reroll") body = Watcher.RandoReroll(run ?? "", seed);
                        else if (path == "/rando/settings") body = Watcher.RandoSettings(run ?? "");
                        else status = 404;
                    }
                    else if (path == "/run/restart")
                    {
                        string run, del, intro, follow; args.TryGetValue("run", out run); args.TryGetValue("delete", out del); args.TryGetValue("intro", out intro); args.TryGetValue("follow", out follow);
                        status = 200; body = Watcher.RunRestart(run ?? "", del == "1", intro == "1", follow == "1");
                    }
                    else if (path == "/intro/save")
                    {
                        string run, name; args.TryGetValue("run", out run); args.TryGetValue("name", out name);
                        status = 200; body = Watcher.IntroSave(run ?? "", name);
                    }
                    else if (path == "/intro/remove")
                    {
                        string lib, id; args.TryGetValue("lib", out lib); args.TryGetValue("id", out id);
                        status = 200; body = Watcher.IntroRemove(lib ?? "", id);
                    }
                    else if (path == "/intro/select")
                    {
                        string lib, id; args.TryGetValue("lib", out lib); args.TryGetValue("id", out id);
                        status = 200; body = Watcher.IntroSelect(lib ?? "", id);
                    }
                    else if (path == "/delrun")
                    {
                        string run; args.TryGetValue("run", out run);
                        status = 200; body = Watcher.DeleteRun(run ?? "");
                    }
                    else if (path == "/link/signal" && parts[0] == "POST")
                    {
                        string run; args.TryGetValue("run", out run);
                        status = 200; body = SoulLink.Signal(run ?? "", postBody) ? "{\"ok\":true}" : "{\"ok\":false}";
                    }
                    else if (path == "/link/coop" && parts[0] == "POST")
                    {
                        string run; args.TryGetValue("run", out run);
                        status = 200; body = SoulLink.Coop(run ?? "", postBody) ? "{\"ok\":true}" : "{\"ok\":false}";
                    }
                    else if (path == "/link/coops")
                    {
                        string run, after; args.TryGetValue("run", out run); args.TryGetValue("after", out after);
                        long a; long.TryParse(after, out a);
                        status = 200; body = new JavaScriptSerializer().Serialize(SoulLink.Coops(run ?? "", a));
                    }
                    else if (path == "/link/signals")
                    {
                        string run, after; args.TryGetValue("run", out run); args.TryGetValue("after", out after);
                        long a; long.TryParse(after, out a);
                        status = 200; body = new JavaScriptSerializer().Serialize(SoulLink.Signals(run ?? "", a));
                    }
                    else if (path == "/link/pending") { status = 200; body = new JavaScriptSerializer().Serialize(SoulLink.Pending().Where(x => { object rm; return !((Dictionary<string, object>)x).TryGetValue("room", out rm) || !Friends.HasPlan(rm as string); }).Concat(Friends.Pending()).ToList()); }   // a room's plan replaces the older "they started a run / attempt" questions
                    else if (path == "/link/dismiss")
                    {
                        string run, room; args.TryGetValue("run", out run); args.TryGetValue("room", out room);
                        if (!string.IsNullOrEmpty(run)) SoulLink.Dismiss(run);
                        if (!string.IsNullOrEmpty(room)) Friends.DismissRoom(room);
                        status = 200; body = "{\"ok\":true}";
                    }
                    else if (path.StartsWith("/friends"))
                    {   // profile, friends, rooms
                        string a1, a2; args.TryGetValue("a", out a1); args.TryGetValue("b", out a2);
                        status = 200;
                        try
                        {
                            Dictionary<string, object> extra = new Dictionary<string, object>();
                            if (path == "/friends/profile") { string a3; args.TryGetValue("c", out a3); Friends.SetProfile(a1, a2, a3); }
                            else if (path == "/friends/skipplan") Friends.SkipPlan(a1 ?? "");
                            else if (path == "/friends/add") Friends.Add(a1);
                            else if (path == "/friends/accept") Friends.Accept(a1 ?? "");
                            else if (path == "/friends/remove") Friends.Remove(a1 ?? "");
                            else if (path == "/friends/room") extra["room"] = Friends.CreateRoom(a1 ?? "", a2);
                            else if (path == "/friends/unroom") Friends.RemoveRoom(a1 ?? "");
                            else if (path == "/friends/renameroom") Friends.RenameRoom(a1 ?? "", a2);
                            else if (path == "/friends/planbuild") { string del; args.TryGetValue("del", out del); string pair; args.TryGetValue("p", out pair); extra["build"] = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(Watcher.PlanBuild(a1 ?? "", del == "1", string.IsNullOrEmpty(pair) ? null : pair)); }
                            else if (path == "/friends/linkrun") { string f; args.TryGetValue("follow", out f); Friends.LinkRun(a1 ?? "", a2 ?? "", f == "1"); }
                            Dictionary<string, object> st = Friends.Status();
                            foreach (var kv in extra) st[kv.Key] = kv.Value;
                            body = new JavaScriptSerializer().Serialize(st);
                        }
                        catch (Exception e) { body = new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "error", e.Message } }); }
                    }
                    else if (path.StartsWith("/link/"))
                    {
                        string run, name, code;
                        args.TryGetValue("run", out run); args.TryGetValue("name", out name); args.TryGetValue("code", out code);
                        status = 200;
                        try
                        {
                            if (string.IsNullOrEmpty(run)) throw new InvalidDataException("no run");
                            if (path == "/link/create") SoulLink.Create(run, name);
                            else if (path == "/link/join") SoulLink.Join(run, code, name);
                            else if (path == "/link/leave") SoulLink.Leave(run);
                            body = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(SoulLink.Status(run));
                        }
                        catch (Exception e) { body = new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "error", e.Message } }); }
                    }
                    else if (path == "/game") { status = 200; body = Watcher.CurrentGame(); }
                    else if (path == "/game/kill") { status = 200; body = Watcher.KillGame(); }
                    else if (path == "/cores") { status = 200; body = Watcher.CoreStatus(); }
                    else if (path == "/installcore")
                    {
                        string which; args.TryGetValue("core", out which);
                        status = 200; body = Watcher.InstallCore(which ?? "ds");
                    }
                    else if (path == "/running") { status = 200; body = Watcher.GameRunning() ? "{\"running\":true}" : "{\"running\":false}"; }
                    else if (path == "/save")
                    {
                        string run; args.TryGetValue("run", out run);
                        status = 200; body = Watcher.SaveLoad(run ?? "");
                    }
                    else if (path == "/linkplan")
                    {
                        string run; args.TryGetValue("run", out run);
                        status = 200; body = parts[0] == "POST" ? SoulLink.SavePlan(run ?? "", postBody) : SoulLink.PlanView(run ?? "");
                    }
                    else if (path == "/savewrite" && parts[0] == "POST")
                    {
                        string run; args.TryGetValue("run", out run);
                        status = 200; body = Watcher.SaveWrite(run ?? "", postBody);
                    }
                    else if (path == "/saverestore")
                    {
                        string run, backup; args.TryGetValue("run", out run); args.TryGetValue("backup", out backup);
                        status = 200; body = Watcher.SaveRestore(run ?? "", backup ?? "");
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
                byte[] data = bin ?? Encoding.UTF8.GetBytes(body);
                byte[] head = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + (status == 200 ? " OK" : " Error") +
                    "\r\nContent-Type: " + (bin != null ? (bin.Length > 3 && bin[0] == (byte)'G' && bin[1] == (byte)'I' ? "image/gif" : "image/png") : "application/json; charset=utf-8") + "\r\nAccess-Control-Allow-Origin: *\r\nCache-Control: no-store" +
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
        autoItem = new ToolStripMenuItem("Auto-randomize new VW2 runs");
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

        menu.Items.Add("Open runs folder", null, delegate { Process.Start("explorer.exe", "\"" + Paths.OwnRuns + "\""); });
        startupItem = new ToolStripMenuItem("Start with Windows") { Checked = StartsWithWindows() };
        startupItem.Click += delegate { SetStartWithWindows(!startupItem.Checked); startupItem.Checked = StartsWithWindows(); };
        menu.Items.Add(startupItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, delegate { icon.Visible = false; try { Friends.PresenceOff(); SoulLink.Stop(); } catch { } ExitThread(); });
        icon.ContextMenuStrip = menu;

        try { DexReader.PixelStart(Watcher.Bb2Rom()); } catch { }                   // the pixel sprites, once
        try { DexReader.SpriteStart("5"); if (Directory.Exists(DexReader.SpriteDir("3d"))) DexReader.SpriteStart("3d"); } catch { }   // every Pokédex sprite, once, so they work offline
        Log.Write("tray started v" + AppInfo.Version + "; auto-patch " + (settings.AutoPatch ? "on" : "off") + ", runs folder " + Paths.Runs);
        if (justUpdated)
            Notify("Weshonator 3000 updated", "You're now on version " + AppInfo.Version + ".");
        else
            Notify("Weshonator 3000 is running", "It's in the tray – click the icon to open it.");
        timer = new System.Threading.Timer(delegate { Scan(); }, null, 2000, 3000);
        try { SoulLink.Start(); } catch (Exception e) { Log.Write("soullink start failed: " + e.Message); }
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
static partial class Watcher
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
        { "pokemon-white-2", "White 2" }, { "pokemon-x", "X" }, { "pokemon-y", "Y" }, { "pokemon-omega-ruby", "Omega Ruby" }, { "pokemon-alpha-sapphire", "Alpha Sapphire" }, { "pokemon-sun", "Sun" },
        { "pokemon-moon", "Moon" }, { "pokemon-ultra-sun", "Ultra Sun" }, { "pokemon-ultra-moon", "Ultra Moon" } };

    class RunInfo { public string Id, Dir, Name, Game, Slot, Rom, Log, GameId, Base, Lib, Chain; public DateTime Active; public bool Own, Vw2; public string Hack; }

    // this player's runs of a game the Pokédex can read, most recently played first
    // really deleted: its folder is gone (a run that's still building, or whose run.json is being written or can't be read
    // this moment, is not in Runs() but still there)
    public static bool RunFolderGone(string id)
    {
        if (string.IsNullOrEmpty(id) || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        return !Directory.Exists(Path.Combine(Paths.OwnRuns, id)) && !(Directory.Exists(Paths.Runs) && Directory.Exists(Path.Combine(Paths.Runs, id)));
    }
    public static string[] RunMeta(string id) { RunInfo r = Runs().FirstOrDefault(x => x.Id == id); return r == null ? null : new[] { LibFor(r), r.Name }; }   // library game, name
    static List<RunInfo> Runs()
    {
        List<RunInfo> list = new List<RunInfo>();
        string installId = ReadText(Path.Combine(Paths.SoulLink, "install-id.txt"));
        List<string> dirs = Directory.GetDirectories(Paths.OwnRuns).ToList();       // Weshonator's own runs
        if (Directory.Exists(Paths.Runs)) dirs.AddRange(Directory.GetDirectories(Paths.Runs));   // + souldew's, if it's installed
        foreach (string dir in dirs)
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
                bool own = Get(run, "weshonator") != null;
                DateTime active = File.Exists(doc) ? File.GetLastWriteTimeUtc(doc) : File.GetLastWriteTimeUtc(runJson);
                foreach (string f in new[] { Path.ChangeExtension(Path.Combine(dir, rom), ".sav"),
                                             Path.Combine(Paths.Home, "nuzlocke", Path.GetFileName(dir) + ".live.json") })
                    if (File.Exists(f) && File.GetLastWriteTimeUtc(f) > active) active = File.GetLastWriteTimeUtc(f);
                list.Add(new RunInfo {
                    Id = Path.GetFileName(dir), Dir = dir, Slot = slot, Rom = Path.Combine(dir, rom), Own = own,
                    Log = log == null ? null : Path.Combine(dir, log),
                    Name = (Get(run, "name") as string) ?? Path.GetFileName(dir),
                    Game = hack == "volt-white-2-redux" ? "Volt White 2 Redux" : hack == Gen5Code.BoundlessId ? Gen5Code.BoundlessName : "Pokémon " + GameNames[gameId],
                    GameId = gameId, Vw2 = hack == "volt-white-2-redux", Hack = hack, Base = Get(run, "base") as string, Lib = Get(run, "lib") as string,
                    Chain = Get(run, "chain") as string, Active = active });
            }
            catch { }                                              // half-written run: skip
        }
        return list.OrderByDescending(r => r.Active).ToList();
    }

    public static string RunList()
    {
        return Json.Serialize(Runs().Select(r =>
        {
            Dictionary<string, object> d = new Dictionary<string, object> { { "id", r.Id }, { "name", r.Name }, { "game", r.Game }, { "own", r.Own } };
            RandoInfo(r, d);
            RunExtras(r, d);
            RunProgress(r, d);
            string room = Friends.RoomOfRun(r.Id);
            if (room != null) d["room"] = room;                // a room's run: shown in that room, not on the Play page
            return d;
        }).ToList());
    }

    // ---- new run (no souldew needed): pick a DS ROM, it's copied into <Home>\runs\<id>\ and patched like the ROMs tab says ----
    public static string NewRun(string name, string kind, string lib = null, string introId = null, string chain = null, string opts = null)      // kind: "vw2" = it's Volt White 2 Redux, else detect; lib: a game from the library
    {
        string picked = null;
        if (!string.IsNullOrEmpty(lib))
        {
            Dictionary<string, object> g = LibGet(lib);
            if (g == null) return Err("That game isn't in the library.");
            picked = LibPath(g);
            if (Get(g, "vw2") is bool && (bool)g["vw2"]) kind = "vw2";
            if ((Get(g, "hack") as string) == Gen5Code.BoundlessId) kind = "bb2";
        }
        else picked = PickFile("New run – pick the game's ROM (.nds) – Weshonator 3000", "DS games (*.nds)|*.nds");
        if (picked == null) return Json.Serialize(new Dictionary<string, object> { { "cancelled", true } });
        try
        {
            string code;
            using (FileStream f = File.OpenRead(picked)) { byte[] h = new byte[16]; f.Read(h, 0, 16); code = Encoding.ASCII.GetString(h, 12, 3); }
            Dictionary<string, string> ids = new Dictionary<string, string> {
                { "IRB", "pokemon-black" }, { "IRA", "pokemon-white" }, { "IRE", "pokemon-black-2" }, { "IRD", "pokemon-white-2" }, { "IMW", "pokemon-black-2" } };
            if (!ids.ContainsKey(code)) return Err("That's not Pokémon Black, White, Black 2, White 2, Volt White 2 Redux or Boundless Black 2 (game code " + code + ").");
            bool bb2 = Gen5Code.Boundless(code);                    // Boundless Black 2: played as it is (no ROM patches – its code is its own)
            if (kind == "vw2" && code != "IRD") return Err("That ROM isn't Volt White 2 Redux (it's a different game, code " + code + ").");
            bool vw2 = code == "IRD" && (kind == "vw2" || Patcher.LooksLikeVw2(picked) || Regex.IsMatch(Path.GetFileName(picked), "volt|redux", RegexOptions.IgnoreCase));
            name = (name ?? "").Trim();
            if (name.Length == 0) name = (vw2 ? "Volt White 2 Redux" : bb2 ? Gen5Code.BoundlessName : "Pokémon " + GameNames[ids[code]]) + " – " + DateTime.Now.ToString("d MMM yyyy");
            if (name.Length > 60) name = name.Substring(0, 60);
            string id;
            using (RandomNumberGenerator r = RandomNumberGenerator.Create()) { byte[] b = new byte[4]; r.GetBytes(b); id = "w" + BitConverter.ToString(b).Replace("-", "").ToLowerInvariant(); }
            string dir = Path.Combine(Paths.OwnRuns, id);
            Directory.CreateDirectory(dir);
            string file = new string(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()) + ".nds";
            string rom = Path.Combine(dir, file);
            File.Copy(picked, rom);
            List<string> notes = new List<string>();
            Settings s = Settings.Load();
            string msg;
            // the run's own options (New run → the game's section + Quality of life): "friendship,eggs,candies" go into the ROM;
            // Volt White 2 Redux's encounters with "vwopts" + "legendary,static,starter,gift,egg,screen". Without them (an older
            // partner's plan) the tray's switches decide, as before
            string[] ro = (opts ?? "").Split(',');
            bool own = ro.Contains("vwopts");
            if (vw2)
            {
                Settings v = s;
                if (own)
                {
                    v = new Settings { Kinds = new HashSet<string>(ro.Where(k => k == "legendary" || k == "static" || k == "starter" || k == "gift" || k == "egg")),
                                       FastEggs = false, StarterScreen = ro.Contains("screen"), RareCandies = ro.Contains("candies"), MaxFriendship = false };
                }
                if ((own || s.AutoPatch) && (v.Kinds.Count > 0 || v.RareCandies))
                { if (Patcher.PatchFile(rom, v, out msg)) notes.Add(msg); else notes.Add("not randomized: " + msg); }
            }
            bool fr = opts != null ? ro.Contains("friendship") : s.RomFriendship, eggs = opts != null ? ro.Contains("eggs") : s.RomFastEggs;
            bool candies = !vw2 && (opts != null ? ro.Contains("candies") : s.RomRareCandies);
            if (opts == null && !(!vw2 && !bb2 && s.RomAny)) fr = eggs = candies = false;
            if ((fr || eggs || candies) && RomPatcher.Patch(rom, fr, eggs, candies, false, out msg)) notes.Add(msg);
            if (opts != null)
            {   // the run's in-game switches (as a 3DS run's extras): kept set while playing / applied when the game starts
                string[] o = opts.Split(',');
                RomPatcher.SetRomOpts(dir, opts);                   // its ROM extras, for a partner's run or a new attempt
                RomPatcher.SetRunSwitch(dir, "battleset", o.Contains("set")); RomPatcher.SetRunSwitch(dir, "textfast", o.Contains("fast"));
                RomPatcher.SetRunSwitch(dir, "lowexp", o.Contains("exp"));
            }
            Dictionary<string, object> game = new Dictionary<string, object> { { "id", ids[code] } };
            if (vw2) game["hackId"] = "volt-white-2-redux";
            if (bb2) game["hackId"] = Gen5Code.BoundlessId;
            File.WriteAllText(Path.Combine(dir, "run.json"), Json.Serialize(new Dictionary<string, object> {
                { "weshonator", 1 }, { "name", name }, { "game", game }, { "created", DateTime.UtcNow.ToString("o") },
                { "source", Path.GetFileName(picked) }, { "lib", lib }, { "chain", chain },
                { "outputs", new Dictionary<string, object> { { "p1", new Dictionary<string, object> { { "rom", file } } } } } }), new UTF8Encoding(false));
            if (!string.IsNullOrEmpty(introId) && !string.IsNullOrEmpty(lib) && IntroApply(lib, id, rom, introId == "picked" ? null : introId)) notes.Add("starts at your intro save");
            Log.Write("new run " + id + " (" + name + ") from " + picked + (notes.Count > 0 ? ": " + string.Join("; ", notes) : ""));
            return Json.Serialize(new Dictionary<string, object> { { "ok", true }, { "id", id }, { "name", name }, { "notes", notes } });
        }
        catch (Exception e) { Log.Write("new run failed: " + e); return Err(e.Message); }
    }

    // removes one of Weshonator's own runs (to the Recycle Bin: ROM, save, run.json); souldew's runs are never touched
    public static string DeleteRun(string id)
    {
        RunInfo r = Runs().FirstOrDefault(x => x.Id == id);
        if (r == null || !r.Own) return Err("run not found");
        if (Playing(id)) return Err("Quit the game first.");
        try
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(r.Dir, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            string load = Path.Combine(Paths.Home, "3ds", r.Id, "Azahar", "load");      // randomized game files: rebuilt on demand, no need to keep
            if (Directory.Exists(load)) Directory.Delete(load, true);
            string ctr = Path.Combine(Paths.Home, "3ds", r.Id);                          // the 3DS save (emulated SD card): Recycle Bin too
            if (Directory.Exists(ctr))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(ctr, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            foreach (string kind in new[] { "states", "save-backups" })                  // its save states and save backups: Recycle Bin too
            {
                string d = Path.Combine(Paths.Home, kind, r.Id);
                try
                {
                    if (Directory.Exists(d))
                        Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(d, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                            Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                }
                catch (Exception e) { Log.Write("run " + id + " " + kind + ": " + e.Message); }
            }
            Log.Write("run " + id + " moved to the Recycle Bin");
            try { SoulLink.RunDeleted(id); } catch (Exception e) { Log.Write("room slot after delete: " + e.Message); }   // a room keeps the slot, empty
            return Json.Serialize(new Dictionary<string, object> { { "ok", true } });
        }
        catch (Exception e) { return Err(e.Message); }
    }

    static string PickFile(string title, string filter)
    {
        string picked = Environment.GetEnvironmentVariable("WESH_PICK");      // testing: no dialog
        if (!string.IsNullOrEmpty(picked)) return picked;
        Thread t = new Thread(() =>
        {
            using (Form owner = new Form { TopMost = true, ShowInTaskbar = false, Opacity = 0, StartPosition = FormStartPosition.CenterScreen })
            using (OpenFileDialog d = new OpenFileDialog { Title = title, Filter = filter })
            {
                owner.Show();                                         // keeps the dialog in front of the app window
                if (d.ShowDialog(owner) == DialogResult.OK) picked = d.FileName;
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start(); t.Join();
        return picked;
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
                string place = null;
                Dictionary<string, object> doc = ReadDoc(r.Dir);
                if (doc != null)
                {
                    Dictionary<string, object> where = Get(Get(doc, "where:" + r.Slot) as Dictionary<string, object>, "v") as Dictionary<string, object>;
                    place = Get(where, "name") as string;
                }
                string lf = Path.Combine(Paths.Home, "nuzlocke", r.Id + ".live.json");       // the built-in game's live side
                if (File.Exists(lf) && (doc == null || File.GetLastWriteTimeUtc(lf) > File.GetLastWriteTimeUtc(Path.Combine(r.Dir, "doc.json"))))
                    place = (Get(ReadNuzlocke(r.Id, ".live.json"), "place") as string) ?? place;
                if (string.IsNullOrEmpty(place)) continue;
                string file = VisitedFile(r.Id);
                HashSet<string> seen = new HashSet<string>(File.Exists(file) ? File.ReadAllLines(file, Encoding.UTF8) : new string[0]);
                if (seen.Add(place)) File.AppendAllText(file, place + Environment.NewLine, Encoding.UTF8);
            }
            catch (Exception e) { Log.Write("visit tracking: " + e.Message); }
        }
    }

    // a run's progress for the Play cards (the Pokémon themes show the lead and team): place, team, caught / lost
    static void RunProgress(RunInfo r, Dictionary<string, object> d)
    {
        try
        {
            Dictionary<string, object> live = ReadNuzlocke(r.Id, ".live.json");
            if (live != null)
            {
                object pl; if (live.TryGetValue("place", out pl) && pl is string) d["place"] = pl;
                List<object> team = new List<object>();
                if (live.ContainsKey("team") && live["team"] is System.Collections.ArrayList)
                    foreach (object o in (System.Collections.ArrayList)live["team"])
                    {
                        Dictionary<string, object> m = o as Dictionary<string, object>;
                        if (m == null) continue;
                        Dictionary<string, object> t = new Dictionary<string, object>();
                        foreach (string k in new[] { "species", "level", "hp", "maxHp", "egg", "nick", "form" }) if (m.ContainsKey(k)) t[k] = m[k];
                        team.Add(t);
                    }
                if (team.Count > 0) d["team"] = team;
            }
            Dictionary<string, object> run = ReadNuzlocke(r.Id, ".json");
            if (run == null) return;
            int caught = 0, dead = 0;
            Action<Dictionary<string, object>> count = p =>
            {
                if (p == null) return;
                object f, x;
                if (!(p.TryGetValue("Fled", out f) && f is bool && (bool)f)) caught++;
                if (p.TryGetValue("Dead", out x) && x is bool && (bool)x) dead++;
            };
            object enc, ex;
            if (run.TryGetValue("Encounters", out enc) && enc is System.Collections.ArrayList)
                foreach (object o in (System.Collections.ArrayList)enc)
                {
                    Dictionary<string, object> e = o as Dictionary<string, object>;
                    System.Collections.ArrayList ps = e != null && e.ContainsKey("Picks") ? e["Picks"] as System.Collections.ArrayList : null;
                    if (ps != null && ps.Count > 0) count(ps[0] as Dictionary<string, object>);
                }
            if (run.TryGetValue("Extras", out ex) && ex is System.Collections.ArrayList)
                foreach (object o in (System.Collections.ArrayList)ex) count(o as Dictionary<string, object>);
            d["caught"] = caught; d["dead"] = dead;
        }
        catch (Exception e) { Log.Write("run progress: " + e.Message); }
    }

    static Dictionary<string, object> ReadNuzlocke(string runId, string ext)
    {
        try
        {
            string p = Path.Combine(Paths.Home, "nuzlocke", runId + ext);
            if (!File.Exists(p)) return null;
            using (FileStream f = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (StreamReader rd = new StreamReader(f, Encoding.UTF8))
                return Json.Deserialize<Dictionary<string, object>>(rd.ReadToEnd());
        }
        catch { return null; }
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
                    // older Boundless Black 2 runs: "Shop 7: TM65, TM12, …" on one line
                    System.Text.RegularExpressions.Match one = System.Text.RegularExpressions.Regex.Match(line, @"^(Shop \d+): (.+)$");
                    if (one.Success)
                    {
                        shops.Add(new object[] { Bb2Randomizer.ShopName(int.Parse(one.Groups[1].Value.Substring(5))), one.Groups[2].Value.Split(new[] { ", " }, StringSplitOptions.None).ToList() });
                        name = null; items = null;
                        continue;
                    }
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
        if (doc == null)
        {   // played in Weshonator: nuzlocke\<run>.json – one encounter per route, Picks[0] is mine
            Dictionary<string, object> run = ReadNuzlocke(r.Id, ".json");
            foreach (object eo in (Get(run, "Encounters") as System.Collections.ArrayList) ?? new System.Collections.ArrayList())
            {
                Dictionary<string, object> e = eo as Dictionary<string, object>;
                System.Collections.ArrayList picks = Get(e, "Picks") as System.Collections.ArrayList;
                Dictionary<string, object> p = picks != null && picks.Count > 0 ? picks[0] as Dictionary<string, object> : null;
                if (p == null || !(Get(p, "Species") is int) || (int)Get(p, "Species") <= 0) continue;
                list.Add(new Dictionary<string, object> {
                    { "key", "enc-" + Get(p, "Pid") }, { "area", Convert.ToString(Get(e, "Place")) }, { "place", Get(e, "Name") },
                    { "species", Get(p, "Species") }, { "nick", Get(p, "Nick") }, { "level", Get(p, "Level") }, { "form", 0 },
                    { "dead", Get(p, "Dead") is bool && (bool)Get(p, "Dead") } });
            }
            return Json.Serialize(new Dictionary<string, object> { { "roster", list } });
        }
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

    // ---- save editor: load, write (with a backup first) and restore a run's in-game save ----
    static string Err(string msg) { return Json.Serialize(new Dictionary<string, object> { { "error", msg } }); }

    // souldew (and its 3DS emulator host) must be closed: the game would overwrite edits with its own copy
    public static bool GameRunning()
    {
        if (Environment.GetEnvironmentVariable("WESH_IGNORE_SOULDEW") == "1") return false;     // testing
        foreach (string n in new[] { "souldew", "SoulLink Studio" })
            if (Process.GetProcessesByName(n).Length > 0) return true;
        // souldew's 3DS emulator host on its own: only while it's really running. souldew can leave a stuck one behind
        // (one thread left, can't be closed until Windows restarts) – that one doesn't play anything
        foreach (Process p in Process.GetProcessesByName("ctrhost"))
            try { if (!p.HasExited && p.Threads.Count > 1) return true; } catch { }
        return false;
    }

    // the built-in game is playing this run right now
    public static bool Playing(string runId)
    {
        RunInfo r = Runs().FirstOrDefault(x => x.Id == runId);
        lock (gameLock) return r != null && game != null && !game.HasExited && string.Equals(gameRom, r.Rom, StringComparison.OrdinalIgnoreCase) && gameRun == r.Id;
    }

    static string BackupDir(string runId) { return Path.Combine(Paths.Home, "save-backups", runId); }

    static List<string> Backups(string runId)
    {
        string dir = BackupDir(runId);
        return Directory.Exists(dir) ? Directory.GetFiles(dir).Select(Path.GetFileName).OrderByDescending(x => x).ToList() : new List<string>();
    }

    // a copy of the save in the run's backups, named "<time>_<tag>"; the newest 30 are kept (never `keep`).
    // When the newest backup already has the same bytes (Play pressed again without playing), no new copy: that one is returned
    static string BackupSave(string runId, string save, string tag, string keep = null)
    {
        string bd = BackupDir(runId);
        Directory.CreateDirectory(bd);
        List<string> list = Backups(runId);
        if (list.Count > 0 && SameBytes(save, Path.Combine(bd, list[0]))) return list[0];
        string name = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + "_" + tag;
        File.Copy(save, Path.Combine(bd, name), true);
        foreach (string old in Backups(runId).Skip(30)) if (old != keep) File.Delete(Path.Combine(bd, old));
        return name;
    }

    static bool SameBytes(string a, string b)
    {
        FileInfo fa = new FileInfo(a), fb = new FileInfo(b);
        return fa.Exists && fb.Exists && fa.Length == fb.Length && File.ReadAllBytes(a).SequenceEqual(File.ReadAllBytes(b));
    }

    // at start: save states and save backups of own runs that were deleted (by older versions, which left them behind)
    // go to the Recycle Bin, and a backup with the same bytes as the one before it is removed (older versions made one
    // on every Play, even when nothing had changed)
    public static void CleanUpLeftovers()
    {
        int gone = 0, dupes = 0;
        foreach (string kind in new[] { "states", "save-backups" })
        {
            string root = Path.Combine(Paths.Home, kind);
            if (!Directory.Exists(root)) continue;
            foreach (string d in Directory.GetDirectories(root))
            {
                string id = Path.GetFileName(d);
                if (!Regex.IsMatch(id, "^w[0-9a-f]{8}$") || Directory.Exists(Path.Combine(Paths.OwnRuns, id))) continue;   // only Weshonator's own run ids
                try
                {
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(d, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                        Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    gone++;
                }
                catch (Exception e) { Log.Write("leftover " + kind + "\\" + id + ": " + e.Message); }
            }
        }
        string broot = Path.Combine(Paths.Home, "save-backups");
        if (Directory.Exists(broot))
            foreach (string d in Directory.GetDirectories(broot))
            {
                string kept = null;
                foreach (string f in Directory.GetFiles(d).OrderBy(x => Path.GetFileName(x), StringComparer.Ordinal))     // oldest first
                    try
                    {
                        if (kept != null && SameBytes(f, kept)) { File.Delete(f); dupes++; }
                        else kept = f;
                    }
                    catch (Exception e) { Log.Write("backup dedupe " + f + ": " + e.Message); }
            }
        if (gone > 0 || dupes > 0) Log.Write("clean-up: " + gone + " folders of deleted runs to the Recycle Bin, " + dupes + " duplicate save backups removed");
    }

    static string SavePathFor(string id, out string error)
    {
        error = null;
        RunInfo r = Runs().FirstOrDefault(x => x.Id == id);
        if (r == null) { error = "run not found"; return null; }
        string save = SaveReader.FindSave(r.Dir, r.Id, r.Slot, r.Rom);
        if (save == null) error = "no save yet – save in the game once";
        return save;
    }

    // the run's game file (the save editor reads Boundless Black 2's item pockets from it), or null
    static string RomOf(string id)
    {
        RunInfo r = Runs().FirstOrDefault(x => x.Id == id);
        return r != null && r.Rom != null && File.Exists(r.Rom) ? r.Rom : null;
    }

    public static string SaveLoad(string id)
    {
        try
        {
            string err, save = SavePathFor(id, out err);
            if (save == null) return Err(err);
            Dictionary<string, object> d = SaveEditor.Load(save, RomOf(id));
            d["saved"] = File.GetLastWriteTime(save).ToString("yyyy-MM-dd HH:mm");
            d["running"] = GameRunning();
            d["backups"] = Backups(id);
            return Json.Serialize(d);
        }
        catch (Exception e) { Log.Write("save load " + id + " failed: " + e); return Err(e.Message); }
    }

    public static string SaveWrite(string id, string body)
    {
        try
        {
            if (GameRunning()) return Err("Close souldew first – the game would overwrite your changes.");
            if (Playing(id)) return Err("Quit the game first – it would overwrite your changes.");
            string err, save = SavePathFor(id, out err);
            if (save == null) return Err(err);
            Dictionary<string, object> edits = Json.Deserialize<Dictionary<string, object>>(body);
            string backup = BackupSave(id, save, Path.GetFileName(save));
            string msg = SaveEditor.Apply(save, edits, RomOf(id));
            Log.Write("save edit " + save + ": " + msg + " (backup " + backup + ")");
            if (SaveEditor.PidMoves.Count > 0)
                try { RunTracker.Rekey(id, SaveEditor.PidMoves); }          // shiny on/off in Gen 5: the run keeps knowing that Pokémon
                catch (Exception e) { Log.Write("save edit: run history not updated: " + e.Message); }
            return Json.Serialize(new Dictionary<string, object> { { "ok", true }, { "message", msg }, { "backup", backup } });
        }
        catch (Exception e) { Log.Write("save write " + id + " failed: " + e); return Err(e.Message); }
    }

    public static string SaveRestore(string id, string backup)
    {
        try
        {
            if (GameRunning()) return Err("Close souldew first.");
            if (Playing(id)) return Err("Quit the game first.");
            if (backup.Contains("..") || backup.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return Err("bad backup name");
            string src = Path.Combine(BackupDir(id), backup);
            if (!File.Exists(src)) return Err("backup not found");
            string err, save = SavePathFor(id, out err);
            if (save == null) return Err(err);
            BackupSave(id, save, "before-restore_" + Path.GetFileName(save), backup);   // the save as it is now, in case this was the wrong backup
            File.Copy(src, save, true);
            Log.Write("save restored " + save + " from " + backup);
            return Json.Serialize(new Dictionary<string, object> { { "ok", true }, { "message", "restored " + backup } });
        }
        catch (Exception e) { return Err(e.Message); }
    }

    // ---- built-in emulator: start the game window for a run's ROM or a ROM file ----
    static string StartGame(string rom, string saveDir = null, string runId = null, string title = null)
    {
        runId = runId ?? Path.GetFileName(Path.GetDirectoryName(rom));       // randomized runs: the game itself sits in the library
        if (EmuWindow.CoreFor(rom) == null) return Err("Weshonator plays DS (.nds) and 3DS (.cxi / .3ds) games.");
        if (!File.Exists(EmuWindow.CoreFor(rom))) return Err("The " + (EmuWindow.Is3ds(rom) ? "3DS" : "DS") + " emulator isn't installed yet.");
        if (GameRunning()) return Err("Close souldew first – two emulators would overwrite each other's save.");
        lock (gameLock)
        {
            // the same game still running (the page was reloaded): hand out its connection again
            if (game != null && !game.HasExited && gameRom == rom && gameRun == runId) return GameInfo();
            if (game != null && !game.HasExited) return Err("Another game is still open – quit it first.");
            TcpListener probe = new TcpListener(System.Net.IPAddress.Loopback, 0);
            probe.Start(); gamePort = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
            byte[] b = new byte[16];
            using (RandomNumberGenerator r = RandomNumberGenerator.Create()) r.GetBytes(b);
            gameToken = BitConverter.ToString(b).Replace("-", "").ToLowerInvariant();
            gameRom = rom; gameRun = runId; gameTitle = title ?? Path.GetFileNameWithoutExtension(rom);
            ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath, "--embed \"" + rom + "\" " + gamePort + " " + gameToken + (saveDir != null ? " \"" + saveDir.TrimEnd('\\') + "\"" : "")) { UseShellExecute = false };
            psi.EnvironmentVariables["WESH_RUN"] = runId;
            game = Process.Start(psi);
            return GameInfo();
        }
    }
    static readonly object gameLock = new object();
    static Process game; static string gameRom, gameRun, gameTitle, gameToken; static int gamePort;
    static string GameInfo()
    {
        return Json.Serialize(new Dictionary<string, object> { { "ok", true }, { "port", gamePort }, { "token", gameToken },
            { "rom", Path.GetFileName(gameRom) }, { "run", gameRun }, { "title", gameTitle } });
    }
    // the last game again, after it was turned off from the game view (the save may have been edited meanwhile)
    public static string RestartGame()
    {
        string rom, run;
        lock (gameLock)
        {
            if (game != null && !game.HasExited) return Err("The game is still shutting down…");
            rom = gameRom; run = gameRun;
        }
        if (string.IsNullOrEmpty(rom)) return Err("No game to start again.");
        try { return Runs().Any(x => x.Id == run) ? PlayRun(run) : StartGame(rom); }
        catch (Exception e) { return Err(e.Message); }
    }
    // the game hangs while closing (the page offers this after 20 s): end its process
    public static string KillGame()
    {
        lock (gameLock)
        {
            if (game == null || game.HasExited) return "{\"ok\":true}";
            try { game.Kill(); game.WaitForExit(3000); Log.Write("game process ended by hand (it hung while closing)"); } catch (Exception e) { return Err(e.Message); }
            return "{\"ok\":true}";
        }
    }
    // the game that's running right now (so the page can reconnect), or none
    public static bool GameOpen() { lock (gameLock) return game != null && !game.HasExited; }
    public static string CurrentGame()
    {
        lock (gameLock) return game != null && !game.HasExited ? GameInfo() : "{\"ok\":false}";
    }

    // the cores come from libretro's official build server, installed on first use:
    // DS = melonDS DS (GPLv3), 3DS = Azahar (GPLv2, the Citra successor)
    static string CoreDll(string which) { return which == "3ds" ? "azahar_libretro.dll" : "melondsds_libretro.dll"; }
    public static string CoreStatus()
    {
        string dir = Path.Combine(Paths.Home, "cores");
        return Json.Serialize(new Dictionary<string, object> { { "ds", File.Exists(Path.Combine(dir, CoreDll("ds"))) },
            { "ctr", File.Exists(Path.Combine(dir, CoreDll("3ds"))) }, { "running", GameRunning() } });
    }
    public static string InstallCore(string which)
    {
        try
        {
            string name = CoreDll(which);
            string CoreUrl = "https://buildbot.libretro.com/nightly/windows/x86_64/latest/" + name + ".zip";
            string dir = Path.Combine(Paths.Home, "cores"), zip = Path.Combine(dir, name + ".zip");
            Directory.CreateDirectory(dir);
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;          // TLS 1.2
            using (WebClient wc = new WebClient()) { wc.Headers["User-Agent"] = "Weshonator3000"; wc.DownloadFile(CoreUrl, zip); }
            using (System.IO.Compression.ZipArchive a = System.IO.Compression.ZipFile.OpenRead(zip))
                foreach (System.IO.Compression.ZipArchiveEntry e in a.Entries)
                    if (e.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                        System.IO.Compression.ZipFileExtensions.ExtractToFile(e, Path.Combine(dir, e.Name), true);
            File.Delete(zip);
            Log.Write("installed the " + (which == "3ds" ? "3DS" : "DS") + " core");
            return CoreStatus();
        }
        catch (Exception e) { Log.Write("core install failed: " + e); return Err("Couldn't download the emulator: " + e.Message); }
    }

    public static string PlayRun(string id)
    {
        RunInfo r = Runs().FirstOrDefault(x => x.Id == id);
        if (r == null) return Err("run not found");
        string notReady = RandoNotReady(r);
        if (notReady != null) return Err(notReady);
        try
        {
            string saveDir = null;
            if (EmuWindow.Is3ds(r.Rom))
            {   // 3DS: the emulated SD card / NAND – souldew's own folder for its runs (same save, either app), ours for ours
                if (r.Own) saveDir = Path.Combine(Paths.Home, "3ds", r.Id);
                else
                {
                    string key;
                    using (SHA1 h = SHA1.Create())
                        key = BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes("run-" + r.Id + "-" + r.Slot))).Replace("-", "").ToLowerInvariant().Substring(0, 16);
                    saveDir = Path.Combine(Paths.SoulLink, "ctr", "saves", key);
                }
                try
                {   // a copy of the in-game save before every start (like the save editor's backups)
                    string save = SaveReader.FindSave(r.Dir, r.Id, r.Slot, r.Rom);
                    if (save != null) BackupSave(r.Id, save, "before-play_main");
                }
                catch (Exception e) { Log.Write("save backup before play failed: " + e.Message); }
                RunSaveOptions(r);
            }
            return StartGame(r.Rom, saveDir, r.Id, r.Own && r.Rom.StartsWith(LibDir, StringComparison.OrdinalIgnoreCase) ? r.Name : null);
        }
        catch (Exception e) { return Err(e.Message); }
    }

    public static string PlayFile()
    {
        string picked = PickFile("Open a game – Weshonator 3000", "DS / 3DS games (*.nds, *.cxi, *.3ds, *.cci)|*.nds;*.cxi;*.3ds;*.cci");
        if (picked == null) return Json.Serialize(new Dictionary<string, object> { { "cancelled", true } });
        try { return StartGame(picked); } catch (Exception e) { return Err(e.Message); }
    }

    public static string RunDex(string id)
    {
        RunInfo r = Runs().FirstOrDefault(x => x.Id == id);
        if (r == null) return Json.Serialize(new Dictionary<string, object> { { "error", "run not found" } });
        try { return DexReader.ForRom(r.Rom, r.Game, RandoMods(r)); }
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
        string own = OwnLiveParty(runId);                  // Weshonator's own game is running: its team, read live
        if (own != null) return own;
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
                    { "fight", Get(where, "fight") }, { "whereAt", Get(where, "at") }, { "partners", DocPartners(doc, slot) } });
            }
            catch { return null; }                                 // being written: the page asks again soon
        }
        return null;
    }

    // the other players of a souldew run (SoulLink): name, team and place, as souldew last heard from them
    static List<object> DocPartners(Dictionary<string, object> doc, string mySlot)
    {
        List<object> list = new List<object>();
        foreach (string k in doc.Keys.Where(x => x.StartsWith("player:")).OrderBy(x => x, StringComparer.Ordinal))
        {
            string slot = k.Substring(7);
            if (slot == mySlot) continue;
            Dictionary<string, object> player = Get(Get(doc, k) as Dictionary<string, object>, "v") as Dictionary<string, object>;
            Dictionary<string, object> live = Get(Get(doc, "live:" + slot) as Dictionary<string, object>, "v") as Dictionary<string, object>;
            Dictionary<string, object> where = Get(Get(doc, "where:" + slot) as Dictionary<string, object>, "v") as Dictionary<string, object>;
            if (live == null) continue;
            list.Add(new Dictionary<string, object> { { "name", Get(player, "name") }, { "party", Get(live, "party") }, { "place", Get(where, "name") },
                { "links", DocLinks(doc, mySlot, slot, Get(live, "party") as System.Collections.ArrayList) } });
        }
        return list;
    }

    // SoulLink pairs: my catch in an area is linked with the partner's catch in the same area. Keyed by the first part of my
    // catch's key (the Pokémon's PID in hex – the same as the team's "key" start and the PC's "pc-<pid>"), the partner's
    // Pokémon as it is now (from its live team if it's in it, else as caught/evolved), dead when the pair is lost.
    static Dictionary<string, object> DocLinks(Dictionary<string, object> doc, string mySlot, string slot, System.Collections.ArrayList theirParty)
    {
        Dictionary<string, object> links = new Dictionary<string, object>();
        if (string.IsNullOrEmpty(mySlot)) return links;
        string tail = ":" + mySlot;
        foreach (string k in doc.Keys)
        {
            if (!k.StartsWith("enc:") || !k.EndsWith(tail)) continue;
            string area = k.Substring(4, k.Length - 4 - tail.Length);
            Dictionary<string, object> mine = Get(Get(doc, k) as Dictionary<string, object>, "v") as Dictionary<string, object>;
            Dictionary<string, object> theirs = Get(Get(doc, "enc:" + area + ":" + slot) as Dictionary<string, object>, "v") as Dictionary<string, object>;
            string myKey = Get(mine, "key") as string;
            if (theirs == null || string.IsNullOrEmpty(myKey) || (Get(theirs, "outcome") as string) != "caught") continue;
            Dictionary<string, object> pair = Get(Get(doc, "pair:" + area) as Dictionary<string, object>, "v") as Dictionary<string, object>;
            Dictionary<string, object> areaInfo = Get(Get(doc, "area:" + area) as Dictionary<string, object>, "v") as Dictionary<string, object>;
            string theirKey = Get(theirs, "key") as string;
            Dictionary<string, object> now = null;
            if (theirParty != null && !string.IsNullOrEmpty(theirKey))
                foreach (object o in theirParty)
                {
                    Dictionary<string, object> m = o as Dictionary<string, object>;
                    if (m != null && (Get(m, "key") as string) == theirKey) { now = m; break; }
                }
            Dictionary<string, object> link = new Dictionary<string, object> {
                { "species", now != null ? Get(now, "species") : Get(theirs, "species") }, { "form", now != null ? Get(now, "form") : Get(theirs, "form") },
                { "nick", now != null ? Get(now, "nick") : Get(theirs, "nickname") }, { "level", now != null ? Get(now, "level") : Get(theirs, "level") },
                { "inTeam", now != null }, { "dead", (Get(pair, "state") as string) == "dead" },
                { "area", area == "starter" ? "Starter" : Get(areaInfo, "name") } };
            if (now != null) { link["hp"] = Get(now, "hp"); link["maxHp"] = Get(now, "maxHp"); link["moves"] = Get(now, "moves"); }
            links[myKey.Split('-')[0].ToLowerInvariant()] = link;
        }
        return links;
    }

    // the built-in game writes <Home>/nuzlocke/<run>.live.json every few seconds while it runs (team, place)
    static string OwnLiveParty(string runId)
    {
        try
        {
            string dir = Path.Combine(Paths.Home, "nuzlocke");
            if (!Directory.Exists(dir)) return null;
            string file = !string.IsNullOrEmpty(runId) ? Path.Combine(dir, runId + ".live.json")
                : Directory.GetFiles(dir, "*.live.json").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            if (file == null || !File.Exists(file) || (DateTime.UtcNow - File.GetLastWriteTimeUtc(file)).TotalSeconds > 30) return null;
            Dictionary<string, object> live = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(file));
            List<object> party = new List<object>();
            System.Collections.ArrayList team = Get(live, "team") as System.Collections.ArrayList;
            int i = 0;
            if (team != null)
                foreach (Dictionary<string, object> m in team)
                {
                    i++;
                    if (m.ContainsKey("egg") && Convert.ToBoolean(m["egg"])) continue;
                    Dictionary<string, object> p = new Dictionary<string, object>(m);
                    p["key"] = "live" + i;
                    party.Add(p);
                }
            return Json.Serialize(new Dictionary<string, object> { { "run", null }, { "location", Get(live, "place") }, { "party", party }, { "at", Get(live, "at") },
                { "fight", Get(live, "fight") }, { "partners", OwnRunPartners(runId) } });
        }
        catch { return null; }
    }

    // a souldew SoulLink run played in Weshonator's own game: the partner's team still comes from souldew's doc.json
    static List<object> OwnRunPartners(string runId)
    {
        try
        {
            if (string.IsNullOrEmpty(runId) || !Directory.Exists(Paths.Runs)) return null;
            string dir = Path.Combine(Paths.Runs, runId), file = Path.Combine(dir, "doc.json");
            if (!File.Exists(file)) return null;
            string slot = MySlot(dir, ReadText(Path.Combine(Paths.SoulLink, "install-id.txt"))) ?? OnlySlot(dir);
            if (slot == null) return null;
            string text;
            using (FileStream f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (StreamReader r = new StreamReader(f, Encoding.UTF8))
                text = r.ReadToEnd();
            return DocPartners(Json.Deserialize<Dictionary<string, object>>(text), slot);
        }
        catch { return null; }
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

    public static bool LooksLikeVw2(string path)
    {
        try
        {
            LoadData();
            byte[] rom = File.ReadAllBytes(path);
            int[] scripts = new Nds(rom).NarcMembers("a/0/5/6");
            int ok = 0, all = 0;
            foreach (Enc e in encounters)
                foreach (int[] o in e.Offsets)
                {
                    all++;
                    if (o[0] >= scripts.Length / 2) continue;
                    int off = scripts[2 * o[0]] + o[1];
                    if (off + 2 <= rom.Length && U16(rom, off) == o[2]) ok++;
                }
            return all > 0 && ok * 10 >= all * 8;
        }
        catch { return false; }
    }

    public static bool PatchFile(string path, Settings settings, out string message) { return PatchFile(path, settings, out message, null); }
    // seed: a randomizer run's own seed (the same seed gives the same specials), else a new one
    public static bool PatchFile(string path, Settings settings, out string message, int? seed)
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
        Random rng = new Random(seed ?? Guid.NewGuid().GetHashCode());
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
    // pictureGroup: the a/0/0/4 group of a species (default species*20; Boundless Black 2 has its later species elsewhere)
    internal static Dictionary<int, byte[]> StarterGraphics(byte[] rom, Nds nds, int[] starters, Func<int, int> pictureGroup = null)
    {
        int[] pokes = nds.NarcMembers("a/0/0/4"), screen = nds.NarcMembers("a/2/0/2");
        Dictionary<int, byte[]> changes = new Dictionary<int, byte[]>();
        for (int slot = 0; slot < 3; slot++)
        {
            int sp = starters[slot], gi = pictureGroup != null ? pictureGroup(sp) : sp * 20;
            if (gi < 0 || 2 * (gi + 18) + 1 >= pokes.Length) return null;
            int ps = pokes[2 * gi], pe = pokes[2 * gi + 1];
            int cs = pokes[2 * (gi + 18)], ce = pokes[2 * (gi + 18) + 1];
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
        // Boundless Black 2 (IMW) keeps Black 2's starter script (854 of a/0/5/6, same hook – checked in v1.0.9)
        string narc = code == "IRA" || code == "IRB" ? "a/0/5/7" : code == "IRE" || code == "IRD" || code == "IMW" ? "a/0/5/6" : null;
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

        return Place(rom, fid, RebuildNarc(narc, blobs));
    }

    // puts a file's new contents (data) in place of file fid: where it is if it fits, else after the last used byte – but before a
    // DSi-enhanced ROM's DSi part. Returns the writes (data, FAT entry, used size, header CRC), or null if there's no room.
    public static Dictionary<int, byte[]> Place(byte[] rom, int fid, byte[] newNarc)
    {
        Nds nds = new Nds(rom);
        int start = nds.FatStart(fid), end = nds.FatEnd(fid);
        // DSi-enhanced ROMs (Black 2 / White 2 and their hacks) have a DSi part from 0x90 × 512 KB on, which a DS can't read:
        // the archive has to end before it (Boundless Black 2: 0x1DB00000, right after the used size – moved there, scripts
        // past that line couldn't be read and the game froze at Bianca and in the intro)
        int twl = (rom[0x12] & 2) != 0 ? BitConverter.ToUInt16(rom, 0x90) * 0x80000 : 0;
        long limit = twl > 0 ? twl : (128L * 1024) << rom[0x14];
        int newStart, newEnd;
        if (FitsInPlace(rom, nds, start, end, newNarc.Length, twl)) { newStart = start; newEnd = start + newNarc.Length; }
        else
        {
            int used = Math.Max(nds.MaxFatEnd(), BitConverter.ToInt32(rom, 0x80));
            newStart = (used + 0x1FF) & ~0x1FF; newEnd = newStart + newNarc.Length;
            if (newEnd > limit) return null;
        }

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

    // the grown archive fits where it is: no file or header part starts before its new end (the gap up to the next file
    // is padding or, in hacks, leftovers of an older file that nothing points at)
    static bool FitsInPlace(byte[] rom, Nds nds, int start, int end, int len, int twl)
    {
        int newEnd = start + len;
        if (newEnd <= end) return true;
        if (newEnd > rom.Length) return false;
        List<int> starts = new List<int>();
        int files = BitConverter.ToInt32(rom, 0x4C) / 8;
        for (int i = 0; i < files; i++) starts.Add(nds.FatStart(i));
        foreach (int h in new[] { 0x20, 0x30, 0x40, 0x48, 0x50, 0x58, 0x68 }) starts.Add(BitConverter.ToInt32(rom, h));
        if (twl > 0) { starts.Add(twl); foreach (int h in new[] { 0x1C0, 0x1D0, 0x1E8, 0x1F0, 0x1F8 }) starts.Add(BitConverter.ToInt32(rom, h)); }
        foreach (int s in starts) if (s >= end && s < newEnd) return false;
        return true;
    }

    internal static byte[] RebuildNarc(byte[] narc, List<byte[]> members)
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

    internal static int Crc16(byte[] b)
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
