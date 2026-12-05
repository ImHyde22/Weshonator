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
    public List<CustomPlace> Custom = new List<CustomPlace>();  // encounters named by hand
}

class RunTracker
{
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
    public readonly RunData Data;
    public readonly string Key;                                 // the run id (souldew run) or a short hash of the ROM path
    readonly string file;
    readonly DexReader.Gen5Names names;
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
        try { if (File.Exists(file)) Data = Json.Deserialize<RunData>(File.ReadAllText(file)); }
        catch (Exception e)
        {   // kept aside, so the first save doesn't replace the run's history with an empty one
            Log.Write("run file unreadable (kept as .broken): " + e.Message);
            try { File.Copy(file, file + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), true); } catch { }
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
        try { File.WriteAllText(LiveFile + ".tmp", Json.Serialize(d)); File.Copy(LiveFile + ".tmp", LiveFile, true); File.Delete(LiveFile + ".tmp"); lastLive = json; lastLiveWrite = DateTime.UtcNow; }
        catch { }
    }
    public bool ReadPartner()
    {
        try
        {
            if (!File.Exists(PartnerFile)) { bool had = Partner != null; Partner = null; return had; }
            DateTime t = File.GetLastWriteTimeUtc(PartnerFile);
            if (t == partnerTime) return false;
            partnerTime = t;
            Dictionary<string, object> p = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(PartnerFile));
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

    public string PlaceName(int id)
    {
        if (id >= SpecialBase) { Special sp = Specials().FirstOrDefault(x => x.Id == id); return sp != null ? sp.Name : "Encounter " + id; }
        return id >= 0 && id < names.Places.Length && names.Places[id].Length > 0 ? names.Places[id] : "Place " + id;
    }

    // ---- encounters that aren't a route: fossils, legendary statics (Ultra Sun / Ultra Moon), named by hand. Fixed ids,
    // so both players' lists line up: fossils 20000 + k, legendaries 30000 + k, own ones 40000 + a hash of the name
    public const int SpecialBase = 20000;
    public class Special { public int Id, Species; public string Name, Kind, Where, Match; }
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
    bool Usum { get { return (Data.Game ?? "").Contains("Ultra"); } }
    // every special encounter: the presets (Ultra Sun / Ultra Moon), then the ones named by hand
    public const int StarterId = 20100;
    static readonly Special Starter = new Special { Id = StarterId, Name = "Starter", Kind = "starter", Where = "your first Pokémon", Match = "" };
    public List<Special> Specials()
    {
        List<Special> l = new List<Special> { Starter };
        if (Usum)
        {
            l.AddRange(Fossils);
            foreach (Special x in Legends) l.Add(x.Name != null ? x : new Special { Id = x.Id, Species = x.Species, Name = SpeciesName(x.Species), Kind = x.Kind, Where = x.Where, Match = x.Match });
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
        if (!Usum || !LegendSpecies.Contains(species) || names.Wild == null || names.Wild.Count == 0) return -1;
        HashSet<int> wild;
        if (names.Wild.TryGetValue(met, out wild) && wild.Contains(species)) return -1;
        string where = met >= 0 && met < names.Places.Length ? names.Places[met] : "";
        Func<Special, bool> open = x => At(x.Id) == null;
        List<Special> here = Legends.Where(x => x.Match.Length > 0 && x.Match.Split('|').Any(t => where.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0) && open(x)).ToList();
        Special pick = here.FirstOrDefault(x => x.Species == species) ?? here.FirstOrDefault();
        if (pick != null) return pick.Id;
        string name = "Legendary · " + (where.Length > 0 ? where : SpeciesName(species));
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
                int at = m.Met, legend = LegendPlace(m.Species, m.Met);
                if (!Data.Started && At(StarterId) == null) { at = StarterId; Log.Write("run: " + SpeciesName(m.Species) + " is the starter"); }   // before the first Poké Balls
                else if (legend >= 0) { at = legend; Log.Write("run: " + SpeciesName(m.Species) + " is a static/gift legendary → " + PlaceName(at)); }
                Pick p = new Pick { Pid = m.Pid, Species = m.Species, Level = m.Level, Nick = m.Nick, Caught = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                                    Dead = Data.Started && m.Party && m.MaxHp > 0 && m.Hp == 0, Place = at };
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

    void Save()
    {
        try { File.WriteAllText(file + ".tmp", Json.Serialize(Data)); File.Copy(file + ".tmp", file, true); File.Delete(file + ".tmp"); }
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
