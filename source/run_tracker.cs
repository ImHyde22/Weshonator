// Weshonator 3000 – the Nuzlocke / SoulLink run: who caught what where, linked by route, and who died. Built for
// several players from the start: every encounter row has one pick per player ("You" first). Player 2's column fills
// in once multiplayer exists. Saved as <Weshonator>\nuzlocke\<run>.json; the game window's sidebar shows it.
// Built with app_launcher.cs (C# 5, .NET Framework 4).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

class Pick
{
    public long Pid; public int Species, Level; public string Nick; public bool Dead; public string Caught, Died;
    public int Place = -1;                                      // where it was met (extras: the route it would belong to)
    public bool Manual, Fled;                                   // added by hand / the encounter that got away (no Pokémon)
    public bool IgnoreFaint;                                    // marked alive by hand: a faint counts again once it's healed
}
class LinkRec { public long A, B; public bool On; public long At; }     // a link drawn by hand: A mine, B the partner's
class CustomPlace { public int Id; public string Name, Kind; }          // an encounter named by hand (a static, a gift…)
class Encounter
{
    public int Place; public string Name; public List<Pick> Picks = new List<Pick>();    // index = player
}
class RunData
{
    public string Game, Rom;
    public List<string> Players = new List<string> { "You", "Player 2" };
    public List<Encounter> Encounters = new List<Encounter>();
    public List<long> Seen = new List<long>();                  // every own Pokémon already counted (player 0)
    public List<Pick> Extras = new List<Pick>();               // caught where an encounter was already used (dupes, gifts…)
    public bool Started; public string StartedAt;              // the run starts with the first Poké Balls: no deaths before
    public List<int> CheatBalls = new List<int>();             // balls the cheat menu gave (they don't start the run)
    public List<LinkRec> Links = new List<LinkRec>();          // links drawn by hand (both players' lists count)
    public List<string> Beaten = new List<string>();           // boss fights ticked off (level caps)
    public bool Challenge;                                     // Redux: Challenge Mode (seen in a fight, or set by hand)
    public List<CustomPlace> Custom = new List<CustomPlace>();  // encounters named by hand
    public string Lost, LostTo;                                // co-op story fight lost (both blacked out): when, against whom
}

class RunTracker
{
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
    // the save editor changed some Gen 5 PIDs (the PID is the Pokémon's identity there): the run's history follows them
    public static void Rekey(string runKey, List<long[]> moves)
    {
        if (string.IsNullOrEmpty(runKey) || runKey.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return;
        string f = Path.Combine(Paths.Home, "nuzlocke", runKey + ".json");
        if (!File.Exists(f)) return;
        RunData d = Json.Deserialize<RunData>(File.ReadAllText(f));
        if (d == null) return;
        int n = 0;
        foreach (long[] m in moves)
        {
            foreach (Pick p in d.Encounters.SelectMany(e => e.Picks).Concat(d.Extras)) if (p != null && p.Pid == m[0]) { p.Pid = m[1]; n++; }
            for (int i = 0; i < d.Seen.Count; i++) if (d.Seen[i] == m[0]) d.Seen[i] = m[1];
            foreach (LinkRec l in d.Links) if (l.A == m[0]) l.A = m[1];
        }
        if (n == 0) return;
        Paths.WriteSafe(f, Json.Serialize(d));
        Log.Write("run " + runKey + ": " + n + " Pokémon followed to their new PID (shiny changed in the save editor)");
    }
    public readonly RunData Data;
    public readonly string Key;                                 // the run id (souldew run) or a short hash of the ROM path
    readonly string file;
    readonly DexReader.Gen5Names names;
    bool challengeSeen;
    Dictionary<string, int> storyLevels;
    // Redux: trainers only Challenge Mode has (its gym leaders, Elite Four, Iris; the Challenge teams of Redux's own fights;
    // Lance, Victini's guardian, the Floccesy Ranch grunts) – a fight against one means the run plays Challenge Mode
    static readonly HashSet<int> ChallengeOnly = new HashSet<int>(Enumerable.Range(764, 18).Concat(new[] {
        825, 827, 829, 831, 833, 835, 837, 840, 841, 844, 845, 846, 847, 850, 851, 852, 868, 884 }));
    // Redux: every trainer's strongest level, by trainer number – the page's fights take their levels from it, so a
    // newer Redux version with other levels stays right
    public Dictionary<string, int> StoryLevels()
    {
        if (storyLevels == null)
        {
            storyLevels = new Dictionary<string, int>();
            foreach (DexReader.Trainer7 t in names.Trainers)
                if (t.Team.Count > 0) storyLevels[t.Id.ToString()] = t.Team.Max(m => m[2]);     // Redux's own fights aren't all story trainers
        }
        return storyLevels;
    }
    public readonly object Lock = new object();
    public LiveState Last;                                      // last good read (for the sidebar)
    public int Version;

    public RunTracker(string romPath, DexReader.Gen5Names names, string game)
    {
        this.names = names;
        // a run (Weshonator's or souldew's): its folder name is the run id; any other ROM: a short hash of its path
        string dir = Path.GetDirectoryName(Path.GetFullPath(romPath));
        string parent = Path.GetFullPath(Path.Combine(dir, "..")).TrimEnd('\\');
        string key = parent.Equals(Path.GetFullPath(Paths.Runs).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ||
                     parent.Equals(Path.GetFullPath(Paths.OwnRuns).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileName(dir)
            : BitConverter.ToString(System.Security.Cryptography.SHA1.Create().ComputeHash(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(romPath).ToLowerInvariant()))).Replace("-", "").Substring(0, 12);
        string given = Environment.GetEnvironmentVariable("WESH_RUN");          // set by the app for its runs (a randomized run's game sits in the library)
        if (!string.IsNullOrEmpty(given) && Directory.Exists(Path.Combine(Paths.OwnRuns, given))) key = given;
        Key = key;
        string folder = Path.Combine(Paths.Home, "nuzlocke");
        Directory.CreateDirectory(folder);
        file = Path.Combine(folder, key + ".json");
        try
        {
            if (File.Exists(file))
            {
                string text = null;
                for (int i = 0; ; i++)                            // briefly in use (the tray reads it every 3 s): try again
                    try { text = File.ReadAllText(file); break; }
                    catch (IOException) { if (i >= 10) throw; System.Threading.Thread.Sleep(100); }
                Data = Json.Deserialize<RunData>(text);
                if (Data == null && new FileInfo(file).Length > 0) throw new InvalidDataException("not a run file");
                if (Data == null && File.Exists(file + ".tmp"))
                {   // empty file next to a full new copy (a crash between the two steps of a save): that copy is the run
                    Data = Json.Deserialize<RunData>(File.ReadAllText(file + ".tmp"));
                    if (Data != null) Log.Write("run file empty – taken from its unfinished save (" + Path.GetFileName(file) + ".tmp)");
                }
            }
        }
        catch (Exception e)
        {   // kept aside, so the first save doesn't replace the run's history with an empty one
            Log.Write("run file unreadable (kept as .broken): " + e.Message);
            try { File.Copy(file, file + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), true); }
            catch (Exception e2) { noSave = true; Log.Write("run file couldn't be kept aside either (" + e2.Message + ") – this session won't write it"); }
        }
        if (Data == null) Data = new RunData();
        Data.Game = game; Data.Rom = Path.GetFileName(romPath);
        while (Data.Players.Count < 2) Data.Players.Add("Player " + (Data.Players.Count + 1));
    }

    // ---- SoulLink files next to the run: my live side for the tray, the partner's side from the tray ----
    string LiveFile { get { return file.Substring(0, file.Length - 5) + ".live.json"; } }
    string PartnerFile { get { return file.Substring(0, file.Length - 5) + ".partner.json"; } }
    string lastLive; DateTime lastLiveWrite = DateTime.MinValue, partnerTime = DateTime.MinValue;
    public Dictionary<string, object> Partner;                  // the partner's state (name, picks, team, place…), or null
    public void WriteLive(LiveState s)
    {
        if (!s.Ok) return;
        Dictionary<string, object> d = new Dictionary<string, object> {
            { "place", ZoneName(s.Zone) }, { "placeId", ZonePlace(s.Zone) }, { "inBattle", s.InBattle }, { "fight", Fight },
            // the whole Pokémon (moves, IVs / EVs, nature, ability, item) so the Pokédex can show its stats like souldew's live team
            { "team", s.Party.Select(m => new Dictionary<string, object> { { "species", m.Egg ? 0 : m.Species }, { "pid", m.Pid }, { "nick", m.Nick }, { "level", m.Level },
                                                                              { "hp", m.Hp }, { "maxHp", m.MaxHp }, { "egg", m.Egg }, { "form", m.Form },
                                                                              { "item", m.Item }, { "moves", m.Moves }, { "summary", new Dictionary<string, object> {
                                                                                  { "nature", m.Nature }, { "ability", m.Ability }, { "ivs", m.Ivs }, { "evs", m.Evs } } } }).ToList() } };
        string json = Json.Serialize(d);
        if (json == lastLive && (DateTime.UtcNow - lastLiveWrite).TotalSeconds < 5) return;
        d["at"] = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds;
        try { Paths.WriteSafe(LiveFile, Json.Serialize(d)); lastLive = json; lastLiveWrite = DateTime.UtcNow; }
        catch { }
    }
    public bool ReadPartner()
    {
        try
        {
            if (!File.Exists(PartnerFile)) { bool had = Partner != null; Partner = null; return had; }
            DateTime t = File.GetLastWriteTimeUtc(PartnerFile);
            if (t == partnerTime) return false;
            Dictionary<string, object> p = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(PartnerFile));
            if (p == null) return false;                          // read mid-write: the last good one stays, tried again next time
            partnerTime = t;
            lock (Lock) { Partner = p; Version++; }
            return true;
        }
        catch { return false; }
    }
    // the partner's pick per route (place id → { species, nick, level, dead })
    public Dictionary<int, Dictionary<string, object>> PartnerPicks()
    {
        Dictionary<int, Dictionary<string, object>> d = new Dictionary<int, Dictionary<string, object>>();
        object o;
        if (Partner != null && Partner.TryGetValue("picks", out o) && o is ArrayList)
            foreach (Dictionary<string, object> p in (ArrayList)o) d[Convert.ToInt32(p["place"])] = p;
        return d;
    }

    // SoulLink pairs, my Pokémon's PID → the partner's, by the page's rule (lkModel): links drawn by hand first (the newest
    // choice per pair wins, both players' lists), then the same route, unless that pair was unlinked by hand
    public Dictionary<long, long> LinkedPairs()
    {
        var res = new Dictionary<long, long>();
        lock (Lock)
        {
            Func<object, long> num = o => { try { return o == null ? 0 : Convert.ToInt64(o); } catch { return 0; } };
            Func<Dictionary<string, object>, string, object> g = (d, k) => { object v; return d != null && (d.TryGetValue(k, out v) || d.TryGetValue(k.ToLowerInvariant(), out v)) ? v : null; };
            var mine = new List<long[]>();                           // { pid, place, extra }
            foreach (Encounter e in Data.Encounters)
                if (e.Picks.Count > 0 && e.Picks[0] != null) mine.Add(new long[] { e.Picks[0].Pid, e.Place, 0 });
            foreach (Pick p in Data.Extras) mine.Add(new long[] { p.Pid, p.Place, 1 });
            var theirs = new List<long[]>();
            foreach (string list in new[] { "picks", "extras" })
            {
                object o;
                if (Partner == null || !Partner.TryGetValue(list, out o) || !(o is ArrayList)) continue;
                foreach (object x in (ArrayList)o)
                {
                    var p = x as Dictionary<string, object>;
                    if (p == null) continue;
                    long place = g(p, "place") != null ? num(g(p, "place")) : -1;
                    long id = g(p, "id") != null ? num(g(p, "id")) : -1000000 - place;
                    theirs.Add(new long[] { id, place, list == "extras" ? 1 : 0 });
                }
            }
            var recs = new Dictionary<string, object[]>();           // "a|b" → { a, b, on, at }
            Action<long, long, bool, long> rec = (a, b, on, at) => { string k = a + "|" + b; object[] r; if (!recs.TryGetValue(k, out r) || (long)r[3] < at) recs[k] = new object[] { a, b, on, at }; };
            foreach (LinkRec l in Data.Links) rec(l.A, l.B, l.On, l.At);
            object pl;
            if (Partner != null && Partner.TryGetValue("links", out pl) && pl is ArrayList)
                foreach (object x in (ArrayList)pl)
                {
                    var l = x as Dictionary<string, object>;
                    if (l == null) continue;
                    object on = g(l, "On");
                    rec(num(g(l, "B")), num(g(l, "A")), on == null || Convert.ToBoolean(on), num(g(l, "At")));   // theirs: A is their Pokémon
                }
            var usedM = new HashSet<long>(); var usedT = new HashSet<long>();
            foreach (object[] r in recs.Values.OrderByDescending(r => (long)r[3]))
            {
                long a = (long)r[0], b = (long)r[1];
                if (!(bool)r[2] || !mine.Any(m => m[0] == a) || !theirs.Any(t => t[0] == b) || usedM.Contains(a) || usedT.Contains(b)) continue;
                usedM.Add(a); usedT.Add(b); res[a] = b;
            }
            foreach (long[] a in mine)
            {
                if (a[2] != 0 || usedM.Contains(a[0])) continue;
                long[] b = theirs.FirstOrDefault(t => t[2] == 0 && t[1] == a[1] && !usedT.Contains(t[0]));
                if (b == null) continue;
                object[] r;
                if (recs.TryGetValue(a[0] + "|" + b[0], out r) && !(bool)r[2]) continue;
                usedM.Add(a[0]); usedT.Add(b[0]); res[a[0]] = b[0];
            }
        }
        return res;
    }

    // co-op story fights: one key for every version of the same fight. The rival's team (and trainer number) depends on
    // the starter he got, so two players with different starters reach different numbers for the same fight: story
    // "Pokémon Trainer" fights (Hugh, Bianca, Cheren, N) with the same name and team levels at consecutive numbers are one
    // fight (key = the lowest number). Not other classes: different Plasma Grunts share name and levels but stand elsewhere.
    public int CoopFightKey(int trainer)
    {
        DexReader.Trainer7 t = names.Trainers.FirstOrDefault(x => x.Id == trainer);
        if (t == null || !t.Story || t.ClassName != "Pokémon Trainer") return trainer;
        Func<DexReader.Trainer7, string> levels = x => string.Join(",", x.Team.Select(m => m[2]).OrderBy(l => l));
        string lv = levels(t);
        int key = trainer;
        for (;;)
        {
            DexReader.Trainer7 b = names.Trainers.FirstOrDefault(x => x.Id == key - 1);
            if (b == null || !b.Story || b.Class != t.Class || b.Name != t.Name || levels(b) != lv) return key;
            key--;
        }
    }

    // co-op story battles: both players blacked out against a story trainer – the 3 that fought are dead and the run is lost
    public void CoopLost(int trainer, IEnumerable<long> pids)
    {
        lock (Lock)
        {
            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            foreach (long pid in pids)
            {
                Pick p = Find(pid);
                if (p != null && !p.Dead) { p.Dead = true; p.Died = now; }
            }
            DexReader.Trainer7 t = names.Trainers.FirstOrDefault(x => x.Id == trainer);
            Data.Lost = now; Data.LostTo = t != null ? t.ClassName + " " + t.Name : "trainer " + trainer;
            Version++; Save();
            Log.Write("run: lost against " + Data.LostTo + " (co-op story fight)");
        }
    }

    public string PlaceName(int id)
    {
        if (id >= SpecialBase) { Special sp = Specials().FirstOrDefault(x => x.Id == id); return sp != null ? sp.Name : "Encounter " + id; }
        return id >= 0 && id < names.Places.Length && names.Places[id].Length > 0 ? names.Places[id] : "Place " + id;
    }

    // ---- encounters that aren't a route: fossils, legendary statics and gifts (per game), named by hand. Fixed ids,
    // so both players' lists line up: fossils 20000 + k, legendaries 30000 + k, own ones 40000 + a hash of the name
    public const int SpecialBase = 20000;
    public class Special { public int Id, Species; public string Name, Kind, Where, Match; public int[] Alt; }   // Alt: the same encounter as another species (version, choice)
    static readonly Special[] Fossils = new[] {
        F(0, "Old Amber", 142, "Aerodactyl"), F(1, "Helix Fossil", 138, "Omanyte"), F(2, "Dome Fossil", 140, "Kabuto"), F(3, "Root Fossil", 345, "Lileep"),
        F(4, "Claw Fossil", 347, "Anorith"), F(5, "Skull Fossil", 408, "Cranidos"), F(6, "Armor Fossil", 410, "Shieldon"), F(7, "Cover Fossil", 564, "Tirtouga"),
        F(8, "Plume Fossil", 566, "Archen"), F(9, "Jaw Fossil", 696, "Tyrunt"), F(10, "Sail Fossil", 698, "Amaura") };
    static Special F(int k, string item, int sp, string mon) { return new Special { Id = 20000 + k, Species = sp, Name = item, Kind = "fossil", Where = "Fossil Restoration Center (Route 8) · normally " + mon, Match = "" }; }
    static readonly Special[] Legends = BuildLegends();
    static Special[] BuildLegends()
    {
        List<Special> l = new List<Special>();
        Action<string, int, string, string> add = (name, sp, where, match) => l.Add(new Special { Id = 30000 + l.Count, Species = sp, Name = name, Kind = "legend", Where = where, Match = match });
        add("Type: Null", 772, "Gift from Gladion · Aether Paradise", "Aether Paradise");
        add("Cosmog", 789, "Gift · Lake of the Sunne / Moone", "Lake of the");
        add("Solgaleo / Lunala", 791, "Story · Altar of the Sunne / Moone", "Altar of the");
        add("Necrozma", 800, "After the story · Megalo Tower", "Megalo");
        add("Tapu Koko", 785, "Ruins of Conflict", "Ruins of Conflict");
        add("Tapu Lele", 786, "Ruins of Life", "Ruins of Life");
        add("Tapu Bulu", 787, "Ruins of Abundance", "Ruins of Abundance");
        add("Tapu Fini", 788, "Ruins of Hope", "Ruins of Hope");
        add("Zygarde", 718, "Zygarde Cube (cells)", "");
        add("Magearna", 801, "QR code gift", "");
        add("Poipole", 803, "Gift · Ultra Recon Squad", "");
        add("Nihilego", 793, "Ultra Deep Sea", "Ultra Deep Sea");
        add("Buzzwole", 794, "Ultra Jungle (Ultra Sun)", "Ultra Jungle");
        add("Pheromosa", 795, "Ultra Desert (Ultra Moon)", "Ultra Desert");
        add("Xurkitree", 796, "Ultra Plant", "Ultra Plant");
        add("Celesteela", 797, "Ultra Crater (Ultra Moon)", "Ultra Crater");
        add("Kartana", 798, "Ultra Forest (Ultra Sun)", "Ultra Forest");
        add("Guzzlord", 799, "Ultra Ruin", "Ultra Ruin");
        add("Stakataka", 805, "Poni Grove (Ultra Moon)", "Poni Grove");
        add("Blacephalon", 806, "Poni Grove (Ultra Sun)", "Poni Grove");
        foreach (int sp in new[] { 144, 145, 146, 150, 243, 244, 245, 249, 250, 377, 378, 379, 380, 381, 382, 383, 384, 480, 481, 482, 483, 484, 485, 486,
                                   487, 488, 638, 639, 640, 641, 642, 643, 644, 645, 646, 716, 717 })
            add(null, sp, "Ultra Wormhole · Ultra Space Wilds", "Ultra Space");
        return l.ToArray();
    }

    // ---- Sun / Moon
    static readonly Special[] FossilsSm = new[] {   // bought in Konikoni City (Olivia's shop), revived on Route 8; same ids as the USUM list
        FX(5, "Skull Fossil", 408, "Sun · bought in Konikoni City · Fossil Restoration Center (Route 8) · normally Cranidos"),
        FX(7, "Cover Fossil", 564, "Sun · bought in Konikoni City · Fossil Restoration Center (Route 8) · normally Tirtouga"),
        FX(6, "Armor Fossil", 410, "Moon · bought in Konikoni City · Fossil Restoration Center (Route 8) · normally Shieldon"),
        FX(8, "Plume Fossil", 566, "Moon · bought in Konikoni City · Fossil Restoration Center (Route 8) · normally Archen") };
    static Special FX(int k, string item, int sp, string where) { return new Special { Id = 20000 + k, Species = sp, Name = item, Kind = "fossil", Where = where, Match = "" }; }

    static Special[] BuildLegendsSm()
    {
        List<Special> l = new List<Special>();
        Action<string, int, string, string> add = (name, sp, where, match) => l.Add(new Special { Id = 30000 + l.Count, Species = sp, Name = name, Kind = "legend", Where = where, Match = match });
        add("Eevee (egg)", 133, "Gift egg · Pokémon Nursery, Paniola Ranch", "");
        add("Solgaleo / Lunala", 791, "Story · Altar of the Sunne / Moone · Lv 55", "Altar of the");
        add("Aerodactyl", 142, "Gift · Seafolk Village (Huntail boat) · Lv 40", "Seafolk Village");
        add("Tapu Koko", 785, "After the Champion fight · Ruins of Conflict · Lv 60", "Ruins of Conflict");
        add("Tapu Lele", 786, "After the story · Ruins of Life · Lv 60", "Ruins of Life");
        add("Tapu Bulu", 787, "After the story · Ruins of Abundance · Lv 60", "Ruins of Abundance");
        add("Tapu Fini", 788, "After the story · Ruins of Hope · Lv 60", "Ruins of Hope");
        add("Type: Null", 772, "Gift from Gladion after the story · Aether Paradise · Lv 40", "Aether Paradise");
        add("Porygon", 137, "Gift after the story · Aether House (Route 15) · Lv 30", "Route 15");
        add("Cosmog", 789, "After the story · Lake of the Sunne / Moone (through the altar's rift)", "Lake of the");
        add("Nihilego", 793, "Ultra Beast quest · Wela Volcano Park or Diglett's Tunnel · Lv 55", "Wela Volcano Park|Diglett");
        add("Buzzwole", 794, "Ultra Beast quest (Sun) · Melemele Meadow · Lv 65", "Melemele Meadow");
        add("Pheromosa", 795, "Ultra Beast quest (Moon) · Verdant Cavern · Lv 60", "Verdant Cavern");
        add("Xurkitree", 796, "Ultra Beast quest · Lush Jungle and Memorial Hill · Lv 65", "Lush Jungle|Memorial Hill");
        add("Kartana", 798, "Ultra Beast quest (Sun) · Malie Garden and Route 17 · Lv 60", "Malie Garden|Route 17");
        add("Celesteela", 797, "Ultra Beast quest (Moon) · Malie Garden and Haina Desert · Lv 65", "Malie Garden|Haina Desert");
        add("Guzzlord", 799, "Ultra Beast quest · Resolution Cave · Lv 70", "Resolution Cave");
        add("Necrozma", 800, "After the Ultra Beast quest · Ten Carat Hill (Farthest Hollow) · Lv 75", "Ten Carat Hill|Farthest Hollow");
        add("Zygarde", 718, "Zygarde Cube (cells) · assembled on Route 16", "");
        add("Magearna", 801, "QR code gift · picked up in Hau'oli City", "");
        return l.ToArray();
    }

    // ---- X / Y
    static readonly Special[] FossilsXy = new[] {   // revived in the Ambrette Town Fossil Lab; same ids as the USUM list
        FX(9, "Jaw Fossil", 696, "Glittering Cave (pick one of the two) · Ambrette Town Fossil Lab · normally Tyrunt"),
        FX(10, "Sail Fossil", 698, "Glittering Cave (pick one of the two) · Ambrette Town Fossil Lab · normally Amaura"),
        FX(0, "Old Amber", 142, "After the Elite Four · Rock Smash in Glittering Cave · normally Aerodactyl"),
        FX(1, "Helix Fossil", 138, "Y · after the Elite Four · Rock Smash in Glittering Cave · normally Omanyte"),
        FX(2, "Dome Fossil", 140, "Y · after the Elite Four · Rock Smash in Glittering Cave · normally Kabuto"),
        FX(3, "Root Fossil", 345, "X · after the Elite Four · Rock Smash in Glittering Cave · normally Lileep"),
        FX(4, "Claw Fossil", 347, "X · after the Elite Four · Rock Smash in Glittering Cave · normally Anorith"),
        FX(5, "Skull Fossil", 408, "After the Elite Four · Rock Smash in Glittering Cave · normally Cranidos"),
        FX(6, "Armor Fossil", 410, "After the Elite Four · Rock Smash in Glittering Cave · normally Shieldon"),
        FX(7, "Cover Fossil", 564, "After the Elite Four · Rock Smash in Glittering Cave · normally Tirtouga"),
        FX(8, "Plume Fossil", 566, "After the Elite Four · Rock Smash in Glittering Cave · normally Archen") };

    static Special[] BuildLegendsXy()
    {
        List<Special> l = new List<Special>();
        Action<string, int, string, string> add = (name, sp, where, match) => l.Add(new Special { Id = 30000 + l.Count, Species = sp, Name = name, Kind = "legend", Where = where, Match = match });
        add("Kanto starter", 1, "Gift from Professor Sycamore · Lumiose City · Lv 10 (Bulbasaur, Charmander or Squirtle)", "Lumiose City");
        add("Snorlax", 143, "Asleep on the bridge (Poké Flute) · Route 7 · Lv 15", "Route 7");
        add("Lucario", 448, "Gift from Korrina · Tower of Mastery · Lv 32", "Tower of Mastery");
        add("Lapras", 131, "Gift · Route 12 · Lv 30", "");
        add("Xerneas / Yveltal", 716, "Story · Team Flare Secret HQ · Lv 50", "Team Flare Secret HQ");
        add("Articuno / Zapdos / Moltres", 144, "Roams after the story, then Sea Spirit's Den · Lv 70 (Chespin: Articuno, Fennekin: Zapdos, Froakie: Moltres)", "Sea Spirit");
        add("Zygarde", 718, "After the story · Terminus Cave · Lv 70", "Terminus Cave");
        add("Mewtwo", 150, "After the story · Unknown Dungeon (Pokémon Village) · Lv 70", "Unknown Dungeon");
        return l.ToArray();
    }
    // ---- Black / White and Black 2 / White 2 (Serebii's gift / legendary pages, levels as in the games; the fossils are
    // revived in the Nacrene City museum). Version-only ones say so; one encounter for both versions' species (Alt).
    static readonly Special[] FossilsBw = new[] {
        FX(7, "Cover Fossil", 564, "Relic Castle (pick it or the Plume Fossil) · Nacrene City museum · normally Tirtouga"),
        FX(8, "Plume Fossil", 566, "Relic Castle (pick it or the Cover Fossil) · Nacrene City museum · normally Archen"),
        FX(1, "Helix Fossil", 138, "After the National Dex · Twist Mountain (a man, one a day) · normally Omanyte"),
        FX(2, "Dome Fossil", 140, "After the National Dex · Twist Mountain (a man, one a day) · normally Kabuto"),
        FX(0, "Old Amber", 142, "After the National Dex · Twist Mountain (a man, one a day) · normally Aerodactyl"),
        FX(3, "Root Fossil", 345, "After the National Dex · Twist Mountain (a man, one a day) · normally Lileep"),
        FX(4, "Claw Fossil", 347, "After the National Dex · Twist Mountain (a man, one a day) · normally Anorith"),
        FX(5, "Skull Fossil", 408, "After the National Dex · Twist Mountain (a man, one a day) · normally Cranidos"),
        FX(6, "Armor Fossil", 410, "After the National Dex · Twist Mountain (a man, one a day) · normally Shieldon") };
    static readonly Special[] FossilsB2w2 = new[] {
        FX(7, "Cover Fossil", 564, "From Lenora (pick it or the Plume Fossil) · Nacrene City museum · normally Tirtouga"),
        FX(8, "Plume Fossil", 566, "From Lenora (pick it or the Cover Fossil) · Nacrene City museum · normally Archen"),
        FX(1, "Helix Fossil", 138, "Twist Mountain (a man, one a day) · Nacrene City museum · normally Omanyte"),
        FX(2, "Dome Fossil", 140, "Twist Mountain (a man, one a day) · Nacrene City museum · normally Kabuto"),
        FX(0, "Old Amber", 142, "Twist Mountain (a man, one a day) · Nacrene City museum · normally Aerodactyl"),
        FX(3, "Root Fossil", 345, "Twist Mountain (a man, one a day) · Nacrene City museum · normally Lileep"),
        FX(4, "Claw Fossil", 347, "Twist Mountain (a man, one a day) · Nacrene City museum · normally Anorith"),
        FX(5, "Skull Fossil", 408, "Twist Mountain (a man, one a day) · Nacrene City museum · normally Cranidos"),
        FX(6, "Armor Fossil", 410, "Twist Mountain (a man, one a day) · Nacrene City museum · normally Shieldon") };
    static Special[] BuildLegendsBw()
    {
        List<Special> l = new List<Special>();
        Action<string, int, string, string, int[]> add = (name, sp, where, match, alt) => l.Add(new Special { Id = 30000 + l.Count, Species = sp, Name = name, Kind = "legend", Where = where, Match = match, Alt = alt });
        add("Elemental monkey", 511, "Gift · Dreamyard · Lv 10 (Pansage, Pansear or Panpour – the one strong against your starter)", "Dreamyard", new[] { 513, 515 });
        add("Magikarp", 129, "Bought for ₽500 · Marvelous Bridge · Lv 5", "Marvelous Bridge", null);
        add("Larvesta (egg)", 636, "Gift egg · Route 18 (a house)", "", null);
        add("Zorua", 570, "Gift (needs the Celebi event) · Castelia City · Lv 10", "", null);
        add("Reshiram / Zekrom", 643, "Story · N's Castle · Lv 50 (Black: Reshiram, White: Zekrom)", "N's Castle|Dragonspiral", new[] { 644 });
        add("Cobalion", 638, "Static · Mistralton Cave (Guidance Chamber) · Lv 42", "Mistralton Cave|Guidance Chamber", null);
        add("Terrakion", 639, "Static · Victory Road (Trial Chamber) · Lv 42", "Victory Road|Trial Chamber", null);
        add("Virizion", 640, "Static · Pinwheel Forest (Rumination Field) · Lv 42", "Pinwheel Forest|Rumination Field", null);
        add("Tornadus / Thundurus", 641, "Roams Unova after the Route 7 event · Lv 40 (Black: Tornadus, White: Thundurus)", "Route", new[] { 642 });
        add("Volcarona", 637, "Static after the story · Relic Castle · Lv 70", "Relic Castle", null);
        add("Kyurem", 646, "Static after the story · Giant Chasm · Lv 75", "Giant Chasm", null);
        add("Landorus", 645, "After the story, with Tornadus and Thundurus · Abundant Shrine · Lv 70", "Abundant Shrine", null);
        add("Victini", 494, "Event (Liberty Pass) · Liberty Garden · Lv 15", "Liberty Garden", null);
        return l.ToArray();
    }
    static Special[] BuildLegendsB2w2()
    {
        List<Special> l = new List<Special>();
        Action<string, int, string, string, int[]> add = (name, sp, where, match, alt) => l.Add(new Special { Id = 30000 + l.Count, Species = sp, Name = name, Kind = "legend", Where = where, Match = match, Alt = alt });
        add("Zorua", 570, "Gift from Rood · Driftveil City · Lv 25", "Driftveil City", null);
        add("Magikarp", 129, "Bought for ₽500 · Marvelous Bridge · Lv 5", "Marvelous Bridge", null);
        add("Deerling", 585, "Gift · Route 6 (weather institute) · Lv 30", "Route 6", null);
        add("Happiny (egg)", 440, "Gift egg · Nacrene City (breeder at the gate)", "", null);
        add("Eevee", 133, "Gift after the Elite Four · Castelia City · Lv 10", "Castelia City", null);
        add("Gible / Dratini", 443, "Gift (shiny) from Benga · Floccesy Town · Lv 1 (Black 2: Gible, White 2: Dratini)", "Floccesy Town", new[] { 147 });
        add("Cobalion", 638, "Static · Route 13 · Lv 45", "Route 13", null);
        add("Virizion", 640, "Static · Route 11 · Lv 45", "Route 11", null);
        add("Terrakion", 639, "Static · Route 22 · Lv 45", "Route 22", null);
        add("Kyurem", 646, "Static after the story · Giant Chasm · Lv 70", "Giant Chasm", null);
        add("Zekrom / Reshiram", 644, "After the story · Dragonspiral Tower · Lv 70 (Black 2: Zekrom, White 2: Reshiram)", "Dragonspiral Tower", new[] { 643 });
        add("Latios / Latias", 381, "After the story · Dreamyard · Lv 68 (Black 2: Latios, White 2: Latias)", "Dreamyard", new[] { 380 });
        add("Uxie", 480, "After the story · Nacrene City · Lv 65", "Nacrene City", null);
        add("Mesprit", 481, "After the story · Celestial Tower · Lv 65", "Celestial Tower", null);
        add("Azelf", 482, "After the story · Route 23 · Lv 65", "Route 23", null);
        add("Regirock", 377, "Static · Underground Ruins (Rock Peak Chamber) · Lv 65", "Rock Peak|Underground Ruins", null);
        add("Registeel / Regice", 379, "Static (key) · Underground Ruins · Lv 65 (Black 2: Registeel, White 2: Regice)", "Iron Chamber|Iceberg Chamber|Underground Ruins", new[] { 378 });
        add("Regigigas", 486, "Static · Twist Mountain · Lv 68", "Twist Mountain", null);
        add("Cresselia", 488, "Static · Marvelous Bridge · Lv 68", "Marvelous Bridge", null);
        add("Heatran", 485, "Static · Reversal Mountain · Lv 68", "Reversal Mountain", null);
        add("Volcarona", 637, "Static after the story · Relic Castle · Lv 65", "Relic Castle", null);
        add("Haxorus (shiny)", 612, "Static after the story · Nature Preserve · Lv 60", "Nature Preserve", null);
        return l.ToArray();
    }
    // Blaze Black 2 / Volt White 2 Redux: its own gifts and legendaries (Redux's "Gift Pokemon" and "Legendary Locations" guides,
    // v1.4.1; levels from the Volt White 2 Redux ROM here – vw2_encounters.py). Every fossil revives at Relic Castle, Lv 25.
    static readonly Special[] FossilsRedux = new[] {
        FX(0, "Old Amber", 142, "Found in Unova · revived at Relic Castle (upper floor) · Lv 25 · normally Aerodactyl"),
        FX(1, "Helix Fossil", 138, "From Roark (random) or found · revived at Relic Castle · Lv 25 · normally Omanyte"),
        FX(2, "Dome Fossil", 140, "From Roark (random) or found · revived at Relic Castle · Lv 25 · normally Kabuto"),
        FX(3, "Root Fossil", 345, "From Roark (random) or found · revived at Relic Castle · Lv 25 · normally Lileep"),
        FX(4, "Claw Fossil", 347, "From Roark (random) or found · revived at Relic Castle · Lv 25 · normally Anorith"),
        FX(5, "Skull Fossil", 408, "From Roark (random) or found · revived at Relic Castle · Lv 25 · normally Cranidos"),
        FX(6, "Armor Fossil", 410, "From Roark (random) or found · revived at Relic Castle · Lv 25 · normally Shieldon"),
        FX(7, "Cover Fossil", 564, "From Roark (random) or found · revived at Relic Castle · Lv 25 · normally Tirtouga"),
        FX(8, "Plume Fossil", 566, "From Roark (random) or found · revived at Relic Castle · Lv 25 · normally Archen") };
    // ---- Omega Ruby / Alpha Sapphire (Serebii's legendary, gift and soaring / Mirage pages; levels as in the games). The
    // fossils are revived at the Devon Corporation in Rustboro City (Serebii's Rock Smash list for the Mirage spots). Version-only ones say so; one encounter for both
    // versions' species (Alt). The Mirage spots' legendaries need the ones named in their text in the party.
    static readonly Special[] FossilsOras = new[] {
        FX(3, "Root Fossil", 345, "Route 111 desert (pick it or the Claw Fossil) · Devon Corporation, Rustboro City · normally Lileep"),
        FX(4, "Claw Fossil", 347, "Route 111 desert (pick it or the Root Fossil) · Devon Corporation, Rustboro City · normally Anorith"),
        FX(1, "Helix Fossil", 138, "Rock Smash rocks in the Mirage spots (rare), Alpha Sapphire · Devon Corporation, Rustboro City · normally Omanyte"),
        FX(2, "Dome Fossil", 140, "Rock Smash rocks in the Mirage spots (rare), Omega Ruby · Devon Corporation, Rustboro City · normally Kabuto"),
        FX(0, "Old Amber", 142, "Rock Smash rocks in the Mirage spots (rare) · Devon Corporation, Rustboro City · normally Aerodactyl"),
        FX(5, "Skull Fossil", 408, "Rock Smash rocks in the Mirage spots (rare), Alpha Sapphire · Devon Corporation, Rustboro City · normally Cranidos"),
        FX(6, "Armor Fossil", 410, "Rock Smash rocks in the Mirage spots (rare), Omega Ruby · Devon Corporation, Rustboro City · normally Shieldon"),
        FX(7, "Cover Fossil", 564, "Rock Smash rocks in the Mirage spots (rare), Alpha Sapphire · Devon Corporation, Rustboro City · normally Tirtouga"),
        FX(8, "Plume Fossil", 566, "Rock Smash rocks in the Mirage spots (rare), Omega Ruby · Devon Corporation, Rustboro City · normally Archen"),
        FX(9, "Jaw Fossil", 696, "not in the Rock Smash lists – by trade · Devon Corporation, Rustboro City · normally Tyrunt"),
        FX(10, "Sail Fossil", 698, "not in the Rock Smash lists – by trade · Devon Corporation, Rustboro City · normally Amaura") };
    static Special[] BuildLegendsOras()
    {
        List<Special> l = new List<Special>();
        Action<string, int, string, string, int[]> add = (name, sp, where, match, alt) => l.Add(new Special { Id = 30000 + l.Count, Species = sp, Name = name, Kind = "legend", Where = where, Match = match, Alt = alt });
        // the story and gifts
        add("Wynaut (egg)", 360, "Gift egg · old woman at the hot springs, Lavaridge Town", "", null);
        add("Cosplay Pikachu", 25, "Gift after your first Contest · Slateport City · Lv 20", "Slateport City", null);
        add("Castform", 351, "Gift after saving the Weather Institute · Route 119 · Lv 30", "Route 119|Weather Institute", null);
        add("Latios / Latias", 381, "Gift · Southern Island (Route 118 event) · Lv 30 (Omega Ruby: Latios, Alpha Sapphire: Latias)", "Southern Island|Route 118", new[] { 380 });
        add("Groudon / Kyogre", 383, "Story · Cave of Origin · Lv 45 (Omega Ruby: Groudon, Alpha Sapphire: Kyogre)", "Cave of Origin", new[] { 382 });
        add("Rayquaza", 384, "Delta Episode · Sky Pillar · Lv 70", "Sky Pillar", null);
        add("Deoxys", 386, "End of the Delta Episode · Sky Pillar (in space) · Lv 80", "Sky Pillar|Soaring", null);
        add("Beldum", 374, "Gift after the Delta Episode · Steven's house, Mossdeep City · Lv 1", "Mossdeep City", null);
        add("Starters from other regions", 152, "Gifts from Professor Birch after the Elite Four / the Delta Episode · Route 101 · Lv 5 (Johto, Sinnoh, Unova)", "",
            new[] { 155, 158, 387, 390, 393, 495, 498, 501 });
        add("Togepi (egg)", 175, "Gift egg after the story · old woman at the hot springs, Lavaridge Town", "", null);
        add("Sharpedo / Camerupt", 319, "Gifts after the Delta Episode · Battle Resort (first beach house) · Lv 40", "Battle Resort", new[] { 323 });
        // after the story
        add("Regirock", 377, "Desert Ruins (Route 111) · Lv 40 – Relicanth first and Wailord last in the party", "Desert Ruins", null);
        add("Regice", 378, "Island Cave (Route 105) · Lv 40", "Island Cave", null);
        add("Registeel", 379, "Ancient Tomb (Route 120) · Lv 40", "Ancient Tomb", null);
        add("Regigigas", 486, "Island Cave · Lv 50 – the three Regis in the party", "Island Cave", null);
        add("Latias / Latios", 380, "Southern Island (Eon Ticket) · Lv 30 (Omega Ruby: Latias, Alpha Sapphire: Latios)", "Southern Island", new[] { 381 });
        add("Ho-Oh / Lugia", 250, "Sea Mauville (Clear Bell / Tidal Bell) · Lv 50 (Omega Ruby: Ho-Oh, Alpha Sapphire: Lugia)", "Sea Mauville", new[] { 249 });
        add("Heatran", 485, "Scorched Slab · Lv 50", "Scorched Slab", null);
        // Mirage spots (soaring)
        add("Uxie / Mesprit / Azelf", 480, "Mirage spot · Nameless Cavern · Lv 50 (by the hour; three Pokémon with max friendship)", "Nameless Cavern", new[] { 481, 482 });
        add("Palkia / Dialga", 484, "Mirage spot · soaring south of Dewford Town · Lv 50 (Omega Ruby: Palkia, Alpha Sapphire: Dialga; Uxie, Mesprit and Azelf in the party)", "Soaring", new[] { 483 });
        add("Giratina", 487, "Mirage spot · soaring south of Dewford Town · Lv 50 (Dialga and Palkia in the party)", "Soaring", null);
        add("Tornadus / Thundurus", 641, "Mirage spot · soaring near Fortree City · Lv 50 (Omega Ruby: Tornadus, Alpha Sapphire: Thundurus; Castform in the party)", "Soaring", new[] { 642 });
        add("Landorus", 645, "Mirage spot · soaring near Fortree City · Lv 50 (Tornadus and Thundurus in the party)", "Soaring", null);
        add("Cobalion / Terrakion / Virizion", 638, "Mirage spot · Pathless Plain · Lv 50 (by the weekday; three Pokémon with max EVs)", "Pathless Plain", new[] { 639, 640 });
        add("Reshiram / Zekrom", 643, "Mirage spot · Fabled Cave · Lv 50 (Omega Ruby: Reshiram, Alpha Sapphire: Zekrom; a Lv 100 Pokémon in the party)", "Fabled Cave", new[] { 644 });
        add("Kyurem", 646, "Mirage spot · Gnarled Den · Lv 50 (Reshiram and Zekrom in the party)", "Gnarled Den", null);
        add("Raikou / Entei / Suicune", 243, "Mirage spot · Trackless Forest · Lv 50 (by the minute; Lugia or Ho-Oh in the party)", "Trackless Forest", new[] { 244, 245 });
        add("Cresselia", 488, "Mirage spot · Crescent Isle · Lv 50", "Crescent Isle", null);
        return l.ToArray();
    }
    static Special[] BuildLegendsRedux()
    {
        List<Special> l = new List<Special>();
        Action<string, int, string, string, int[]> add = (name, sp, where, match, alt) => l.Add(new Special { Id = 30000 + l.Count, Species = sp, Name = name, Kind = "legend", Where = where, Match = match, Alt = alt });
        // gifts and eggs, in story order
        add("Elemental monkey", 515, "Gift from the Mart assistant · Floccesy Town · Lv 5 (Pansage, Pansear or Panpour – the one weak to your starter)", "Floccesy Town", new[] { 511, 513 });
        add("Ranch egg", 172, "Gift egg from the daycare woman · Floccesy Ranch (random: Pichu, Igglybuff, Teddiursa, Munna, Litwick…)", "Floccesy Ranch", null);
        add("Kanto starter", 1, "Gift from the Juggler · Virbank City (house by the Gym) · Lv 5 (Bulbasaur, Charmander or Squirtle)", "Virbank City", new[] { 4, 7 });
        add("Meditite (egg)", 307, "Gift egg from Brawly after beating him · Virbank City", "Virbank City", null);
        add("Eevee", 133, "Gift from Amanita · Castelia City (Fennel's office) · Lv 10 (Challenge Mode: after the story)", "Castelia City", null);
        add("Johto starter", 152, "Gift from the Juggler · Castelia City (Battle Company, top floor) · Lv 5 (Chikorita, Cyndaquil or Totodile)", "Castelia City", new[] { 155, 158 });
        add("Battle Company egg", 438, "Gift egg from the janitor after every trainer · Castelia City (Battle Company) (Bonsly, Mime Jr., Glameow or Stunky)", "Castelia City", new[] { 439, 431, 434 });
        add("Victini", 494, "Static behind a strong trainer · Liberty Garden lighthouse (Castelia Gardens) · Lv 15", "Liberty Garden|Castelia Gardens", null);
        add("Hoenn starter", 252, "Gift from the Juggler · Anville Town (south-west house) · Lv 5 (Treecko, Torchic or Mudkip)", "Anville Town", new[] { 255, 258 });
        add("Sinnoh starter", 387, "Gift from the Juggler · Driftveil City (south-west house) · Lv 5 (Turtwig, Chimchar or Piplup)", "Driftveil City", new[] { 390, 393 });
        add("N's Zorua", 570, "Gift from Rood · Team Plasma's safehouse (Driftveil City) · Lv 25", "Driftveil City", null);
        add("Corsola (shiny)", 222, "Gift from the scientist · Season Research Lab (Route 6) · Lv 30", "Route 6", null);
        add("Gible / Dratini", 443, "Gift · Floccesy Town · Lv 1 (Gible or Dratini)", "Floccesy Town", new[] { 147 });
        add("Magikarp", 129, "Bought · Marvelous Bridge · Lv 5", "Marvelous Bridge", null);
        add("Volcarona", 637, "Static · Relic Passage (back chambers) · Lv 40", "Relic Passage", null);
        add("Lapras", 131, "Static · Village Bridge (water behind it) · Lv 50", "Village Bridge", null);
        add("Rotom", 479, "Static · Shopping Mall Nine (back room, Route 9) · Lv 50", "Route 9", null);
        add("Cobalion", 638, "Static · Route 13 (grove) · Lv 80", "Route 13", null);
        add("Virizion", 640, "Static · Route 11 · Lv 80", "Route 11", null);
        add("Terrakion", 639, "Static after Marlon · Route 22 · Lv 80", "Route 22", null);
        // legendaries (each only once – save first)
        add("Jirachi", 385, "Static · Dreamyard · Lv 65", "Dreamyard", null);
        add("Latias", 380, "Static · Route 15 (by the Transfer Lab) · Lv 75", "Route 15", null);
        add("Latios", 381, "Static · Route 18 · Lv 75", "Route 18", null);
        add("Groudon", 383, "Static (Red Orb from Chili) · Desert Resort · Lv 85", "Desert Resort", null);
        add("Kyogre", 382, "Static (Blue Orb from Cress) · Abyssal Ruins · Lv 85", "Abyssal Ruins|Undella Bay", null);
        add("Rayquaza", 384, "Static (Jade Orb from Cilan) · Celestial Tower (top) · Lv 85", "Celestial Tower", null);
        add("Articuno", 144, "Static (after Bronius) · outside Giant Chasm · Lv 70", "Giant Chasm|Route 22", null);
        add("Zapdos", 145, "Static (after Bronius) · Chargestone Cave · Lv 70", "Chargestone Cave", null);
        add("Moltres", 146, "Static (after Bronius) · ledge outside Reversal Mountain · Lv 70", "Reversal Mountain|Route 7", null);
        add("Mewtwo", 150, "Static after Blue · Wellspring Cave (basement) · Lv 85", "Wellspring Cave", null);
        add("Mew", 151, "Roaming · Faraway Island (map from N, boat from Virbank City) · Lv 70", "Faraway Island", null);
        add("Raikou", 243, "Static (after Morty) · Chargestone Cave · Lv 75", "Chargestone Cave", null);
        add("Entei", 244, "Static (after Morty) · Route 23 (ledge behind a house) · Lv 70", "Route 23", null);
        add("Suicune", 245, "Static (after Morty) · Route 13 (cliff) · Lv 70", "Route 13", null);
        add("Lugia", 249, "Static (wings from Lance, bells from Jasmine) · Route 17 (rapids) · Lv 80", "Route 17", null);
        add("Ho-Oh", 250, "Static (wings from Lance, bells from Jasmine) · Aspertia City (lookout) · Lv 80", "Aspertia City", null);
        add("Celebi", 251, "Static (after Erika) · back of the Entralink · Lv 70", "Entralink|Entree Forest", null);
        add("Regirock", 377, "Static · Underground Ruins (Rock Peak Chamber) · Lv 65", "Rock Peak|Underground Ruins", null);
        add("Regice", 378, "Static · Underground Ruins (Iceberg Chamber) · Lv 65", "Iceberg Chamber|Underground Ruins", null);
        add("Registeel", 379, "Static · Underground Ruins (Iron Chamber) · Lv 65", "Iron Chamber|Underground Ruins", null);
        add("Regigigas", 486, "Static after the other Regis · Twist Mountain · Lv 68", "Twist Mountain", null);
        add("Deoxys", 386, "Static (after the old man in Nacrene Museum) · Giant Chasm · Lv 75", "Giant Chasm", null);
        add("Uxie", 480, "After the story · Nacrene City (museum) · Lv 65", "Nacrene City", null);
        add("Mesprit", 481, "After the story · Celestial Tower (top) · Lv 65", "Celestial Tower", null);
        add("Azelf", 482, "After the story · Route 23 (strength puzzle) · Lv 65", "Route 23", null);
        add("Heatran", 485, "Static (Magma Stone from Route 18) · Reversal Mountain · Lv 68", "Reversal Mountain", null);
        add("Cresselia", 488, "After the story · Marvelous Bridge · Lv 68", "Marvelous Bridge", null);
        add("Darkrai", 491, "After Cresselia (Cresselia first) · Strange House · Lv 75", "Strange House", null);
        add("Manaphy (egg)", 490, "Gift egg after the story · Route 3 gate", "Route 3", null);
        add("Shaymin", 492, "After the story (with Cheren) · Pinwheel Forest (Rumination Field) · Lv 70", "Pinwheel Forest|Rumination", null);
        add("Tornadus", 641, "After the story · Moor of Icirrus · Lv 70", "Moor of Icirrus", null);
        add("Thundurus", 642, "After the story · outside Dragonspiral Tower · Lv 70", "Dragonspiral Tower|Route 8|Icirrus", null);
        add("Landorus", 645, "After Tornadus, Thundurus and the Route 7 family · Abundant Shrine · Lv 75", "Abundant Shrine", null);
        add("Reshiram / Zekrom", 643, "After N's Castle (his stone) · Dragonspiral Tower · Lv 75 – the other one after Kyurem", "Dragonspiral Tower", new[] { 644 });
        add("Zekrom / Reshiram", 644, "After Kyurem (the other stone) · Dragonspiral Tower · Lv 75", "Dragonspiral Tower", new[] { 643 });
        add("Kyurem", 646, "After the story · Giant Chasm · Lv 70", "Giant Chasm", null);
        add("Keldeo", 647, "After the Shadow Triad (Icirrus City) and Darmanitan · Pledge Grove · Lv 75", "Pledge Grove|Moor of Icirrus", null);
        add("Meloetta", 648, "House up the hill · Accumula Town · Lv 75", "Accumula Town", null);
        add("Genesect", 649, "P2 Laboratory · Lv 75", "P2 Laboratory", null);
        add("Dialga", 483, "Looker's quest · Mistralton Cave · Lv 85", "Mistralton Cave|Guidance Chamber", null);
        add("Palkia", 484, "Looker's quest · Route 18 · Lv 85", "Route 18", null);
        add("Giratina", 487, "Looker's quest (after Dialga and Palkia) · Unity Tower · Lv 85", "Unity Tower", null);
        add("Arceus", 493, "End of Looker's quest (Azure Flute) · Nature Preserve · Lv 90", "Nature Preserve", null);
        return l.ToArray();
    }
    static readonly Special[] LegendsSm = BuildLegendsSm(), LegendsXy = BuildLegendsXy(), LegendsBw = BuildLegendsBw(), LegendsB2w2 = BuildLegendsB2w2(), LegendsRedux = BuildLegendsRedux(), LegendsOras = BuildLegendsOras();
    public const string OrasGame = "Omega Ruby / Alpha Sapphire";

    // this run's game: its preset specials (fossils, legendaries, gifts) – Ultra Sun / Ultra Moon, Sun / Moon, X / Y
    bool Usum { get { return (Data.Game ?? "").Contains("Ultra"); } }
    Special[] GameFossils { get { string g = Data.Game ?? ""; return Usum ? Fossils : g == "Sun / Moon" ? FossilsSm : g == "X / Y" ? FossilsXy : g == "Black / White" ? FossilsBw : g == "Black 2 / White 2" ? FossilsB2w2 : g == ReduxGame ? FossilsRedux : g == OrasGame ? FossilsOras : new Special[0]; } }
    Special[] GameLegends { get { string g = Data.Game ?? ""; return Usum ? Legends : g == "Sun / Moon" ? LegendsSm : g == "X / Y" ? LegendsXy : g == "Black / White" ? LegendsBw : g == "Black 2 / White 2" ? LegendsB2w2 : g == ReduxGame ? LegendsRedux : g == OrasGame ? LegendsOras : new Special[0]; } }
    public const string ReduxGame = "Black 2 / White 2 Redux";
    // every special encounter: the presets of the run's game, then the ones named by hand
    public const int StarterId = 20100;
    static readonly Special Starter = new Special { Id = StarterId, Name = "Starter", Kind = "starter", Where = "your first Pokémon", Match = "" };
    public List<Special> Specials()
    {
        List<Special> l = new List<Special> { Starter };
        {
            l.AddRange(GameFossils);
            foreach (Special x in GameLegends) l.Add(x.Name != null ? x : new Special { Id = x.Id, Species = x.Species, Name = SpeciesName(x.Species), Kind = x.Kind, Where = x.Where, Match = x.Match, Alt = x.Alt });
        }
        foreach (CustomPlace c in Data.Custom) if (!l.Any(x => x.Id == c.Id)) l.Add(new Special { Id = c.Id, Name = c.Name, Kind = c.Kind ?? "custom", Where = "", Match = "" });
        return l;
    }
    public static int CustomId(string name)
    {
        string n = new string((name ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        uint h = 2166136261;
        foreach (char ch in n) { h ^= ch; h *= 16777619; }
        return 40000 + (int)(h % 900000);
    }
    static readonly HashSet<int> LegendSpecies = new HashSet<int>(new[] { 144, 145, 146, 150, 151, 243, 244, 245, 249, 250, 251 }
        .Concat(Enumerable.Range(377, 10)).Concat(Enumerable.Range(480, 15)).Concat(Enumerable.Range(638, 12)).Concat(Enumerable.Range(716, 6))
        .Concat(new[] { 772, 773 }).Concat(Enumerable.Range(785, 25)));
    // a legendary / mythical / Ultra Beast that isn't in the wild tables where it was met: a static or a gift → its encounter
    int LegendPlace(int species, int met)
    {
        Special[] legends = GameLegends;
        // a legendary, or one of this game's gifts / statics (other forms of one: the other Kanto starters, legendary birds,
        // version counterparts)
        Func<Special, bool> isIt = x => x.Species == species || (x.Alt != null && x.Alt.Contains(species)) ||
                       (x.Species == 1 && (species == 4 || species == 7)) || (x.Species == 144 && (species == 145 || species == 146));
        bool special = LegendSpecies.Contains(species) || legends.Any(x => x.Match.Length > 0 && isIt(x));
        if (legends.Length == 0 || !special || names.Wild == null || names.Wild.Count == 0) return -1;
        HashSet<int> wild;
        if (names.Wild.TryGetValue(met, out wild) && wild.Contains(species)) return -1;
        string where = met >= 0 && met < names.Places.Length ? names.Places[met] : "";
        Func<Special, bool> open = x => At(x.Id) == null;
        List<Special> here = legends.Where(x => x.Match.Length > 0 && x.Match.Split('|').Any(t => where.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0) && open(x)).ToList();
        Special pick = here.FirstOrDefault(x => x.Species == species) ?? here.FirstOrDefault(isIt) ?? here.FirstOrDefault();
        if (pick != null) return pick.Id;
        string name = (LegendSpecies.Contains(species) ? "Legendary · " : "Gift · ") + (where.Length > 0 ? where : SpeciesName(species));
        int id = CustomId(name);
        if (At(id) != null) { name += " · " + SpeciesName(species); id = CustomId(name); }
        if (!Data.Custom.Any(c => c.Id == id)) Data.Custom.Add(new CustomPlace { Id = id, Name = name, Kind = "legend" });
        return id;
    }
    public string SpeciesName(int sp) { return sp > 0 && sp < names.Species.Length ? names.Species[sp] : "#" + sp; }
    public int ZonePlace(int zone) { return zone >= 0 && zone < names.ZonePlace.Length ? names.ZonePlace[zone] : -1; }
    public string ZoneName(int zone) { return zone >= 0 && zone < names.ZonePlace.Length ? PlaceName(names.ZonePlace[zone]) : ""; }

    // ---- a wild battle that ended without a catch on a route that's still open: ask whether it was the encounter ----
    int battleFoe, battleLevel, battleFoeHp, battlePlace = -1, battleSeen; bool battleWild, watching; DateTime battleEnd;
    public Dictionary<string, object> Pending;                  // { id, place, name, species, level } – the page asks
    static long Now() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds; }
    Encounter At(int place) { return Data.Encounters.FirstOrDefault(e => e.Place == place && e.Picks.Count > 0 && e.Picks[0] != null); }
    void Battle(LiveState s)
    {
        if (s.InBattle && !s.Trainer && s.FoeSpecies > 0)
        {
            if (!battleWild) { battleWild = true; battleSeen = Data.Seen.Count; battlePlace = ZonePlace(s.Zone); watching = false; }
            battleFoe = s.FoeSpecies; battleLevel = s.FoeLevel; battleFoeHp = s.FoeHp;
        }
        else if (!s.InBattle && battleWild) { battleWild = false; watching = true; battleEnd = DateTime.UtcNow; }
        // knocked out: it can't have been caught, ask right away; ran / it fled: a catch shows up within a few seconds
        // (after the nickname screen), so wait a little for that
        if (watching && (DateTime.UtcNow - battleEnd).TotalSeconds > (battleFoeHp == 0 ? 0.5 : 3.5))
        {
            watching = false;
            if (Data.Started && battlePlace >= 0 && At(battlePlace) == null && Data.Seen.Count == battleSeen)
                Pending = new Dictionary<string, object> { { "id", Now().ToString() }, { "place", battlePlace }, { "name", PlaceName(battlePlace) },
                                                           { "species", battleFoe }, { "level", battleLevel }, { "fainted", battleFoeHp == 0 } };
        }
        if (Pending != null && At(Convert.ToInt32(Pending["place"])) != null) Pending = null;
    }

    // ---- the battle right now, for the battle helper (Partner tab, Pokédex): wild / trainer / totem, which trainer (found
    // by its team in the ROM's trainer data: species + levels of everyone it sent), whether it's a story fight, every
    // opponent and the one that's out. Which one is out isn't in the battle data we know, so: the lead at first, then
    // whoever's HP changed last (it's the one being hit), the next one alive after it faints.
    public Dictionary<string, object> Fight;
    int[] foeHp = new int[24]; int foeOut = -1; bool fightOn;
    Dictionary<string, object> FightOf(LiveState s)
    {
        if (!s.InBattle || s.Foes.Count == 0) { fightOn = false; return null; }
        if (!fightOn) { fightOn = true; foeOut = -1; for (int i = 0; i < 24; i++) foeHp[i] = -1; }
        foreach (int[] f in s.Foes)
        {
            if (foeHp[f[0]] >= 0 && foeHp[f[0]] != f[3]) foeOut = f[0];
            foeHp[f[0]] = f[3];
        }
        int[] cur = s.Foes.FirstOrDefault(f => f[0] == foeOut);
        if (cur == null || cur[3] == 0) { cur = s.Foes.FirstOrDefault(f => f[3] > 0) ?? s.Foes[0]; foeOut = cur[0]; }

        // who: a trainer whose team has every opponent seen (species + level), the same size first; a wild one: a totem?
        string kind = s.Trainer ? "trainer" : "wild";
        DexReader.Trainer7 who = null; int[] totem = null;
        if (s.Trainer && names.Trainers.Count > 0)
        {
            Func<DexReader.Trainer7, bool> fits = t => s.Foes.All(f => t.Team.Count(m => m[0] == f[1] && m[2] == f[2]) >= s.Foes.Count(g => g[1] == f[1] && g[2] == f[2]));
            List<DexReader.Trainer7> hits = names.Trainers.Where(fits).ToList();
            who = hits.FirstOrDefault(t => t.Team.Count == s.Foes.Count) ?? hits.FirstOrDefault();
            if (who != null && !who.Story && hits.Any(t => t.Story && t.Team.Count == who.Team.Count)) who = hits.First(t => t.Story && t.Team.Count == who.Team.Count);
            // Redux: the gym leaders, Elite Four and Iris of Challenge Mode are trainers of their own (764-781) – this run plays it
            if (who != null && ChallengeOnly.Contains(who.Id) && Data.Game == ReduxGame && !Data.Challenge)
            { Data.Challenge = true; challengeSeen = true; Log.Write("run: Challenge Mode (" + who.ClassName + " " + who.Name + ")"); }
        }
        else if (!s.Trainer)
        {
            totem = names.Totems.FirstOrDefault(t => s.Foes.Any(f => f[1] == t[0] && f[2] == t[2]));
            if (totem != null) kind = "totem";
        }
        Func<int[], List<int>> movesOf = f =>
        {   // the moves the game gave it: a trainer's set moves, a totem's, none (= the page uses its level-up moves)
            int[] m = who != null ? who.Team.FirstOrDefault(x => x[0] == f[1] && x[2] == f[2]) : totem != null && totem[0] == f[1] && totem[2] == f[2] ? totem : null;
            return m == null ? new List<int>() : m.Skip(3).Where(x => x > 0).ToList();
        };
        Func<int[], int> formOf = f =>
        {
            int[] m = who != null ? who.Team.FirstOrDefault(x => x[0] == f[1] && x[2] == f[2]) : totem != null && totem[0] == f[1] && totem[2] == f[2] ? totem : null;
            return m == null ? 0 : m[1];
        };
        return new Dictionary<string, object> {
            { "kind", kind }, { "species", cur[1] }, { "level", cur[2] }, { "hp", cur[3] }, { "maxHp", cur[4] }, { "form", formOf(cur) }, { "moves", movesOf(cur) },
            { "out", cur[0] },
            { "foes", s.Foes.Select(f => (object)new Dictionary<string, object> { { "id", f[0] }, { "species", f[1] }, { "level", f[2] }, { "hp", f[3] },
                                                                                  { "maxHp", f[4] }, { "form", formOf(f) }, { "moves", movesOf(f) } }).ToList() },
            { "trainer", who == null ? null : who.ClassName + " " + who.Name },
            { "story", kind == "totem" || (who != null && who.Story) } };
    }

    // one live read → events; true when something changed
    public bool Update(LiveState s)
    {
        if (!s.Ok) return false;
        bool changed = false;
        lock (Lock)
        {
            Last = s;
            // the run starts once the bag has Poké Balls – not ones the cheat menu put there (a reader that can't tell: now)
            if (!Data.Started && (s.Balls == null || s.Balls.Any(b => !Data.CheatBalls.Contains(b))))
            {
                Data.Started = true; Data.StartedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm"); changed = true;
                Log.Write("run: started (Poké Balls in the bag)");
            }
            Battle(s);
            Fight = FightOf(s);
            if (challengeSeen) { challengeSeen = false; changed = true; }
            if (!starterChecked) { starterChecked = true; if (StarterFromOld()) changed = true; }
            uint me = s.TrainerId;
            IEnumerable<LiveMon> mine = s.Party.Concat(s.Boxes).Where(m => !m.Egg && m.Species > 0 && m.OtId == me);
            foreach (LiveMon m in mine)
            {
                Pick known = Find(m.Pid);
                if (known != null)
                {   // keep it current: evolutions, levels, nicknames
                    if (known.Species != m.Species || (m.Party && known.Level != m.Level) || known.Nick != m.Nick)
                    { known.Species = m.Species; if (m.Party) known.Level = m.Level; known.Nick = m.Nick; changed = true; }
                    if (m.Party && m.Hp > 0 && known.IgnoreFaint) { known.IgnoreFaint = false; changed = true; }
                    if (m.Party && m.MaxHp > 0 && m.Hp == 0 && !known.Dead && !known.IgnoreFaint && Data.Started)
                    { known.Dead = true; known.Died = DateTime.Now.ToString("yyyy-MM-dd HH:mm"); changed = true; Log.Write("run: " + known.Nick + " fainted"); }
                    continue;
                }
                if (Data.Seen.Contains(m.Pid)) continue;
                Data.Seen.Add(m.Pid);
                int at = m.Met, legend;
                bool toExtras = false;
                if (!Data.Started && At(StarterId) == null) { at = StarterId; Log.Write("run: " + SpeciesName(m.Species) + " is the starter"); }   // before the first Poké Balls
                else if (m.EggMet != 0)
                {   // hatched from an egg: Met is only where it hatched – a gift egg's own entry if this game has one, else an extra
                    Special egg = GameLegends.FirstOrDefault(x => x.Name.IndexOf("egg", StringComparison.OrdinalIgnoreCase) >= 0 &&
                                                                  (x.Species == m.Species || (x.Alt != null && x.Alt.Contains(m.Species))) && At(x.Id) == null);
                    if (egg != null) { at = egg.Id; Log.Write("run: " + SpeciesName(m.Species) + " hatched → " + egg.Name); }
                    else { toExtras = true; Log.Write("run: " + SpeciesName(m.Species) + " hatched from an egg → extras (not " + PlaceName(m.Met) + ")"); }
                }
                else if ((legend = LegendPlace(m.Species, m.Met)) >= 0) { at = legend; Log.Write("run: " + SpeciesName(m.Species) + " is a static/gift legendary → " + PlaceName(at)); }
                else if (at >= SpecialBase) { toExtras = true; Log.Write("run: " + SpeciesName(m.Species) + " met at a special place (" + at + ") → extras"); }   // Poké Pelago, events…
                Pick p = new Pick { Pid = m.Pid, Species = m.Species, Level = m.Level, Nick = m.Nick, Caught = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                                    Dead = Data.Started && m.Party && m.MaxHp > 0 && m.Hp == 0, Place = at };
                if (toExtras) { if (p.Place >= SpecialBase || m.EggMet != 0) p.Place = -1; Data.Extras.Add(p); changed = true; continue; }
                Encounter e = Data.Encounters.FirstOrDefault(x => x.Place == at);
                if (e == null) { e = new Encounter { Place = at, Name = PlaceName(at) }; Data.Encounters.Add(e); }
                while (e.Picks.Count < Data.Players.Count) e.Picks.Add(null);
                if (e.Picks[0] == null) { e.Picks[0] = p; Log.Write("run: " + p.Nick + " (" + SpeciesName(p.Species) + ") on " + e.Name); }
                else Data.Extras.Add(p);
                changed = true;
            }
            if (changed) { Version++; Save(); }
        }
        return changed;
    }

    // runs from before the Starter encounter: the first Pokémon counted, if it came before the first Poké Balls, moves there
    bool starterChecked;
    bool StarterFromOld()
    {
        if (At(StarterId) != null || Data.Seen.Count == 0 || string.IsNullOrEmpty(Data.StartedAt)) return false;
        long first = Data.Seen[0];
        Encounter e = Data.Encounters.FirstOrDefault(x => x.Picks.Count > 0 && x.Picks[0] != null && x.Picks[0].Pid == first);
        Pick p = e != null ? e.Picks[0] : null;
        if (p == null || p.Manual || p.Fled || string.IsNullOrEmpty(p.Caught) || string.CompareOrdinal(p.Caught, Data.StartedAt) >= 0) return false;
        e.Picks[0] = null;
        Data.Encounters.RemoveAll(x => x.Picks.All(q => q == null));
        Encounter st = new Encounter { Place = StarterId, Name = "Starter" };
        while (st.Picks.Count < Data.Players.Count) st.Picks.Add(null);
        st.Picks[0] = p; p.Place = StarterId; Data.Encounters.Add(st);
        Log.Write("run: " + SpeciesName(p.Species) + " moved to the Starter encounter");
        return true;
    }

    // ---- changes from the page (the Links list): op + its values; returns an error text or null ----
    public string Edit(Dictionary<string, object> m)
    {
        string op = m.ContainsKey("op") ? Convert.ToString(m["op"]) : "";
        Func<string, int> I = k => m.ContainsKey(k) && m[k] != null ? Convert.ToInt32(m[k]) : -1;
        Func<string, long> L = k => m.ContainsKey(k) && m[k] != null ? Convert.ToInt64(m[k]) : 0;
        lock (Lock)
        {
            switch (op)
            {
                case "add":            // a Pokémon by hand on a route (it didn't register, or it's from before)
                case "fled":           // the route's encounter got away / was knocked out: the route is used
                {
                    int place = I("place"), sp = I("species");
                    if (place < 0 || (op == "add" && sp <= 0)) return "Pick a route and a Pokémon.";
                    long id = -(long)(new Random().Next(1, int.MaxValue));
                    string nick = m.ContainsKey("nick") ? Convert.ToString(m["nick"]) : "";
                    Pick p = new Pick { Pid = id, Species = Math.Max(0, sp), Level = Math.Max(0, I("level")), Nick = nick ?? "", Place = place,
                                        Manual = op == "add", Fled = op == "fled", Caught = DateTime.Now.ToString("yyyy-MM-dd HH:mm") };
                    Encounter e = Data.Encounters.FirstOrDefault(x => x.Place == place);
                    if (e == null) { e = new Encounter { Place = place, Name = PlaceName(place) }; Data.Encounters.Add(e); }
                    while (e.Picks.Count < Data.Players.Count) e.Picks.Add(null);
                    if (e.Picks[0] == null) e.Picks[0] = p;
                    else if (op == "fled") return "This route's encounter is used already.";
                    else Data.Extras.Add(p);
                    Pending = null;
                    break;
                }
                case "rescan":         // read the game again: Pokémon taken off the run come back (they're still in the game)
                {
                    HashSet<long> kept = new HashSet<long>(Data.Encounters.SelectMany(e => e.Picks).Where(p => p != null).Select(p => p.Pid).Concat(Data.Extras.Select(p => p.Pid)));
                    int n = Data.Seen.RemoveAll(pid => !kept.Contains(pid));
                    Log.Write("run: refresh, " + n + " Pokémon read again");
                    break;
                }
                case "dismiss": Pending = null; return null;              // the battle didn't count (a dupe, a static, a scripted one)
                case "remove":         // take a Pokémon off the run (the game's own ones stay off: they're known)
                {
                    long pid = L("pid");
                    foreach (Encounter e in Data.Encounters) for (int k = 0; k < e.Picks.Count; k++) if (e.Picks[k] != null && e.Picks[k].Pid == pid) e.Picks[k] = null;
                    Data.Extras.RemoveAll(p => p.Pid == pid);
                    Data.Encounters.RemoveAll(e => e.Picks.All(p => p == null));
                    Data.Links.RemoveAll(l => l.A == pid);
                    break;
                }
                case "place":          // move a Pokémon (an extra, or another encounter's) onto an open route / fossil / static
                {
                    long pid = L("pid"); int place = I("place");
                    Pick p = Find(pid);
                    if (p == null || place < 0) return "Not found.";
                    if (At(place) != null) return "That encounter is used already.";
                    if (!Data.Extras.Remove(p))
                        foreach (Encounter x in Data.Encounters) for (int k = 0; k < x.Picks.Count; k++) if (x.Picks[k] == p) x.Picks[k] = null;
                    Data.Encounters.RemoveAll(x => x.Picks.All(q => q == null));
                    Encounter e = Data.Encounters.FirstOrDefault(x => x.Place == place);
                    if (e == null) { e = new Encounter { Place = place, Name = PlaceName(place) }; Data.Encounters.Add(e); }
                    while (e.Picks.Count < Data.Players.Count) e.Picks.Add(null);
                    e.Picks[0] = p; p.Place = place;
                    break;
                }
                case "extra":          // an encounter's Pokémon back to the extras (the route / static is open again)
                {
                    Pick p = Find(L("pid"));
                    if (p == null || Data.Extras.Contains(p)) return "Not found.";
                    foreach (Encounter x in Data.Encounters) for (int k = 0; k < x.Picks.Count; k++) if (x.Picks[k] == p) x.Picks[k] = null;
                    Data.Encounters.RemoveAll(x => x.Picks.All(q => q == null));
                    if (p.Fled) break;
                    Data.Extras.Add(p);
                    break;
                }
                case "custom":         // a new encounter named by hand
                {
                    string name = (Convert.ToString(m.ContainsKey("name") ? m["name"] : "") ?? "").Trim();
                    if (name.Length == 0) return "Give it a name.";
                    if (name.Length > 60) name = name.Substring(0, 60);
                    int id = CustomId(name);
                    if (!Data.Custom.Any(c => c.Id == id)) Data.Custom.Add(new CustomPlace { Id = id, Name = name, Kind = "custom" });
                    break;
                }
                case "uncustom":       // delete one (only while it's empty)
                {
                    int id = I("place");
                    if (At(id) != null) return "Move or remove its Pokémon first.";
                    Data.Custom.RemoveAll(c => c.Id == id);
                    Data.Encounters.RemoveAll(x => x.Place == id);
                    break;
                }
                case "dead":           // fix a death by hand (marked wrongly, or one the game didn't show)
                {
                    Pick p = Find(L("pid"));
                    if (p == null) return "Not found.";
                    bool dead = Convert.ToBoolean(m["dead"]);
                    p.Dead = dead; p.Died = dead ? DateTime.Now.ToString("yyyy-MM-dd HH:mm") : null; p.IgnoreFaint = !dead;
                    break;
                }
                case "link":           // a link drawn (or undone) by hand: my Pokémon ↔ the partner's
                {
                    long a = L("a"), b = L("b"); bool on = !m.ContainsKey("on") || Convert.ToBoolean(m["on"]);
                    Data.Links.RemoveAll(l => l.A == a && l.B == b);
                    Data.Links.Add(new LinkRec { A = a, B = b, On = on, At = Now() });
                    break;
                }
                case "beaten":         // a boss fight ticked off (or back)
                {
                    string id = Convert.ToString(m["id"]); bool on = Convert.ToBoolean(m["on"]);
                    Data.Beaten.Remove(id); if (on) Data.Beaten.Add(id);
                    break;
                }
                case "challenge":      // Redux: Challenge Mode on / off by hand
                    Data.Challenge = Convert.ToBoolean(m["on"]);
                    break;
                case "lost":           // "Not lost": a co-op blackout counted by mistake (the dead Pokémon stay dead)
                    if (!Convert.ToBoolean(m["on"])) { Data.Lost = null; Data.LostTo = null; }
                    break;
                case "started":
                    Data.Started = Convert.ToBoolean(m["on"]);
                    if (Data.Started) Data.StartedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                    break;
                default: return "unknown change";
            }
            Version++; Save();
        }
        return null;
    }
    public void CheatBall(int item) { lock (Lock) if (!Data.Started && !Data.CheatBalls.Contains(item)) { Data.CheatBalls.Add(item); Save(); } }
    public int[] Routes { get { return names.Routes ?? new int[0]; } }

    Pick Find(long pid)
    {
        foreach (Encounter e in Data.Encounters) foreach (Pick p in e.Picks) if (p != null && p.Pid == pid) return p;
        return Data.Extras.FirstOrDefault(p => p.Pid == pid);
    }

    bool noSave;                                                // the run file couldn't be read nor kept aside: never overwrite it
    void Save()
    {
        if (noSave) return;
        try { Paths.WriteSafe(file, Json.Serialize(Data)); }
        catch (Exception e) { Log.Write("run file not saved: " + e.Message); }
    }
}

// ------------------------------------------------------------------------------------------------ sprites (cached)
static class Sprites
{
    static readonly Dictionary<int, Image> cache = new Dictionary<int, Image>();
    static readonly HashSet<int> loading = new HashSet<int>();
    public static event Action Loaded;

    public static Image Get(int species)
    {
        lock (cache)
        {
            Image img;
            if (cache.TryGetValue(species, out img)) return img;
            string path = Path.Combine(Paths.Home, "sprites", species + ".png");
            if (File.Exists(path)) { try { using (Image i = Image.FromFile(path)) img = new Bitmap(i); } catch { } cache[species] = img; return img; }
            if (species <= 0 || species > 1025 || loading.Contains(species)) return null;
            loading.Add(species);
        }
        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                string dir = Path.Combine(Paths.Home, "sprites");
                Directory.CreateDirectory(dir);
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
                using (WebClient wc = new WebClient())
                    wc.DownloadFile("https://raw.githubusercontent.com/PokeAPI/sprites/master/sprites/pokemon/" + species + ".png", Path.Combine(dir, species + ".png"));
                lock (cache) cache.Remove(species);
                if (Loaded != null) Loaded();
            }
            catch { lock (cache) cache[species] = null; }
        });
        return null;
    }
}

// ------------------------------------------------------------------------------------------------ the sidebar
class RunPanel : Control
{
    RunTracker tracker;
    int scroll;
    static readonly Color Bg = Color.FromArgb(22, 24, 28), Card = Color.FromArgb(32, 35, 41), Line = Color.FromArgb(48, 52, 60),
                          Text_ = Color.FromArgb(232, 234, 238), Muted = Color.FromArgb(140, 146, 156), Ok = Color.FromArgb(74, 222, 128),
                          Bad = Color.FromArgb(248, 113, 113), Warn = Color.FromArgb(245, 197, 66);
    readonly Font title = new Font("Segoe UI Semibold", 11f), body = new Font("Segoe UI", 9f), small = new Font("Segoe UI", 8f), bold = new Font("Segoe UI Semibold", 9f);

    public RunPanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);              // never takes the keyboard from the game
        BackColor = Bg;
        Sprites.Loaded += () => { try { if (IsHandleCreated) BeginInvoke((Action)Invalidate); } catch { } };
    }

    public void SetTracker(RunTracker t) { tracker = t; Invalidate(); }
    protected override void OnMouseWheel(MouseEventArgs e) { scroll = Math.Max(0, scroll - e.Delta / 2); Invalidate(); }

    void Sprite(Graphics g, int species, int x, int y, int size, bool dead)
    {
        Image img = Sprites.Get(species);
        if (img == null) { using (Brush b = new SolidBrush(Line)) g.FillEllipse(b, x + 6, y + 6, size - 12, size - 12); return; }
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        // the sprites are 96×96 with the Pokémon in the middle: draw the middle 64×64 into the box
        Rectangle src = new Rectangle(img.Width / 6, img.Height / 6, img.Width * 2 / 3, img.Height * 2 / 3), dst = new Rectangle(x, y, size, size);
        if (!dead) { g.DrawImage(img, dst, src, GraphicsUnit.Pixel); return; }
        using (System.Drawing.Imaging.ImageAttributes a = new System.Drawing.Imaging.ImageAttributes())
        {   // grey and faded for the dead
            System.Drawing.Imaging.ColorMatrix cm = new System.Drawing.Imaging.ColorMatrix(new[] {
                new[] { .3f, .3f, .3f, 0, 0 }, new[] { .3f, .3f, .3f, 0, 0 }, new[] { .3f, .3f, .3f, 0, 0 }, new[] { 0, 0, 0, .45f, 0f }, new[] { 0, 0, 0, 0, 1f } });
            a.SetColorMatrix(cm);
            g.DrawImage(img, dst, src.X, src.Y, src.Width, src.Height, GraphicsUnit.Pixel, a);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.Clear(Bg);
        int w = Width, x0 = 12, y = 12 - scroll;
        using (Brush text = new SolidBrush(Text_), muted = new SolidBrush(Muted), card = new SolidBrush(Card))
        {
            if (tracker == null) { g.DrawString("Live run data appears here once the game is loaded.", body, muted, new RectangleF(x0, y, w - 24, 60)); return; }
            LiveState s; RunData d;
            lock (tracker.Lock)
            {
                s = tracker.Last;
                d = tracker.Data;
                // ---- where ----
                string where = s != null ? tracker.ZoneName(s.Zone) : "";
                g.DrawString(where.Length > 0 ? where : "…", title, text, x0, y);
                if (s != null && s.InBattle)
                {
                    SizeF sz = g.MeasureString("BATTLE", small);
                    using (Brush b = new SolidBrush(Color.FromArgb(70, Bad))) g.FillRectangle(b, w - sz.Width - 20, y + 4, sz.Width + 8, sz.Height);
                    g.DrawString("BATTLE", small, new SolidBrush(Bad), w - sz.Width - 16, y + 4);
                }
                y += 28;
                // ---- team ----
                g.DrawString("TEAM", small, muted, x0, y); y += 18;
                if (s != null)
                    foreach (LiveMon m in s.Party)
                    {
                        g.FillRectangle(card, x0, y, w - 24, 40);
                        Sprite(g, m.Egg ? 0 : m.Species, x0 + 2, y + 2, 36, m.Hp == 0 && !m.Egg);
                        string name = m.Egg ? "Egg" : (m.Nick.Length > 0 ? m.Nick : tracker.SpeciesName(m.Species));
                        g.DrawString(name, bold, m.Hp == 0 && !m.Egg ? new SolidBrush(Bad) : text, x0 + 44, y + 3);
                        if (!m.Egg)
                        {
                            g.DrawString("Lv " + m.Level, small, muted, w - 60, y + 4);
                            float f = m.MaxHp > 0 ? (float)m.Hp / m.MaxHp : 0;
                            using (Brush bar = new SolidBrush(Line)) g.FillRectangle(bar, x0 + 44, y + 26, w - 24 - 54, 5);
                            using (Brush hp = new SolidBrush(f > .5f ? Ok : f > .2f ? Warn : Bad)) g.FillRectangle(hp, x0 + 44, y + 26, (w - 24 - 54) * f, 5);
                        }
                        y += 44;
                    }
                y += 8;
                // ---- SoulLink partner ----
                Dictionary<string, object> partner = tracker.Partner;
                string pname = partner != null && partner.ContainsKey("name") ? Convert.ToString(partner["name"]) : "Player 2";
                if (partner != null)
                {
                    bool playing = partner.ContainsKey("playing") && Convert.ToBoolean(partner["playing"]);
                    long at = partner.ContainsKey("at") ? Convert.ToInt64(partner["at"]) : 0;
                    double ago = ((DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds - at) / 60000.0;
                    bool online = playing && ago < 1.5;
                    string pwhere = partner.ContainsKey("place") ? Convert.ToString(partner["place"]) : "";
                    string status = online ? "playing" + (pwhere.Length > 0 ? " · " + pwhere : "")
                                  : "last seen " + (ago < 60 ? Math.Max(1, (int)ago) + " min ago" : ago < 2880 ? (int)(ago / 60) + " h ago" : (int)(ago / 1440) + " days ago");
                    g.FillRectangle(card, x0, y, w - 24, 24);
                    using (Brush dot = new SolidBrush(online ? Ok : Muted)) g.FillEllipse(dot, x0 + 8, y + 8, 8, 8);
                    g.DrawString(pname + " – " + status, small, text, new RectangleF(x0 + 22, y + 5, w - 50, 16));
                    y += 32;
                }
                // ---- encounters: one row per route, one column per player (mine, then the partner's) ----
                Dictionary<int, Dictionary<string, object>> theirs = tracker.PartnerPicks();
                List<int> places = d.Encounters.Where(x => x.Picks.Count > 0 && x.Picks[0] != null).Select(x => x.Place).ToList();
                foreach (int pl in theirs.Keys) if (!places.Contains(pl)) places.Add(pl);
                int cols = 2, colW = (w - 24) / cols;
                g.DrawString("ENCOUNTERS", small, muted, x0, y); y += 18;
                g.DrawString(d.Players[0], small, muted, x0 + 4, y); g.DrawString(pname, small, muted, x0 + colW + 4, y);
                y += 16;
                if (places.Count == 0) { g.DrawString("Your first catch shows up here.", body, muted, x0, y); y += 20; }
                for (int i = places.Count - 1; i >= 0; i--)
                {
                    int pl = places[i];
                    Encounter en = d.Encounters.FirstOrDefault(x => x.Place == pl);
                    Pick mine = en != null && en.Picks.Count > 0 ? en.Picks[0] : null;
                    Dictionary<string, object> other; theirs.TryGetValue(pl, out other);
                    bool otherDead = other != null && Convert.ToBoolean(other["dead"]);
                    bool anyDead = (mine != null && mine.Dead) || otherDead;
                    string route = en != null ? en.Name : other != null ? Convert.ToString(other["name"]) : tracker.PlaceName(pl);
                    g.DrawString(route, small, anyDead ? new SolidBrush(Bad) : muted, x0, y); y += 15;
                    using (Brush row = new SolidBrush(anyDead ? Color.FromArgb(40, Bad) : Card)) g.FillRectangle(row, x0, y, w - 24, 42);
                    // mine
                    if (mine == null) g.DrawString("—", body, muted, x0 + 8, y + 12);
                    else
                    {
                        bool linked = otherDead && !mine.Dead;          // SoulLink: the partner's died, so this one goes too
                        Sprite(g, mine.Species, x0 + 2, y + 3, 36, mine.Dead || linked);
                        g.DrawString(mine.Nick.Length > 0 ? mine.Nick : tracker.SpeciesName(mine.Species), bold, mine.Dead ? new SolidBrush(Bad) : text, new RectangleF(x0 + 40, y + 4, colW - 44, 16));
                        g.DrawString(mine.Dead ? "dead" : linked ? "linked death" : mine.Level > 0 ? "Lv " + mine.Level : "in the PC", small,
                                     mine.Dead || linked ? new SolidBrush(linked ? Warn : Bad) : muted, x0 + 40, y + 21);
                    }
                    // theirs
                    int cx = x0 + colW;
                    if (other == null) g.DrawString("—", body, muted, cx + 8, y + 12);
                    else
                    {
                        int sp = Convert.ToInt32(other["species"]), lv = Convert.ToInt32(other["level"]);
                        string nick = Convert.ToString(other["nick"]);
                        bool linked = mine != null && mine.Dead && !otherDead;
                        Sprite(g, sp, cx + 2, y + 3, 36, otherDead || linked);
                        g.DrawString(nick.Length > 0 ? nick : tracker.SpeciesName(sp), bold, otherDead ? new SolidBrush(Bad) : text, new RectangleF(cx + 40, y + 4, colW - 44, 16));
                        g.DrawString(otherDead ? "dead" : linked ? "linked death" : lv > 0 ? "Lv " + lv : "in the PC", small,
                                     otherDead || linked ? new SolidBrush(linked ? Warn : Bad) : muted, cx + 40, y + 21);
                    }
                    using (Pen link = new Pen(Line, 1)) g.DrawLine(link, x0 + colW, y + 6, x0 + colW, y + 36);
                    y += 48;
                }
            }
        }
        int contentEnd = y + scroll, maxScroll = Math.Max(0, contentEnd + 12 - Height);   // y + scroll: the content's full height
        if (scroll > maxScroll) { scroll = maxScroll; Invalidate(); }
    }
}
