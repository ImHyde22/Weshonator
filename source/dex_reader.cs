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
using System.Security.Cryptography;
using System.Text;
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
                fi.FullName.ToLowerInvariant() + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks + "|v6" + modStamp))).Replace("-", "").Substring(0, 16);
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
            bool b2w2 = code.StartsWith("IRE") || code.StartsWith("IRD");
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
        bool b2w2 = n.Code.StartsWith("IRE") || n.Code.StartsWith("IRD");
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
                for (int k = 0; k < 56; k++) { int sp = BitConverter.ToUInt16(e, s + 8 + 4 * k) & 0x7FF; if (sp > 0 && sp <= 649) set.Add(sp); }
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
        byte[] arm9 = Blz.Decompress(nds.Arm9());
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
        Dictionary<string, object> d = Build(text, personal, entry, learn, moves, tms, tutors, tutorBits, 649, Types5, FormNames5,
                     b2w2 ? "Black 2 / White 2" : "Black / White");
        d["evos"] = Evolutions(Narc(nds.File("a/0/1/9")), 7, 6, 649, false);
        // type chart: in arm9 or a battle overlay (Volt White 2 Redux keeps an 18-type chart with Fairy in ov167)
        List<byte[]> code5 = new List<byte[]> { arm9 };
        code5.AddRange(nds.Overlays());
        object chart = null;
        foreach (int n in new[] { 18, 17 })
            foreach (byte[] c5 in code5)
                if (chart == null) chart = TypeChart(c5, n);
        if (chart != null) d["typechart"] = chart;
        return d;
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
            for (int k = 0; k < 3; k++) { int a = p[0x18 + k]; ab[k] = a > 0 && a < text.Abilities.Length ? text.Abilities[a] : ""; }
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
    static string[] DecodeText5(byte[] b)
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
