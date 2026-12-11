// Randomizer runs (3DS first: Sun/Moon, Ultra Sun/Ultra Moon, X/Y) built with Universal Pokemon Randomizer ZX.
//
//   Game library   <Home>\library\<id>.cxi (+ .png box art)  – the base game, copied once, never changed
//   A run          <Home>\runs\<run>\run.json + spoiler.txt   – settings, seed, build state
//                  <Home>\3ds\<run>\Azahar\load\mods\<title id>\ – only the files the randomizer changed (LayeredFS);
//                  the 3DS core loads them over the base game, so a build takes seconds and no ROM is copied
//   Tools          <Home>\java\ (Temurin JRE, downloaded once), <Home>\randomizer\ (UPR ZX jar + our WeshUpr.class)
//
// Each player builds their own run on their own PC (no waiting for each other); several builds can run at once.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

static partial class Watcher
{
    // ---- tools ---------------------------------------------------------------------------------
    const string JreUrl = "https://github.com/adoptium/temurin21-binaries/releases/download/jdk-21.0.13.1%2B2/OpenJDK21U-jre_x64_windows_hotspot_21.0.13.1_2.zip";
    const string JreSha256 = "e15ee1e54a5a3b38027a09cedfa87bc3348d7dd3ce50866dd3d9671d7fffc6c1";
    const string UprUrl = "https://github.com/Ajarmar/universal-pokemon-randomizer-zx/releases/download/v4.6.1/PokeRandoZX-v4_6_1.zip";
    const string UprJarSha256 = "380dc1e6c704a9a4ed8433e8b7892a149390f8912b9107a2a0e7263cfd71c7d8";

    static string LibDir { get { return Path.Combine(Paths.Home, "library"); } }
    static string ToolDir { get { return Path.Combine(Paths.Home, "randomizer"); } }
    static string JavaExe()
    {
        string root = Path.Combine(Paths.Home, "java");
        if (!Directory.Exists(root)) return null;
        return Directory.GetFiles(root, "java.exe", SearchOption.AllDirectories).FirstOrDefault(p => p.EndsWith("\\bin\\java.exe", StringComparison.OrdinalIgnoreCase));
    }
    static bool ToolsReady() { return JavaExe() != null && File.Exists(Path.Combine(ToolDir, "PokeRandoZX.jar")); }

    static readonly object toolLock = new object();
    static string toolState = "";                     // what the download is doing right now (for the page)
    static void Download(string url, string file)
    {
        ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;          // TLS 1.2
        using (WebClient wc = new WebClient()) { wc.Headers["User-Agent"] = "Weshonator3000"; wc.DownloadFile(url, file); }
    }
    static string Sha256(string file)
    {
        using (SHA256 h = SHA256.Create()) using (FileStream f = File.OpenRead(file))
            return BitConverter.ToString(h.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
    }
    // Java (~49 MB) and the randomizer (~1 MB), once; both checked against known SHA-256s
    static void InstallTools()
    {
        lock (toolLock)
        try
        {
            if (JavaExe() == null)
            {
                toolState = "Downloading Java (49 MB, once)…";
                string root = Path.Combine(Paths.Home, "java"), zip = Path.Combine(Paths.Home, "java-download.zip");
                Download(JreUrl, zip);
                if (Sha256(zip) != JreSha256) { File.Delete(zip); throw new InvalidDataException("the Java download is damaged – try again"); }
                toolState = "Unpacking Java…";
                // unpacked next to it, then moved in one step: a half-unpacked Java (app closed, disk full) is never taken for a whole one
                string part = root + ".part";
                if (Directory.Exists(part)) Directory.Delete(part, true);
                System.IO.Compression.ZipFile.ExtractToDirectory(zip, part);
                if (Directory.Exists(root)) Directory.Delete(root, true);
                Directory.Move(part, root);
                File.Delete(zip);
                Log.Write("installed Java (Temurin JRE 21)");
            }
            string jar = Path.Combine(ToolDir, "PokeRandoZX.jar");
            if (!File.Exists(jar))
            {
                toolState = "Downloading the randomizer (1 MB, once)…";
                Directory.CreateDirectory(ToolDir);
                string zip = Path.Combine(ToolDir, "upr-download.zip");
                Download(UprUrl, zip);
                using (System.IO.Compression.ZipArchive a = System.IO.Compression.ZipFile.OpenRead(zip))
                {
                    System.IO.Compression.ZipArchiveEntry e = a.Entries.FirstOrDefault(x => x.Name == "PokeRandoZX.jar");
                    if (e == null) throw new InvalidDataException("the randomizer download has no PokeRandoZX.jar");
                    System.IO.Compression.ZipFileExtensions.ExtractToFile(e, jar + ".part", true);
                }
                File.Delete(zip);
                if (Sha256(jar + ".part") != UprJarSha256) { File.Delete(jar + ".part"); throw new InvalidDataException("the randomizer download is damaged – try again"); }
                File.Move(jar + ".part", jar);
                Log.Write("installed Universal Pokemon Randomizer ZX 4.6.1");
            }
            // our small front end for it (+ its hack-safe Gen 5 handler), shipped inside the .exe
            string[] names = typeof(Watcher).Assembly.GetManifestResourceNames().Where(x => x.StartsWith("weshupr/") && x.EndsWith(".class")).ToArray();
            if (!names.Contains("weshupr/WeshUpr.class") || !names.Contains("weshupr/WeshGen5.class")) throw new InvalidDataException("WeshUpr.class missing from the app");
            foreach (string name in names)
                using (Stream s = typeof(Watcher).Assembly.GetManifestResourceStream(name))
                {
                    byte[] b = new byte[s.Length]; s.Read(b, 0, b.Length);
                    string cls = Path.Combine(ToolDir, name.Substring(8));
                    if (!File.Exists(cls) || !File.ReadAllBytes(cls).SequenceEqual(b)) File.WriteAllBytes(cls, b);
                }
        }
        finally { toolState = ""; }                               // a failed download doesn't keep saying "Downloading…"
    }

    // ---- game library ----------------------------------------------------------------------------
    class GameKind { public string Id, Name, Art; public bool Ds; }
    static readonly Dictionary<string, GameKind> TitleIds = new Dictionary<string, GameKind> {
        { "0004000000055D00", new GameKind { Id = "pokemon-x", Name = "Pokémon X", Art = "3DS|Pokemon X (USA) (En,Ja,Fr,De,Es,It,Ko)" } },
        { "0004000000055E00", new GameKind { Id = "pokemon-y", Name = "Pokémon Y", Art = "3DS|Pokemon Y (USA) (En,Ja,Fr,De,Es,It,Ko)" } },
        { "000400000011C400", new GameKind { Id = "pokemon-omega-ruby", Name = "Pokémon Omega Ruby", Art = "3DS|Pokemon Omega Ruby (USA) (En,Ja,Fr,De,Es,It,Ko)" } },
        { "000400000011C500", new GameKind { Id = "pokemon-alpha-sapphire", Name = "Pokémon Alpha Sapphire", Art = "3DS|Pokemon Alpha Sapphire (USA) (En,Ja,Fr,De,Es,It,Ko)" } },
        { "0004000000164800", new GameKind { Id = "pokemon-sun", Name = "Pokémon Sun", Art = "3DS|Pokemon Sun (USA) (En,Ja,Fr,De,Es,It,Zh,Ko)" } },
        { "0004000000175E00", new GameKind { Id = "pokemon-moon", Name = "Pokémon Moon", Art = "3DS|Pokemon Moon (USA) (En,Ja,Fr,De,Es,It,Zh,Ko)" } },
        { "00040000001B5000", new GameKind { Id = "pokemon-ultra-sun", Name = "Pokémon Ultra Sun", Art = "3DS|Pokemon Ultra Sun (USA) (En,Ja,Fr,De,Es,It,Zh,Ko)" } },
        { "00040000001B5100", new GameKind { Id = "pokemon-ultra-moon", Name = "Pokémon Ultra Moon", Art = "3DS|Pokemon Ultra Moon (USA) (En,Ja,Fr,De,Es,It,Zh,Ko)" } } };
    static readonly Dictionary<string, GameKind> DsCodes = new Dictionary<string, GameKind> {
        { "IRB", new GameKind { Id = "pokemon-black", Name = "Pokémon Black", Ds = true, Art = "DS|Pokemon - Black Version (USA, Europe) (NDSi Enhanced)" } },
        { "IRA", new GameKind { Id = "pokemon-white", Name = "Pokémon White", Ds = true, Art = "DS|Pokemon - White Version (USA, Europe) (NDSi Enhanced)" } },
        { "IRE", new GameKind { Id = "pokemon-black-2", Name = "Pokémon Black 2", Ds = true, Art = "DS|Pokemon - Black Version 2 (USA, Europe) (NDSi Enhanced)" } },
        { "IRD", new GameKind { Id = "pokemon-white-2", Name = "Pokémon White 2", Ds = true, Art = "DS|Pokemon - White Version 2 (USA, Europe) (NDSi Enhanced)" } },
        // Boundless Black 2 (a Black 2 hack with its own game code): played as it is – the randomizer can't read its tables yet
        { "IMW", new GameKind { Id = "pokemon-black-2", Name = Gen5Code.BoundlessName, Ds = true } } };

    static string LibFile { get { return Path.Combine(LibDir, "library.json"); } }
    static List<Dictionary<string, object>> LibLoad()
    {
        try { return Json.Deserialize<List<Dictionary<string, object>>>(File.ReadAllText(LibFile)) ?? new List<Dictionary<string, object>>(); }
        catch { return new List<Dictionary<string, object>>(); }
    }
    static void LibSave(List<Dictionary<string, object>> l)
    {
        Directory.CreateDirectory(LibDir);
        Paths.WriteSafe(LibFile, Json.Serialize(l));
    }
    static Dictionary<string, object> LibGet(string id) { return LibLoad().FirstOrDefault(g => (g["id"] as string) == id); }
    // the hack a library game is (null = the game itself); entries from before "hack" only say vw2
    static string LibHack(Dictionary<string, object> g) { return (Get(g, "hack") as string) ?? (Get(g, "vw2") is bool && (bool)g["vw2"] ? "volt-white-2-redux" : null); }
    static string LibPath(Dictionary<string, object> g) { return Path.Combine(LibDir, (string)g["file"]); }
    // a Boundless Black 2 in the library (for its pixel sprites), or null
    public static string Bb2Rom() { Dictionary<string, object> g = LibLoad().FirstOrDefault(x => LibHack(x) == "boundless-black-2" && File.Exists(LibPath(x))); return g != null ? LibPath(g) : null; }

    public static string Library()
    {
        List<Dictionary<string, object>> l = LibLoad().Where(g => File.Exists(LibPath(g))).ToList();
        foreach (Dictionary<string, object> g in l) { g["hasArt"] = File.Exists(Path.Combine(LibDir, (string)g["id"] + ".png")); g["intro"] = IntroInfo((string)g["id"]); g["intros"] = IntroList((string)g["id"]); g["introSel"] = IntroSelected((string)g["id"]); }
        return Json.Serialize(new Dictionary<string, object> { { "games", l }, { "tools", ToolsReady() }, { "toolState", toolState }, { "adding", libAdding } });
    }
    public static byte[] LibraryArt(string id)
    {
        if (id == null || !Regex.IsMatch(id, "^[a-z0-9-]+$")) return null;
        string p = Path.Combine(LibDir, id + ".png");
        return File.Exists(p) ? File.ReadAllBytes(p) : null;
    }

    // NCCH program id of a .cxi (NCCH at 0) or .3ds/.cci (NCSD, the game in partition 0); start = where the NCCH begins
    static string ProgramId(string path, out long start, out long size)
    {
        start = 0; size = 0;
        using (FileStream f = File.OpenRead(path))
        {
            byte[] h = new byte[0x200];
            if (f.Read(h, 0, h.Length) < h.Length) return null;
            string magic = Encoding.ASCII.GetString(h, 0x100, 4);
            if (magic == "NCSD")
            {
                start = BitConverter.ToUInt32(h, 0x120) * 0x200L; size = BitConverter.ToUInt32(h, 0x124) * 0x200L;
                f.Position = start;
                if (f.Read(h, 0, h.Length) < h.Length) return null;
                magic = Encoding.ASCII.GetString(h, 0x100, 4);
            }
            else size = f.Length;
            if (magic != "NCCH") return null;
            if ((h[0x188 + 7] & 4) == 0) throw new InvalidDataException("this game file is encrypted – it needs to be a decrypted dump (.3ds / .cxi)");
            return BitConverter.ToUInt64(h, 0x118).ToString("X16");
        }
    }

    static volatile string libAdding = "";
    // "Add a game…": pick the file, recognise it, copy it into the library (3DS: just the game partition, as .cxi)
    public static string LibraryAdd()
    {
        string picked = PickFile("Add a game – pick its ROM – Weshonator 3000", "Pokémon games (*.3ds, *.cci, *.cxi, *.nds)|*.3ds;*.cci;*.cxi;*.nds");
        if (picked == null) return Json.Serialize(new Dictionary<string, object> { { "cancelled", true } });
        try
        {
            GameKind kind; string tid = null, ext; long start = 0, size = 0; bool vw2 = false, bb2 = false;
            if (picked.EndsWith(".nds", StringComparison.OrdinalIgnoreCase))
            {
                string code;
                using (FileStream f = File.OpenRead(picked)) { byte[] h = new byte[16]; f.Read(h, 0, 16); code = Encoding.ASCII.GetString(h, 12, 3); }
                if (!DsCodes.TryGetValue(code, out kind)) return Err("That's not Pokémon Black, White, Black 2, White 2, Volt White 2 Redux or Boundless Black 2 (game code " + code + ").");
                bb2 = Gen5Code.Boundless(code);
                vw2 = code == "IRD" && (Patcher.LooksLikeVw2(picked) || Regex.IsMatch(Path.GetFileName(picked), "volt|redux", RegexOptions.IgnoreCase));
                ext = ".nds";
            }
            else
            {
                tid = ProgramId(picked, out start, out size);
                if (tid == null) return Err("That file isn't a 3DS game.");
                if (!TitleIds.TryGetValue(tid, out kind))
                    return Err("That's not a Pokémon game Weshonator knows (title " + tid + ").");
                ext = ".cxi";
            }
            string id = vw2 ? "volt-white-2-redux" : bb2 ? Gen5Code.BoundlessId : kind.Id;
            string name = vw2 ? "Volt White 2 Redux" : kind.Name;
            Directory.CreateDirectory(LibDir);
            string dest = Path.Combine(LibDir, id + ext);
            libAdding = name;
            try
            {
                // copy (a 3DS game is a few GB – the page shows "adding…" meanwhile)
                using (FileStream src = File.OpenRead(picked)) using (FileStream dst = File.Create(dest + ".part"))
                {
                    if (size == 0) size = src.Length;
                    src.Position = start;
                    byte[] buf = new byte[4 << 20]; long left = size;
                    while (left > 0) { int r = src.Read(buf, 0, (int)Math.Min(buf.Length, left)); if (r <= 0) throw new EndOfStreamException(); dst.Write(buf, 0, r); left -= r; }
                }
                if (File.Exists(dest)) File.Delete(dest);
                File.Move(dest + ".part", dest);
            }
            finally { libAdding = ""; try { File.Delete(dest + ".part"); } catch { } }
            if (kind.Art != null) try
            {   // box art from libretro-thumbnails (best effort)
                string[] a = kind.Art.Split('|');
                string repo = a[0] == "3DS" ? "Nintendo_-_Nintendo_3DS" : "Nintendo_-_Nintendo_DS";
                Download("https://raw.githubusercontent.com/libretro-thumbnails/" + repo + "/master/Named_Boxarts/" + Uri.EscapeDataString(a[1]) + ".png", Path.Combine(LibDir, id + ".png"));
            }
            catch (Exception e) { Log.Write("box art for " + id + ": " + e.Message); }
            List<Dictionary<string, object>> l = LibLoad().Where(g => (g["id"] as string) != id).ToList();
            l.Add(new Dictionary<string, object> { { "id", id }, { "game", kind.Id }, { "name", name }, { "file", id + ext }, { "titleId", tid },
                                                   { "ds", kind.Ds }, { "vw2", vw2 }, { "hack", bb2 ? Gen5Code.BoundlessId : vw2 ? "volt-white-2-redux" : null }, { "source", Path.GetFileName(picked) }, { "added", DateTime.UtcNow.ToString("o") } });
            LibSave(l);
            Log.Write("library: added " + name + " from " + picked);
            if (bb2) try { DexReader.PixelStart(Bb2Rom()); } catch { }              // its pixel sprites, once (DexReader)
            return Json.Serialize(new Dictionary<string, object> { { "ok", true }, { "id", id }, { "name", name } });
        }
        catch (Exception e) { Log.Write("library add failed: " + e); return Err(e.Message); }
    }

    public static string LibraryRemove(string id)
    {
        List<Dictionary<string, object>> l = LibLoad();
        Dictionary<string, object> g = l.FirstOrDefault(x => (x["id"] as string) == id);
        if (g == null) return Err("not in the library");
        if (Runs().Any(r => r.Own && string.Equals(r.Rom, LibPath(g), StringComparison.OrdinalIgnoreCase)))
            return Err("Runs still use this game – remove them first.");
        try { File.Delete(LibPath(g)); File.Delete(Path.Combine(LibDir, id + ".png")); } catch (Exception e) { return Err(e.Message); }
        LibSave(l.Where(x => x != g).ToList());
        return Library();
    }

    // ---- runs --------------------------------------------------------------------------------------
    static string ModsDir(string runId, string titleId) { return Path.Combine(Paths.Home, "3ds", runId, "Azahar", "load", "mods", titleId); }

    static long NewSeed()
    {
        byte[] b = new byte[8];
        using (RandomNumberGenerator r = RandomNumberGenerator.Create()) r.GetBytes(b);
        return (long)(BitConverter.ToUInt64(b, 0) % 1000000000000UL);       // 12 digits: easy to read out loud
    }
    static Dictionary<string, object> ReadRun(string dir) { return Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(Path.Combine(dir, "run.json"))); }
    static void WriteRun(string dir, Dictionary<string, object> run)
    {
        string p = Path.Combine(dir, "run.json");
        Paths.WriteSafe(p, Json.Serialize(run));
    }

    // POST body: { game, name, mode: "solo"|"soullink", seed (optional), upr: {UPR setting: value}, tweaks: [..], extras: {friendship, fastEggs} }
    public static string RandoNew(string body)
    {
        string dir = null;
        try
        {
            Dictionary<string, object> req = Json.Deserialize<Dictionary<string, object>>(body);
            Dictionary<string, object> g = LibGet(Get(req, "game") as string);
            if (g == null) return Err("Pick a game first.");
            bool ds = (bool)g["ds"], vw2 = Get(g, "vw2") is bool && (bool)g["vw2"];
            string name = ((Get(req, "name") as string) ?? "").Trim();
            if (name.Length == 0) name = (string)g["name"] + " – " + DateTime.Now.ToString("d MMM yyyy");
            if (name.Length > 60)
            {   // shortened before an attempt's " #n", which has to stay (it numbers the attempts)
                System.Text.RegularExpressions.Match an = System.Text.RegularExpressions.Regex.Match(name, @"\s+#\d+$");
                name = an.Success ? name.Substring(0, Math.Max(1, 60 - an.Length)).TrimEnd() + an.Value : name.Substring(0, 60);
            }
            long seed;
            if (!long.TryParse(Convert.ToString(Get(req, "seed")), out seed)) seed = NewSeed();
            string id;
            using (RandomNumberGenerator r = RandomNumberGenerator.Create()) { byte[] b = new byte[4]; r.GetBytes(b); id = "w" + BitConverter.ToString(b).Replace("-", "").ToLowerInvariant(); }
            dir = Path.Combine(Paths.OwnRuns, id);
            Directory.CreateDirectory(dir);
            // a DS game is randomized into the run's own copy of the ROM (the base game is copied first, so the run is
            // listed while it builds); a 3DS game plays the library's game with the changed files laid over it
            string rom = LibPath(g);
            Dictionary<string, object> game = new Dictionary<string, object> { { "id", g["game"] } };
            if (ds)
            {
                rom = new string(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()) + ".nds";
                File.Copy(LibPath(g), Path.Combine(dir, rom));
                if (LibHack(g) != null) game["hackId"] = LibHack(g);          // Volt White 2 Redux, Boundless Black 2
            }
            Dictionary<string, object> run = new Dictionary<string, object> {
                { "weshonator", 1 }, { "name", name }, { "game", game },
                { "created", DateTime.UtcNow.ToString("o") }, { "base", g["id"] }, { "mode", (Get(req, "mode") as string) == "soullink" ? "soullink" : "solo" },
                { "rando", new Dictionary<string, object> { { "seed", seed.ToString() }, { "seedMode", (Get(req, "seedMode") as string) == "same" ? "same" : "unique" }, { "upr", Get(req, "upr") ?? new Dictionary<string, object>() },
                                                            { "tweaks", Get(req, "tweaks") ?? new object[0] }, { "extras", Get(req, "extras") ?? new Dictionary<string, object>() } } },
                { "build", "building" }, { "chain", Get(req, "chain") as string },
                { "outputs", new Dictionary<string, object> { { "p1", new Dictionary<string, object> { { "rom", rom }, { "log", "spoiler.txt" } } } } } };
            if (ds) run["lib"] = g["id"];
            Dictionary<string, object> rx = (Dictionary<string, object>)run["rando"], ex = rx["extras"] as Dictionary<string, object>;
            if (ex != null && Get(ex, "coopStory") is bool && (bool)ex["coopStory"])
            {   // co-op story fights: the battle data (trainers, Pokémon, moves) comes from this seed – the room's host's – so both
                // games fight the same story battles; the rest of the game (starters, encounters, items) follows the run's own seed
                long bs;
                rx["battleSeed"] = (long.TryParse(Convert.ToString(Get(req, "battleSeed")), out bs) ? bs : seed).ToString();
            }
            WriteRun(dir, run);
            string introId = Get(req, "introId") as string, romFile = ds ? Path.Combine(dir, rom) : null;
            bool intro = introId != null ? introId != "" && IntroApply((string)g["id"], id, romFile, introId)
                                         : Get(req, "intro") is bool && (bool)req["intro"] && IntroApply((string)g["id"], id, romFile);
            StartBuild(id);
            return Json.Serialize(new Dictionary<string, object> { { "ok", true }, { "id", id }, { "name", name }, { "intro", intro } });
        }
        catch (Exception e)
        {
            Log.Write("new randomized run failed: " + e);
            // a run folder without its run.json (the ROM copy failed: disk full…) is only a half-copied ROM: gone again
            try { if (dir != null && Directory.Exists(dir) && !File.Exists(Path.Combine(dir, "run.json"))) Directory.Delete(dir, true); } catch { }
            return Err(e.Message);
        }
    }

    // ---- rooms: a run's plan (game + every randomizer setting + the seed if both play the same one) for the partner
    public static void RoomPublishPlan(string runId, string replaces = null)
    {
        try
        {
            LinkInfo l = SoulLink.LinkFor(runId);
            if (l == null || l.RoomId == null) return;
            RunInfo r = Runs().FirstOrDefault(x => x.Id == runId);
            if (r == null) return;
            Dictionary<string, object> g = LibGet(LibFor(r));
            Dictionary<string, object> run = r.Own ? ReadRun(r.Dir) : null;
            Dictionary<string, object> rando = run == null ? null : Get(run, "rando") as Dictionary<string, object>;
            string mode = rando != null && (Get(rando, "seedMode") as string) == "same" ? "same" : "unique";
            Dictionary<string, object> p = new Dictionary<string, object> {
                { "game", g == null ? null : g["game"] }, { "titleId", g == null ? null : Get(g, "titleId") }, { "gameName", g == null ? r.Name : g["name"] },
                { "runName", Regex.Replace(r.Name, @"\s+#\d+$", "") }, { "ds", rando == null }, { "seedMode", mode }, { "attempt", l.Attempt }, { "pair", l.Pair },
                { "vw2", g != null && Get(g, "vw2") is bool && (bool)g["vw2"] }, { "hack", g == null ? null : LibHack(g) } };
            if (replaces != null) p["replaces"] = replaces;
            p["app"] = AppInfo.Version;                          // the same seed only gives the same game with the same app and base game
            try { if (g != null) p["romSize"] = new FileInfo(LibPath(g)).Length; } catch { }
            if (rando != null)
            {
                p["upr"] = Get(rando, "upr"); p["tweaks"] = Get(rando, "tweaks"); p["extras"] = Get(rando, "extras");
                if (mode == "same") p["seed"] = Get(rando, "seed");
                if (Get(rando, "battleSeed") != null) p["battleSeed"] = Get(rando, "battleSeed");   // co-op: the shared battle data
            }
            else p["dsOpts"] = RomPatcher.DsOpts(r.Dir);            // a DS run: Set / Fast / 1 EXP go to the partner too
            Friends.PublishPlan(l.RoomId, p);
        }
        catch (Exception e) { Log.Write("room plan: " + e.Message); }
    }

    // the partner's plan, built here: the same game from my library, their settings, their seed or a new one.
    // pair: my half of that room run (built again after a delete, or one I skipped); else the plan waiting in the room
    public static string PlanBuild(string roomId, bool deleteOld, string pair = null)
    {
        try
        {
            Dictionary<string, object> p = pair != null ? Friends.PlanFor(roomId, pair) : Friends.Plan(roomId);
            if (p == null) return Err(pair != null ? "This run's settings haven't arrived yet – try again in a moment." : "There's no new run to follow in this room (any more).");
            pair = Friends.PlanPair(p);
            string kind = Get(p, "game") as string, tid = Convert.ToString(Get(p, "titleId"));
            bool hack = Get(p, "vw2") is bool && (bool)p["vw2"];           // Volt White 2 Redux and White 2 are both "pokemon-white-2"
            List<Dictionary<string, object>> have = LibLoad().Where(x => File.Exists(LibPath(x))).ToList();
            // the exact game: Black 2, Boundless Black 2 and the hacks all say "pokemon-black-2"/"-white-2" – never one for another.
            // A plan from an older Weshonator has no "hack": its vw2 flag and the game's name tell
            string want = p.ContainsKey("hack") ? Get(p, "hack") as string : hack ? "volt-white-2-redux"
                        : (Get(p, "gameName") as string) == Gen5Code.BoundlessName ? Gen5Code.BoundlessId : null;
            Dictionary<string, object> g = have.FirstOrDefault(x => kind != null && (x["game"] as string) == kind && LibHack(x) == want)
                ?? (want == null ? have.FirstOrDefault(x => !string.IsNullOrEmpty(tid) && Convert.ToString(Get(x, "titleId")) == tid && LibHack(x) == null) : null);
            if (g == null) return Err("You need " + (Get(p, "gameName") ?? "their game") + " in your library first – add it under ＋ New run, then build again.");
            if (Friends.MyRoomRun(roomId, pair) != null) return Err("You have your run of this one already.");
            string rep = Get(p, "replaces") as string, old = rep == null ? null : Friends.MyRoomRun(roomId, rep);   // a restart: my run of the attempt before
            if (old != null && deleteOld && Playing(old)) return Err("Quit the game first.");
            string name = ((Get(p, "runName") as string) ?? (string)g["name"]).Trim();
            if (Runs().Any(x => x.Name == name || Regex.IsMatch(x.Name, "^" + Regex.Escape(name) + @"\s+#\d+$"))) name = name + " #" + NextAttempt(name);
            string res;
            if (Get(p, "ds") is bool && (bool)p["ds"]) res = NewRun(name, null, (string)g["id"], null, null, Get(p, "dsOpts") as string);
            else
            {
                res = RandoNew(Json.Serialize(new Dictionary<string, object> { { "game", g["id"] }, { "mode", "soullink" }, { "name", name },
                    { "seed", (Get(p, "seedMode") as string) == "same" ? Get(p, "seed") : null }, { "seedMode", Get(p, "seedMode") },
                    { "upr", Get(p, "upr") }, { "tweaks", Get(p, "tweaks") }, { "extras", Get(p, "extras") }, { "battleSeed", Get(p, "battleSeed") } }));
            }
            Dictionary<string, object> d = Json.Deserialize<Dictionary<string, object>>(res);
            if (!d.ContainsKey("ok")) return res;
            string id = (string)d["id"];
            Friends.LinkRun(id, roomId, true, pair, p);
            if (Friends.PlanPair(Friends.Plan(roomId)) == pair) Friends.PlanDone(roomId);
            if (deleteOld && old != null && old != id)
            {
                Dictionary<string, object> del = Json.Deserialize<Dictionary<string, object>>(DeleteRun(old));
                d["deleted"] = del.ContainsKey("ok");
                if (!del.ContainsKey("ok")) d["deleteError"] = del["error"];
            }
            Log.Write("room " + roomId + ": built " + id + " from the partner's plan (seed " + Get(p, "seedMode") + ")");
            // the same seed / the shared co-op battles need the same Weshonator version and the same base game on both sides
            List<string> differ = new List<string>();
            string theirApp = Get(p, "app") as string;
            if (theirApp != null && theirApp != AppInfo.Version) differ.Add("you have Weshonator " + AppInfo.Version + ", your partner " + theirApp);
            try { if (Get(p, "romSize") != null && Convert.ToInt64(Get(p, "romSize")) != new FileInfo(LibPath(g)).Length) differ.Add("your copies of the game aren't the same file"); } catch { }
            if (differ.Count > 0 && ((Get(p, "seedMode") as string) == "same" || Get(p, "battleSeed") != null))
            {
                d["warning"] = "Heads-up: " + string.Join("; ", differ) + " – the two games may not come out the same. Update or use the same game file, then build again.";
                Log.Write("room " + roomId + ": " + d["warning"]);
            }
            return Json.Serialize(d);
        }
        catch (Exception e) { Log.Write("plan build failed: " + e); return Err(e.Message); }
    }

    // a fresh run with the same game and settings, new seed ("Same settings again" after a lost run)
    public static string RandoAgain(string runId, bool intro = false)
    {
        try
        {
            string dir = Path.Combine(Paths.OwnRuns, runId);
            Dictionary<string, object> run = ReadRun(dir);
            Dictionary<string, object> rando = Get(run, "rando") as Dictionary<string, object>;
            if (rando == null) return Err("This run wasn't made by the randomizer.");
            string name = Regex.Replace((string)run["name"], @"\s+#\d+$", "");
            int n = NextAttempt(name);
            return RandoNew(Json.Serialize(new Dictionary<string, object> { { "game", run["base"] }, { "name", name + " #" + n }, { "mode", run["mode"] },
                { "upr", rando["upr"] }, { "tweaks", rando["tweaks"] }, { "extras", rando["extras"] }, { "seedMode", Get(rando, "seedMode") },
                { "chain", (Get(run, "chain") as string) ?? runId }, { "intro", intro } }));
        }
        catch (Exception e) { return Err(e.Message); }
    }

    // new seed for a run that hasn't been played yet (unplayable starters? reroll in seconds)
    public static string RandoReroll(string runId, string seedText)
    {
        try
        {
            string dir = Path.Combine(Paths.OwnRuns, runId);
            Dictionary<string, object> run = ReadRun(dir);
            Dictionary<string, object> rando = Get(run, "rando") as Dictionary<string, object>;
            if (rando == null) return Err("This run wasn't made by the randomizer.");
            if (Playing(runId)) return Err("Quit the game first.");
            // a build that never finished can always go again (its save is only the intro's, the game was never played)
            string bst = Get(run, "build") as string;
            if (bst != "failed" && bst != "building" && Played(runId)) return Err("This run has a save already – use “Same settings again” for a fresh run.");
            LinkInfo rl = SoulLink.LinkFor(runId);
            if (rl != null && rl.RoomId != null)                 // the partner already has this run's plan (and maybe its seed)
                return Err("This run is in a room – your partner already got its plan. Use “End & reset run” for a new attempt together.");
            bool busy; lock (building) busy = building.ContainsKey(runId);
            if (busy) return Err("It's still building.");
            long seed;
            rando["seed"] = (long.TryParse(seedText, out seed) ? seed : NewSeed()).ToString();
            run["build"] = "building";
            WriteRun(dir, run);
            StartBuild(runId);
            return Json.Serialize(new Dictionary<string, object> { { "ok", true } });
        }
        catch (Exception e) { return Err(e.Message); }
    }

    static bool Played(string runId)
    {
        string sd = Path.Combine(Paths.Home, "3ds", runId, "Azahar", "sdmc", "Nintendo 3DS"), own = Path.Combine(Paths.OwnRuns, runId);
        return (Directory.Exists(sd) && Directory.GetFiles(sd, "main", SearchOption.AllDirectories).Any()) ||
               (Directory.Exists(own) && Directory.GetFiles(own, "*.sav").Any());     // a DS run: the save next to its ROM
    }

    static readonly Dictionary<string, string> building = new Dictionary<string, string>();   // run -> what it's doing
    static void StartBuild(string runId)
    {
        lock (building) building[runId] = "Starting…";
        new Thread(() =>
        {
            string dir = Path.Combine(Paths.OwnRuns, runId);
            string state = "failed", msg = null;
            List<string> starters = new List<string>();
            try
            {
                Dictionary<string, object> run = ReadRun(dir);
                Dictionary<string, object> g = LibGet(run["base"] as string);
                if (g == null) throw new InvalidDataException("the game isn't in the library any more");
                Dictionary<string, object> rando = (Dictionary<string, object>)run["rando"];
                string seed = (string)rando["seed"];
                if ((Get(g, "hack") as string) == Gen5Code.BoundlessId)
                {   // Boundless Black 2: Weshonator's own randomizer (UPR can't read the hack), then the usual DS finish
                    lock (building) building[runId] = "Randomizing…";
                    string bt = Path.Combine(dir, "build.nds"), blog = Path.Combine(dir, "spoiler.txt");
                    Stopwatch bw = Stopwatch.StartNew();
                    File.Copy(LibPath(g), bt, true);
                    // the game tweaks ride along as "t_NAME": true (FASTEST_TEXT → t_FASTEST_TEXT)
                    Dictionary<string, object> bupr = new Dictionary<string, object>(Get(rando, "upr") as Dictionary<string, object> ?? new Dictionary<string, object>());
                    object[] btw = Get(rando, "tweaks") as object[] ?? (Get(rando, "tweaks") as System.Collections.ArrayList ?? new System.Collections.ArrayList()).ToArray();
                    foreach (object t in btw) if (t != null) bupr["t_" + Convert.ToString(t)] = true;
                    string sum = Bb2Randomizer.Run(bt, bupr, long.Parse(seed), blog);
                    Log.Write("run " + runId + ": " + sum);
                    if (File.Exists(blog))
                        starters.AddRange(File.ReadAllLines(blog).Select(l => Regex.Match(l, @"^\s*Set starter (\d) to (.+)$")).Where(mt => mt.Success)
                                          .OrderBy(mt => mt.Groups[1].Value).Select(mt => mt.Groups[2].Value.Trim()));
                    lock (building) building[runId] = "Finishing…";
                    FinishDs(runId, dir, run, g, rando, bt, blog, starters);
                    state = "ready";
                    Log.Write("run " + runId + " randomized in " + bw.ElapsedMilliseconds + " ms (seed " + seed + ")");
                    goto record;                                  // past the UPR build, to recording the result
                }
                lock (building) building[runId] = "Getting the randomizer ready…";
                InstallTools();                                   // downloads only the first time; refreshes WeshUpr.class
                // settings file: UPR fields + misc tweaks
                StringBuilder props = new StringBuilder("# Weshonator → UPR ZX settings\n");
                Dictionary<string, object> upr = Get(rando, "upr") as Dictionary<string, object> ?? new Dictionary<string, object>();
                if (LibHack(g) == "volt-white-2-redux" && Get(upr, "balanceShopPrices") is bool && (bool)upr["balanceShopPrices"])
                {   // UPR's price balancing reads White 2's item data archive, which Redux moved (a 12-byte file there): the
                    // build crashed in Gen5RomHandler.setShopPrices. Shops still get random items, at the hack's own prices.
                    upr = new Dictionary<string, object>(upr); upr["balanceShopPrices"] = false;
                    Log.Write("run " + runId + ": fair shop prices skipped (Volt White 2 Redux keeps its item data where the randomizer can't read it)");
                }
                Dictionary<string, object> ex0 = Get(rando, "extras") as Dictionary<string, object>;
                if (ex0 != null && Get(ex0, "coopStory") is bool && (bool)ex0["coopStory"]
                    && new[] { "randomizeTrainerNames", "randomizeTrainerClassNames" }.Any(k => Get(upr, k) is bool && (bool)upr[k]))
                {   // co-op story fights find the story trainers by their names and classes ("Leader", "Hugh"…): random names would
                    // share the wrong fights, and each player's own seed would name them differently
                    upr = new Dictionary<string, object>(upr); upr["randomizeTrainerNames"] = false; upr["randomizeTrainerClassNames"] = false;
                    Log.Write("run " + runId + ": random trainer names skipped (co-op story fights need the real names)");
                }
                foreach (KeyValuePair<string, object> kv in upr)
                    if (Regex.IsMatch(kv.Key, "^[A-Za-z0-9]+$") && !(Convert.ToString(kv.Value, System.Globalization.CultureInfo.InvariantCulture) ?? "").Any(ch => ch == '\r' || ch == '\n'))
                        props.Append(kv.Key).Append('=').Append(kv.Value is bool ? ((bool)kv.Value ? "true" : "false") : Convert.ToString(kv.Value, System.Globalization.CultureInfo.InvariantCulture)).Append('\n');
                object[] tw = Get(rando, "tweaks") as object[] ?? (Get(rando, "tweaks") as System.Collections.ArrayList ?? new System.Collections.ArrayList()).ToArray();
                props.Append("@miscTweaks=").Append(string.Join(",", tw.Select(t => Convert.ToString(t)).Where(t => Regex.IsMatch(t, "^[A-Z0-9_]+$")))).Append('\n');
                string propsFile = Path.Combine(dir, "settings.properties");
                File.WriteAllText(propsFile, props.ToString(), new UTF8Encoding(false));

                bool ds = (bool)g["ds"];                          // DS: one randomized .nds; 3DS: a LayeredFS folder
                string tid = ds ? null : (string)g["titleId"];
                string mods = ds ? null : ModsDir(runId, tid), tmp = Path.Combine(dir, ds ? "build.nds" : "build");
                string work = Path.Combine(dir, "work");
                foreach (string x in new[] { tmp, work }) if (Directory.Exists(x)) Directory.Delete(x, true);
                if (File.Exists(tmp)) File.Delete(tmp);
                Directory.CreateDirectory(work);
                // UPR keeps its temp files next to its jar: each build gets its own copy (1 MB), so builds can run side by side
                File.Copy(Path.Combine(ToolDir, "PokeRandoZX.jar"), Path.Combine(work, "PokeRandoZX.jar"));
                lock (building) building[runId] = "Randomizing…";
                string log = Path.Combine(dir, "spoiler.txt"), outLog = Path.Combine(dir, "build-log.txt");
                Stopwatch sw = Stopwatch.StartNew();
                RunUpr(LibPath(g), tmp, propsFile, seed, log, outLog, work);
                lock (building) building[runId] = "Finishing…";
                if (ds) { FinishDs(runId, dir, run, g, rando, tmp, log, starters); try { Directory.Delete(work, true); } catch { } }
                else
                {
                    // the randomizer writes <tmp>\<title id>\ (code.bin + romfs\…): move it where the 3DS core looks
                    string built = Path.Combine(tmp, tid);
                    if (!Directory.Exists(built)) throw new InvalidDataException("the randomizer wrote no files");
                    Dictionary<string, object> extras = Get(rando, "extras") as Dictionary<string, object> ?? new Dictionary<string, object>();
                    bool fr = Get(extras, "friendship") is bool && (bool)extras["friendship"], eggs = Get(extras, "fastEggs") is bool && (bool)extras["fastEggs"];
                    if (fr || eggs)
                    {
                        string m;
                        if (RomPatcher.PatchMods(LibPath(g), Path.Combine(built, "romfs"), fr, eggs, out m)) Log.Write("run " + runId + ": " + m);
                        else Log.Write("run " + runId + ": extras not applied: " + m);
                    }
                    if (Get(extras, "lowExp") is bool && (bool)extras["lowExp"])    // applied when the game starts (switchable in the game)
                        RomPatcher.SetLowExpWanted(Path.Combine(Paths.Home, "3ds", runId), true);
                    if (Directory.Exists(mods)) Directory.Delete(mods, true);
                    Directory.CreateDirectory(Path.GetDirectoryName(mods));
                    Directory.Move(built, mods);
                    Directory.Delete(tmp, true);
                    try { Directory.Delete(work, true); } catch { }
                }
                foreach (string line in File.ReadAllLines(log))
                {
                    Match mt = Regex.Match(line, @"^\s*Set starter \d+ to (.+)$");
                    if (mt.Success) starters.Add(mt.Groups[1].Value.Trim());
                }
                state = "ready";
                Log.Write("run " + runId + " randomized in " + sw.ElapsedMilliseconds + " ms (seed " + seed + ")");
            }
            catch (Exception e)
            {
                msg = e.Message; Log.Write("build of run " + runId + " failed: " + e);
                // the half-made build files go (a 512 MB build.nds, UPR's work folders): Reroll starts clean
                foreach (string f in new[] { "build.nds", "battle.nds" }) try { File.Delete(Path.Combine(dir, f)); } catch { }
                foreach (string d in new[] { "build", "work", "work-battle" }) try { if (Directory.Exists(Path.Combine(dir, d))) Directory.Delete(Path.Combine(dir, d), true); } catch { }
            }
            record:
            try
            {
                Dictionary<string, object> run = ReadRun(dir);
                run["build"] = state; run["buildMsg"] = msg; run["starters"] = starters; run["builtAt"] = DateTime.UtcNow.ToString("o");
                WriteRun(dir, run);
            }
            catch (Exception e) { Log.Write("run " + runId + ": couldn't record the build: " + e.Message); }
            lock (building) building.Remove(runId);
        }) { IsBackground = true, Name = "build " + runId }.Start();
    }

    // a DS build: the randomized .nds (built) gets Weshonator's parts, then replaces the run's ROM.
    //   Volt White 2 Redux  its legendaries, statics, gifts, eggs and starters sit in its own scripts, where UPR can't place them
    //                       (UPR does its wild Pokémon, grottos, trainers, items…): Weshonator's Redux patcher, with the run's seed,
    //                       for what the game's section turns on (older runs: Starters → starters; Legendaries, statics & gifts → the rest)
    //   extras              max friendship / fast eggs / 999 Rare Candies into the ROM; Set / Fast / 1 EXP as the run's in-game switches
    // the UPR randomizer (Java): the library game + settings file + seed -> a randomized game (+ spoiler log); work holds its
    // own copy of the jar (UPR keeps temp files next to it). Throws with the randomizer's error line when it fails.
    static void RunUpr(string libRom, string outRom, string propsFile, string seed, string spoiler, string outLog, string work)
    {
        ProcessStartInfo psi = new ProcessStartInfo(JavaExe(),
            "-Xmx4096M -cp \"" + ToolDir + ";" + Path.Combine(work, "PokeRandoZX.jar") + "\" WeshUpr \"" + libRom + "\" \"" + outRom + "\" \"" + propsFile + "\" " + seed + " \"" + spoiler + "\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = work };
        StringBuilder output = new StringBuilder();
        using (Process p = Process.Start(psi))
        {
            p.OutputDataReceived += (s, e) => { if (e.Data != null && !e.Data.StartsWith("NCCH: Visiting")) lock (output) output.AppendLine(e.Data); };
            p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
            p.BeginOutputReadLine(); p.BeginErrorReadLine();
            if (!p.WaitForExit(10 * 60 * 1000)) { try { p.Kill(); } catch { } throw new TimeoutException("the randomizer took more than 10 minutes"); }
            p.WaitForExit();
            File.WriteAllText(outLog, output.ToString(), new UTF8Encoding(false));
            if (p.ExitCode != 0)
            {
                string err = output.ToString().Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("ERROR") || l.Contains("Exception")) ?? "exit code " + p.ExitCode;
                throw new InvalidDataException("the randomizer failed: " + err);
            }
        }
    }

    static void FinishDs(string runId, string dir, Dictionary<string, object> run, Dictionary<string, object> g, Dictionary<string, object> rando,
                         string built, string log, List<string> starters)
    {
        if (!File.Exists(built)) throw new InvalidDataException("the randomizer wrote no game");
        Dictionary<string, object> extras = Get(rando, "extras") as Dictionary<string, object> ?? new Dictionary<string, object>();
        Dictionary<string, object> upr = Get(rando, "upr") as Dictionary<string, object> ?? new Dictionary<string, object>();
        Func<string, bool> on = k => Get(extras, k) is bool && (bool)extras[k];
        Func<string, bool> randomized = k => { string v = Convert.ToString(Get(upr, k)); return !string.IsNullOrEmpty(v) && v != "UNCHANGED"; };
        Settings mine = Settings.Load();
        bool vw2 = Get(g, "vw2") is bool && (bool)g["vw2"];
        string m;
        // the game's section (New run, at the top): its switches are in the extras; a run made before it (or an older partner's
        // plan) has none – then Starters / Legendaries & statics and the tray's switches decide, as before
        bool own = extras.ContainsKey("vwLegendary") || extras.ContainsKey("rareCandies");
        bool candiesWanted = own ? on("rareCandies") : vw2 ? mine.RareCandies : mine.RomRareCandies;
        if (vw2)
        {
            Settings s = new Settings { Kinds = new HashSet<string>(), FastEggs = !own && mine.FastEggs, StarterScreen = !own || on("vwScreen"), RareCandies = candiesWanted, MaxFriendship = false };
            if (own)
            {
                foreach (KeyValuePair<string, string> k in new Dictionary<string, string> { { "vwLegendary", "legendary" }, { "vwStatic", "static" }, { "vwStarter", "starter" }, { "vwGift", "gift" }, { "vwEgg", "egg" } })
                    if (on(k.Key)) s.Kinds.Add(k.Value);
            }
            else
            {
                if (randomized("startersMod")) s.Kinds.Add("starter");
                if (randomized("staticPokemonMod")) foreach (string k in new[] { "legendary", "static", "gift", "egg" }) s.Kinds.Add(k);
            }
            if (s.Kinds.Count > 0 || s.RareCandies)
            {
                long seed = long.Parse((string)rando["seed"]);
                if (Patcher.PatchFile(built, s, out m, (int)(seed ^ (seed >> 32)))) Log.Write("run " + runId + ": " + m);
                else Log.Write("run " + runId + ": Redux specials not randomized: " + m);
                string sp = Path.Combine(dir, Path.GetFileNameWithoutExtension(built) + " - Weshonator spoiler.txt");
                if (File.Exists(sp))
                {   // into the run's spoiler log; the new starters for the run card
                    string[] lines = File.ReadAllLines(sp);
                    File.AppendAllText(log, "\r\n--Volt White 2 Redux: legendaries, statics, gifts, eggs and starters (Weshonator)--\r\n" + string.Join("\r\n", lines.Skip(1)) + "\r\n", new UTF8Encoding(false));
                    foreach (string l in lines)
                    {
                        Match mt = Regex.Match(l, @"^starter\s+\S.*?->\s+(.+?)(\s+\[.*\])?$");
                        if (mt.Success) starters.Add(mt.Groups[1].Value.Trim());
                    }
                    File.Delete(sp);
                }
            }
        }
        if (vw2 && on("coopStory"))
        {   // co-op story fights: every story trainer fights a double battle (one with a single Pokémon gets a second) – the
            // two players' story fights become one shared double battle. Same seed on both sides = the same extra Pokémon.
            string bwork = Path.Combine(dir, "work-battle"), donor = Path.Combine(dir, "battle.nds");
            try
            {
                string seed = (string)rando["seed"], bs = (Get(rando, "battleSeed") as string) ?? seed;
                if (bs == seed)
                {   // this run's own seed is the battle seed (the host's run, or "same for both")
                    int[] ids = DexReader.Gen5(built).Trainers.Where(t => t.Story && CoopBattle.CoopFight(t.Id)).Select(t => t.Id).ToArray();
                    Log.Write("run " + runId + ": " + CoopStep(Bb2Randomizer.CoopStoryDoubles(built, ids, long.Parse(seed))));
                }
                else
                {   // the partner's run: the same settings with the host's seed, in a hidden copy, give the battle data – trainers,
                    // Pokémon stats / types / abilities, level-up moves, move data – so both games fight the same story battles
                    if (Directory.Exists(bwork)) Directory.Delete(bwork, true);
                    Directory.CreateDirectory(bwork);
                    File.Copy(Path.Combine(ToolDir, "PokeRandoZX.jar"), Path.Combine(bwork, "PokeRandoZX.jar"));
                    RunUpr(LibPath(g), donor, Path.Combine(dir, "settings.properties"), bs, Path.Combine(bwork, "spoiler.txt"), Path.Combine(bwork, "build-log.txt"), bwork);
                    int[] ids = DexReader.Gen5(donor).Trainers.Where(t => t.Story && CoopBattle.CoopFight(t.Id)).Select(t => t.Id).ToArray();
                    Log.Write("run " + runId + ": battle data from seed " + bs + ": " + CoopStep(Bb2Randomizer.CoopStoryDoubles(donor, ids, long.Parse(bs))));
                    Log.Write("run " + runId + ": " + CoopStep(Bb2Randomizer.CoopStoryDoubles(built, new int[0], long.Parse(seed))));   // the double-battle code
                    Log.Write("run " + runId + ": " + CoopStep(Bb2Randomizer.TakeFiles(built, donor, Bb2Randomizer.BattleFiles)));
                }
            }
            catch (Exception e)
            {
                Log.Write("run " + runId + ": co-op doubles failed: " + e.Message);
                try { if (File.Exists(donor)) File.Delete(donor); if (Directory.Exists(bwork)) Directory.Delete(bwork, true); } catch { }
                throw new InvalidOperationException("the co-op story fights couldn't be built (" + e.Message + ") – press Reroll to try again");
            }
            try { Log.Write("run " + runId + ": " + Bb2Randomizer.CoopWaitText(built)); } catch (Exception e) { Log.Write("run " + runId + ": co-op texts failed: " + e.Message); }
            try { if (File.Exists(donor)) File.Delete(donor); if (Directory.Exists(bwork)) Directory.Delete(bwork, true); } catch { }
        }
        bool fr = on("friendship"), eggs = on("fastEggs"), candies = !vw2 && candiesWanted;
        if (fr || eggs || candies)
        {
            if (RomPatcher.Patch(built, fr, eggs, candies, false, out m)) Log.Write("run " + runId + ": " + m);
            else Log.Write("run " + runId + ": extras not applied: " + m);
        }
        RomPatcher.SetRunSwitch(dir, "battleset", on("battleSet")); RomPatcher.SetRunSwitch(dir, "textfast", on("textFast"));
        RomPatcher.SetRunSwitch(dir, "lowexp", on("lowExp"));
        Dictionary<string, object> p1 = (Dictionary<string, object>)((Dictionary<string, object>)run["outputs"])["p1"];
        File.Copy(built, Path.Combine(dir, (string)p1["rom"]), true);
        File.Delete(built);
        // a new ROM (Reroll): "1 EXP is on" belonged to the old one – the next start patches this one afresh
        try { File.Delete(Path.Combine(dir, (string)p1["rom"]) + ".wesh-1exp"); } catch { }
    }

    // a co-op build step's answer: "not done" / "no room" means the two games wouldn't match – the build fails
    static string CoopStep(string msg)
    {
        if (msg != null && (msg.Contains("not done") || msg.Contains("no room"))) throw new InvalidOperationException(msg);
        return msg;
    }

    public static string RandoStatus(string runId)
    {
        string now;
        lock (building) building.TryGetValue(runId ?? "", out now);
        if (now != null) return Json.Serialize(new Dictionary<string, object> { { "build", "building" }, { "step", toolState != "" && now.StartsWith("Getting") ? toolState : now } });
        try
        {
            Dictionary<string, object> run = ReadRun(Path.Combine(Paths.OwnRuns, runId));
            return Json.Serialize(new Dictionary<string, object> { { "build", Get(run, "build") ?? "ready" }, { "msg", Get(run, "buildMsg") }, { "starters", Get(run, "starters") } });
        }
        catch (Exception e) { return Err(e.Message); }
    }

    // the run's settings (for "Change settings" in the new-run form)
    public static string RandoSettings(string runId)
    {
        try
        {
            Dictionary<string, object> run = ReadRun(Path.Combine(Paths.OwnRuns, runId));
            return Json.Serialize(new Dictionary<string, object> { { "game", run["base"] }, { "mode", run["mode"] }, { "rando", run["rando"] }, { "name", run["name"] } });
        }
        catch (Exception e) { return Err(e.Message); }
    }

    // extra fields for the runs list
    static void RandoInfo(RunInfo r, Dictionary<string, object> d)
    {
        if (!r.Own) return;
        try
        {
            Dictionary<string, object> run = ReadRun(r.Dir);
            if (Get(run, "rando") == null) return;
            string now;
            lock (building) building.TryGetValue(r.Id, out now);
            d["rando"] = true;
            d["build"] = now != null ? "building" : (Get(run, "build") as string) == "building" ? "failed" : Get(run, "build") ?? "ready";   // "building" on disk + no thread = the app was closed meanwhile
            d["buildMsg"] = now ?? Get(run, "buildMsg");
            d["starters"] = Get(run, "starters");
            d["seed"] = Get((Dictionary<string, object>)run["rando"], "seed");
            d["mode"] = Get(run, "mode");
            d["base"] = Get(run, "base");
            d["played"] = Played(r.Id);
        }
        catch { }
    }
}

static partial class Watcher
{
    // why a randomized run can't be played yet (null = it can)
    static string RandoNotReady(RunInfo r)
    {
        if (!r.Own) return null;
        Dictionary<string, object> d = new Dictionary<string, object>();
        RandoInfo(r, d);
        if (!d.ContainsKey("rando")) return null;
        if ((d["build"] as string) == "building") return "It's still being randomized – a few seconds.";
        if ((d["build"] as string) != "ready") return "This run's randomization failed – press Reroll to build it again.";
        return null;
    }
    // folder with the randomized game files of a run (null = not a randomized run)
    static string RandoMods(RunInfo r)
    {
        if (!r.Own) return null;
        try
        {
            Dictionary<string, object> run = ReadRun(r.Dir);
            if (Get(run, "rando") == null) return null;
            Dictionary<string, object> g = LibGet(run["base"] as string);
            return g == null || (bool)g["ds"] ? null : ModsDir(r.Id, (string)g["titleId"]);      // a DS run's ROM is randomized itself
        }
        catch { return null; }
    }
}

// ---- restarts, intro saves, run pictures --------------------------------------------------------------------
//   A restart ("End & reset run") makes a new attempt of the same run: same game and settings, new seed, and the
//   new run.json gets "chain" = the first attempt's id, so attempts of one run belong together.
//   Intro save   <Home>\intros\<library game>\ (intro.json + the 3DS SD card "sdmc\", or a DS "save.sav"): a save you
//                made once (e.g. right before the starters) that new attempts / runs of that game can start from.
static partial class Watcher
{
    // the next attempt number after every "<name> #n" there is (counts up even when older attempts were removed)
    static int NextAttempt(string name)
    {
        int n = 1;
        foreach (RunInfo r in Runs())
        {
            Match m = Regex.Match(r.Name, "^" + Regex.Escape(name) + @"\s+#(\d+)$");
            if (m.Success) n = Math.Max(n, int.Parse(m.Groups[1].Value));
        }
        return n + 1;
    }
    // <Home>\intros\<game>\<intro id>\ (intro.json + "sdmc\" or "save.sav"); selected.txt = the one new attempts start from
    static string IntroDir(string lib) { return Path.Combine(Paths.Home, "intros", lib); }
    static string IntroSlot(string lib, string id) { return Path.Combine(IntroDir(lib), id); }

    // the first version kept one intro right in the game's folder: move it into a slot of its own
    static void IntroMigrate(string lib)
    {
        try
        {
            string dir = IntroDir(lib), old = Path.Combine(dir, "intro.json");
            if (!File.Exists(old)) return;
            string id = "i" + File.GetLastWriteTimeUtc(old).ToString("yyyyMMddHHmmss"), slot = IntroSlot(lib, id);
            Directory.CreateDirectory(slot);
            foreach (string n in new[] { "sdmc", "save.sav" })
            {
                string f = Path.Combine(dir, n);
                if (Directory.Exists(f)) Directory.Move(f, Path.Combine(slot, n));
                else if (File.Exists(f)) File.Move(f, Path.Combine(slot, n));
            }
            File.Move(old, Path.Combine(slot, "intro.json"));
            File.WriteAllText(Path.Combine(dir, "selected.txt"), id);
        }
        catch (Exception e) { Log.Write("intro migrate " + lib + ": " + e.Message); }
    }

    static List<Dictionary<string, object>> IntroList(string lib)
    {
        List<Dictionary<string, object>> l = new List<Dictionary<string, object>>();
        if (string.IsNullOrEmpty(lib) || !Directory.Exists(IntroDir(lib))) return l;
        IntroMigrate(lib);
        foreach (string d in Directory.GetDirectories(IntroDir(lib)).OrderBy(x => x))
            try
            {
                string f = Path.Combine(d, "intro.json");
                if (!File.Exists(f)) continue;
                Dictionary<string, object> i = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(f));
                i["id"] = Path.GetFileName(d);
                if (!(Get(i, "name") is string)) i["name"] = "Intro " + (l.Count + 1);
                l.Add(i);
            }
            catch { }
        return l;
    }
    static string IntroSelected(string lib)
    {
        if (string.IsNullOrEmpty(lib)) return null;
        IntroMigrate(lib);
        string f = Path.Combine(IntroDir(lib), "selected.txt");
        string id = File.Exists(f) ? File.ReadAllText(f).Trim() : null;
        return !string.IsNullOrEmpty(id) && File.Exists(Path.Combine(IntroSlot(lib, id), "intro.json")) ? id : null;
    }
    // the library game a run is made from (null = not in the library)
    static string LibFor(RunInfo r)
    {
        if (!string.IsNullOrEmpty(r.Base)) return r.Base;
        if (!string.IsNullOrEmpty(r.Lib)) return r.Lib;
        Dictionary<string, object> g = LibLoad().FirstOrDefault(x => (x["game"] as string) == r.GameId && LibHack(x) == r.Hack);
        return g == null ? null : (string)g["id"];
    }

    // the intro new attempts start from (null = from the very beginning)
    static Dictionary<string, object> IntroInfo(string lib)
    {
        string id = IntroSelected(lib);
        return id == null ? null : IntroList(lib).FirstOrDefault(i => (string)i["id"] == id);
    }

    // extra fields for the runs list: picture, last played, restart / intro info
    static void RunExtras(RunInfo r, Dictionary<string, object> d)
    {
        string lib = LibFor(r);
        bool ds = r.Rom.EndsWith(".nds", StringComparison.OrdinalIgnoreCase);
        d["lib"] = lib;
        d["art"] = (lib != null && File.Exists(Path.Combine(LibDir, lib + ".png"))) || ds;
        d["active"] = r.Active.ToString("o");
        d["chain"] = r.Chain;
        d["is3ds"] = !ds;
        d["canRestart"] = r.Own && lib != null && (ds || d.ContainsKey("rando"));
        d["intro"] = IntroInfo(lib);
        try { d["hasSave"] = SaveReader.FindSave(r.Dir, r.Id, r.Slot, r.Rom) != null; } catch { d["hasSave"] = false; }
    }

    // a run's picture: the library game's box art, else a DS ROM's own icon (from its banner)
    public static byte[] RunArt(string runId)
    {
        RunInfo r = Runs().FirstOrDefault(x => x.Id == runId);
        if (r == null) return null;
        string lib = LibFor(r);
        if (lib != null && File.Exists(Path.Combine(LibDir, lib + ".png"))) return File.ReadAllBytes(Path.Combine(LibDir, lib + ".png"));
        if (!r.Rom.EndsWith(".nds", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            using (FileStream f = File.OpenRead(r.Rom))
            {
                byte[] h = new byte[0x70]; f.Read(h, 0, h.Length);
                long banner = BitConverter.ToUInt32(h, 0x68);
                if (banner == 0) return null;
                byte[] b = new byte[0x240]; f.Position = banner; if (f.Read(b, 0, b.Length) < b.Length) return null;
                using (System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                {
                    System.Drawing.Color[] pal = new System.Drawing.Color[16];
                    for (int i = 0; i < 16; i++)
                    {
                        int c = BitConverter.ToUInt16(b, 0x220 + 2 * i);
                        pal[i] = System.Drawing.Color.FromArgb(i == 0 ? 0 : 255, (c & 31) * 255 / 31, ((c >> 5) & 31) * 255 / 31, ((c >> 10) & 31) * 255 / 31);
                    }
                    for (int ty = 0; ty < 4; ty++) for (int tx = 0; tx < 4; tx++) for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++)
                    {
                        int v = b[0x20 + (ty * 4 + tx) * 32 + y * 4 + x / 2];
                        bmp.SetPixel(tx * 8 + x, ty * 8 + y, pal[(x & 1) == 0 ? v & 15 : v >> 4]);
                    }
                    using (MemoryStream m = new MemoryStream()) { bmp.Save(m, System.Drawing.Imaging.ImageFormat.Png); return m.ToArray(); }
                }
            }
        }
        catch { return null; }
    }

    // "Save as a new intro": copies the run's current in-game save into a new intro of its game (and picks it)
    public static string IntroSave(string runId, string name)
    {
        try
        {
            RunInfo r = Runs().FirstOrDefault(x => x.Id == runId);
            if (r == null) return Err("run not found");
            string lib = LibFor(r);
            if (lib == null) return Err("This run's game isn't in your library – add it on the Play page (＋ New run → Add a game) first.");
            string save = SaveReader.FindSave(r.Dir, r.Id, r.Slot, r.Rom);
            if (save == null) return Err("No save yet – save in the game first.");
            IntroMigrate(lib);
            name = (name ?? "").Trim();
            if (name.Length == 0) name = "Intro " + (IntroList(lib).Count + 1);
            if (name.Length > 40) name = name.Substring(0, 40);
            string id = "i" + DateTime.UtcNow.ToString("yyyyMMddHHmmss"), slot = IntroSlot(lib, id), tmp = slot + ".new";
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            Directory.CreateDirectory(tmp);
            if (r.Rom.EndsWith(".nds", StringComparison.OrdinalIgnoreCase)) File.Copy(save, Path.Combine(tmp, "save.sav"));
            else
            {
                int at = save.IndexOf(@"\sdmc\", StringComparison.OrdinalIgnoreCase);
                if (at < 0) return Err("Couldn't find the save's SD card folder.");
                CopyDir(Path.Combine(save.Substring(0, at), "sdmc", "Nintendo 3DS"), Path.Combine(tmp, "sdmc", "Nintendo 3DS"));
            }
            File.WriteAllText(Path.Combine(tmp, "intro.json"), Json.Serialize(new Dictionary<string, object> {
                { "name", name }, { "saved", File.GetLastWriteTime(save).ToString("yyyy-MM-dd HH:mm") }, { "from", r.Name } }), new UTF8Encoding(false));
            if (Directory.Exists(slot)) Directory.Delete(slot, true);
            Directory.Move(tmp, slot);
            File.WriteAllText(Path.Combine(IntroDir(lib), "selected.txt"), id);
            Log.Write("intro save “" + name + "” for " + lib + " from run " + r.Id + " (" + save + ")");
            return Json.Serialize(new Dictionary<string, object> { { "ok", true }, { "lib", lib }, { "id", id }, { "intro", IntroInfo(lib) } });
        }
        catch (Exception e) { Log.Write("intro save failed: " + e); return Err(e.Message); }
    }

    static bool IntroOk(string lib, string id)
    {
        return lib != null && Regex.IsMatch(lib, "^[a-z0-9-]+$") && (id == null || Regex.IsMatch(id, "^i[0-9]+$"));
    }
    public static string IntroRemove(string lib, string id)
    {
        if (!IntroOk(lib, id) || id == null) return Err("bad intro");
        try
        {
            if (Directory.Exists(IntroSlot(lib, id))) Directory.Delete(IntroSlot(lib, id), true);
            return Json.Serialize(new Dictionary<string, object> { { "ok", true } });
        }
        catch (Exception e) { return Err(e.Message); }
    }
    // which intro new attempts of the game start from ("" = from the beginning)
    public static string IntroSelect(string lib, string id)
    {
        if (string.IsNullOrEmpty(id)) id = null;
        if (!IntroOk(lib, id)) return Err("bad intro");
        try
        {
            Directory.CreateDirectory(IntroDir(lib));
            File.WriteAllText(Path.Combine(IntroDir(lib), "selected.txt"), id ?? "");
            return Json.Serialize(new Dictionary<string, object> { { "ok", true } });
        }
        catch (Exception e) { return Err(e.Message); }
    }

    // puts an intro save into a new run (3DS: its SD card; DS: the .sav next to its ROM); id null = the picked one
    static bool IntroApply(string lib, string runId, string rom, string id = null)
    {
        try
        {
            if (id == null) id = IntroSelected(lib);
            if (id == null || !IntroOk(lib, id)) return false;
            string dir = IntroSlot(lib, id);
            if (!File.Exists(Path.Combine(dir, "intro.json"))) return false;
            if (Directory.Exists(Path.Combine(dir, "sdmc")))
                CopyDir(Path.Combine(dir, "sdmc"), Path.Combine(Paths.Home, "3ds", runId, "Azahar", "sdmc"));
            else if (rom != null && File.Exists(Path.Combine(dir, "save.sav")))
                File.Copy(Path.Combine(dir, "save.sav"), Path.ChangeExtension(rom, ".sav"), true);
            else return false;
            Log.Write("run " + runId + " starts from the " + lib + " intro " + id);
            return true;
        }
        catch (Exception e) { Log.Write("intro for run " + runId + " failed: " + e.Message); return false; }
    }

    // the run's "Battle style: Set" / "Text speed: Fast" settings go into its save every time it starts
    static void RunSaveOptions(RunInfo r)
    {
        try
        {
            if (!r.Own || Playing(r.Id)) return;            // never under a running game
            Dictionary<string, object> rando = Get(ReadRun(r.Dir), "rando") as Dictionary<string, object>;
            Dictionary<string, object> x = rando == null ? null : Get(rando, "extras") as Dictionary<string, object>;
            bool set = Get(x, "battleSet") is bool && (bool)x["battleSet"], fast = Get(x, "textFast") is bool && (bool)x["textFast"];
            string sd = Path.Combine(Paths.Home, "3ds", r.Id);                   // the emulator keeps them set in the game's memory
            RomPatcher.SetRunSwitch(sd, "battleset", set); RomPatcher.SetRunSwitch(sd, "textfast", fast);
            if (!set && !fast) return;
            string save = SaveReader.FindSave(r.Dir, r.Id, r.Slot, r.Rom);
            if (save == null) return;
            string m = SaveEditor.SetOptions7(save, set, fast);
            if (!string.IsNullOrEmpty(m)) Log.Write("run " + r.Id + ": save options set: " + m);
        }
        catch (Exception e) { Log.Write("save options for run " + r.Id + ": " + e.Message); }
    }

    static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true);
        foreach (string d in Directory.GetDirectories(from)) CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
    }

    // "End & reset run": a new attempt (same game + settings, new seed), optionally removing this one
    public static string RunRestart(string runId, bool delete, bool intro, bool follow = false)
    {
        try
        {
            RunInfo r = Runs().FirstOrDefault(x => x.Id == runId);
            if (r == null) return Err("run not found");
            if (!r.Own) return Err("Runs made in souldew restart in souldew.");
            if (Playing(runId)) return Err("Quit the game first.");
            LinkInfo gl = SoulLink.LinkFor(runId);
            if (gl != null && gl.RoomId != null && !Friends.RoomExists(gl.RoomId))
            {   // its room was deleted (by the partner, or the friend removed): the run goes on alone
                SoulLink.Leave(runId);
                Log.Write("run " + runId + ": its room is gone, restarting it on its own");
            }
            string lib = LibFor(r), res;
            if (Get(ReadRun(r.Dir), "rando") != null) res = RandoAgain(runId, intro);
            else if (lib != null && r.Rom.EndsWith(".nds", StringComparison.OrdinalIgnoreCase))
            {
                string name = Regex.Replace(r.Name, @"\s+#\d+$", "");
                int n = NextAttempt(name);
                res = NewRun(name + " #" + n, null, lib, intro ? "picked" : null, r.Chain ?? r.Id, RomPatcher.DsOpts(r.Dir));
            }
            else return Err("This run's game isn't in your library – add it on the Play page first.");
            Dictionary<string, object> d = Json.Deserialize<Dictionary<string, object>>(res);
            if (!d.ContainsKey("ok")) return res;
            LinkInfo rl = SoulLink.LinkFor(runId);
            if (rl != null && rl.RoomId != null)
            {   // a room: the new attempt is a new run of the room; my partner is asked to build theirs (and may drop their old one)
                Friends.LinkRun((string)d["id"], rl.RoomId, false, null, null, rl.Pair);
                d["linked"] = true;
            }
            else if (rl != null)
            {   // a SoulLink goes on with the new attempt; the partner is asked to start one too (unless I'm following theirs)
                long their = follow ? SoulLink.PendingAttempt(runId) : 0;
                SoulLink.MoveLink(runId, (string)d["id"], their > 0 ? their : (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds);
                d["linked"] = true;
                if (their == 0) RoomPublishPlan((string)d["id"]);       // a room: the partner gets my new attempt's plan
            }
            if (delete)
            {
                Dictionary<string, object> del = Json.Deserialize<Dictionary<string, object>>(DeleteRun(runId));
                d["deleted"] = del.ContainsKey("ok");
                if (!del.ContainsKey("ok")) d["deleteError"] = del["error"];
            }
            Log.Write("run " + runId + " restarted as " + d["id"] + (delete ? " (old attempt removed)" : ""));
            return Json.Serialize(d);
        }
        catch (Exception e) { Log.Write("restart failed: " + e); return Err(e.Message); }
    }
}
