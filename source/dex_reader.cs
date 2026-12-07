// Weshonator 3000 – Pokédex data straight from a souldew run's game file (so randomized TMs, abilities,
// stats or moves show up as they are in that run). Supports:
//   Gen 5  Black/White, Black 2/White 2 (incl. Volt White 2 Redux)   .nds
//   Gen 6  X/Y                                                       .cxi (decrypted 3DS NCCH, as souldew keeps it)
//   Gen 7  Sun/Moon, Ultra Sun/Ultra Moon                            .cxi
// Output is the same JSON the app page uses for its built-in Volt White 2 data (see vw2_dex.py):
//   mons [[name,[hp,atk,def,spa,spd,spe],[t1,t2],[a1,a2,hidden],[lv,move,...],tmHex,tutorHex]], forms {species:[index]},
//   moves [[name,type,cat,power,acc,pp,prio]], tms [[label,move]], tutors [[label,[move]]], types, natures,
//   items, abilities, move_desc, ability_desc, item_desc, count (species), game
// Results are cached per ROM file (path + size + time) in %LOCALAPPDATA%\Weshonator3000\dex.
// Built with app_launcher.cs (C# 5, .NET Framework 4).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

static class DexReader
{
    static readonly string[] Types5 = { "Normal", "Fighting", "Flying", "Poison", "Ground", "Rock", "Bug", "Ghost", "Steel",
                                        "Fire", "Water", "Grass", "Electric", "Psychic", "Ice", "Dragon", "Dark" };
    static readonly string[] Natures = { "Hardy", "Lonely", "Brave", "Adamant", "Naughty", "Bold", "Docile", "Relaxed", "Impish",
        "Lax", "Timid", "Hasty", "Serious", "Jolly", "Naive", "Modest", "Mild", "Quiet", "Bashful", "Rash", "Calm", "Gentle",
        "Sassy", "Careful", "Quirky" };
    // personal 0x38: Grass/Fire/Water Pledge, Frenzy Plant, Blast Burn, Hydro Cannon, Draco Meteor (+ Dragon Ascent in Gen 7)
    static readonly int[] SpecialTutors = { 520, 519, 518, 338, 307, 308, 434, 620 };
    static readonly Dictionary<int, string[]> FormNames5 = new Dictionary<int, string[]> {
        { 386, new[] { "Attack", "Defense", "Speed" } }, { 413, new[] { "Sandy", "Trash" } }, { 487, new[] { "Origin" } },
        { 479, new[] { "Heat", "Wash", "Frost", "Fan", "Mow" } }, { 492, new[] { "Sky" } }, { 550, new[] { "Blue-Striped" } },
        { 555, new[] { "Zen" } }, { 641, new[] { "Therian" } }, { 642, new[] { "Therian" } }, { 645, new[] { "Therian" } },
        { 646, new[] { "White", "Black" } }, { 647, new[] { "Resolute" } }, { 648, new[] { "Pirouette" } } };
    // Gen 6/7 form labels (personal form order); anything else shows as "Form N"
    static Dictionary<int, string[]> FormNames67()
    {
        Dictionary<int, string[]> d = new Dictionary<int, string[]>(FormNames5);
        foreach (int s in new[] { 3, 9, 15, 18, 65, 80, 94, 115, 127, 130, 142, 181, 208, 212, 214, 229, 248, 254, 257, 260,
                                  282, 302, 303, 306, 308, 310, 319, 323, 334, 354, 359, 362, 373, 376, 380, 381, 384, 428,
                                  445, 448, 460, 475, 531, 719 })
            d[s] = new[] { "Mega" };
        d[6] = new[] { "Mega X", "Mega Y" }; d[150] = new[] { "Mega X", "Mega Y" };
        d[382] = new[] { "Primal" }; d[383] = new[] { "Primal" };
        foreach (int s in new[] { 19, 26, 27, 28, 37, 38, 50, 51, 52, 53, 74, 75, 76, 88, 89, 103 }) d[s] = new[] { "Alola" };
        d[20] = new[] { "Alola", "Alola Totem" }; d[105] = new[] { "Alola", "Alola Totem" };
        d[678] = new[] { "Female" }; d[681] = new[] { "Blade" }; d[720] = new[] { "Unbound" };
        d[658] = new[] { "Battle Bond", "Ash" }; d[741] = new[] { "Pom-Pom", "Pa'u", "Sensu" };
        d[745] = new[] { "Midnight", "Dusk" }; d[746] = new[] { "School" };
        d[800] = new[] { "Dusk Mane", "Dawn Wings", "Ultra" };
        return d;
    }
    // Ultra Sun / Ultra Moon BP tutors: move -> [place, BP] (Bulbapedia, "Move Tutor")
    static readonly Dictionary<string, string[]> UsumTutors = BuildUsumTutors();
    static Dictionary<string, string[]> BuildUsumTutors()
    {
        Dictionary<string, string[]> d = new Dictionary<string, string[]>();
        string[] lists = {
            "Big Wave Beach|Snore 4,Heal Bell 8,Electroweb 8,Defog 8,Low Kick 8,Uproar 8,Bind 4,Helping Hand 8,Shock Wave 4,Block 8,Last Resort 12,Worry Seed 8,Covet 4,Bug Bite 4,Snatch 8,Recycle 8",
            "Heahea Beach|Iron Tail 8,Spite 8,After You 8,Giga Drain 8,Synthesis 8,Ally Switch 8,Signal Beam 8,Gravity 8,Stealth Rock 8,Iron Defense 8,Telekinesis 8,Magnet Rise 8,Bounce 8,Role Play 8,Fire Punch 8,Water Pulse 4",
            "Ula'ula Beach|Iron Head 8,Aqua Tail 12,Pain Split 8,Tailwind 8,Thunder Punch 8,Endeavor 16,Focus Punch 16,Icy Wind 12,Zen Headbutt 8,Seed Bomb 12,Laser Focus 12,Trick 8,Drill Run 8,Magic Coat 8,Ice Punch 8,Magic Room 8,Wonder Room 8",
            "Battle Tree|Liquidation 16,Gastro Acid 8,Foul Play 12,Super Fang 12,Outrage 16,Sky Attack 16,Throat Chop 16,Stomping Tantrum 12,Skill Swap 8,Earth Power 12,Gunk Shot 16,Dual Chop 12,Drain Punch 8,Heat Wave 12,Hyper Voice 12,Superpower 16,Knock Off 12,Dragon Pulse 12" };
        foreach (string l in lists)
        {
            string place = l.Split('|')[0];
            foreach (string e in l.Split('|')[1].Split(','))
            {
                int sp = e.LastIndexOf(' ');
                d[e.Substring(0, sp)] = new[] { place, e.Substring(sp + 1) };
            }
        }
        return d;
    }
    static readonly object CacheLock = new object();
    public static readonly string[] Supported = { "pokemon-black", "pokemon-white", "pokemon-black-2", "pokemon-white-2",
        "pokemon-x", "pokemon-y", "pokemon-omega-ruby", "pokemon-alpha-sapphire", "pokemon-sun", "pokemon-moon", "pokemon-ultra-sun", "pokemon-ultra-moon" };

    // ---------------------------------------------------------------------------------------------
    // mods: a LayeredFS folder (code.bin + romfs\…) whose files replace the game's – a randomized run (null = none)
    public static string ForRom(string romPath, string gameLabel, string mods = null)
    {
        FileInfo fi = new FileInfo(romPath);
        string modStamp = "";
        if (mods != null && Directory.Exists(mods))
            modStamp = mods.ToLowerInvariant() + "|" + Directory.GetFiles(mods, "*", SearchOption.AllDirectories).Select(x => File.GetLastWriteTimeUtc(x).Ticks).DefaultIfEmpty(0).Max();
        else mods = null;
        string key;
        using (SHA1 h = SHA1.Create())
            key = BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(
                fi.FullName.ToLowerInvariant() + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks + "|v8" + modStamp))).Replace("-", "").Substring(0, 16);
        string dir = Path.Combine(Paths.Home, "dex");
        string cache = Path.Combine(dir, key + ".json");
        lock (CacheLock)
        {
            if (File.Exists(cache)) return File.ReadAllText(cache, Encoding.UTF8);
            Dictionary<string, object> d = Extract(romPath, mods);
            d["game"] = gameLabel;
            string json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(d);
            Directory.CreateDirectory(dir);
            foreach (string old in Directory.GetFiles(dir, "*.json").OrderByDescending(File.GetLastWriteTimeUtc).Skip(20))
                try { File.Delete(old); } catch { }                // keep the cache small
            File.WriteAllText(cache, json, new UTF8Encoding(false));
            Log.Write("dex data read from " + Path.GetFileName(romPath));
            return json;
        }
    }

    // Gen 5 names for the live reader: place names (index = met location), zone id -> place name index (zone headers
    // a/0/1/2, 48 bytes per zone, name at +0x1A), species names. Text file 89 (B/W) / 109 (B2/W2) of a/0/0/2.
    public class Gen5Names { public string Code; public ulong Program; public string[] Places, Species; public int[] ZonePlace; public byte[] ZoneTable; public int[] Routes; public string RouteInfo;
        public Dictionary<int, HashSet<int>> Wild = new Dictionary<int, HashSet<int>>();   // Gen 7: place → species in its wild tables
        public List<Trainer7> Trainers = new List<Trainer7>();   // Gen 7: every trainer (to tell from a battle's opponents who it is)
        public List<int[]> Totems = new List<int[]>();           // Gen 7: the totem fights (+ Nihilego, Necrozma): species, form, level, 4 moves
    }
    public class Trainer7 { public int Id, Class; public string Name, ClassName; public bool Story; public List<int[]> Team = new List<int[]>(); }   // team: species, form, level, 4 moves

    // the story fights: rivals, captains + trials, kahunas, the villain teams, Aether, the League – by trainer class, plus the
    // story characters who are plain "Pokémon Trainer"s. Route trainers (and trial guides) aren't
    static readonly HashSet<string> StoryClasses = new HashSet<string> { "Island Kahuna", "Captain", "Team Skull", "Team Skull Boss",
        "Team Skull Admin", "Aether President", "Aether Branch Chief", "Aether Foundation", "Elite Four", "Champion", "Ultra Recon Squad",
        "Team Aqua", "Team Galactic", "Team Magma", "Team Plasma", "Team Flare", "Team Rainbow Rocket", "Kantonian Gym", "Pokémon Professor",
        "Leader", "Successor", "Team Flare Boss",                                                    // these three: X / Y
        "Leaders", "Aqua Leader", "Magma Leader", "Aqua Admin", "Magma Admin", "Lorekeeper", "Sootopolitan" };   // Omega Ruby / Alpha Sapphire
    static readonly HashSet<string> StoryNames = new HashSet<string> { "Hau", "Gladion", "Sina", "Dexio", "Hapu", "Ryuki", "Lillie", "Guzma", "Plumeria", "Lusamine", "Faba", "Kukui",
        "Shauna", "Tierno", "Trevor", "Serena", "Calem", "Sycamore", "AZ",
        "Brendan", "May", "Wally", "Steven", "Zinnia", "Maxie", "Archie" };                           // the last seven: Omega Ruby / Alpha Sapphire

    // trainers: class + team per trainer (as UPR's gen7_offsets: data a/1/0/5 + 6 S/M, a/1/0/6 + 7 US/UM; 0x20 bytes per
    // Pokémon: level +0x0E, species +0x10, form +0x12, moves +0x18); the aura statics (a/1/5/5 / a/1/5/9 file 1, 0x38
    // bytes each: species +0, form +2, level +3, moves +0x0C)
    static void Trainers7(CxiFile c, List<string[]> texts, bool usum, Gen5Names n)
    {
        List<byte[]> trd = Garc(c.File(usum ? "a/1/0/6" : "a/1/0/5")), trp = Garc(c.File(usum ? "a/1/0/7" : "a/1/0/6"));
        string[] names = texts.Count > (usum ? 110 : 105) ? texts[usum ? 110 : 105] : null, classes = texts.Count > (usum ? 111 : 106) ? texts[usum ? 111 : 106] : null;
        for (int i = 1; i < trd.Count && i < trp.Count; i++)
        {
            byte[] d = trd[i], p = trp[i];
            if (d.Length < 4) continue;
            Trainer7 t = new Trainer7 { Id = i, Class = d[0] };
            t.Name = names != null && i < names.Length ? names[i] : "";
            t.ClassName = classes != null && t.Class < classes.Length ? classes[t.Class] : "";
            t.Story = StoryClasses.Contains(t.ClassName) || (t.ClassName == "Pokémon Trainer" && StoryNames.Contains(t.Name));
            for (int k = 0; k < d[3] && (k + 1) * 0x20 <= p.Length; k++)
            {
                int o = k * 0x20;
                t.Team.Add(new int[] { BitConverter.ToUInt16(p, o + 0x10), BitConverter.ToUInt16(p, o + 0x12), BitConverter.ToUInt16(p, o + 0x0E),
                                   BitConverter.ToUInt16(p, o + 0x18), BitConverter.ToUInt16(p, o + 0x1A), BitConverter.ToUInt16(p, o + 0x1C), BitConverter.ToUInt16(p, o + 0x1E) });
            }
            if (t.Team.Count > 0) n.Trainers.Add(t);
        }
        List<byte[]> st = Garc(c.File(usum ? "a/1/5/9" : "a/1/5/5"));
        if (st.Count > 1)
            foreach (int k in usum ? new[] { 1, 4, 9, 24, 39, 45, 137, 146, 158, 159, 160, 162, 229, 231, 249 } : new[] { 1, 4, 9, 14, 19, 24, 33, 39, 45 })
            {   // the totem (and Nihilego / Necrozma) fights: UPR's TotemPokemonIndices (their places stay when a run randomizes them)
                byte[] e = st[1]; int o = k * 0x38;
                if (o + 0x38 > e.Length) continue;
                n.Totems.Add(new int[] { BitConverter.ToUInt16(e, o), e[o + 2], e[o + 3], BitConverter.ToUInt16(e, o + 0x0C), BitConverter.ToUInt16(e, o + 0x0E),
                                     BitConverter.ToUInt16(e, o + 0x10), BitConverter.ToUInt16(e, o + 0x12) });
            }
    }
    public static Gen5Names Gen5(string path)
    {
        using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            NdsFile nds = new NdsFile(f);
            string code = Encoding.ASCII.GetString(nds.Header, 0x0C, 4);
            bool b2w2 = Gen5Code.B2w2(code);
            List<byte[]> texts = Narc(nds.File("a/0/0/2"));
            byte[] zones = Narc(nds.File("a/0/1/2"))[0];
            Gen5Names n = new Gen5Names { Code = code, Places = DecodeText5(texts[b2w2 ? 109 : 89]) ?? new string[0], ZoneTable = zones };
            n.ZonePlace = new int[zones.Length / 48];
            for (int z = 0; z < n.ZonePlace.Length; z++) n.ZonePlace[z] = zones[z * 48 + 0x1A];
            n.Species = Text.Find(texts.Select(DecodeText5)).Species ?? new string[0];
            try { Routes5(nds, b2w2, n); } catch (Exception e) { n.RouteInfo = "no wild areas: " + e.Message; }
            try { Trainers5(nds, texts, b2w2, n); } catch (Exception e) { n.RouteInfo += "; no trainers: " + e.Message; }
            return n;
        }
    }

    // the run's game for a Gen 5 ROM: "Black / White" or "Black 2 / White 2" – the run tracker's gifts / legendaries and the
    // page's fights and level caps are for those. A ROM hack on the same game code (Volt White 2 Redux…) with other trainer
    // levels gets " (ROM hack)" so none of them shows wrong: the vanilla games' champions are Alder Lv 77 (B/W) and Iris
    // Lv 59 (B2/W2, Normal mode), checked in White and White 2 (Volt White 2 Redux: Iris Lv 75).
    public static string Gen5Game(Gen5Names n)
    {
        if (Gen5Code.Boundless(n.Code)) return Gen5Code.BoundlessName;      // its own story, gifts and levels: none of the lists below
        bool b2w2 = Gen5Code.B2w2(n.Code);
        string g = b2w2 ? "Black 2 / White 2" : "Black / White";
        if (n.Trainers.Count == 0) return g;
        // Blaze Black 2 / Volt White 2 Redux: Red, Blue and Hilbert are trainers there (not in the games themselves)
        Func<string, bool> has = name => n.Trainers.Any(t => t.Name == name && t.ClassName == "Pokémon Trainer");
        if (b2w2 && has("Red") && has("Blue") && has("Hilbert")) return RunTracker.ReduxGame;
        bool vanilla = n.Trainers.Any(t => t.ClassName == "Champion" && t.Team.Max(m => m[2]) == (b2w2 ? 59 : 77));
        return vanilla ? g : g + " (ROM hack)";
    }

    // Gen 5 wild areas: a zone header's encounter file is its byte +0x14 (0xFF: none; the byte after it holds other bits in
    // Black 2 / White 2) in a/1/2/6 (B/W) / a/1/2/7 (B2/W2). A file is one season (232 bytes) or four: 8 bytes of rates, then
    // 56 slots of { u16 species | form << 11, u8 min, u8 max } (grass, dark grass, rustling grass, surfing, ripples, fishing,
    // ripples). The places in zone order (roughly the story's; the page sorts them by its own list), as Gen 7's Routes7.
    // Checked against White and White 2: every file is used, Route 1 has Lillipup / Patrat, the Relic Castle Sandile / Yamask.
    static void Routes5(NdsFile nds, bool b2w2, Gen5Names n)
    {
        List<byte[]> enc = Narc(nds.File(b2w2 ? "a/1/2/7" : "a/1/2/6"));
        List<int> places = new List<int>();
        for (int z = 0; z < n.ZonePlace.Length; z++)
        {
            int w = n.ZoneTable[z * 48 + 0x14];
            if (w == 0xFF || w >= enc.Count || enc[w].Length < 232) continue;
            int pl = n.ZonePlace[z];
            HashSet<int> set;
            if (!n.Wild.TryGetValue(pl, out set)) n.Wild[pl] = set = new HashSet<int>();
            byte[] e = enc[w];
            for (int s = 0; s + 232 <= e.Length; s += 232)
                for (int k = 0; k < 56; k++) { int sp = BitConverter.ToUInt16(e, s + 8 + 4 * k) & 0x7FF; if (sp > 0 && sp <= Gen5Code.MaxSpecies(n.Code)) set.Add(sp); }
            // (one entry per name: Black 2 / White 2 have two "Victory Road" places)
            if (set.Count > 0 && !places.Contains(pl) && !places.Any(x => n.Places[x] == n.Places[pl])) places.Add(pl);
        }
        n.Routes = places.ToArray();
        n.RouteInfo = (b2w2 ? "B2/W2" : "B/W") + " encounter files " + enc.Count + ", wild places " + places.Count;
    }

    // Gen 5 trainers (UPR's Gen5RomHandler): a/0/9/2 + a/0/9/3 (B/W), a/0/9/1 + a/0/9/2 (B2/W2). Data: u8 flags (1 = set moves,
    // 2 = held items), u8 class, u8 battle type, u8 count; Pokémon: u8 difficulty, u8 gender/ability, u8 level, u8 –,
    // u16 species, u16 form, [u16 item], [4 x u16 moves]. Names text 190 / 382 (packed), classes 191 / 383 of a/0/0/2
    // ("⒆⒇ Trainer" = Pokémon Trainer). Checked in White and White 2 (Chili, Cheren, the Elite Four, Hugh = "Rival").
    static readonly HashSet<string> StoryNames5 = new HashSet<string> { "Cheren", "Bianca", "N", "Rival", "Colress", "Rood", "Alder", "Cynthia", "Lance", "Blue", "Red",
        "Chili", "Cress", "Cilan", "Hugh" };
    static void Trainers5(NdsFile nds, List<byte[]> texts, bool b2w2, Gen5Names n)
    {
        List<byte[]> trd = Narc(nds.File(b2w2 ? "a/0/9/1" : "a/0/9/2")), trp = Narc(nds.File(b2w2 ? "a/0/9/2" : "a/0/9/3"));
        int nt = b2w2 ? 382 : 190;
        string[] names = texts.Count > nt + 1 ? DecodeText5(texts[nt]) : null, classes = texts.Count > nt + 1 ? DecodeText5(texts[nt + 1]) : null;
        for (int i = 1; i < trd.Count && i < trp.Count; i++)
        {
            byte[] d = trd[i], p = trp[i];
            if (d.Length < 4) continue;
            Trainer7 t = new Trainer7 { Id = i, Class = d[1] };
            t.Name = names != null && i < names.Length ? names[i] : "";
            t.ClassName = classes != null && t.Class < classes.Length ? classes[t.Class].Replace("⒆⒇", "Pokémon").Replace("⑭", "").Replace("⑮", "").Trim() : "";
            t.Story = StoryClasses.Contains(t.ClassName) || (t.ClassName == "Pokémon Trainer" && StoryNames5.Contains(t.Name));
            if (t.ClassName == "Pokémon Trainer" && t.Name == "Rival") t.Name = "Hugh";
            int o = 0;
            for (int k = 0; k < d[3] && o + 8 <= p.Length; k++)
            {
                int lv = p[o + 2], sp = BitConverter.ToUInt16(p, o + 4), form = BitConverter.ToUInt16(p, o + 6);
                o += 8;
                if ((d[0] & 2) != 0) o += 2;
                int[] mv = new int[4];
                if ((d[0] & 1) != 0 && o + 8 <= p.Length) { for (int m = 0; m < 4; m++) mv[m] = BitConverter.ToUInt16(p, o + 2 * m); o += 8; }
                t.Team.Add(new int[] { sp, form, lv, mv[0], mv[1], mv[2], mv[3] });
            }
            if (t.Team.Count > 0) n.Trainers.Add(t);
        }
    }

    // Gen 7 names for the live reader (Sun / Moon, Ultra Sun / Ultra Moon): place names (index = met location; an even
    // entry is the place, the odd one after it the part of it, e.g. "Route 1" + "Hau'oli Outskirts"), the zone table
    // (a/0/7/7 file 0, LZ11, 0x54 bytes per zone, its place at +0x1C; pk3DS's ZoneData7) and species names, from the English text
    // the places with wild Pokémon, in the order the game's zones come (roughly the story's): pk3DS's Area7 – each zone's
    // world (a/0/7/7 file 1: u16 per zone) maps it to an encounter area (the world file, a/0/9/1, "WD" pack: from the
    // offset at +8, { u16 zone, u16 area }), area i's tables are encounter file 9 + 11 i (a/0/8/2 Sun, a/0/8/3 Moon)
    static int[] Routes7(CxiFile c, int[] zonePlace, Dictionary<int, HashSet<int>> wild, out string info)
    {
        List<byte[]> zd = Garc(c.File("a/0/7/7"));
        byte[] worldOf = zd[1]; if (worldOf.Length > 4 && worldOf[0] == 0x11) worldOf = Lz.Decompress(worldOf);
        List<byte[]> worlds = Garc(c.File("a/0/9/1")).Select(b => b.Length > 4 && b[0] == 0x11 ? Lz.Decompress(b) : b).ToList();
        // Sun / Ultra Sun: a/0/8/2, Moon / Ultra Moon: a/0/8/3 (title IDs ...164800 / ...175E00 Sun / Moon, ...1B5000 / ...1B5100 US / UM)
        bool moon = (c.ProgramId & 0xFFFFFF00) == 0x001B5100 || (c.ProgramId & 0xFFFFFF00) == 0x00175E00;
        List<byte[]> enc = Garc(c.File(moon ? "a/0/8/3" : "a/0/8/2"));
        int[] area = new int[zonePlace.Length];
        for (int z = 0; z < area.Length; z++)
        {
            area[z] = -1;
            int w = 2 * z + 1 < worldOf.Length ? BitConverter.ToUInt16(worldOf, 2 * z) : -1;
            if (w < 0 || w >= worlds.Count) continue;
            byte[] wd = worlds[w];
            if (wd.Length < 12 || wd[0] != 'W' || wd[1] != 'D') continue;
            byte[] first = Mini(wd)[0];
            if (first.Length < 12) continue;
            int map = BitConverter.ToInt32(first, 8);
            for (int i = map; i >= 0 && i + 4 <= first.Length; i += 4)
                if (BitConverter.ToUInt16(first, i) == z) { area[z] = BitConverter.ToUInt16(first, i + 2); break; }
        }
        List<int> places = new List<int>();
        for (int z = 0; z < area.Length; z++)
        {
            int f = area[z] < 0 ? -1 : 9 + 11 * area[z];
            int len = f >= 0 && f < enc.Count ? enc[f].Length : -1;
            if (len > 0x10 && !places.Contains(zonePlace[z])) places.Add(zonePlace[z]);
            if (len > 0x10) try { WildSpecies(enc[f], zonePlace[z], wild); } catch { }
        }
        info = (moon ? "Moon" : "Sun") + " encounter files " + enc.Count + ", worlds " + worlds.Count;
        return places.ToArray();
    }

    // every species in an area's wild tables (LZ11; tables are min / max level, 10 rates adding up to 100, then 80 slots
    // of species | form << 11 – 10 regular + 7 SOS rows)
    static void WildSpecies(byte[] d, int place, Dictionary<int, HashSet<int>> wild)
    {
        if (d.Length < 4 || d[0] != 0x11) return;
        byte[] u = Lz.Decompress(d);
        HashSet<int> set;
        if (!wild.TryGetValue(place, out set)) wild[place] = set = new HashSet<int>();
        for (int t = 0; t + 12 + 320 <= u.Length; )
        {
            int sum = 0; for (int k = 2; k < 12; k++) sum += u[t + k];
            bool table = u[t] >= 1 && u[t] <= u[t + 1] && u[t + 1] <= 100 && sum == 100;
            for (int k = 0; table && k < 80; k++) { uint v = BitConverter.ToUInt32(u, t + 12 + 4 * k); if ((v >> 16) != 0 || (v & 0x7FF) > 807) table = false; }
            if (!table) { t += 4; continue; }
            for (int k = 0; k < 80; k++) { int sp = BitConverter.ToUInt16(u, t + 12 + 4 * k) & 0x7FF; if (sp > 0) set.Add(sp); }
            t += 12 + 320;
        }
    }

    // Gen 6 names for the live reader (X / Y): the same kinds of things as Gen7 below, from X / Y's files (UPR's
    // gen6_offsets, pk3DS): text a/0/7/2-9 (place names: an even entry the place, the odd one its part, as in Gen 7);
    // the encounter archive a/0/1/2 holds one file per zone (LZ11; its wild slots at u32 +0x10 + 0x10: 94 slots of
    // u16 species | form << 11, u8 min, u8 max – grass, flowers, rough terrain, surf, rock smash, rods, hordes), its last
    // file the zone table (0x38 bytes per zone, the place at +0x1C); trainers a/0/3/8 (u8 type, u8 class, u8 battle type,
    // u8 count) + a/0/4/0 (8 bytes per Pokémon: level +2, species +4, form +6; then u16 item if type & 2, 4 moves if
    // type & 1), names text 21, classes text 20. Checked in Pokémon Y.
    // Omega Ruby / Alpha Sapphire ("sango"): encounters a/0/1/3 (one file per zone, then the zone table – 0x38 bytes per
    // zone as X / Y – then one more file); the wild slots at u32 +0x10 + 0xE: 61 slots – grass 12, tall grass 12, 3 unused
    // (left out: Zorua on Route 101 isn't in the game), surf 5, rock smash 5, rods 3 x 3, hordes 3 x 5 (UPR's ORAS reader);
    // trainers a/0/3/6 (u8 type, u16 class at +2, u8 count at +7) + a/0/3/8 (as X / Y, each file padded to 4 bytes);
    // names text 22, classes 21. Checked in Omega Ruby (EU).
    static Gen5Names Gen6(CxiFile c)
    {
        bool oras = c.Title.StartsWith("sango");
        for (int i = 0; i < 10; i++)
        {
            string p = "a/0/7/" + i;
            if (!c.Has(p)) continue;
            List<string[]> texts;
            try { texts = Garc(c.File(p)).Select(b => { try { return DecodeText67(b); } catch { return null; } }).ToList(); } catch { continue; }
            Text t = Text.Find(texts);
            if (t.Species == null || t.Moves == null || t.Moves[1] != "Pound") continue;        // the English archive
            string[] raw = texts.FirstOrDefault(l => l != null && l.Length > 100 && l[2] == "Mystery Zone" && l[8] == "Route 1");
            if (raw == null) throw new InvalidDataException("no place names found in this game");
            string[] places = new string[raw.Length];
            for (int k = 0; k < raw.Length; k++)
                places[k] = k % 2 == 0 && k + 1 < raw.Length && raw[k + 1].Length > 0 ? raw[k] + " (" + raw[k + 1] + ")" : raw[k];
            Gen5Names n = new Gen5Names { Code = c.Title, Program = c.ProgramId, Places = places, Species = t.Species };
            List<byte[]> enc = Garc(c.File(oras ? "a/0/1/3" : "a/0/1/2"));
            int zoneFiles = enc.Count - (oras ? 2 : 1);
            byte[] zones = enc[zoneFiles];
            n.ZonePlace = new int[zones.Length / 0x38];
            for (int z = 0; z < n.ZonePlace.Length; z++) n.ZonePlace[z] = BitConverter.ToUInt16(zones, z * 0x38 + 0x1C) & 0x1FF;
            List<int> routes = new List<int>();
            for (int z = 0; z < zoneFiles && z < n.ZonePlace.Length; z++)
                try
                {
                    byte[] b = enc[z];
                    if (b.Length > 4 && b[0] == 0x11) b = Lz.Decompress(b);
                    if (b.Length < 0x14) continue;
                    int off = BitConverter.ToInt32(b, 0x10) + (oras ? 0xE : 0x10), slots = oras ? 61 : 94;
                    if (off < 0x14 || b.Length - off < slots * 4) continue;
                    HashSet<int> set = new HashSet<int>();
                    for (int k = 0; k < slots; k++)
                    {
                        if (oras && k >= 24 && k < 27) continue;
                        int sp = BitConverter.ToUInt16(b, off + 4 * k) & 0x7FF;
                        if (sp > 0 && sp <= 721) set.Add(sp);
                    }
                    if (set.Count == 0) continue;
                    int place = n.ZonePlace[z];
                    HashSet<int> had;
                    if (!n.Wild.TryGetValue(place, out had)) n.Wild[place] = had = new HashSet<int>();
                    had.UnionWith(set);
                    if (!routes.Contains(place)) routes.Add(place);
                }
                catch { }
            n.Routes = routes.ToArray();
            n.RouteInfo = (oras ? "Omega Ruby / Alpha Sapphire" : "X / Y") + " encounter files " + zoneFiles + ", zones " + n.ZonePlace.Length;
            try
            {
                List<byte[]> trd = Garc(c.File(oras ? "a/0/3/6" : "a/0/3/8")), trp = Garc(c.File(oras ? "a/0/3/8" : "a/0/4/0"));
                int ni = oras ? 22 : 21;
                string[] names = texts.Count > ni ? texts[ni] : null, classes = texts.Count > ni - 1 ? texts[ni - 1] : null;
                for (int k = 1; k < trd.Count && k < trp.Count; k++)
                {
                    byte[] d = trd[k], pk = trp[k];
                    if (d.Length < (oras ? 8 : 4)) continue;
                    int type = d[0], size = 8 + ((type & 2) != 0 ? 2 : 0) + ((type & 1) != 0 ? 8 : 0), mv = (type & 2) != 0 ? 10 : 8;
                    int count = oras ? d[7] : d[3];
                    Trainer7 tr = new Trainer7 { Id = k, Class = oras ? BitConverter.ToUInt16(d, 2) : d[1] };
                    tr.Name = names != null && k < names.Length ? names[k] : "";
                    tr.ClassName = classes != null && tr.Class < classes.Length ? classes[tr.Class] : "";
                    tr.Story = StoryClasses.Contains(tr.ClassName) || (tr.ClassName == "Pokémon Trainer" && StoryNames.Contains(tr.Name));
                    for (int m = 0; m < count && (m + 1) * size <= pk.Length; m++)
                    {
                        int o = m * size;
                        bool moves = (type & 1) != 0;
                        tr.Team.Add(new int[] { BitConverter.ToUInt16(pk, o + 4), BitConverter.ToUInt16(pk, o + 6), BitConverter.ToUInt16(pk, o + 2),
                            moves ? BitConverter.ToUInt16(pk, o + mv) : 0, moves ? BitConverter.ToUInt16(pk, o + mv + 2) : 0,
                            moves ? BitConverter.ToUInt16(pk, o + mv + 4) : 0, moves ? BitConverter.ToUInt16(pk, o + mv + 6) : 0 });
                    }
                    if (tr.Team.Count > 0) n.Trainers.Add(tr);
                }
                n.RouteInfo += "; trainers " + n.Trainers.Count + " (story: " + string.Join(", ", n.Trainers.Where(x => x.Story).Select(x => x.Name).Distinct()) + ")";
            }
            catch (Exception e) { n.RouteInfo += "; trainers: " + e.Message; }
            return n;
        }
        throw new InvalidDataException("no English text found in this game");
    }

    public static Gen5Names Gen7(string path, string mods)
    {
        using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            CxiFile c = new CxiFile(f) { Mods = mods };
            if (c.Title.StartsWith("kujira") || c.Title.StartsWith("sango")) return Gen6(c);
            for (int i = 0; i < 10; i++)
            {
                string p = "a/0/3/" + i;
                if (!c.Has(p)) continue;
                List<string[]> texts;
                try { texts = Garc(c.File(p)).Select(b => { try { return DecodeText67(b); } catch { return null; } }).ToList(); } catch { continue; }
                Text t = Text.Find(texts);
                if (t.Species == null || t.Moves == null || t.Moves[1] != "Pound") continue;        // the English archive
                string[] raw = texts.FirstOrDefault(l => l != null && l.Length > 100 && l[6] == "Route 1" && l[2] == "Mystery Zone");
                if (raw == null) throw new InvalidDataException("no place names found in this game");
                string[] places = new string[raw.Length];
                for (int k = 0; k < raw.Length; k++)
                    places[k] = k % 2 == 0 && k + 1 < raw.Length && raw[k + 1].Length > 0 ? raw[k] + " (" + raw[k + 1] + ")" : raw[k];
                byte[] zones = Garc(c.File("a/0/7/7"))[0];
                if (zones.Length > 4 && zones[0] == 0x11) zones = Lz.Decompress(zones);       // LZ11-packed
                Gen5Names n = new Gen5Names { Code = c.Title, Program = c.ProgramId, Places = places, Species = t.Species };
                n.ZonePlace = new int[zones.Length / 0x54];
                for (int z = 0; z < n.ZonePlace.Length; z++) n.ZonePlace[z] = BitConverter.ToInt32(zones, z * 0x54 + 0x1C);
                try { n.Routes = Routes7(c, n.ZonePlace, n.Wild, out n.RouteInfo); } catch (Exception e) { n.RouteInfo = "routes: " + e.Message; }
                try
                {
                    Trainers7(c, texts, t.Species.Length > 805, n);
                    n.RouteInfo += "; trainers " + n.Trainers.Count + " (story: " + string.Join(", ", n.Trainers.Where(x => x.Story).Select(x => x.Name).Distinct()) + "), totems " + string.Join(" ", n.Totems.Select(x => x[0] + "/" + x[2]));
                }
                catch (Exception e) { n.RouteInfo += "; trainers: " + e.Message; }
                return n;
            }
            throw new InvalidDataException("no English text found in this game");
        }
    }

    public static Dictionary<string, object> Extract(string path, string mods = null)
    {
        using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            byte[] head = Read(f, 0, 0x200);
            if (Encoding.ASCII.GetString(head, 0x100, 4) == "NCCH") return Extract3ds(f, mods);
            return Extract5(f);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Gen 5 (.nds)
    static Dictionary<string, object> Extract5(FileStream f)
    {
        NdsFile nds = new NdsFile(f);
        string code = Encoding.ASCII.GetString(nds.Header, 0x0C, 4);
        List<byte[]> personal = Narc(nds.File("a/0/1/6"));
        int entry = personal.Count > 2 ? personal[1].Length : 0x4C;          // 0x3C B/W, 0x4C B2/W2
        bool b2w2 = entry >= 0x4C;
        Text text = Text.Find(Narc(nds.File("a/0/0/2")).Select(DecodeText5));
        List<byte[]> moves = Narc(nds.File("a/0/2/1"));
        List<byte[]> learn = Narc(nds.File("a/0/1/8"));

        // TMs: arm9 (BLZ-packed on B/W), after the item ids 0x387 0x388: TM01-92, HM01-06, TM93-95
        byte[] arm9 = Arm9Code(nds.Arm9());
        List<object[]> tms = new List<object[]>();
        int at = Find(arm9, new byte[] { 0x87, 0x03, 0x88, 0x03 });
        if (at < 0) at = Find(arm9, U16s(468, 337, 473, 347)); else at += 4;
        if (at >= 0)
        {
            int[] raw = Words(arm9, at, 101);
            for (int i = 0; i < 95; i++) tms.Add(new object[] { "TM" + (i + 1).ToString("00"), raw[i < 92 ? i : i + 6] });
            for (int i = 0; i < 6; i++) tms.Add(new object[] { "HM" + (i + 1).ToString("00"), raw[92 + i] });
        }

        // tutors: special (0x38) + B2/W2's four towns (overlay 36; personal 0x3C + 4*town)
        // tutors: [label, moves, costs (or null), currency]
        List<object[]> tutors = new List<object[]> { new object[] { "Special tutor", SpecialTutors.Take(7).ToArray(), null, "Free" } };
        List<int[]> tutorBits = new List<int[]> { new[] { 0x38, 7 } };
        if (b2w2)
        {
            int[][] costs;
            int[][] towns = B2w2Tutors(nds.Overlay(36), out costs);
            string[] names = { "Driftveil City", "Lentimas Town", "Humilau City", "Nacrene City" };
            string[] shards = { "Red Shard", "Blue Shard", "Yellow Shard", "Green Shard" };
            if (towns != null)
                for (int g = 0; g < 4; g++)
                {
                    tutors.Add(new object[] { names[g], towns[g], costs[g], shards[g] });
                    tutorBits.Add(new[] { 0x3C + 4 * g, towns[g].Length });
                }
        }
        Dictionary<string, object> d = Build(text, personal, entry, learn, moves, tms, tutors, tutorBits, Gen5Code.MaxSpecies(code), Types5, FormNames5,
                     b2w2 ? "Black 2 / White 2" : "Black / White");
        d["evos"] = Evolutions(Narc(nds.File("a/0/1/9")), 7, 6, Gen5Code.MaxSpecies(code), false);
        // type chart: in arm9 or a battle overlay (Volt White 2 Redux keeps an 18-type chart with Fairy in ov167)
        List<byte[]> code5 = new List<byte[]> { arm9 };
        code5.AddRange(nds.Overlays());
        object chart = null;
        foreach (int n in new[] { 18, 17 })
            foreach (byte[] c5 in code5)
                if (chart == null) chart = TypeChart(c5, n);
        if (chart != null) d["typechart"] = chart;
        if (Gen5Code.Boundless(code)) NationalNumbers(d, text.Species);
        return d;
    }

    // arm9 as the game runs it: unpacked, unless its module params say it's stored unpacked already (compressed end 0;
    // Boundless Black 2 runs with random TMs keep it that way)
    internal static byte[] Arm9Code(byte[] raw)
    {
        for (int i = 0; i + 8 <= Math.Min(raw.Length, 0x8000); i += 4)
            if (BitConverter.ToUInt32(raw, i) == 0xDEC00621 && BitConverter.ToUInt32(raw, i + 4) == 0x2106C0DE)
                return BitConverter.ToUInt32(raw, i - 8) == 0 ? raw : Blz.Decompress(raw);
        return Blz.Decompress(raw);
    }

    // Boundless Black 2: species past 649 come in the hack's own order (Froakie is 710, Pecharunt 1085), with names cut to 10
    // letters ("IronBouldr"). Each gets its national number by name – the whole name, else the one national name that starts
    // with the same letter and has its letters in order ("Corvsquire" → Corvisquire) – and the full name. The page shows
    // pictures by national number (d["nat"]: species → national, 0 = none).
    // the national Pokédex's English names, 1-1025 (PokéAPI's pokemon_species_names)
    static readonly string NationalNames = "Bulbasaur|Ivysaur|Venusaur|Charmander|Charmeleon|Charizard|Squirtle|Wartortle|Blastoise|Caterpie|Metapod|Butterfree|Weedle|Kakuna|Beedrill|Pidgey|Pidgeotto|Pidgeot|Rattata|Raticate|Spearow|Fearow|Ekans|Arbok|Pikachu|Raichu|Sandshrew|Sandslash|Nidoran♀|Nidorina|Nidoqueen|Nidoran♂|Nidorino|Nidoking|Clefairy|Clefable|Vulpix|Ninetales|Jigglypuff|Wigglytuff|Zubat|Golbat|Oddish|Gloom|Vileplume|Paras|Parasect|Venonat|Venomoth|Diglett|Dugtrio|Meowth|Persian|Psyduck|Golduck|Mankey|Primeape|Growlithe|Arcanine|Poliwag|Poliwhirl|Poliwrath|Abra|Kadabra|Alakazam|Machop|Machoke|Machamp|Bellsprout|Weepinbell|Victreebel|Tentacool|Tentacruel|Geodude|Graveler|Golem|Ponyta|Rapidash|Slowpoke|Slowbro|Magnemite|Magneton|Farfetch’d|Doduo|Dodrio|Seel|Dewgong|Grimer|Muk|Shellder|Cloyster|Gastly|Haunter|Gengar|Onix|Drowzee|Hypno|Krabby|Kingler|Voltorb|Electrode|Exeggcute|Exeggutor|Cubone|Marowak|Hitmonlee|Hitmonchan|Lickitung|Koffing|Weezing|Rhyhorn|Rhydon|Chansey|Tangela|Kangaskhan|Horsea|Seadra|Goldeen|Seaking|Staryu|Starmie|Mr. Mime|Scyther|Jynx|Electabuzz|Magmar|Pinsir|Tauros|Magikarp|Gyarados|Lapras|Ditto|Eevee|Vaporeon|Jolteon|Flareon|Porygon|Omanyte|Omastar|Kabuto|Kabutops|Aerodactyl|Snorlax|Articuno|Zapdos|Moltres|Dratini|Dragonair|Dragonite|Mewtwo|Mew|Chikorita|Bayleef|Meganium|Cyndaquil|Quilava|Typhlosion|Totodile|Croconaw|Feraligatr|Sentret|Furret|Hoothoot|Noctowl|Ledyba|Ledian|Spinarak|Ariados|Crobat|Chinchou|Lanturn|Pichu|Cleffa|Igglybuff|Togepi|Togetic|Natu|Xatu|Mareep|Flaaffy|Ampharos|Bellossom|Marill|Azumarill|Sudowoodo|Politoed|Hoppip|Skiploom|Jumpluff|Aipom|Sunkern|Sunflora|Yanma|Wooper|Quagsire|Espeon|Umbreon|Murkrow|Slowking|Misdreavus|Unown|Wobbuffet|Girafarig|Pineco|Forretress|Dunsparce|Gligar|Steelix|Snubbull|Granbull|Qwilfish|Scizor|Shuckle|Heracross|Sneasel|Teddiursa|Ursaring|Slugma|Magcargo|Swinub|Piloswine|Corsola|Remoraid|Octillery|Delibird|Mantine|Skarmory|Houndour|Houndoom|Kingdra|Phanpy|Donphan|Porygon2|Stantler|Smeargle|Tyrogue|Hitmontop|Smoochum|Elekid|Magby|Miltank|Blissey|Raikou|Entei|Suicune|Larvitar|Pupitar|Tyranitar|Lugia|Ho-Oh|Celebi|Treecko|Grovyle|Sceptile|Torchic|Combusken|Blaziken|Mudkip|Marshtomp|Swampert|Poochyena|Mightyena|Zigzagoon|Linoone|Wurmple|Silcoon|Beautifly|Cascoon|Dustox|Lotad|Lombre|Ludicolo|Seedot|Nuzleaf|Shiftry|Taillow|Swellow|Wingull|Pelipper|Ralts|Kirlia|Gardevoir|Surskit|Masquerain|Shroomish|Breloom|Slakoth|Vigoroth|Slaking|Nincada|Ninjask|Shedinja|Whismur|Loudred|Exploud|Makuhita|Hariyama|Azurill|Nosepass|Skitty|Delcatty|Sableye|Mawile|Aron|Lairon|Aggron|Meditite|Medicham|Electrike|Manectric|Plusle|Minun|Volbeat|Illumise|Roselia|Gulpin|Swalot|Carvanha|Sharpedo|Wailmer|Wailord|Numel|Camerupt|Torkoal|Spoink|Grumpig|Spinda|Trapinch|Vibrava|Flygon|Cacnea|Cacturne|Swablu|Altaria|Zangoose|Seviper|Lunatone|Solrock|Barboach|Whiscash|Corphish|Crawdaunt|Baltoy|Claydol|Lileep|Cradily|Anorith|Armaldo|Feebas|Milotic|Castform|Kecleon|Shuppet|Banette|Duskull|Dusclops|Tropius|Chimecho|Absol|Wynaut|Snorunt|Glalie|Spheal|Sealeo|Walrein|Clamperl|Huntail|Gorebyss|Relicanth|Luvdisc|Bagon|Shelgon|Salamence|Beldum|Metang|Metagross|Regirock|Regice|Registeel|Latias|Latios|Kyogre|Groudon|Rayquaza|Jirachi|Deoxys|Turtwig|Grotle|Torterra|Chimchar|Monferno|Infernape|Piplup|Prinplup|Empoleon|Starly|Staravia|Staraptor|Bidoof|Bibarel|Kricketot|Kricketune|Shinx|Luxio|Luxray|Budew|Roserade|Cranidos|Rampardos|Shieldon|Bastiodon|Burmy|Wormadam|Mothim|Combee|Vespiquen|Pachirisu|Buizel|Floatzel|Cherubi|Cherrim|Shellos|Gastrodon|Ambipom|Drifloon|Drifblim|Buneary|Lopunny|Mismagius|Honchkrow|Glameow|Purugly|Chingling|Stunky|Skuntank|Bronzor|Bronzong|Bonsly|Mime Jr.|Happiny|Chatot|Spiritomb|Gible|Gabite|Garchomp|Munchlax|Riolu|Lucario|Hippopotas|Hippowdon|Skorupi|Drapion|Croagunk|Toxicroak|Carnivine|Finneon|Lumineon|Mantyke|Snover|Abomasnow|Weavile|Magnezone|Lickilicky|Rhyperior|Tangrowth|Electivire|Magmortar|Togekiss|Yanmega|Leafeon|Glaceon|Gliscor|Mamoswine|Porygon-Z|Gallade|Probopass|Dusknoir|Froslass|Rotom|Uxie|Mesprit|Azelf|Dialga|Palkia|Heatran|Regigigas|Giratina|Cresselia|Phione|Manaphy|Darkrai|Shaymin|Arceus|Victini|Snivy|Servine|Serperior|Tepig|Pignite|Emboar|Oshawott|Dewott|Samurott|Patrat|Watchog|Lillipup|Herdier|Stoutland|Purrloin|Liepard|Pansage|Simisage|Pansear|Simisear|Panpour|Simipour|Munna|Musharna|Pidove|Tranquill|Unfezant|Blitzle|Zebstrika|Roggenrola|Boldore|Gigalith|Woobat|Swoobat|Drilbur|Excadrill|Audino|Timburr|Gurdurr|Conkeldurr|Tympole|Palpitoad|Seismitoad|Throh|Sawk|Sewaddle|Swadloon|Leavanny|Venipede|Whirlipede|Scolipede|Cottonee|Whimsicott|Petilil|Lilligant|Basculin|Sandile|Krokorok|Krookodile|Darumaka|Darmanitan|Maractus|Dwebble|Crustle|Scraggy|Scrafty|Sigilyph|Yamask|Cofagrigus|Tirtouga|Carracosta|Archen|Archeops|Trubbish|Garbodor|Zorua|Zoroark|Minccino|Cinccino|Gothita|Gothorita|Gothitelle|Solosis|Duosion|Reuniclus|Ducklett|Swanna|Vanillite|Vanillish|Vanilluxe|Deerling|Sawsbuck|Emolga|Karrablast|Escavalier|Foongus|Amoonguss|Frillish|Jellicent|Alomomola|Joltik|Galvantula|Ferroseed|Ferrothorn|Klink|Klang|Klinklang|Tynamo|Eelektrik|Eelektross|Elgyem|Beheeyem|Litwick|Lampent|Chandelure|Axew|Fraxure|Haxorus|Cubchoo|Beartic|Cryogonal|Shelmet|Accelgor|Stunfisk|Mienfoo|Mienshao|Druddigon|Golett|Golurk|Pawniard|Bisharp|Bouffalant|Rufflet|Braviary|Vullaby|Mandibuzz|Heatmor|Durant|Deino|Zweilous|Hydreigon|Larvesta|Volcarona|Cobalion|Terrakion|Virizion|Tornadus|Thundurus|Reshiram|Zekrom|Landorus|Kyurem|Keldeo|Meloetta|Genesect|Chespin|Quilladin|Chesnaught|Fennekin|Braixen|Delphox|Froakie|Frogadier|Greninja|Bunnelby|Diggersby|Fletchling|Fletchinder|Talonflame|Scatterbug|Spewpa|Vivillon|Litleo|Pyroar|Flabébé|Floette|Florges|Skiddo|Gogoat|Pancham|Pangoro|Furfrou|Espurr|Meowstic|Honedge|Doublade|Aegislash|Spritzee|Aromatisse|Swirlix|Slurpuff|Inkay|Malamar|Binacle|Barbaracle|Skrelp|Dragalge|Clauncher|Clawitzer|Helioptile|Heliolisk|Tyrunt|Tyrantrum|Amaura|Aurorus|Sylveon|Hawlucha|Dedenne|Carbink|Goomy|Sliggoo|Goodra|Klefki|Phantump|Trevenant|Pumpkaboo|Gourgeist|Bergmite|Avalugg|Noibat|Noivern|Xerneas|Yveltal|Zygarde|Diancie|Hoopa|Volcanion|Rowlet|Dartrix|Decidueye|Litten|Torracat|Incineroar|Popplio|Brionne|Primarina|Pikipek|Trumbeak|Toucannon|Yungoos|Gumshoos|Grubbin|Charjabug|Vikavolt|Crabrawler|Crabominable|Oricorio|Cutiefly|Ribombee|Rockruff|Lycanroc|Wishiwashi|Mareanie|Toxapex|Mudbray|Mudsdale|Dewpider|Araquanid|Fomantis|Lurantis|Morelull|Shiinotic|Salandit|Salazzle|Stufful|Bewear|Bounsweet|Steenee|Tsareena|Comfey|Oranguru|Passimian|Wimpod|Golisopod|Sandygast|Palossand|Pyukumuku|Type: Null|Silvally|Minior|Komala|Turtonator|Togedemaru|Mimikyu|Bruxish|Drampa|Dhelmise|Jangmo-o|Hakamo-o|Kommo-o|Tapu Koko|Tapu Lele|Tapu Bulu|Tapu Fini|Cosmog|Cosmoem|Solgaleo|Lunala|Nihilego|Buzzwole|Pheromosa|Xurkitree|Celesteela|Kartana|Guzzlord|Necrozma|Magearna|Marshadow|Poipole|Naganadel|Stakataka|Blacephalon|Zeraora|Meltan|Melmetal|Grookey|Thwackey|Rillaboom|Scorbunny|Raboot|Cinderace|Sobble|Drizzile|Inteleon|Skwovet|Greedent|Rookidee|Corvisquire|Corviknight|Blipbug|Dottler|Orbeetle|Nickit|Thievul|Gossifleur|Eldegoss|Wooloo|Dubwool|Chewtle|Drednaw|Yamper|Boltund|Rolycoly|Carkol|Coalossal|Applin|Flapple|Appletun|Silicobra|Sandaconda|Cramorant|Arrokuda|Barraskewda|Toxel|Toxtricity|Sizzlipede|Centiskorch|Clobbopus|Grapploct|Sinistea|Polteageist|Hatenna|Hattrem|Hatterene|Impidimp|Morgrem|Grimmsnarl|Obstagoon|Perrserker|Cursola|Sirfetch’d|Mr. Rime|Runerigus|Milcery|Alcremie|Falinks|Pincurchin|Snom|Frosmoth|Stonjourner|Eiscue|Indeedee|Morpeko|Cufant|Copperajah|Dracozolt|Arctozolt|Dracovish|Arctovish|Duraludon|Dreepy|Drakloak|Dragapult|Zacian|Zamazenta|Eternatus|Kubfu|Urshifu|Zarude|Regieleki|Regidrago|Glastrier|Spectrier|Calyrex|Wyrdeer|Kleavor|Ursaluna|Basculegion|Sneasler|Overqwil|Enamorus|Sprigatito|Floragato|Meowscarada|Fuecoco|Crocalor|Skeledirge|Quaxly|Quaxwell|Quaquaval|Lechonk|Oinkologne|Tarountula|Spidops|Nymble|Lokix|Pawmi|Pawmo|Pawmot|Tandemaus|Maushold|Fidough|Dachsbun|Smoliv|Dolliv|Arboliva|Squawkabilly|Nacli|Naclstack|Garganacl|Charcadet|Armarouge|Ceruledge|Tadbulb|Bellibolt|Wattrel|Kilowattrel|Maschiff|Mabosstiff|Shroodle|Grafaiai|Bramblin|Brambleghast|Toedscool|Toedscruel|Klawf|Capsakid|Scovillain|Rellor|Rabsca|Flittle|Espathra|Tinkatink|Tinkatuff|Tinkaton|Wiglett|Wugtrio|Bombirdier|Finizen|Palafin|Varoom|Revavroom|Cyclizar|Orthworm|Glimmet|Glimmora|Greavard|Houndstone|Flamigo|Cetoddle|Cetitan|Veluza|Dondozo|Tatsugiri|Annihilape|Clodsire|Farigiraf|Dudunsparce|Kingambit|Great Tusk|Scream Tail|Brute Bonnet|Flutter Mane|Slither Wing|Sandy Shocks|Iron Treads|Iron Bundle|Iron Hands|Iron Jugulis|Iron Moth|Iron Thorns|Frigibax|Arctibax|Baxcalibur|Gimmighoul|Gholdengo|Wo-Chien|Chien-Pao|Ting-Lu|Chi-Yu|Roaring Moon|Iron Valiant|Koraidon|Miraidon|Walking Wake|Iron Leaves|Dipplin|Poltchageist|Sinistcha|Okidogi|Munkidori|Fezandipiti|Ogerpon|Archaludon|Hydrapple|Gouging Fire|Raging Bolt|Iron Boulder|Iron Crown|Terapagos|Pecharunt";
    // ---------------------------------------------------------------------------------------------
    // Pixel sprites from Boundless Black 2: rendered once into <home>\sprites\pixel (national number.png, forms by their
    // PokeAPI sprite name, e.g. 10034.png = Mega Charizard X), then every game's Pokédex uses them – no ROM is read for them again.
    // Pictures: a/0/0/4, front sprite at group*20, colours at group*20+18; species 1-649 group = species, 710-1085 the hack's
    // rule (arm9 0x0209ECA4); its extra forms by the table the game builds in RAM at 0x02204E7C (species . form . file).
    public const string PixelVersion = "1";
    internal const string Bb2FormGroups =
        "3.1.22585|3.2.22605|6.1.22625|6.2.22645|6.3.22665|9.1.22685|9.2.22705|12.1.22725|15.1.22745|18.1.22765|19.1.22785|20.1.22805|" +
        "25.1.22825|25.2.22845|25.3.22865|25.4.22885|25.5.22905|25.6.22925|25.7.22945|25.8.22965|25.9.22985|25.10.23005|25.11.23025|" +
        "25.12.23045|25.13.23065|25.14.23085|25.15.23105|26.1.23125|26.2.23145|26.3.23165|27.1.23185|28.1.23205|36.1.23225|37.1.23245|" +
        "38.1.23265|50.1.23285|51.1.23305|52.1.23325|52.2.23345|52.3.23365|53.1.23385|58.1.23405|59.1.23425|65.1.23445|68.1.23465|" +
        "71.1.23485|74.1.23505|75.1.23525|76.1.23545|77.1.23565|78.1.23585|79.1.23605|80.1.23625|80.2.23645|83.1.23665|88.1.23685|" +
        "89.1.23705|94.1.23725|94.2.23745|99.1.23765|100.1.23785|101.1.23805|103.1.23825|105.1.23845|110.1.23865|115.1.23885|121.1.23905|" +
        "122.1.23925|127.1.23945|128.1.23965|128.2.23985|128.3.24005|130.1.24025|131.1.24045|133.1.24065|142.1.24085|143.1.24105|" +
        "144.1.24125|145.1.24145|146.1.24165|149.1.24185|150.1.24205|150.2.24225|154.1.24245|157.1.24265|160.1.24285|181.1.24305|" +
        "194.1.24325|199.1.24345|208.1.24365|211.1.24385|212.1.24405|214.1.24425|215.1.24445|222.1.24465|227.1.24485|229.1.24505|" +
        "248.1.24525|254.1.24545|257.1.24565|260.1.24585|263.1.24605|264.1.24625|282.1.24645|302.1.24665|303.1.24685|306.1.24705|" +
        "308.1.24725|310.1.24745|319.1.24765|323.1.24785|334.1.24805|354.1.24825|358.1.24845|359.1.24865|359.2.24885|362.1.24905|" +
        "373.1.24925|376.1.24945|380.1.24965|381.1.24985|382.1.25005|383.1.25025|384.1.25045|398.1.25065|428.1.25085|445.1.25105|" +
        "445.2.25125|448.1.25145|448.2.25165|460.1.25185|475.1.25205|478.1.25225|483.1.25245|484.1.25265|485.1.25285|491.1.25305|" +
        "493.17.25325|500.1.25345|503.1.25365|530.1.25385|531.1.25405|545.1.25425|549.1.25445|550.2.25465|554.1.25485|555.2.25505|" +
        "555.3.25525|560.1.25545|562.1.25565|569.1.25585|570.1.25605|571.1.25625|604.1.25645|609.1.25665|618.1.25685|623.1.25705|" +
        "628.1.25725|712.1.25745|712.2.25765|712.3.25785|716.1.25805|716.2.25825|716.3.25845|716.4.25865|717.1.25885|717.2.25905|" +
        "717.3.25925|717.4.25945|717.5.25965|717.6.25985|718.1.26005|718.2.26025|718.3.26045|718.4.26065|723.1.26085|724.1.26105|" +
        "724.2.26125|738.1.26145|742.1.26165|744.1.26185|757.1.26205|761.1.26225|786.1.26245|795.1.26265|802.1.26285|811.1.26305|" +
        "814.1.26325|816.1.26345|828.1.26365|830.1.26385|830.2.26405|842.1.26425|846.1.26445|852.1.26465|856.1.26485|864.1.26505|" +
        "865.1.26525|865.2.26545|868.1.26565|868.2.26585|868.3.26605|873.1.26625|875.1.26645|876.1.26665|877.1.26685|885.1.26705|" +
        "885.2.26725|885.3.26745|885.4.26765|885.5.26785|885.6.26805|885.7.26825|885.8.26845|885.9.26865|885.10.26885|885.11.26905|" +
        "885.12.26925|885.13.26945|885.14.26965|885.15.26985|885.16.27005|885.17.27025|885.18.27045|885.19.27065|889.1.27085|890.1.27105|" +
        "903.1.27125|908.1.27145|912.1.27165|914.1.27185|921.1.27205|922.1.27225|928.1.27245|928.2.27265|928.3.27285|928.4.27305|" +
        "928.5.27325|928.6.27345|928.7.27365|929.1.27385|929.2.27405|929.3.27425|930.1.27445|930.2.27465|930.3.27485|932.1.27505|" +
        "938.1.27525|939.1.27545|941.1.27565|941.2.27585|941.3.27605|941.4.27625|941.5.27645|945.1.27665|946.1.27685|948.1.27705|" +
        "951.1.27725|958.1.27745|962.1.27765|962.2.27785|962.3.27805|967.1.27825|970.1.27845|970.2.27865|970.3.27885|970.4.27905|" +
        "970.5.27925|970.6.27945|970.7.27965|970.8.27985|970.9.28005|970.10.28025|970.11.28045|970.12.28065|970.13.28085|970.14.28105|" +
        "970.15.28125|970.16.28145|970.17.28165|975.1.28185|987.1.28205|990.1.28225|1003.1.28245|1004.1.28265|1005.1.28285|1008.1.28305|" +
        "1008.2.28325|1008.3.28345|1008.4.28365|1008.5.28385|1011.1.28405|1013.1.28425|1030.1.28445|1032.1.28465|1046.1.28485|1048.1.28505|" +
        "1048.2.28525|1051.1.28545|1051.2.28565|1051.3.28585|1054.1.28605|1054.2.28625|1054.3.28645|1065.1.28665|1084.1.28685|1084.2.28705";

    static readonly object PixelLock = new object();
    static bool pixelBusy;
    public static string PixelDir { get { return Path.Combine(Paths.Home, "sprites", "pixel"); } }
    public static bool PixelReady { get { try { return File.ReadAllText(Path.Combine(PixelDir, "done.txt")).Trim() == PixelVersion; } catch { return false; } } }

    // in the background, once: needs a Boundless Black 2 ROM (path from the library)
    public static void PixelStart(string bb2Rom)
    {
        if (bb2Rom == null || !File.Exists(bb2Rom) || PixelReady) return;
        lock (PixelLock) { if (pixelBusy) return; pixelBusy = true; }
        new System.Threading.Thread(() =>
        {
            try { int n = PixelExtract(bb2Rom, PixelDir); Log.Write("pixel sprites: " + n + " pictures from Boundless Black 2"); }
            catch (Exception e) { Log.Write("pixel sprites failed: " + e.Message); }
            finally { lock (PixelLock) pixelBusy = false; }
        }) { IsBackground = true, Priority = System.Threading.ThreadPriority.BelowNormal }.Start();
    }

    public static int PixelExtract(string rom, string dir)
    {
        Dictionary<string, object> d = Extract(rom);
        if (!d.ContainsKey("nat") || !d.ContainsKey("sprite")) throw new InvalidDataException("not Boundless Black 2");
        int[] nat = (int[])d["nat"];
        Dictionary<string, string> sprite = (Dictionary<string, string>)d["sprite"];
        Dictionary<string, object> forms = (Dictionary<string, object>)d["forms"];
        Dictionary<long, int> fg = new Dictionary<long, int>();
        foreach (string row in Bb2FormGroups.Split('|')) { string[] x = row.Split('.'); fg[long.Parse(x[0]) << 16 | long.Parse(x[1])] = int.Parse(x[2]); }
        List<KeyValuePair<string, int>> todo = new List<KeyValuePair<string, int>>();       // file name, picture group
        for (int sp = 1; sp < nat.Length && sp <= 1085; sp++)
        {
            if (sp <= 649) todo.Add(new KeyValuePair<string, int>(sp.ToString(), sp * 20));
            else if (sp >= 710 && nat[sp] > 0) todo.Add(new KeyValuePair<string, int>(nat[sp].ToString(), 15065 + (sp - 710) * 20));
        }
        foreach (KeyValuePair<string, object> kv in forms)
        {
            int[] list = (int[])kv.Value; int g; string key;
            for (int k = 0; k < list.Length; k++)
                if (sprite.TryGetValue(list[k].ToString(), out key) && (key = key.Split('|')[0]) != "" && fg.TryGetValue(long.Parse(kv.Key) << 16 | (long)(k + 1), out g))
                    todo.Add(new KeyValuePair<string, int>(key, g));
        }
        string tmp = dir + ".tmp";
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        Directory.CreateDirectory(tmp);
        int done = 0;
        using (FileStream f = new FileStream(rom, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            List<byte[]> pics = Narc(new NdsFile(f).File("a/0/0/4"));
            foreach (KeyValuePair<string, int> t in todo)
            {
                if (t.Value + 18 >= pics.Count) continue;
                byte[] png = PixelPng(pics[t.Value], pics[t.Value + 18]);
                if (png == null) continue;
                File.WriteAllBytes(Path.Combine(tmp, t.Key + ".png"), png);
                done++;
            }
        }
        File.WriteAllText(Path.Combine(tmp, "done.txt"), PixelVersion);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.Move(tmp, dir);
        return done;
    }

    // a 96x96 Gen 5 front sprite: LZ-packed RGCN, 4 bpp tiles in four cells (64x64, 32x64 right, 64x32 below, 32x32 corner);
    // RLCN colours, colour 0 = see-through
    static byte[] PixelPng(byte[] packed, byte[] pal)
    {
        if (packed.Length < 8 || pal.Length < 0x28 + 32 || Encoding.ASCII.GetString(pal, 0, 4) != "RLCN") return null;
        byte[] pic = Lz.Decompress(packed);
        if (pic.Length < 0x30 + 0x1200 || Encoding.ASCII.GetString(pic, 0, 4) != "RGCN") return null;
        int[] col = new int[16];
        for (int i = 1; i < 16; i++)
        {
            int c = BitConverter.ToUInt16(pal, 0x28 + 2 * i);
            int r = (c & 31) * 255 / 31, g = (c >> 5 & 31) * 255 / 31, b = (c >> 10 & 31) * 255 / 31;
            col[i] = unchecked((int)0xFF000000) | r << 16 | g << 8 | b;
        }
        int[][] cells = { new[] { 0, 0, 8, 8 }, new[] { 64, 0, 4, 8 }, new[] { 0, 64, 8, 4 }, new[] { 64, 64, 4, 4 } };
        using (System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(96, 96, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            int tile = 0;
            foreach (int[] c in cells)
                for (int ty = 0; ty < c[3]; ty++)
                    for (int tx = 0; tx < c[2]; tx++, tile++)
                        for (int py = 0; py < 8; py++)
                            for (int px = 0; px < 8; px++)
                            {
                                int v = pic[0x30 + tile * 32 + py * 4 + px / 2] >> (4 * (px & 1)) & 15;
                                if (v != 0) bmp.SetPixel(c[0] + tx * 8 + px, c[1] + ty * 8 + py, System.Drawing.Color.FromArgb(col[v]));
                            }
            using (MemoryStream ms = new MemoryStream()) { bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png); return ms.ToArray(); }
        }
    }

    // the page asks for these: the names of the pictures there are, and one picture
    public static string PixelList()
    {
        if (!PixelReady) return "[]";
        return new JavaScriptSerializer().Serialize(Directory.GetFiles(PixelDir, "*.png").Select(Path.GetFileNameWithoutExtension).ToArray());
    }
    public static byte[] PixelGet(string key)
    {
        if (string.IsNullOrEmpty(key) || !System.Text.RegularExpressions.Regex.IsMatch(key, "^[0-9a-z-]{1,40}$")) return null;
        string p = Path.Combine(PixelDir, key + ".png");
        return File.Exists(p) ? File.ReadAllBytes(p) : null;
    }


    // ---------------------------------------------------------------------------------------------
    // Sprites for every game's Pokédex, in two sets the user picks from (the page's "Sprites" setting), each kept on disk once
    // fetched so they work offline:
    //   "5"  (<home>\sprites\web): pixel, the Gen 5 style – Black / White animated up to 649, Showdown's animated Gen 5 style past
    //        that and for forms, else the Boundless Black 2 picture (above), else Showdown's still Gen 5 style, else PokeAPI's.
    //   "3d" (<home>\sprites\3d): Showdown's animated 3D ones, else its still 3D picture, else PokeAPI's HOME picture, else set "5".
    // The page always asks the tray (/sprite?n=…&s=…): a saved one is sent right away, a missing one is fetched then. The tray
    // fetches a whole set once in the background – "5" on every start until done, "3d" once it has been asked for.
    public const string SpriteVersion = "1";
    // Showdown's name for 1..1025
    static readonly string[] SdNames = (
        "bulbasaur|ivysaur|venusaur|charmander|charmeleon|charizard|squirtle|wartortle|blastoise|caterpie|metapod|butterfree|weedle|kakuna|" +
        "beedrill|pidgey|pidgeotto|pidgeot|rattata|raticate|spearow|fearow|ekans|arbok|pikachu|raichu|sandshrew|sandslash|nidoranf|nidorina|" +
        "nidoqueen|nidoranm|nidorino|nidoking|clefairy|clefable|vulpix|ninetales|jigglypuff|wigglytuff|zubat|golbat|oddish|gloom|vileplume|" +
        "paras|parasect|venonat|venomoth|diglett|dugtrio|meowth|persian|psyduck|golduck|mankey|primeape|growlithe|arcanine|poliwag|" +
        "poliwhirl|poliwrath|abra|kadabra|alakazam|machop|machoke|machamp|bellsprout|weepinbell|victreebel|tentacool|tentacruel|geodude|" +
        "graveler|golem|ponyta|rapidash|slowpoke|slowbro|magnemite|magneton|farfetchd|doduo|dodrio|seel|dewgong|grimer|muk|shellder|" +
        "cloyster|gastly|haunter|gengar|onix|drowzee|hypno|krabby|kingler|voltorb|electrode|exeggcute|exeggutor|cubone|marowak|hitmonlee|" +
        "hitmonchan|lickitung|koffing|weezing|rhyhorn|rhydon|chansey|tangela|kangaskhan|horsea|seadra|goldeen|seaking|staryu|starmie|mrmime|" +
        "scyther|jynx|electabuzz|magmar|pinsir|tauros|magikarp|gyarados|lapras|ditto|eevee|vaporeon|jolteon|flareon|porygon|omanyte|omastar|" +
        "kabuto|kabutops|aerodactyl|snorlax|articuno|zapdos|moltres|dratini|dragonair|dragonite|mewtwo|mew|chikorita|bayleef|meganium|" +
        "cyndaquil|quilava|typhlosion|totodile|croconaw|feraligatr|sentret|furret|hoothoot|noctowl|ledyba|ledian|spinarak|ariados|crobat|" +
        "chinchou|lanturn|pichu|cleffa|igglybuff|togepi|togetic|natu|xatu|mareep|flaaffy|ampharos|bellossom|marill|azumarill|sudowoodo|" +
        "politoed|hoppip|skiploom|jumpluff|aipom|sunkern|sunflora|yanma|wooper|quagsire|espeon|umbreon|murkrow|slowking|misdreavus|unown|" +
        "wobbuffet|girafarig|pineco|forretress|dunsparce|gligar|steelix|snubbull|granbull|qwilfish|scizor|shuckle|heracross|sneasel|" +
        "teddiursa|ursaring|slugma|magcargo|swinub|piloswine|corsola|remoraid|octillery|delibird|mantine|skarmory|houndour|houndoom|kingdra|" +
        "phanpy|donphan|porygon2|stantler|smeargle|tyrogue|hitmontop|smoochum|elekid|magby|miltank|blissey|raikou|entei|suicune|larvitar|" +
        "pupitar|tyranitar|lugia|hooh|celebi|treecko|grovyle|sceptile|torchic|combusken|blaziken|mudkip|marshtomp|swampert|poochyena|" +
        "mightyena|zigzagoon|linoone|wurmple|silcoon|beautifly|cascoon|dustox|lotad|lombre|ludicolo|seedot|nuzleaf|shiftry|taillow|swellow|" +
        "wingull|pelipper|ralts|kirlia|gardevoir|surskit|masquerain|shroomish|breloom|slakoth|vigoroth|slaking|nincada|ninjask|shedinja|" +
        "whismur|loudred|exploud|makuhita|hariyama|azurill|nosepass|skitty|delcatty|sableye|mawile|aron|lairon|aggron|meditite|medicham|" +
        "electrike|manectric|plusle|minun|volbeat|illumise|roselia|gulpin|swalot|carvanha|sharpedo|wailmer|wailord|numel|camerupt|torkoal|" +
        "spoink|grumpig|spinda|trapinch|vibrava|flygon|cacnea|cacturne|swablu|altaria|zangoose|seviper|lunatone|solrock|barboach|whiscash|" +
        "corphish|crawdaunt|baltoy|claydol|lileep|cradily|anorith|armaldo|feebas|milotic|castform|kecleon|shuppet|banette|duskull|dusclops|" +
        "tropius|chimecho|absol|wynaut|snorunt|glalie|spheal|sealeo|walrein|clamperl|huntail|gorebyss|relicanth|luvdisc|bagon|shelgon|" +
        "salamence|beldum|metang|metagross|regirock|regice|registeel|latias|latios|kyogre|groudon|rayquaza|jirachi|deoxys|turtwig|grotle|" +
        "torterra|chimchar|monferno|infernape|piplup|prinplup|empoleon|starly|staravia|staraptor|bidoof|bibarel|kricketot|kricketune|shinx|" +
        "luxio|luxray|budew|roserade|cranidos|rampardos|shieldon|bastiodon|burmy|wormadam|mothim|combee|vespiquen|pachirisu|buizel|floatzel|" +
        "cherubi|cherrim|shellos|gastrodon|ambipom|drifloon|drifblim|buneary|lopunny|mismagius|honchkrow|glameow|purugly|chingling|stunky|" +
        "skuntank|bronzor|bronzong|bonsly|mimejr|happiny|chatot|spiritomb|gible|gabite|garchomp|munchlax|riolu|lucario|hippopotas|hippowdon|" +
        "skorupi|drapion|croagunk|toxicroak|carnivine|finneon|lumineon|mantyke|snover|abomasnow|weavile|magnezone|lickilicky|rhyperior|" +
        "tangrowth|electivire|magmortar|togekiss|yanmega|leafeon|glaceon|gliscor|mamoswine|porygonz|gallade|probopass|dusknoir|froslass|" +
        "rotom|uxie|mesprit|azelf|dialga|palkia|heatran|regigigas|giratina|cresselia|phione|manaphy|darkrai|shaymin|arceus|victini|snivy|" +
        "servine|serperior|tepig|pignite|emboar|oshawott|dewott|samurott|patrat|watchog|lillipup|herdier|stoutland|purrloin|liepard|pansage|" +
        "simisage|pansear|simisear|panpour|simipour|munna|musharna|pidove|tranquill|unfezant|blitzle|zebstrika|roggenrola|boldore|gigalith|" +
        "woobat|swoobat|drilbur|excadrill|audino|timburr|gurdurr|conkeldurr|tympole|palpitoad|seismitoad|throh|sawk|sewaddle|swadloon|" +
        "leavanny|venipede|whirlipede|scolipede|cottonee|whimsicott|petilil|lilligant|basculin|sandile|krokorok|krookodile|darumaka|" +
        "darmanitan|maractus|dwebble|crustle|scraggy|scrafty|sigilyph|yamask|cofagrigus|tirtouga|carracosta|archen|archeops|trubbish|" +
        "garbodor|zorua|zoroark|minccino|cinccino|gothita|gothorita|gothitelle|solosis|duosion|reuniclus|ducklett|swanna|vanillite|" +
        "vanillish|vanilluxe|deerling|sawsbuck|emolga|karrablast|escavalier|foongus|amoonguss|frillish|jellicent|alomomola|joltik|" +
        "galvantula|ferroseed|ferrothorn|klink|klang|klinklang|tynamo|eelektrik|eelektross|elgyem|beheeyem|litwick|lampent|chandelure|axew|" +
        "fraxure|haxorus|cubchoo|beartic|cryogonal|shelmet|accelgor|stunfisk|mienfoo|mienshao|druddigon|golett|golurk|pawniard|bisharp|" +
        "bouffalant|rufflet|braviary|vullaby|mandibuzz|heatmor|durant|deino|zweilous|hydreigon|larvesta|volcarona|cobalion|terrakion|" +
        "virizion|tornadus|thundurus|reshiram|zekrom|landorus|kyurem|keldeo|meloetta|genesect|chespin|quilladin|chesnaught|fennekin|braixen|" +
        "delphox|froakie|frogadier|greninja|bunnelby|diggersby|fletchling|fletchinder|talonflame|scatterbug|spewpa|vivillon|litleo|pyroar|" +
        "flabebe|floette|florges|skiddo|gogoat|pancham|pangoro|furfrou|espurr|meowstic|honedge|doublade|aegislash|spritzee|aromatisse|" +
        "swirlix|slurpuff|inkay|malamar|binacle|barbaracle|skrelp|dragalge|clauncher|clawitzer|helioptile|heliolisk|tyrunt|tyrantrum|amaura|" +
        "aurorus|sylveon|hawlucha|dedenne|carbink|goomy|sliggoo|goodra|klefki|phantump|trevenant|pumpkaboo|gourgeist|bergmite|avalugg|" +
        "noibat|noivern|xerneas|yveltal|zygarde|diancie|hoopa|volcanion|rowlet|dartrix|decidueye|litten|torracat|incineroar|popplio|brionne|" +
        "primarina|pikipek|trumbeak|toucannon|yungoos|gumshoos|grubbin|charjabug|vikavolt|crabrawler|crabominable|oricorio|cutiefly|" +
        "ribombee|rockruff|lycanroc|wishiwashi|mareanie|toxapex|mudbray|mudsdale|dewpider|araquanid|fomantis|lurantis|morelull|shiinotic|" +
        "salandit|salazzle|stufful|bewear|bounsweet|steenee|tsareena|comfey|oranguru|passimian|wimpod|golisopod|sandygast|palossand|" +
        "pyukumuku|typenull|silvally|minior|komala|turtonator|togedemaru|mimikyu|bruxish|drampa|dhelmise|jangmoo|hakamoo|kommoo|tapukoko|" +
        "tapulele|tapubulu|tapufini|cosmog|cosmoem|solgaleo|lunala|nihilego|buzzwole|pheromosa|xurkitree|celesteela|kartana|guzzlord|" +
        "necrozma|magearna|marshadow|poipole|naganadel|stakataka|blacephalon|zeraora|meltan|melmetal|grookey|thwackey|rillaboom|scorbunny|" +
        "raboot|cinderace|sobble|drizzile|inteleon|skwovet|greedent|rookidee|corvisquire|corviknight|blipbug|dottler|orbeetle|nickit|" +
        "thievul|gossifleur|eldegoss|wooloo|dubwool|chewtle|drednaw|yamper|boltund|rolycoly|carkol|coalossal|applin|flapple|appletun|" +
        "silicobra|sandaconda|cramorant|arrokuda|barraskewda|toxel|toxtricity|sizzlipede|centiskorch|clobbopus|grapploct|sinistea|" +
        "polteageist|hatenna|hattrem|hatterene|impidimp|morgrem|grimmsnarl|obstagoon|perrserker|cursola|sirfetchd|mrrime|runerigus|milcery|" +
        "alcremie|falinks|pincurchin|snom|frosmoth|stonjourner|eiscue|indeedee|morpeko|cufant|copperajah|dracozolt|arctozolt|dracovish|" +
        "arctovish|duraludon|dreepy|drakloak|dragapult|zacian|zamazenta|eternatus|kubfu|urshifu|zarude|regieleki|regidrago|glastrier|" +
        "spectrier|calyrex|wyrdeer|kleavor|ursaluna|basculegion|sneasler|overqwil|enamorus|sprigatito|floragato|meowscarada|fuecoco|" +
        "crocalor|skeledirge|quaxly|quaxwell|quaquaval|lechonk|oinkologne|tarountula|spidops|nymble|lokix|pawmi|pawmo|pawmot|tandemaus|" +
        "maushold|fidough|dachsbun|smoliv|dolliv|arboliva|squawkabilly|nacli|naclstack|garganacl|charcadet|armarouge|ceruledge|tadbulb|" +
        "bellibolt|wattrel|kilowattrel|maschiff|mabosstiff|shroodle|grafaiai|bramblin|brambleghast|toedscool|toedscruel|klawf|capsakid|" +
        "scovillain|rellor|rabsca|flittle|espathra|tinkatink|tinkatuff|tinkaton|wiglett|wugtrio|bombirdier|finizen|palafin|varoom|revavroom|" +
        "cyclizar|orthworm|glimmet|glimmora|greavard|houndstone|flamigo|cetoddle|cetitan|veluza|dondozo|tatsugiri|annihilape|clodsire|" +
        "farigiraf|dudunsparce|kingambit|greattusk|screamtail|brutebonnet|fluttermane|slitherwing|sandyshocks|irontreads|ironbundle|" +
        "ironhands|ironjugulis|ironmoth|ironthorns|frigibax|arctibax|baxcalibur|gimmighoul|gholdengo|wochien|chienpao|tinglu|chiyu|" +
        "roaringmoon|ironvaliant|koraidon|miraidon|walkingwake|ironleaves|dipplin|poltchageist|sinistcha|okidogi|munkidori|fezandipiti|" +
        "ogerpon|archaludon|hydrapple|gougingfire|ragingbolt|ironboulder|ironcrown|terapagos|pecharunt").Split('|');
    // past 649: the ones Showdown has an animated Gen 5 style sprite for
    static readonly HashSet<int> SdAnim = new HashSet<int>(new[] {
        651,652,653,654,656,658,661,662,663,664,665,666,667,668,669,670,671,672,674,675,679,681,682,684,685,686,687,688,691,692,693,694,
        696,697,698,700,702,703,704,705,706,707,708,709,712,713,714,715,716,717,718,719,720,721,722,725,727,728,729,730,731,732,733,734,
        735,736,737,738,739,740,742,743,744,745,746,748,749,750,751,752,753,754,755,756,759,760,761,762,764,767,769,770,771,772,773,774,
        775,776,777,778,779,780,781,782,783,784,785,786,787,789,790,791,792,793,794,795,796,797,798,800,801,802,804,805,806,807,808,809,
        810,811,813,814,816,817,818,821,822,823,830,831,832,833,834,835,837,839,840,843,844,845,846,847,848,849,852,856,858,859,861,862,
        863,864,866,867,868,869,870,871,872,873,874,875,876,877,878,880,882,883,884,885,886,887,888,889,890,895,896,898,899,901,902,904,
        924,925,932,938,969,978,980,984,987,992,994,995,996,997,999,1000,1001,1002,1003,1004,1006,1008,1019,1020,1024 });
    public static string SpriteDir(string style) { return Path.Combine(Paths.Home, "sprites", style == "3d" ? "3d" : "web"); }
    static string SpriteMissingFile { get { return Path.Combine(Paths.Home, "sprites", "missing.txt"); } }
    static HashSet<string> spriteMissing;                                    // addresses that answered "not found" (kept in missing.txt)
    static readonly object SpriteLock = new object();
    static readonly HashSet<string> spriteBusy = new HashSet<string>(), spriteDone = new HashSet<string>();

    // key: a national number, or a form's PokeAPI name from Bb2Forms (e.g. 10034) → (animated sources, still sources)
    static void SpriteSources(string key, string style, List<string> anim, List<string> still)
    {
        const string api = "https://raw.githubusercontent.com/PokeAPI/sprites/master/sprites/pokemon/", sd = "https://play.pokemonshowdown.com/sprites/";
        string[] form = Bb2Forms.Split('|').Select(r => r.Split(':')).FirstOrDefault(x => x[1] == key);
        string name = null, gen5 = "";                                       // Showdown's name; a / s: its Gen 5 style sprite is there
        int n;
        if (form != null) { name = form[3] != "" ? form[3] : null; gen5 = form[4]; }
        else if (int.TryParse(key, out n) && n >= 1 && n <= SdNames.Length) { name = SdNames[n - 1]; gen5 = n <= 649 ? "bw" : SdAnim.Contains(n) ? "a" : "s"; }
        else return;
        if (style == "3d")
        {
            if (name != null) { anim.Add(sd + "ani/" + name + ".gif"); still.Add(sd + "dex/" + name + ".png"); }
            still.Add(api + "other/home/" + key + ".png");
            return;
        }
        if (gen5 == "bw") anim.Add(api + "versions/generation-v/black-white/animated/" + key + ".gif");
        else if (gen5 == "a") anim.Add(sd + "gen5ani/" + name + ".gif");
        if (gen5 != "") still.Add(sd + "gen5/" + name + ".png");
        still.Add(api + key + ".png");
    }

    // fetch one address into file; false = not there (remembered) or no connection
    static bool SpriteFetch(string url, string file)
    {
        lock (SpriteLock)
        {
            if (spriteMissing == null)
                try { spriteMissing = new HashSet<string>(File.ReadAllLines(SpriteMissingFile)); } catch { spriteMissing = new HashSet<string>(); }
            if (spriteMissing.Contains(url)) return false;
        }
        try
        {
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;          // TLS 1.2
            HttpWebRequest r = (HttpWebRequest)WebRequest.Create(url);
            r.UserAgent = "Weshonator3000"; r.Timeout = 10000; r.ReadWriteTimeout = 10000;
            byte[] data;
            using (WebResponse resp = r.GetResponse())
            using (Stream s = resp.GetResponseStream())
            using (MemoryStream ms = new MemoryStream()) { s.CopyTo(ms); data = ms.ToArray(); }
            if (data.Length < 8 || !(data[0] == 'G' && data[1] == 'I' || data[1] == 'P' && data[2] == 'N')) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(tmp, data);
            try { File.Move(tmp, file); } catch { File.Delete(tmp); }              // fetched twice at once: keep the first
            return true;
        }
        catch (WebException e)
        {
            HttpWebResponse hr = e.Response as HttpWebResponse;
            if (hr != null && hr.StatusCode == HttpStatusCode.NotFound)
                lock (SpriteLock) { if (spriteMissing.Add(url)) try { File.AppendAllText(SpriteMissingFile, url + "\r\n"); } catch { } }
            return false;
        }
        catch { return false; }
    }

    // the picture for key in a set (gif or png), fetching what's missing when online; null = none
    public static byte[] SpriteGet(string key, string style = "5", bool online = true)
    {
        if (string.IsNullOrEmpty(key) || !System.Text.RegularExpressions.Regex.IsMatch(key, "^[0-9a-z-]{1,40}$")) return null;
        style = style == "3d" ? "3d" : "5";
        string dir = SpriteDir(style), gif = Path.Combine(dir, key + ".gif"), png = Path.Combine(dir, key + ".png"), pixel = Path.Combine(PixelDir, key + ".png");
        if (File.Exists(gif)) return File.ReadAllBytes(gif);
        List<string> anim = new List<string>(), still = new List<string>();
        SpriteSources(key, style, anim, still);
        if (online) foreach (string u in anim) if (SpriteFetch(u, gif)) return File.ReadAllBytes(gif);
        if (style == "5" && File.Exists(pixel)) return File.ReadAllBytes(pixel);
        if (File.Exists(png)) return File.ReadAllBytes(png);
        if (online) foreach (string u in still) if (SpriteFetch(u, png)) return File.ReadAllBytes(png);
        return style == "3d" ? SpriteGet(key, "5", online) : null;               // no 3D picture: the Gen 5 style one
    }

    // a whole set, once, in the background (again on the next start if the connection dropped). On tray start: "5", and "3d"
    // if it was asked for before (its folder is there); the page's first 3D sprite starts "3d".
    public static void SpriteStart(string style = "5")
    {
        style = style == "3d" ? "3d" : "5";
        lock (SpriteLock) { if (spriteBusy.Contains(style) || spriteDone.Contains(style)) return; }
        string dir = SpriteDir(style);
        try { if (File.ReadAllText(Path.Combine(dir, "done.txt")).Trim() == SpriteVersion) { lock (SpriteLock) spriteDone.Add(style); return; } } catch { }
        lock (SpriteLock) { if (!spriteBusy.Add(style)) return; }
        new Thread(() =>
        {
            try
            {
                Directory.CreateDirectory(dir);
                List<string> keys = Enumerable.Range(1, SdNames.Length).Select(i => i.ToString()).ToList();
                keys.AddRange(Bb2Forms.Split('|').Select(r => r.Split(':')[1]).Where(k => k != "").Distinct());
                int got = 0, left = 0;
                foreach (string k in keys)
                {
                    if (SpriteGet(k, style) != null) got++;
                    else
                    {
                        List<string> a = new List<string>(), s = new List<string>();
                        SpriteSources(k, style, a, s);
                        lock (SpriteLock) if (a.Concat(s).Any(u => !spriteMissing.Contains(u))) left++;   // not a "not found": no connection
                    }
                    if (left > 20) break;                                               // offline: try again next start
                    Thread.Sleep(30);
                }
                if (left == 0) { File.WriteAllText(Path.Combine(dir, "done.txt"), SpriteVersion); lock (SpriteLock) spriteDone.Add(style); }
                Log.Write("sprites (" + (style == "3d" ? "3D" : "Gen 5 style") + "): " + got + " of " + keys.Count + " saved" + (left > 0 ? ", the rest next time (no connection)" : ""));
            }
            catch (Exception e) { Log.Write("sprites failed: " + e.Message); }
            finally { lock (SpriteLock) spriteBusy.Remove(style); }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start();
    }

    // Boundless Black 2 forms (personal index : PokeAPI sprite file : label : Showdown name : a = animated / s = still Gen 5 style sprite there), matched to PokeAPI by stats / types / abilities.
    // Its extra +100 forms that look like Gigantamax get the Gigantamax sprite.
    const string Bb2Forms =
        "685:10001:Attack:deoxys-attack:a|686:10002:Defense:deoxys-defense:a|687:10003:Speed:deoxys-speed:a|688:10004:Sandy:wormadam-sandy:a|" +
        "689:10005:Trash:wormadam-trash:a|690:10006:Sky:shaymin-sky:a|691:10007:Origin:giratina-origin:a|692:10008:Heat:rotom-heat:a|" +
        "693:10009:Wash:rotom-wash:a|694:10010:Frost:rotom-frost:a|695:10011:Fan:rotom-fan:a|696:10012:Mow:rotom-mow:a|" +
        "697:10013:Sunny:castform-sunny:a|698:10014:Rainy:castform-rainy:a|699:10015:Snowy:castform-snowy:a|702:10018:Pirouette:meloetta-pirouette:a|" +
        "703:10023:White:kyurem-white:a|704:10022:Black:kyurem-black:a|705:10024:Resolute:keldeo-resolute:a|706:10019:Therian:tornadus-therian:a|" +
        "707:10020:Therian:thundurus-therian:a|708:10021:Therian:landorus-therian:a|1222:10033:Mega:venusaur-mega:s|" +
        "1223:10195:Gigantamax:venusaur-gmax:s|1224:10034:Mega X:charizard-megax:a|1225:10035:Mega Y:charizard-megay:s|" +
        "1226:10196:Gigantamax:charizard-gmax:s|1227:10036:Mega:blastoise-mega:s|1228:10197:Gigantamax:blastoise-gmax:s|" +
        "1229:10198:Gigantamax:butterfree-gmax:s|1230:10090:Mega:beedrill-mega:a|1231:10073:Mega:pidgeot-mega:s|1232:10091:Alolan:rattata-alola:a|" +
        "1233:10092:Alolan:raticate-alola:a|1234:10158:Partner:pikachu-starter:a|1235:10080:Rock Star:pikachu-rockstar:s|" +
        "1236:10081:Belle:pikachu-belle:s|1237:10082:Pop Star:pikachu-popstar:s|1238:10083:PhD:pikachu-phd:s|1239:10084:Libre:pikachu-libre:s|" +
        "1240:10094:Original Cap:pikachu-original:a|1241:10095:Hoenn Cap:pikachu-hoenn:a|1242:10096:Sinnoh Cap:pikachu-sinnoh:a|" +
        "1243:10097:Unova Cap:pikachu-unova:a|1244:10098:Kalos Cap:pikachu-kalos:a|1245:10099:Alolan Cap:pikachu-alola:a|" +
        "1246:10148:Partner Cap:pikachu-partner:a|1247:10160:World Cap:pikachu-world:a|1248:10199:Gigantamax:pikachu-gmax:s|" +
        "1249:10100:Alolan:raichu-alola:a|1250:10304:Mega X:raichu-megax:|1251:10305:Mega Y:raichu-megay:|1252:10101:Alolan:sandshrew-alola:a|" +
        "1253:10102:Alolan:sandslash-alola:a|1254:10278:Mega:clefable-mega:s|1255:10103:Alolan:vulpix-alola:a|1256:10104:Alolan:ninetales-alola:a|" +
        "1257:10105:Alolan:diglett-alola:a|1258:10106:Alolan:dugtrio-alola:a|1259:10107:Alolan:meowth-alola:a|1260:10161:Galarian:meowth-galar:a|" +
        "1261:10200:Gigantamax:meowth-gmax:a|1262:10108:Alolan:persian-alola:a|1263:10229:Hisuian:growlithe-hisui:s|" +
        "1264:10230:Hisuian:arcanine-hisui:s|1265:10037:Mega:alakazam-mega:a|1266:10201:Gigantamax:machamp-gmax:s|1267:10279:Mega:victreebel-mega:s|" +
        "1268:10109:Alolan:geodude-alola:a|1269:10110:Alolan:graveler-alola:a|1270:10111:Alolan:golem-alola:a|1271:10162:Galarian:ponyta-galar:a|" +
        "1272:10163:Galarian:rapidash-galar:s|1273:10164:Galarian:slowpoke-galar:a|1274:10165:Galarian:slowbro-galar:a|1275:10071:Mega:slowbro-mega:s|" +
        "1276:10166:Galarian:farfetchd-galar:a|1277:10112:Alolan:grimer-alola:a|1278:10113:Alolan:muk-alola:a|1279:10038:Mega:gengar-mega:s|" +
        "1280:10202:Gigantamax:gengar-gmax:s|1281:10203:Gigantamax:kingler-gmax:s|1282:10231:Hisuian:voltorb-hisui:a|" +
        "1283:10232:Hisuian:electrode-hisui:s|1284:10114:Alolan:exeggutor-alola:a|1285:10115:Alolan:marowak-alola:a|" +
        "1286:10167:Galarian:weezing-galar:a|1287:10039:Mega:kangaskhan-mega:s|1288:10280:Mega:starmie-mega:s|1289:10168:Galarian:mrmime-galar:s|" +
        "1290:10040:Mega:pinsir-mega:s|1291:10250:Paldean Combat:tauros-paldeacombat:s|1292:10251:Paldean Blaze:tauros-paldeablaze:s|" +
        "1293:10252:Paldean Aqua:tauros-paldeaaqua:s|1294:10041:Mega:gyarados-mega:s|1295:10204:Gigantamax:lapras-gmax:s|" +
        "1296:10205:Gigantamax:eevee-gmax:a|1297:10042:Mega:aerodactyl-mega:s|1298:10206:Gigantamax:snorlax-gmax:s|" +
        "1299:10169:Galarian:articuno-galar:a|1300:10170:Galarian:zapdos-galar:a|1301:10171:Galarian:moltres-galar:s|1302:10281:Mega:dragonite-mega:s|" +
        "1303:10043:Mega X:mewtwo-megax:a|1304:10044:Mega Y:mewtwo-megay:a|1305:10282:Mega:meganium-mega:s|1306:10233:Hisuian:typhlosion-hisui:s|" +
        "1307:10283:Mega:feraligatr-mega:s|1308:10045:Mega:ampharos-mega:a|1309:10253:Paldean:wooper-paldea:a|1310:10172:Galarian:slowking-galar:a|" +
        "1311:10072:Mega:steelix-mega:a|1312:10234:Hisuian:qwilfish-hisui:s|1313:10046:Mega:scizor-mega:a|1314:10047:Mega:heracross-mega:s|" +
        "1315:10235:Hisuian:sneasel-hisui:s|1316:10173:Galarian:corsola-galar:a|1317:10284:Mega:skarmory-mega:s|1318:10048:Mega:houndoom-mega:s|" +
        "1319:10049:Mega:tyranitar-mega:a|1320:10065:Mega:sceptile-mega:s|1321:10050:Mega:blaziken-mega:a|1322:10064:Mega:swampert-mega:s|" +
        "1323:10174:Galarian:zigzagoon-galar:a|1324:10175:Galarian:linoone-galar:a|1325:10051:Mega:gardevoir-mega:a|1326:10066:Mega:sableye-mega:s|" +
        "1327:10052:Mega:mawile-mega:a|1328:10053:Mega:aggron-mega:s|1329:10054:Mega:medicham-mega:a|1330:10055:Mega:manectric-mega:a|" +
        "1331:10070:Mega:sharpedo-mega:s|1332:10087:Mega:camerupt-mega:s|1333:10067:Mega:altaria-mega:s|1334:10056:Mega:banette-mega:a|" +
        "1335:10306:Mega:chimecho-mega:s|1336:10057:Mega:absol-mega:a|1337:10307:Mega Z:absol-megaz:s|1338:10074:Mega:glalie-mega:a|" +
        "1339:10089:Mega:salamence-mega:a|1340:10076:Mega:metagross-mega:s|1341:10062:Mega:latias-mega:a|1342:10063:Mega:latios-mega:a|" +
        "1343:10077:Primal:kyogre-primal:a|1344:10078:Primal:groudon-primal:a|1345:10079:Mega:rayquaza-mega:a|1346:10308:Mega:staraptor-mega:|" +
        "1347:10088:Mega:lopunny-mega:s|1348:10058:Mega:garchomp-mega:a|1349:10309:Mega Z:garchomp-megaz:s|1350:10059:Mega:lucario-mega:a|" +
        "1351:10310:Mega Z:lucario-megaz:s|1352:10060:Mega:abomasnow-mega:a|1353:10068:Mega:gallade-mega:s|1354:10285:Mega:froslass-mega:s|" +
        "1355:10245:Origin:dialga-origin:a|1356:10246:Origin:palkia-origin:s|1357:10311:Mega:heatran-mega:s|1358:10312:Mega:darkrai-mega:|" +
        "1359:493-fighting:Fighting:arceus-fighting:a|1360:493-flying:Flying:arceus-flying:a|1361:493-poison:Poison:arceus-poison:a|" +
        "1362:493-ground:Ground:arceus-ground:a|1363:493-rock:Rock:arceus-rock:a|1364:493-bug:Bug:arceus-bug:a|1365:493-ghost:Ghost:arceus-ghost:a|" +
        "1366:493-steel:Steel:arceus-steel:a|1367:493-fire:Fire:arceus-fire:a|1368:493-water:Water:arceus-water:a|1369:493-grass:Grass:arceus-grass:a|" +
        "1370:493-electric:Electric:arceus-electric:a|1371:493-psychic:Psychic:arceus-psychic:a|1372:493-ice:Ice:arceus-ice:a|" +
        "1373:493-dragon:Dragon:arceus-dragon:a|1374:493-dark:Dark:arceus-dark:a|1375:493-fairy:Fairy:arceus-fairy:a|1376:10286:Mega:emboar-mega:s|" +
        "1377:10236:Hisuian:samurott-hisui:a|1378:10287:Mega:excadrill-mega:s|1379:10069:Mega:audino-mega:s|1380:10288:Mega:scolipede-mega:|" +
        "1381:10237:Hisuian:lilligant-hisui:a|1382:10016:Blue Striped:basculin-bluestriped:a|1383:10247:White Striped:basculin-whitestriped:a|" +
        "1384:10176:Galarian:darumaka-galar:s|1385:10017:Zen:darmanitan-zen:a|1386:10177:Galarian Standard:darmanitan-galar:s|" +
        "1387:10178:Galarian Zen:darmanitan-galarzen:a|1388:10289:Mega:scrafty-mega:|1389:10179:Galarian:yamask-galar:s|1390:10207:Gigantamax:garbodor-gmax:a|" +
        "1391:10238:Hisuian:zorua-hisui:s|1392:10239:Hisuian:zoroark-hisui:a|1393:10290:Mega:eelektross-mega:|1394:10291:Mega:chandelure-mega:s|" +
        "1395:10180:Galarian:stunfisk-galar:s|1396:10313:Mega:golurk-mega:s|1397:10240:Hisuian:braviary-hisui:s|1398:10294:Mega:greninja-mega:s|" +
        "1399:10116:Battle Bond:greninja-bond:s|1400:10117:Ash:greninja-ash:s|1401:669-yellow:Yellow:flabebe-yellow:a|" +
        "1402:669-orange:Orange:flabebe-orange:a|1403:669-blue:Blue:flabebe-blue:a|1404:669-white:White:flabebe-white:a|" +
        "1405:670-yellow:Yellow:floette-yellow:s|1406:670-orange:Orange:floette-orange:s|1407:670-blue:Blue:floette-blue:s|" +
        "1408:670-white:White:floette-white:s|1409:10061:Eternal:floette-eternal:s|1410:10296:Mega:floette-mega:s|" +
        "1411:671-yellow:Yellow:florges-yellow:s|1412:671-orange:Orange:florges-orange:s|1413:671-blue:Blue:florges-blue:s|" +
        "1414:671-white:White:florges-white:s|1415:10151:Own Tempo:rockruff:a|1416:10126:Midnight:lycanroc-midnight:a|1417:10152:Dusk:lycanroc-dusk:a|" +
        "1418:10299:Mega:dragalge-mega:|1419:10316:Mega:golisopod-mega:s|1420:10214:Gigantamax:drednaw-gmax:a|1421:10212:Gigantamax:corviknight-gmax:s|" +
        "1422:10254:Female:oinkologne-f:s|1423:10215:Gigantamax:coalossal-gmax:a|1424:10218:Gigantamax:sandaconda-gmax:s|1425:10295:Mega:pyroar-mega:|" +
        "1426:10292:Mega:chesnaught-mega:s|1427:10293:Mega:delphox-mega:s|1428:10297:Mega:malamar-mega:|1429:10224:Gigantamax:copperajah-gmax:s|" +
        "1430:10184:Low Key:toxtricity-lowkey:s|1431:10219:Gigantamax:toxtricity-gmax:a|1432:10221:Gigantamax:hatterene-gmax:a|" +
        "1433:10220:Gigantamax:centiskorch-gmax:s|1434:10321:Mega:glimmora-mega:s|1435:10222:Gigantamax:grimmsnarl-gmax:s|1436:10303:Mega:falinks-mega:|" +
        "1437:10182:Gulping:cramorant-gulping:s|1438:10183:Gorging:cramorant-gorging:s|1439:10025:Female:meowstic-f:s|1440:10314:Mega Male:meowstic-mega:|" +
        "1441:10326:Mega Female:meowsticf-mega:|1442:10143:Busted:mimikyu-busted:a|1443:10241:Hisuian:sliggoo-hisui:a|1444:10242:Hisuian:goodra-hisui:a|" +
        "1445:10186:Female:indeedee-f:a|1446:666-icy-snow:Icy Snow:vivillon-icysnow:a|1447:666-polar:Polar:vivillon-polar:a|" +
        "1448:666-tundra:Tundra:vivillon-tundra:a|1449:666-continental:Continental:vivillon-continental:a|1450:666-garden:Garden:vivillon-garden:a|" +
        "1451:666-elegant:Elegant:vivillon-elegant:a|1452:666-modern:Modern:vivillon-modern:a|1453:666-marine:Marine:vivillon-marine:a|" +
        "1454:666-archipelago:Archipelago:vivillon-archipelago:a|1455:666-high-plains:High Plains:vivillon-highplains:a|" +
        "1456:666-sandstorm:Sandstorm:vivillon-sandstorm:a|1457:666-river:River:vivillon-river:a|1458:666-monsoon:Monsoon:vivillon-monsoon:a|" +
        "1459:666-savanna:Savanna:vivillon-savanna:a|1460:666-sun:Sun:vivillon-sun:a|1461:666-ocean:Ocean:vivillon-ocean:a|" +
        "1462:666-jungle:Jungle:vivillon-jungle:a|1463:666-fancy:Fancy:vivillon-fancy:a|1464:666-poke-ball:Poké Ball:vivillon-pokeball:a|" +
        "1465:10213:Gigantamax:orbeetle-gmax:a|1466:10187:Hangry:morpeko-hangry:a|1467:10026:Blade:aegislash-blade:a|" +
        "1468:10315:Mega:crabominable-mega:s|1469:10210:Gigantamax:cinderace-gmax:a|1470:10223:Gigantamax:alcremie-gmax:s|" +
        "1471:10320:Mega:scovillain-mega:s|1472:10300:Mega:hawlucha-mega:s|1473:10136:Red:minior:a|1474:10137:Orange:minior-orange:a|" +
        "1475:10138:Yellow:minior-yellow:a|1476:10139:Green:minior-green:a|1477:10140:Blue:minior-blue:a|1478:10141:Indigo:minior-indigo:a|" +
        "1479:10142:Violet:minior-violet:a|1480:10123:Pom-Pom:oricorio-pompom:a|1481:10124:Pa'u:oricorio-pau:a|1482:10125:Sensu:oricorio-sensu:a|" +
        "1483:10260:Blue Plumage:squawkabilly-blue:s|1484:10261:Yellow Plumage:squawkabilly-yellow:s|1485:10262:White Plumage:squawkabilly-white:s|" +
        "1486:10225:Gigantamax:duraludon-gmax:s|1487:10256:Hero:palafin-hero:s|1488:10127:School:wishiwashi-school:a|" +
        "1489:10258:Droopy:tatsugiri-droopy:a|1490:10259:Stretchy:tatsugiri-stretchy:a|1491:10322:Mega:tatsugiri-curlymega:s|" +
        "1492:10323:Mega:tatsugiri-droopymega:s|1493:10324:Mega:tatsugiri-stretchymega:s|1494:10185:Noice:eiscue-noice:a|" +
        "1495:10302:Mega:drampa-mega:s|1496:10298:Mega:barbaracle-mega:|1497:10243:Hisuian:avalugg-hisui:s|1498:10248:Female:basculegion-f:a|" +
        "1499:10191:Rapid Strike:urshifu-rapidstrike:s|1500:10226:Gigantamax:urshifu-gmax:s|1501:10227:Gigantamax:urshifu-rapidstrikegmax:s|" +
        "1502:10075:Mega:diancie-mega:s|1503:773-fighting:Fighting:silvally-fighting:a|1504:773-flying:Flying:silvally-flying:a|" +
        "1505:773-poison:Poison:silvally-poison:a|1506:773-ground:Ground:silvally-ground:a|1507:773-rock:Rock:silvally-rock:a|" +
        "1508:773-bug:Bug:silvally-bug:a|1509:773-ghost:Ghost:silvally-ghost:a|1510:773-steel:Steel:silvally-steel:a|" +
        "1511:773-fire:Fire:silvally-fire:a|1512:773-water:Water:silvally-water:a|1513:773-grass:Grass:silvally-grass:a|" +
        "1514:773-electric:Electric:silvally-electric:a|1515:773-psychic:Psychic:silvally-psychic:a|1516:773-ice:Ice:silvally-ice:a|" +
        "1517:773-dragon:Dragon:silvally-dragon:a|1518:773-dark:Dark:silvally-dark:a|1519:773-fairy:Fairy:silvally-fairy:a|" +
        "1520:10244:Hisuian:decidueye-hisui:s|1521:10209:Gigantamax:rillaboom-gmax:s|1522:10211:Gigantamax:inteleon-gmax:s|" +
        "1523:10188:Crowned:zacian-crowned:a|1524:10189:Crowned:zamazenta-crowned:a|1525:10325:Mega:baxcalibur-mega:s|" +
        "1526:10118:10% Power Construct:zygarde-10:a|1527:10119:50% Power Construct:zygarde:a|1528:10181:10%:zygarde-10:a|" +
        "1529:10120:Complete:zygarde-complete:s|1530:10301:Mega:zygarde-mega:|1531:10272:Bloodmoon:ursaluna-bloodmoon:a|1532:10317:Mega:magearna-mega:|" +
        "1533:10249:Therian:enamorus-therian:s|1534:10319:Mega:zeraora-mega:|1535:10208:Gigantamax:melmetal-gmax:s|1536:10193:Ice:calyrex-ice:a|" +
        "1537:10194:Shadow:calyrex-shadow:s|1538:10273:Wellspring Mask:ogerpon-wellspring:s|1539:10274:Hearthflame Mask:ogerpon-hearthflame:s|" +
        "1540:10275:Cornerstone Mask:ogerpon-cornerstone:s|1541:10155:Dusk:necrozma-duskmane:a|1542:10156:Dawn:necrozma-dawnwings:a|" +
        "1543:10157:Ultra:necrozma-ultra:a|1544:10086:Unbound:hoopa-unbound:a|1545:10276:Terastal:terapagos-terastal:a|" +
        "1546:10277:Stellar:terapagos-stellar:a";

    static void NationalNumbers(Dictionary<string, object> d, string[] species)
    {
        string[] nat = NationalNames.Split('|');
        Func<string, string> norm = s => new string((s ?? "").ToLowerInvariant().Replace("♀", "f").Replace("♂", "m").Replace("é", "e").Where(char.IsLetterOrDigit).ToArray());
        Dictionary<string, int> full = new Dictionary<string, int>();
        for (int i = 0; i < nat.Length; i++) full[norm(nat[i])] = i + 1;
        Func<string, string, bool> inOrder = (a, b) => { int j = 0; foreach (char ch in b) if (j < a.Length && a[j] == ch) j++; return j == a.Length; };
        List<object> mons = (List<object>)d["mons"];
        int[] map = new int[mons.Count];
        for (int sp = 1; sp < mons.Count && sp < species.Length; sp++)
        {
            if (sp <= 649) { map[sp] = sp; continue; }
            if (sp < 710) continue;                                   // the original game's extra entries and forms
            string k = norm(species[sp]);
            int n;
            if (k.Length == 0) continue;
            if (!full.TryGetValue(k, out n))
            {
                int[] c = Enumerable.Range(0, nat.Length).Where(i => norm(nat[i]).Length > 0 && norm(nat[i])[0] == k[0] && inOrder(k, norm(nat[i]))).ToArray();
                if (c.Length != 1) continue;
                n = c[0] + 1;
            }
            map[sp] = n;
            object[] m = mons[sp] as object[];
            if (m != null) m[0] = nat[n - 1];
        }
        d["nat"] = map;
        // forms: their names, and which sprite to show
        Dictionary<int, int> baseOf = new Dictionary<int, int>();
        foreach (KeyValuePair<string, object> kv in (Dictionary<string, object>)d["forms"])
            foreach (int f in (int[])kv.Value) baseOf[f] = int.Parse(kv.Key);
        Dictionary<string, string> sprite = new Dictionary<string, string>();
        foreach (string row in Bb2Forms.Split('|'))
        {
            string[] x = row.Split(':');
            int fi = int.Parse(x[0]), b;
            object[] m = fi < mons.Count ? mons[fi] as object[] : null;
            if (m == null || !baseOf.TryGetValue(fi, out b)) continue;
            m[0] = ((object[])mons[b])[0] + " (" + x[2] + ")";
            sprite[x[0]] = x[1] + "|" + x[4] + "|" + x[3];         // PokeAPI name | a/s | Showdown name
        }
        d["sprite"] = sprite;
    }

    // B2/W2 tutor table: 60 entries of (move u32, cost u32, menu position u32), towns stored Humilau(13),
    // Driftveil(15), Nacrene(15), Lentimas(17); found by that shape so randomized tutor moves still work.
    static int[][] B2w2Tutors(byte[] ov, out int[][] costs)
    {
        int[] sizes = { 13, 15, 15, 17 }, order = { 2, 0, 3, 1 };
        costs = null;
        for (int p = 0; p + 60 * 12 <= ov.Length; p += 4)
        {
            bool ok = true; int q = p;
            for (int g = 0; g < 4 && ok; g++)
            {
                bool[] seen = new bool[sizes[g]];
                for (int k = 0; k < sizes[g] && ok; k++, q += 12)
                {
                    int move = BitConverter.ToInt32(ov, q), cost = BitConverter.ToInt32(ov, q + 4), pos = BitConverter.ToInt32(ov, q + 8);
                    ok = move > 0 && move < 1000 && cost > 0 && cost < 100 && pos >= 0 && pos < sizes[g] && !seen[pos];
                    if (ok) seen[pos] = true;
                }
            }
            if (!ok) continue;
            int[][] towns = new int[4][];
            costs = new int[4][];
            q = p;
            for (int g = 0; g < 4; g++)
            {
                int[] list = new int[sizes[g]], cost = new int[sizes[g]];
                for (int k = 0; k < sizes[g]; k++, q += 12)                     // bit k = k-th entry
                {
                    list[k] = BitConverter.ToInt32(ov, q);
                    cost[k] = BitConverter.ToInt32(ov, q + 4);
                }
                towns[order[g]] = list;
                costs[order[g]] = cost;
            }
            return towns;
        }
        return null;
    }

    // ---------------------------------------------------------------------------------------------
    // Gen 6 / 7 (.cxi)
    static Dictionary<string, object> Extract3ds(FileStream f, string mods)
    {
        CxiFile c = new CxiFile(f) { Mods = mods };
        bool oras = c.Title.StartsWith("sango");                            // Omega Ruby / Alpha Sapphire
        bool xy = c.Title.StartsWith("kujira") || oras;                     // Gen 6 (X/Y, OR/AS); Gen 7 is "niji…" / "momiji"
        List<byte[]> personal, learn, moves;
        Text text = null;
        if (oras)
        {   // ORAS (pk3DS / UPR gen6_offsets): personal a/1/9/5 (0x50 a species: X / Y's + the move tutor bits), level-up a/1/9/1,
            // evolutions a/1/9/2, moves a/1/8/9 (one packed file, as Gen 7)
            personal = Garc(c.File("a/1/9/5")); learn = Garc(c.File("a/1/9/1")); moves = Mini(Garc(c.File("a/1/8/9"))[0]);
        }
        else if (xy)
        {
            personal = Garc(c.File("a/2/1/8")); learn = Garc(c.File("a/2/1/4")); moves = Garc(c.File("a/2/1/2"));
        }
        else
        {
            personal = Garc(c.File("a/0/1/7")); learn = Garc(c.File("a/0/1/3"));
            moves = Mini(Garc(c.File("a/0/1/1"))[0]);
        }
        int entry = personal[1].Length;                                     // 0x40 X/Y, 0x54 S/M + US/UM
        // English text archive (every language ships in the game): the one where Bulbasaur and Pound are English
        string dirPrefix = xy ? "a/0/7/" : "a/0/3/";
        for (int i = 0; i < 10 && text == null; i++)
        {
            string p = dirPrefix + i;
            if (!c.Has(p)) continue;
            try
            {
                Text t = Text.Find(Garc(c.File(p)).Select(DecodeText67));
                if (t.Species != null && t.Moves != null && t.Moves[1] == "Pound") text = t;
            }
            catch { }
        }
        if (text == null) throw new InvalidDataException("no English text found in this game");
        bool usum = text.Species.Length > 805;

        byte[] code = c.Code();
        List<object[]> tms = new List<object[]>();
        List<object[]> tutors = new List<object[]>();
        List<int[]> tutorBits = new List<int[]>();
        if (xy)
        {
            int at = Find(code, new byte[] { 0xD4, 0x00, 0xAE, 0x02, 0xAF, 0x02, 0xB0, 0x02 });   // TM01-92, HM01-05, TM93-100
            if (at >= 0 && !oras)
            {
                int[] raw = Words(code, at + 8, 105);
                for (int i = 0; i < 100; i++) tms.Add(new object[] { "TM" + (i + 1).ToString("00"), raw[i < 92 ? i : i + 5] });
                for (int i = 0; i < 5; i++) tms.Add(new object[] { "HM" + (i + 1).ToString("00"), raw[92 + i] });
            }
            else if (at >= 0)
            {   // ORAS: TM01-92, HM01-06, TM93-100, HM07 (Dive) – the personal bits are TM01-100 then HM01-07
                int[] raw = Words(code, at + 8, 107);
                for (int i = 0; i < 100; i++) tms.Add(new object[] { "TM" + (i + 1).ToString("00"), raw[i < 92 ? i : i + 6] });
                for (int i = 0; i < 7; i++) tms.Add(new object[] { "HM" + (i + 1).ToString("00"), raw[i < 6 ? 92 + i : 106] });
            }
            tutors.Add(new object[] { "Special tutor", SpecialTutors.Take(7).ToArray(), null, "Free" }); tutorBits.Add(new[] { 0x38, 7 });
            if (oras)
            {   // the four Battle Resort move tutors (BP): four lists of moves, each ended by 622, in code.bin; personal bits 0x40 / 44 / 48 / 4C
                int bp = Find(code, U16s(450, 343, 162, 530));
                for (int g = 0; bp >= 0 && g < 4; g++)
                {
                    List<int> list = new List<int>();
                    while (bp + 1 < code.Length && list.Count < 32) { int m = BitConverter.ToUInt16(code, bp); bp += 2; if (m == 622 || m == 0 || m >= moves.Count) break; list.Add(m); }
                    if (list.Count == 0) break;
                    tutors.Add(new object[] { "Battle Resort move tutor " + (g + 1), list.ToArray(), null, "BP" });
                    tutorBits.Add(new[] { 0x40 + 4 * g, list.Count });
                }
            }
        }
        else
        {
            int at = Find(code, new byte[] { 0xBC, 0x03, 0xBD, 0x03, 0xBE, 0x03, 0xBF, 0x03 });
            if (at >= 0 && !Words(code, at + 8, 100).All(m => m > 0 && m < moves.Count)) at = -1; else if (at >= 0) at += 8;
            if (at < 0) at = Find(code, U16s(526, 337, 473, 347));          // vanilla TM01-04
            if (at >= 0)
            {
                int[] raw = Words(code, at, 100);
                for (int i = 0; i < 100; i++) tms.Add(new object[] { "TM" + (i + 1).ToString("00"), raw[i] });
            }
            tutors.Add(new object[] { "Special tutor", SpecialTutors, null, "Free" }); tutorBits.Add(new[] { 0x38, 8 });
            if (usum)
            {   // BP move tutors (67), after "_on_off" + 0xFF in code.bin; personal 0x3C
                int bp = Find(code, new byte[] { 0x5F, 0x6F, 0x6E, 0x5F, 0x6F, 0x66, 0x66, 0xFF });
                if (bp >= 0) bp += 8;
                if (bp < 0 || !Words(code, bp, 67).All(m => m > 0 && m < moves.Count)) bp = Find(code, U16s(450, 343, 162, 530));
                if (bp >= 0)
                {   // prices and places aren't stored in a readable table: Bulbapedia's list, matched by move name
                    int[] list = Words(code, bp, 67);
                    int[] costs = new int[67];
                    string[] places = new string[67];
                    for (int k = 0; k < 67; k++)
                    {
                        string[] info;
                        if (list[k] < text.Moves.Length && UsumTutors.TryGetValue(text.Moves[list[k]], out info))
                        { places[k] = info[0]; costs[k] = int.Parse(info[1]); }
                        else places[k] = "Move tutors (BP)";
                    }
                    tutors.Add(new object[] { "Move tutors (BP)", list, costs, "BP", places });
                    tutorBits.Add(new[] { 0x3C, 67 });
                }
            }
        }
        int count = xy ? 721 : usum ? 807 : 802;
        string[] types = Types5.Concat(new[] { "Fairy" }).ToArray();
        Dictionary<string, object> d = Build(text, personal, entry, learn, moves, tms, tutors, tutorBits, count, types, FormNames67(),
                     oras ? "Omega Ruby / Alpha Sapphire" : xy ? "X / Y" : usum ? "Ultra Sun / Ultra Moon" : "Sun / Moon");
        d["evos"] = xy ? Evolutions(Garc(c.File(oras ? "a/1/9/2" : "a/2/1/5")), 8, 6, count, false)
                       : Evolutions(Garc(c.File("a/0/1/4")), 8, 8, count, true);
        object chart = TypeChart(code, 18);
        if (chart != null) d["typechart"] = chart;                         // X/Y: not in code.bin → page uses the standard chart
        return d;
    }

    // type effectiveness matrix (attacker rows x defender columns, unit = 1x), found by its shape:
    // Normal row: Rock = Steel = 1/2, Ghost = 0; Ghost->Normal 0; Electric->Ground 0; Fire->Grass 2x; Water->Fire 2x
    static double[][] TypeChart(byte[] d, int n)
    {
        for (int i = 0; i + n * n <= d.Length; i++)
        {
            int one = d[i];
            if (one != 4 && one != 8 && one != 10) continue;
            if (d[i + 5] * 2 != one || d[i + 8] * 2 != one || d[i + 7] != 0) continue;
            if (d[i + 7 * n] != 0 || d[i + 12 * n + 4] != 0 || d[i + 9 * n + 11] != one * 2 || d[i + 10 * n + 9] != one * 2) continue;
            bool ok = true;
            for (int k = 0; k < n * n && ok; k++) { int v = d[i + k]; ok = v == 0 || v * 2 == one || v == one || v == one * 2; }
            if (!ok) continue;
            double[][] m = new double[n][];
            for (int a = 0; a < n; a++)
            {
                m[a] = new double[n];
                for (int b = 0; b < n; b++) m[a][b] = d[i + a * n + b] / (double)one;
            }
            return m;
        }
        return null;
    }

    // evolution table -> { species: [[method, value, target, level], ...] }
    // Gen 5: 7 x (method, value, target); Gen 6: 8 x the same; Gen 7: 8 x (method, value, target, form, level)
    static readonly HashSet<int> LevelMethods = new HashSet<int> { 4, 9, 10, 11, 12, 13, 14, 15, 23, 24, 28, 30, 31, 32, 33 };
    static Dictionary<string, object> Evolutions(List<byte[]> table, int slots, int size, int count, bool gen7)
    {
        Dictionary<string, object> evos = new Dictionary<string, object>();
        for (int sp = 1; sp <= count && sp < table.Count; sp++)
        {
            byte[] b = table[sp];
            List<int[]> list = new List<int[]>();
            for (int k = 0; k < slots && (k + 1) * size <= b.Length; k++)
            {
                int method = BitConverter.ToUInt16(b, k * size), value = BitConverter.ToUInt16(b, k * size + 2),
                    target = BitConverter.ToUInt16(b, k * size + 4);
                if (method == 0 || target == 0) continue;
                int level = gen7 ? b[k * size + 7] : LevelMethods.Contains(method) ? value : 0;
                list.Add(new[] { method, value, target, level });
            }
            if (list.Count > 0) evos[sp.ToString()] = list;
        }
        return evos;
    }

    // ---------------------------------------------------------------------------------------------
    static Dictionary<string, object> Build(Text text, List<byte[]> personal, int entry, List<byte[]> learn, List<byte[]> moveData,
        List<object[]> tms, List<object[]> tutors, List<int[]> tutorBits, int count, string[] types,
        Dictionary<int, string[]> formNames, string family)
    {
        if (text.Species == null || text.Moves == null || text.Abilities == null)
            throw new InvalidDataException("couldn't find the English names in this game");
        if (types.Length == 17 && personal.Any(p => p.Length == entry && (p[6] == 17 || p[7] == 17)))
            types = types.Concat(new[] { "Fairy" }).ToArray();             // hacks like Volt White 2 Redux add Fairy
        List<object> moves = new List<object>();
        for (int i = 0; i < moveData.Count && i < text.Moves.Length; i++)
        {
            byte[] m = moveData[i];
            if (m.Length < 7) { moves.Add(new object[] { text.Moves[i], 0, 0, 0, 0, 0, 0 }); continue; }
            // battle effect data (same layout Gen 5-7): see MoveFx in the page
            object fx = null;
            if (m.Length >= 30)
                fx = new int[] { m[1], m[7], BitConverter.ToUInt16(m, 8), m[10], m[14], m[15], (sbyte)m[18], (sbyte)m[19], m[20],
                             BitConverter.ToUInt16(m, 16), m[21], m[22], m[23], (sbyte)m[24], (sbyte)m[25], (sbyte)m[26],
                             m[27], m[28], m[29], m[12], m[13] };
            moves.Add(new object[] { text.Moves[i], (int)m[0], (int)m[2], (int)m[3], (int)m[4], (int)m[5], (int)(sbyte)m[6], fx });
        }

        List<object> mons = new List<object>();
        Dictionary<string, object> forms = new Dictionary<string, object>();
        for (int i = 0; i < personal.Count; i++)
        {
            byte[] p = personal[i];
            if (p.Length != entry) { mons.Add(null); continue; }
            List<int> lv = new List<int>();
            if (i < learn.Count)
            {
                byte[] l = learn[i];
                for (int k = 0; k + 3 < l.Length; k += 4)
                {
                    int mv = BitConverter.ToUInt16(l, k), level = BitConverter.ToUInt16(l, k + 2);
                    if (mv == 0xFFFF) break;
                    lv.Add(level); lv.Add(mv);
                }
            }
            // TM/HM bits 0x28.. (in the order of the tms list), tutor bits group after group
            byte[] tmBits = new byte[16];
            Array.Copy(p, 0x28, tmBits, 0, 16);
            List<bool> tutorFlags = new List<bool>();
            foreach (int[] g in tutorBits)
                for (int k = 0; k < g[1]; k++)
                    tutorFlags.Add(g[0] + k / 8 < p.Length && (p[g[0] + k / 8] >> (k % 8) & 1) == 1);
            string[] ab = new string[3];
            bool abHigh = p.Length > 0x3A && p[0x39] == 'B' && p[0x3A] == '2';   // Boundless Black 2: abilities past 255, high bit at 0x35-0x37
            for (int k = 0; k < 3; k++) { int a = p[0x18 + k] | (abHigh ? (p[0x35 + k] & 1) << 8 : 0); ab[k] =a > 0 && a < text.Abilities.Length ? text.Abilities[a] : ""; }
            string name = i < text.Species.Length && i <= count ? text.Species[i] : "";
            mons.Add(new object[] { name, new[] { (int)p[0], p[1], p[2], p[4], p[5], p[3] }, new[] { (int)p[6], p[7] }, ab,
                                    lv.ToArray(), Hex(BitsOf(tmBits, tms.Count)), Hex(tutorFlags),
                                    (int)p[8], (int)BitConverter.ToUInt16(p, 0x26), (int)p[0x15] });   // catch rate, weight (0.1 kg), growth rate
            int formStart = BitConverter.ToUInt16(p, 0x1C), formCount = p[0x20];
            if (i > 0 && i <= count && formStart > 0 && formCount > 1)
                forms[i.ToString()] = Enumerable.Range(0, formCount - 1).Select(k => formStart + k).Where(x => x < personal.Count).ToArray();
        }
        // forms share the species name, plus a label
        foreach (KeyValuePair<string, object> kv in forms)
        {
            int sp = int.Parse(kv.Key);
            int[] list = (int[])kv.Value;
            string[] labels;
            if (formNames == null || !formNames.TryGetValue(sp, out labels)) labels = new string[0];
            for (int k = 0; k < list.Length; k++)
            {
                object[] m = mons[list[k]] as object[];
                if (m == null) continue;
                m[0] = ((object[])mons[sp])[0] + " (" + (k < labels.Length ? labels[k] : "Form " + (k + 2)) + ")";
            }
        }
        return new Dictionary<string, object> {
            { "mons", mons }, { "forms", forms }, { "moves", moves }, { "tms", tms }, { "tutors", tutors },
            { "types", types }, { "natures", Natures }, { "items", text.Items ?? new string[0] },
            { "abilities", text.Abilities }, { "move_desc", text.MoveDesc ?? new string[0] },
            { "ability_desc", text.AbilityDesc ?? new string[0] }, { "item_desc", text.ItemDesc ?? new string[0] },
            { "count", count }, { "family", family } };
    }

    static List<bool> BitsOf(byte[] b, int n)
    {
        List<bool> l = new List<bool>();
        for (int k = 0; k < n; k++) l.Add((b[k / 8] >> (k % 8) & 1) == 1);
        return l;
    }

    // bit list -> hex number (bit 0 = lowest), as the page expects
    static string Hex(List<bool> bits)
    {
        StringBuilder sb = new StringBuilder();
        for (int i = (bits.Count + 3) / 4 - 1; i >= 0; i--)
        {
            int v = 0;
            for (int k = 3; k >= 0; k--) { int j = 4 * i + k; v = v * 2 + (j < bits.Count && bits[j] ? 1 : 0); }
            sb.Append("0123456789abcdef"[v]);
        }
        string s = sb.ToString().TrimStart('0');
        return s.Length == 0 ? "0" : s;
    }

    // ---------------------------------------------------------------------------------------------
    // the text files we need, recognised by their first entries
    class Text
    {
        public string[] Species, Moves, Abilities, Items, MoveDesc, AbilityDesc, ItemDesc;

        public static Text Find(IEnumerable<string[]> files)
        {
            Text t = new Text();
            foreach (string[] l in files)
            {
                if (l == null || l.Length < 151) continue;
                string a = l[1];
                if (t.Species == null && a == "Bulbasaur" && l[150] == "Mewtwo" && l.Length >= 650) t.Species = l;
                else if (t.Moves == null && a == "Pound" && l.Length >= 500) t.Moves = l;
                else if (t.Abilities == null && a == "Stench") t.Abilities = l;
                else if (t.Items == null && a == "Master Ball") t.Items = l;
                else if (t.MoveDesc == null && a.StartsWith("The target is physically pounded")) t.MoveDesc = l;
                else if (t.AbilityDesc == null && a.Length > 20 && a.IndexOf("stench", StringComparison.OrdinalIgnoreCase) >= 0) t.AbilityDesc = l;
                else if (t.ItemDesc == null && a.StartsWith("The best")) t.ItemDesc = l;
            }
            return t;
        }
    }

    // Gen 5 text: each line XOR-ed with a key that rotates from the last character backwards
    internal static string[] DecodeText5(byte[] b)
    {
        try
        {
            int count = BitConverter.ToUInt16(b, 2), sec = BitConverter.ToInt32(b, 12);
            string[] out_ = new string[count];
            for (int i = 0; i < count; i++)
            {
                int off = BitConverter.ToInt32(b, sec + 4 + 8 * i), n = BitConverter.ToUInt16(b, sec + 8 + 8 * i);
                int[] enc = new int[n];
                for (int j = 0; j < n; j++) enc[j] = BitConverter.ToUInt16(b, sec + off + 2 * j);
                int key = enc[n - 1] ^ 0xFFFF;
                int[] dec = new int[n];
                for (int j = n - 1; j >= 0; j--) { dec[j] = enc[j] ^ key; key = ((key >> 3) | (key << 13)) & 0xFFFF; }
                if (n > 0 && dec[0] == 0xF100)
                {   // a packed line (trainer names): 9-bit characters, 0x1FF ends it (UPR's PPTxtHandler)
                    List<int> ch9 = new List<int>(); int cont = 0, bits = 0; bool end = false;
                    for (int j = 1; j < n && !end; j++)
                    {
                        cont |= dec[j] << bits; bits += 16;
                        while (bits >= 9 && !end) { bits -= 9; int c9 = cont & 0x1FF; cont >>= 9; if (c9 == 0x1FF) end = true; else ch9.Add(c9); }
                    }
                    ch9.Add(0xFFFF);
                    dec = ch9.ToArray(); n = dec.Length;
                }
                StringBuilder s = new StringBuilder();
                for (int j = 0; j < n; j++)
                {
                    int ch = dec[j];
                    if (ch == 0xFFFF) break;
                    if (ch == 0xFFFE) s.Append(' ');
                    else if (ch == 0xF000 && j + 2 < n) j += 2 + dec[j + 2];        // variable: code, arg count, args
                    else if (ch < 0xF000) s.Append((char)ch);
                }
                out_[i] = s.ToString().Replace("  ", " ").Trim();
            }
            return out_;
        }
        catch { return null; }
    }

    // Gen 6/7 text: key 0x7C89 (+0x2983 per line), rotated left by 3 per character
    static string[] DecodeText67(byte[] b)
    {
        try
        {
            int lines = BitConverter.ToUInt16(b, 2), sec = BitConverter.ToInt32(b, 12);
            string[] out_ = new string[lines];
            int key = 0x7C89;
            for (int i = 0; i < lines; i++)
            {
                int off = BitConverter.ToInt32(b, sec + 4 + 8 * i), n = BitConverter.ToUInt16(b, sec + 8 + 8 * i);
                int k = key;
                int[] dec = new int[n];
                for (int j = 0; j < n; j++)
                {
                    dec[j] = BitConverter.ToUInt16(b, sec + off + 2 * j) ^ k;
                    k = ((k << 3) | (k >> 13)) & 0xFFFF;
                }
                StringBuilder s = new StringBuilder();
                for (int j = 0; j < n; j++)
                {
                    int d = dec[j];
                    if (d == 0) break;
                    if (d == 0x10) { if (j + 1 < n) j += 1 + dec[j + 1]; continue; }   // variable: length, then its data
                    if (d == 0xE07F) s.Append(' ');
                    else if (d == 0xE08D) s.Append('…');
                    else if (d == '\n' || d == '\r') s.Append(' ');
                    else if (d < 0xE000 || d > 0xF8FF) s.Append((char)d);
                }
                out_[i] = s.ToString().Replace("  ", " ").Trim();
                key = (key + 0x2983) & 0xFFFF;
            }
            return out_;
        }
        catch { return null; }
    }

    // ---------------------------------------------------------------------------------------------
    // containers
    public static List<byte[]> Narc(byte[] d)
    {
        int pos = BitConverter.ToUInt16(d, 0x0C);
        int btaf = BitConverter.ToInt32(d, pos + 4), count = BitConverter.ToUInt16(d, pos + 8);
        int gmif = pos + btaf;
        gmif += BitConverter.ToInt32(d, gmif + 4);
        int data = gmif + 8;
        List<byte[]> l = new List<byte[]>();
        for (int i = 0; i < count; i++)
        {
            int s = BitConverter.ToInt32(d, pos + 12 + 8 * i), e = BitConverter.ToInt32(d, pos + 16 + 8 * i);
            l.Add(Slice(d, data + s, e - s));
        }
        return l;
    }

    // GARC -> first sub-file of every entry
    public static List<byte[]> Garc(byte[] d)
    {
        if (Encoding.ASCII.GetString(d, 0, 4) != "CRAG") throw new InvalidDataException("not a GARC");
        int pos = BitConverter.ToInt32(d, 4), dataOff = BitConverter.ToInt32(d, 0x10);
        int fato = BitConverter.ToInt32(d, pos + 4), count = BitConverter.ToUInt16(d, pos + 8);
        int fatb = pos + fato;
        List<byte[]> l = new List<byte[]>();
        for (int i = 0; i < count; i++)
        {
            int p = fatb + 12 + BitConverter.ToInt32(d, pos + 12 + 4 * i);
            uint vec = BitConverter.ToUInt32(d, p);
            byte[] first = new byte[0];
            if (vec != 0)
            {
                int s = BitConverter.ToInt32(d, p + 4), e = BitConverter.ToInt32(d, p + 8);
                first = Slice(d, dataOff + s, e - s);
            }
            l.Add(first);
        }
        return l;
    }

    // "mini" pack (e.g. "WD" move data): magic, count, offsets[count+1]
    static List<byte[]> Mini(byte[] d)
    {
        int count = BitConverter.ToUInt16(d, 2);
        List<byte[]> l = new List<byte[]>();
        for (int i = 0; i < count; i++)
        {
            int s = BitConverter.ToInt32(d, 4 + 4 * i), e = BitConverter.ToInt32(d, 8 + 4 * i);
            l.Add(Slice(d, s, e - s));
        }
        return l;
    }

    class NdsFile
    {
        readonly FileStream f;
        public readonly byte[] Header;
        readonly Dictionary<string, int> paths = new Dictionary<string, int>();
        readonly byte[] fnt, fat;

        public NdsFile(FileStream fs)
        {
            f = fs;
            Header = Read(f, 0, 0x200);
            int fntOff = BitConverter.ToInt32(Header, 0x40), fntLen = BitConverter.ToInt32(Header, 0x44);
            int fatOff = BitConverter.ToInt32(Header, 0x48), fatLen = BitConverter.ToInt32(Header, 0x4C);
            fnt = Read(f, fntOff, fntLen);
            fat = Read(f, fatOff, fatLen);
            Walk(0xF000, "", 0);
        }

        void Walk(int dirId, string prefix, int depth)
        {
            if (depth > 32) throw new InvalidDataException("bad file table");
            int entry = (dirId & 0xFFF) * 8;
            int pos = BitConverter.ToInt32(fnt, entry), id = BitConverter.ToUInt16(fnt, entry + 4);
            while (true)
            {
                int len = fnt[pos++];
                if (len == 0) break;
                string name = Encoding.ASCII.GetString(fnt, pos, len & 0x7F);
                pos += len & 0x7F;
                if ((len & 0x80) != 0) { int sub = BitConverter.ToUInt16(fnt, pos); pos += 2; Walk(sub, prefix + name + "/", depth + 1); }
                else paths[prefix + name] = id++;
            }
        }

        public byte[] FileById(int id)
        {
            int s = BitConverter.ToInt32(fat, 8 * id), e = BitConverter.ToInt32(fat, 8 * id + 4);
            return Read(f, s, e - s);
        }
        public byte[] File(string path) { return FileById(paths[path]); }
        public byte[] Arm9() { return Read(f, BitConverter.ToInt32(Header, 0x20), BitConverter.ToInt32(Header, 0x2C)); }

        public IEnumerable<byte[]> Overlays()
        {
            byte[] y9 = Read(f, BitConverter.ToInt32(Header, 0x50), BitConverter.ToInt32(Header, 0x54));
            for (int i = 0; i + 32 <= y9.Length; i += 32)
            {
                byte[] d = FileById(BitConverter.ToInt32(y9, i + 24));
                byte[] o;
                try { o = (BitConverter.ToUInt32(y9, i + 28) & 0x01000000) != 0 ? Blz.Decompress(d) : d; } catch { continue; }
                yield return o;
            }
        }

        public byte[] Overlay(int ov)
        {
            byte[] y9 = Read(f, BitConverter.ToInt32(Header, 0x50), BitConverter.ToInt32(Header, 0x54));
            for (int i = 0; i + 32 <= y9.Length; i += 32)
                if (BitConverter.ToInt32(y9, i) == ov)
                {
                    byte[] d = FileById(BitConverter.ToInt32(y9, i + 24));
                    return (BitConverter.ToUInt32(y9, i + 28) & 0x01000000) != 0 ? Blz.Decompress(d) : d;
                }
            return new byte[0];
        }
    }

    public class CxiFile
    {
        readonly FileStream f;
        readonly long exefs, l3, dataOff;
        readonly bool codeCompressed;
        readonly Dictionary<string, long[]> files = new Dictionary<string, long[]>();
        readonly byte[] dirMeta, fileMeta;
        public readonly string Title;                                       // exheader application title
        public readonly ulong ProgramId;                                    // e.g. 0x00040000001B5100 (Ultra Moon)

        public CxiFile(FileStream fs)
        {
            f = fs;
            byte[] h = Read(f, 0, 0x200);
            Title = Encoding.ASCII.GetString(Read(f, 0x200, 8)).TrimEnd('\0');
            ProgramId = BitConverter.ToUInt64(h, 0x118);
            exefs = BitConverter.ToUInt32(h, 0x1A0) * 0x200L;
            long romfs = BitConverter.ToUInt32(h, 0x1B0) * 0x200L;
            codeCompressed = (Read(f, 0x200 + 0xD, 1)[0] & 1) != 0;          // exheader system control info flags
            byte[] ivfc = Read(f, romfs, 0x60);
            if (Encoding.ASCII.GetString(ivfc, 0, 4) != "IVFC") throw new InvalidDataException("not a decrypted 3DS game (no RomFS)");
            long master = BitConverter.ToUInt32(ivfc, 8), bs = 1L << BitConverter.ToInt32(ivfc, 0x4C);
            l3 = romfs + (0x60 + master + bs - 1) / bs * bs;
            byte[] hdr = Read(f, l3, 0x28);
            dirMeta = Read(f, l3 + BitConverter.ToUInt32(hdr, 0x0C), BitConverter.ToInt32(hdr, 0x10));
            fileMeta = Read(f, l3 + BitConverter.ToUInt32(hdr, 0x1C), BitConverter.ToInt32(hdr, 0x20));
            dataOff = l3 + BitConverter.ToUInt32(hdr, 0x24);
            Walk(0, "", 0);
        }

        void Walk(int d, string prefix, int depth)
        {
            if (depth > 32) return;
            int child = BitConverter.ToInt32(dirMeta, d + 8), file = BitConverter.ToInt32(dirMeta, d + 12), nlen = BitConverter.ToInt32(dirMeta, d + 20);
            string name = Encoding.Unicode.GetString(dirMeta, d + 24, nlen);
            string path = name.Length > 0 ? prefix + name + "/" : prefix;
            while (file != -1)
            {
                int sib = BitConverter.ToInt32(fileMeta, file + 4), fl = BitConverter.ToInt32(fileMeta, file + 28);
                long off = BitConverter.ToInt64(fileMeta, file + 8), size = BitConverter.ToInt64(fileMeta, file + 16);
                files[path + Encoding.Unicode.GetString(fileMeta, file + 32, fl)] = new[] { dataOff + off, size };
                file = sib;
            }
            while (child != -1)
            {
                Walk(child, path, depth + 1);
                child = BitConverter.ToInt32(dirMeta, child + 4);
            }
        }

        public bool Has(string path) { return files.ContainsKey(path); }
        public IEnumerable<string> Paths { get { return files.Keys; } }
        public long[] Entry(string path) { return files[path]; }          // [absolute offset in the .cxi, size]
        public string Mods;                                                 // LayeredFS folder whose files win (randomized runs)
        public byte[] File(string path)
        {
            if (Mods != null)
            {
                string m = Path.Combine(Mods, "romfs", path.Replace('/', Path.DirectorySeparatorChar));
                if (System.IO.File.Exists(m)) return System.IO.File.ReadAllBytes(m);
            }
            long[] e = files[path]; return Read(f, e[0], (int)e[1]);
        }

        public byte[] Code()
        {
            if (Mods != null)
                foreach (string m in new[] { Path.Combine(Mods, "code.bin"), Path.Combine(Mods, "exefs", "code.bin") })
                    if (System.IO.File.Exists(m)) return System.IO.File.ReadAllBytes(m);
            byte[] h = Read(f, exefs, 0x200);
            for (int i = 0; i < 10; i++)
                if (Encoding.ASCII.GetString(h, 16 * i, 8).TrimEnd('\0') == ".code")
                {
                    byte[] d = Read(f, exefs + 0x200 + BitConverter.ToUInt32(h, 16 * i + 8), BitConverter.ToInt32(h, 16 * i + 12));
                    return codeCompressed ? Blz.Decompress(d) : d;
                }
            throw new InvalidDataException("no .code in ExeFS");
        }
    }

    // ---------------------------------------------------------------------------------------------
    static byte[] Read(FileStream f, long off, int n)
    {
        byte[] b = new byte[n];
        f.Seek(off, SeekOrigin.Begin);
        int got = 0;
        while (got < n) { int r = f.Read(b, got, n - got); if (r <= 0) throw new EndOfStreamException(); got += r; }
        return b;
    }
    static byte[] Slice(byte[] d, int s, int n) { byte[] b = new byte[Math.Max(0, n)]; Array.Copy(d, s, b, 0, b.Length); return b; }
    static int[] Words(byte[] d, int at, int n)
    {
        int[] w = new int[n];
        for (int i = 0; i < n; i++) w[i] = at + 2 * i + 1 < d.Length ? BitConverter.ToUInt16(d, at + 2 * i) : 0;
        return w;
    }
    static byte[] U16s(params int[] v) { return v.SelectMany(x => new[] { (byte)(x & 0xFF), (byte)(x >> 8) }).ToArray(); }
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
}
