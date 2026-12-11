// Weshonator 3000 – save editor (like PKHeX, not live): reads a souldew run's in-game save and writes edits back.
// Gen 5 (Black/White, Black 2/White 2, Volt White 2 Redux, Boundless Black 2), Gen 6 (X/Y), Gen 7 (Sun/Moon, Ultra Sun/Ultra Moon).
// Layouts, checksums and the Gen 7 save signature follow PKHeX.Core (kwsch/PKHeX, GPLv3).
// Built with app_launcher.cs (C# 5, .NET Framework 4).
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

static class SaveEditor
{
    class Layout
    {
        public string Game, Pockets;
        public int Gen, Size, Party, PartyCountAt, PartySize, Stored, Box, Boxes, BoxStride;
        public int Inventory, Money, Bp, BpSize, Badges = -1, Tid, OtName, OtLen;
        public int SigAt = -1, SigTable, SigTableLen, BlockCount;
        public int[][] Gen5Blocks;               // [offset, length, checksum at, mirror]
        public int Gen5Table, Gen5TableLen, Gen5TableChk, MaxSpecies;
        public bool Bb2;                         // Boundless Black 2: 40 boxes, abilities past 255
        public SaveTables.Pocket[] Bag;
    }

    // box b's 30 Pokémon. Boundless Black 2 keeps boxes 25-40 after Black 2's blocks, from 0x25F00 (where B2 has its checksum table)
    static int BoxAt(Layout l, int b) { return l.Bb2 && b >= 24 ? 0x25F00 + 0x1000 * (b - 24) : l.Box + b * l.BoxStride; }

    // ---------------------------------------------------------------- layouts
    static readonly int[][] Bw5 = {
        new[] { 0x18400, 0x09C0, 0x18DC2, 0x23F32 }, new[] { 0x18E00, 0x0534, 0x19336, 0x23F34 },
        new[] { 0x19400, 0x0068, 0x1946A, 0x23F36 }, new[] { 0x21200, 0x00EC, 0x212EE, 0x23F68 },
        new[] { 0x21D00, 0x01AC, 0x21EAE, 0x23F74 } };
    static readonly int[][] B2w2_5 = {
        new[] { 0x18400, 0x09EC, 0x18DEE, 0x25F32 }, new[] { 0x18E00, 0x0534, 0x19336, 0x25F34 },
        new[] { 0x19400, 0x00B0, 0x194B2, 0x25F36 }, new[] { 0x21100, 0x00F0, 0x211F2, 0x25F68 },
        new[] { 0x21B00, 0x01AC, 0x21CAE, 0x25F72 } };

    // rom: the run's game, for Boundless Black 2's own items (which bag pocket each one goes in); may be null
    static Layout Detect(byte[] s, string rom = null)
    {
        Layout l = DetectSize(s);
        if (l.MaxSpecies == 0) l.MaxSpecies = l.Gen == 5 ? 649 : l.Gen == 6 ? 721 : 807;
        l.Bag = SaveTables.Pockets[l.Pockets];
        if (l.Bb2 && rom != null) try { l.Bag = Bb2Bag(rom, l.Bag); } catch (Exception e) { Log.Write("save editor: BB2 item pockets: " + e.Message); }
        return l;
    }

    // Black 2's pockets, plus every item the ROM's item data puts in that pocket (u16 at 8, bits 7-10: 0 items, 1 medicine,
    // 2 TMs, 3 berries, 4 key items) – so the hack's own items (Mega Stones, TM96+…) can be added too
    static SaveTables.Pocket[] Bb2Bag(string romPath, SaveTables.Pocket[] b2)
    {
        byte[] rom = File.ReadAllBytes(romPath);
        int[] data = new Nds(rom).NarcMembers("a/0/2/4");
        string[] byPocket = { "Items", "Medicine", "TMs & HMs", "Berries", "Key Items" };
        Dictionary<string, HashSet<ushort>> legal = b2.ToDictionary(p => p.Name, p => new HashSet<ushort>(p.Legal));
        for (int i = 1; i < data.Length / 2 && i <= 0x3FF; i++)
        {
            if (data[2 * i + 1] - data[2 * i] < 36 || !Enumerable.Range(data[2 * i], 36).Any(k => rom[k] != 0)) continue;
            int pk = (BitConverter.ToUInt16(rom, data[2 * i] + 8) >> 7) & 0xF;
            if (pk < byPocket.Length && legal.ContainsKey(byPocket[pk]) && !legal.Values.Any(x => x.Contains((ushort)i)))
                legal[byPocket[pk]].Add((ushort)i);
        }
        return b2.Select(p => new SaveTables.Pocket { Name = p.Name, Offset = p.Offset, Slots = p.Slots, Max = p.Max,
            Legal = legal[p.Name].OrderBy(x => x).ToArray() }).ToArray();
    }

    static Layout DetectSize(byte[] s)
    {
        switch (s.Length)
        {
            case 0x100000:
            {
                // Boundless Black 2 (1 MB): Black 2's blocks where B2 has them, boxes 25-40 from 0x25F00, the checksum table
                // (90 entries: B2's first 73, boxes 25-40, one of the hack's) at 0x36200, a second copy 0xC5000 later. The hack's Pokédex extension
                // (0x80000-0xC2000, "B2DEXEXT"…) holds a SHA-256 seal of the main save: Bb2Reseal.
                ushort party = Crc16Ccitt(s, 0x18E00, 0x534);
                if (BitConverter.ToUInt16(s, 0x36234) != party) break;
                int[][] blocks = B2w2_5.Select(b => new[] { b[0], b[1], b[2], b[3] - 0x25F00 + 0x36200 }).ToArray();
                return new Layout { Gen = 5, Bb2 = true, Game = "Boundless Black 2", Pockets = "B2W2", Size = s.Length, Party = 0x18E08,
                    PartyCountAt = 0x18E04, PartySize = 220, Stored = 136, Box = 0x400, Boxes = 40, BoxStride = 0x1000, Inventory = 0x18400,
                    Tid = 0x19414, OtName = 0x19404, OtLen = 16, BpSize = 2, Money = 0x21100, Badges = 0x21104, Bp = 0x21B00,
                    Gen5Blocks = blocks, Gen5Table = 0x36200, Gen5TableLen = 0xB4, Gen5TableChk = 0x362C2, MaxSpecies = 1200 };
            }
            case 0x80000:
            {
                // B2W2 keeps its checksum table at 0x25F00, BW at 0x23F00: see which one matches the party block
                ushort party = Crc16Ccitt(s, 0x18E00, 0x534);
                bool b2w2 = BitConverter.ToUInt16(s, 0x25F34) == party && BitConverter.ToUInt16(s, 0x23F34) != party;
                Layout l = new Layout { Gen = 5, Size = s.Length, Party = 0x18E08, PartyCountAt = 0x18E04, PartySize = 220, Stored = 136,
                    Box = 0x400, Boxes = 24, BoxStride = 0x1000, Inventory = 0x18400, Tid = 0x19414, OtName = 0x19404, OtLen = 16, BpSize = 2 };
                if (b2w2) { l.Game = "Black 2 / White 2"; l.Pockets = "B2W2"; l.Money = 0x21100; l.Badges = 0x21104; l.Bp = 0x21B00; l.Gen5Blocks = B2w2_5;
                          l.Gen5Table = 0x25F00; l.Gen5TableLen = 0x94; l.Gen5TableChk = 0x25FA2; }
                else { l.Game = "Black / White"; l.Pockets = "BW"; l.Money = 0x21200; l.Badges = 0x21204; l.Bp = 0x21D00; l.Gen5Blocks = Bw5;
                       l.Gen5Table = 0x23F00; l.Gen5TableLen = 0x8C; l.Gen5TableChk = 0x23F9A; }
                return l;
            }
            case 0x65600:
                return new Layout { Gen = 6, Game = "X / Y", Pockets = "XY", Size = s.Length, Party = 0x14200, PartyCountAt = 0x14200 + 6 * 260,
                    PartySize = 260, Stored = 232, Box = 0x22600, Boxes = 31, BoxStride = 30 * 232, Inventory = 0x400, Money = 0x4208,
                    Badges = 0x420C, Bp = 0x423C, BpSize = 2, Tid = 0x14000, OtName = 0x14048, OtLen = 0x1A, BlockCount = 55 };
            case 0x76000:       // Omega Ruby / Alpha Sapphire (58 blocks; checked against a real save: money 0x4208, MyStatus 0x14000, boxes 0x33000)
                return new Layout { Gen = 6, Game = "Omega Ruby / Alpha Sapphire", Pockets = "AO", Size = s.Length, Party = 0x14200, PartyCountAt = 0x14200 + 6 * 260,
                    PartySize = 260, Stored = 232, Box = 0x33000, Boxes = 31, BoxStride = 30 * 232, Inventory = 0x400, Money = 0x4208,
                    Badges = 0x420C, Bp = 0x4230, BpSize = 2, Tid = 0x14000, OtName = 0x14048, OtLen = 0x1A, BlockCount = 58 };
            case 0x6BE00:
                return new Layout { Gen = 7, Game = "Sun / Moon", Pockets = "SM", Size = s.Length, Party = 0x1400, PartyCountAt = 0x1400 + 6 * 260,
                    PartySize = 260, Stored = 232, Box = 0x4E00, Boxes = 32, BoxStride = 30 * 232, Inventory = 0, Money = 0x4004,
                    Bp = 0x411C, BpSize = 4, Tid = 0x1200, OtName = 0x1238, OtLen = 0x1A, BlockCount = 37,
                    SigAt = 0x6BA00 + 0x100, SigTable = 0x6BC00, SigTableLen = 0x140 };
            case 0x6CC00:
                return new Layout { Gen = 7, Game = "Ultra Sun / Ultra Moon", Pockets = "USUM", Size = s.Length, Party = 0x1600, PartyCountAt = 0x1600 + 6 * 260,
                    PartySize = 260, Stored = 232, Box = 0x5200, Boxes = 32, BoxStride = 30 * 232, Inventory = 0, Money = 0x4404,
                    Bp = 0x451C, BpSize = 4, Tid = 0x1400, OtName = 0x1438, OtLen = 0x1A, BlockCount = 39,
                    SigAt = 0x6C000 + 0x100, SigTable = 0x6CA00, SigTableLen = 0x150 };
        }
        throw new InvalidDataException("unknown save size " + s.Length);
    }

    // ---------------------------------------------------------------- reading
    public static Dictionary<string, object> Load(string path, string rom = null)
    {
        byte[] s = File.ReadAllBytes(path);
        Layout l = Detect(s, rom);
        if (l.Gen >= 6 && !BlocksValid(s, l)) throw new InvalidDataException("the save's checksums don't match – not touching it");
        if (l.Gen == 5 && !Gen5BlocksValid(s, l)) throw new InvalidDataException("the save's checksums don't match – not touching it");
        int tid = BitConverter.ToUInt16(s, l.Tid), sid = BitConverter.ToUInt16(s, l.Tid + 2);

        List<object> party = new List<object>();
        int count = Math.Min(6, (int)s[l.PartyCountAt]);
        for (int i = 0; i < count; i++)
        {
            int off = l.Party + i * l.PartySize;
            Dictionary<string, object> p = ReadMon(s, off, l, tid, sid);
            if (p == null) continue;
            byte[] ext = new byte[l.PartySize];                           // party-only battle data, own PID/EC stream
            Array.Copy(s, off, ext, 0, l.PartySize);
            Crypt(ext, l.Stored, l.PartySize, BitConverter.ToUInt32(ext, 0));
            p["ext"] = Convert.ToBase64String(ext, l.Stored, l.PartySize - l.Stored);
            p["level"] = (int)ext[l.Stored + 4];
            party.Add(p);
        }
        List<object> boxes = new List<object>();
        for (int b = 0; b < l.Boxes; b++)
            for (int k = 0; k < 30; k++)
            {
                Dictionary<string, object> p = ReadMon(s, BoxAt(l, b) + k * l.Stored, l, tid, sid);
                if (p == null) continue;
                p["box"] = b + 1; p["slot"] = k + 1;
                boxes.Add(p);
            }

        List<object> bag = new List<object>();
        foreach (SaveTables.Pocket pk in l.Bag)
        {
            List<object> items = new List<object>();
            for (int i = 0; i < pk.Slots; i++)
            {
                int at = l.Inventory + pk.Offset + 4 * i, id, n;
                if (l.Gen == 7) { uint v = BitConverter.ToUInt32(s, at); id = (int)(v & 0x3FF); n = (int)((v >> 10) & 0x3FF); }
                else { id = BitConverter.ToUInt16(s, at); n = BitConverter.ToUInt16(s, at + 2); }
                if (id != 0) items.Add(new[] { id, n });
            }
            bag.Add(new Dictionary<string, object> { { "name", pk.Name }, { "max", pk.Max }, { "slots", pk.Slots },
                { "legal", pk.Legal.Select(x => (int)x).ToArray() }, { "items", items } });
        }

        Dictionary<string, object> trainer = new Dictionary<string, object> {
            { "name", ReadString(s, l.OtName, l.OtLen / 2, l.Gen == 5 ? 0xFFFF : 0) }, { "tid", tid }, { "sid", sid },
            { "money", BitConverter.ToUInt32(s, l.Money) },
            { "bp", l.BpSize == 2 ? BitConverter.ToUInt16(s, l.Bp) : (long)BitConverter.ToUInt32(s, l.Bp) } };
        if (l.Badges >= 0) trainer["badges"] = (int)s[l.Badges];
        return new Dictionary<string, object> { { "game", l.Game }, { "gen", l.Gen }, { "boxCount", l.Boxes },
            { "party", party }, { "boxes", boxes }, { "bag", bag }, { "trainer", trainer } };
    }

    static Dictionary<string, object> ReadMon(byte[] s, int off, Layout l, int tid, int sid)
    {
        byte[] d = DecryptAt(s, off, l);
        if (d == null) return null;
        int sp = BitConverter.ToUInt16(d, 8);
        if (sp == 0) return null;
        bool g5 = l.Gen == 5;
        uint iv = BitConverter.ToUInt32(d, g5 ? 0x38 : 0x74);
        uint pid = BitConverter.ToUInt32(d, g5 ? 0 : 0x18);
        int[] ivs = new int[6]; for (int i = 0; i < 6; i++) ivs[i] = (int)((iv >> (5 * i)) & 31);
        int evAt = g5 ? 0x18 : 0x1E, mvAt = g5 ? 0x28 : 0x5A, ppAt = g5 ? 0x30 : 0x62;
        int xor = (int)((pid >> 16) ^ (pid & 0xFFFF)) ^ tid ^ sid;
        return new Dictionary<string, object> {
            { "raw", Convert.ToBase64String(d, 0, l.Stored) },
            { "species", sp }, { "form", (g5 ? d[0x40] : d[0x1D]) >> 3 },
            { "nick", ReadString(d, g5 ? 0x48 : 0x40, g5 ? 11 : 13, g5 ? 0xFFFF : 0) }, { "nicknamed", (iv >> 31) != 0 },
            { "egg", ((iv >> 30) & 1) != 0 }, { "exp", BitConverter.ToUInt32(d, 0x10) },
            { "ability", g5 ? d[0x15] | (Bb2HighAbility(d) ? d[0x47] << 8 : 0) : d[0x14] }, { "abilityNum", g5 ? ((d[0x42] & 1) != 0 ? 4 : 0) : d[0x15] & 7 },
            { "nature", g5 ? d[0x41] : d[0x1C] }, { "item", BitConverter.ToUInt16(d, 0x0A) },
            { "moves", Enumerable.Range(0, 4).Select(k => (int)BitConverter.ToUInt16(d, mvAt + 2 * k)).ToArray() },
            { "ivs", Showdown(ivs) }, { "evs", Showdown(Enumerable.Range(0, 6).Select(k => (int)d[evAt + k]).ToArray()) },
            { "friendship", g5 ? d[0x14] : d[0xCA] }, { "shiny", xor < (l.Gen >= 6 ? 16 : 8) },
            { "gender", ((g5 ? d[0x40] : d[0x1D]) >> 1) & 3 }, { "ball", g5 ? d[0x83] : d[0xDC] },
            { "ppUps", Enumerable.Range(0, 4).Select(k => (int)d[(g5 ? 0x34 : 0x66) + k]).ToArray() },
            { "pokerus", (int)d[g5 ? 0x82 : 0x2B] }, { "metLevel", d[g5 ? 0x84 : 0xDD] & 0x7F } };
    }

    // ---------------------------------------------------------------- writing
    // edits: { party: [mon…] (the whole new party, in order), box: [{box, slot, mon|null}], bag: [{name, items:[[id,n]…]}],
    //          trainer: {money, bp, badges} }.  mon: { raw (base64, the original decrypted data or a template), fresh (new
    //          Pokémon from a template), fields: {...}, stats: [hp, atk, def, spa, spd, spe] (party), level }
    // Gen 5 Pokémon whose PID the last Apply changed (shiny on/off): old, new
    public static List<long[]> PidMoves = new List<long[]>();
    public static string Apply(string path, Dictionary<string, object> edits, string rom = null)
    {
        PidMoves = new List<long[]>();
        byte[] s = File.ReadAllBytes(path);
        Layout l = Detect(s, rom);
        if (l.Gen >= 6 && !BlocksValid(s, l)) throw new InvalidDataException("the save's checksums don't match – not touching it");
        if (l.Gen == 5 && !Gen5BlocksValid(s, l)) throw new InvalidDataException("the save's checksums don't match – not touching it");
        int bb2Slot = l.Bb2 ? Bb2Slot(s) : -1;
        if (l.Bb2 && bb2Slot < 0) throw new InvalidDataException("the save's Boundless Black 2 seal doesn't match – not touching it");
        int tid = BitConverter.ToUInt16(s, l.Tid), sid = BitConverter.ToUInt16(s, l.Tid + 2);
        List<string> done = new List<string>();
        Random rng = new Random();

        object v;
        if (edits.TryGetValue("party", out v) && v is ArrayList)
        {
            ArrayList list = (ArrayList)v;
            if (list.Count < 1 || list.Count > 6) throw new InvalidDataException("the party needs 1 to 6 Pokémon");
            int tidNow = BitConverter.ToUInt16(s, l.Tid), sidNow = BitConverter.ToUInt16(s, l.Tid + 2);
            for (int i = 0; i < Math.Min(6, (int)s[l.PartyCountAt]); i++)
                if (ReadMon(s, l.Party + i * l.PartySize, l, tidNow, sidNow) == null)   // a Bad Egg: the editor doesn't show it, so it would be lost
                    throw new InvalidDataException("party slot " + (i + 1) + " can't be read (a Bad Egg?) – the party isn't changed, so it isn't lost");
            for (int i = 0; i < 6; i++)
            {
                byte[] mon = i < list.Count ? BuildMon((Dictionary<string, object>)list[i], l, tid, sid, rng, true) : new byte[l.PartySize];
                WriteEncrypted(s, l.Party + i * l.PartySize, mon, l);
            }
            s[l.PartyCountAt] = (byte)list.Count;
            done.Add("party");
        }
        if (edits.TryGetValue("box", out v) && v is ArrayList)
        {
            foreach (Dictionary<string, object> e in (ArrayList)v)
            {
                int b = Convert.ToInt32(e["box"]) - 1, k = Convert.ToInt32(e["slot"]) - 1;
                if (b < 0 || b >= l.Boxes || k < 0 || k >= 30) throw new InvalidDataException("bad box slot");
                object m; e.TryGetValue("mon", out m);
                byte[] mon = m is Dictionary<string, object> ? BuildMon((Dictionary<string, object>)m, l, tid, sid, rng, false) : new byte[l.Stored];
                WriteEncrypted(s, BoxAt(l, b) + k * l.Stored, mon, l);
            }
            done.Add("boxes");
        }
        if (edits.TryGetValue("bag", out v) && v is ArrayList)
        {
            foreach (Dictionary<string, object> e in (ArrayList)v)
            {
                SaveTables.Pocket pk = l.Bag.FirstOrDefault(x => x.Name == (string)e["name"]);
                if (pk == null) throw new InvalidDataException("unknown pocket");
                ArrayList items = (ArrayList)e["items"];
                if (items.Count > pk.Slots) throw new InvalidDataException(pk.Name + ": too many different items (max " + pk.Slots + ")");
                // the pocket as the game left it: one u32 (Gen 7: packed id/count/sort index/NEW) or u16 id + u16 count per slot
                int baseAt = l.Inventory + pk.Offset;
                uint[] slot = new uint[pk.Slots];
                for (int i = 0; i < pk.Slots; i++) slot[i] = BitConverter.ToUInt32(s, baseAt + 4 * i);
                Func<uint, int> idOf = x => l.Gen == 7 ? (int)(x & 0x3FF) : (int)(x & 0xFFFF);
                Func<uint, int, uint> withCount = (x, n) => l.Gen == 7 ? (x & ~(0x3FFu << 10)) | ((uint)n << 10) : (x & 0xFFFF) | ((uint)n << 16);
                HashSet<int> had = new HashSet<int>(slot.Select(idOf).Where(x => x != 0));
                Dictionary<int, int> want = new Dictionary<int, int>();
                List<int> order = new List<int>();
                foreach (ArrayList it in items)
                {
                    int id = Convert.ToInt32(it[0]), n = Math.Max(0, Math.Min(pk.Max, Convert.ToInt32(it[1])));   // 0 is real (Gen 7 keeps them)
                    if (id <= 0 || id > 0x3FF) throw new InvalidDataException("bad item " + id);
                    if (!pk.Legal.Contains((ushort)id) && !had.Contains(id))                         // only items that belong here
                        throw new InvalidDataException("item " + id + " doesn't belong in " + pk.Name);
                    if (!want.ContainsKey(id)) order.Add(id);
                    want[id] = n;
                }
                // 1) items that stay: new count, same slot and flags; removed ones leave a gap
                for (int i = 0; i < pk.Slots; i++)
                {
                    int id = idOf(slot[i]);
                    if (id == 0) continue;
                    slot[i] = want.ContainsKey(id) ? withCount(slot[i], want[id]) : 0;
                }
                // 2) close the gaps in the main list (up to the first empty slot the game left); entries the game parks
                //    further back (Gen 7 keeps some at the end of a pocket) stay where they are
                int mainEnd = 0;
                while (mainEnd < pk.Slots && idOf(BitConverter.ToUInt32(s, baseAt + 4 * mainEnd)) != 0) mainEnd++;
                List<uint> main = slot.Take(mainEnd).Where(x => idOf(x) != 0).ToList();
                // 3) new items go right after the main list, as NEW (Gen 7)
                foreach (int id in order)
                    if (!had.Contains(id)) main.Add(l.Gen == 7 ? (uint)id | ((uint)want[id] << 10) | 0x40000000u : (uint)id | ((uint)want[id] << 16));
                for (int i = 0; i < main.Count; i++)
                {
                    if (i >= mainEnd && slot[i] != 0) throw new InvalidDataException(pk.Name + " is full");
                    slot[i] = main[i];
                }
                for (int i = main.Count; i < mainEnd; i++) slot[i] = 0;
                for (int i = 0; i < pk.Slots; i++) Array.Copy(BitConverter.GetBytes(slot[i]), 0, s, baseAt + 4 * i, 4);
            }
            done.Add("bag");
        }
        if (edits.TryGetValue("trainer", out v) && v is Dictionary<string, object>)
        {
            Dictionary<string, object> t = (Dictionary<string, object>)v;
            object x;
            if (t.TryGetValue("money", out x)) Array.Copy(BitConverter.GetBytes((uint)Math.Max(0, Math.Min(9999999, Convert.ToInt64(x)))), 0, s, l.Money, 4);
            if (t.TryGetValue("bp", out x))
            {
                long bp = Math.Max(0, Math.Min(9999, Convert.ToInt64(x)));
                if (l.BpSize == 2) Array.Copy(BitConverter.GetBytes((ushort)bp), 0, s, l.Bp, 2);
                else Array.Copy(BitConverter.GetBytes((uint)bp), 0, s, l.Bp, 4);
            }
            if (t.TryGetValue("badges", out x) && l.Badges >= 0) s[l.Badges] = (byte)Convert.ToInt32(x);
            done.Add("trainer");
        }

        FixChecksums(s, l);
        if (l.Bb2) Bb2Reseal(s, bb2Slot);
        // check our own work before touching the file
        if (l.Gen >= 6 && !BlocksValid(s, l)) throw new InvalidDataException("internal error: checksums didn't come out right");
        if (l.Gen == 5 && !Gen5BlocksValid(s, l)) throw new InvalidDataException("internal error: checksums didn't come out right");
        if (l.Bb2 && Bb2Slot(s) != bb2Slot) throw new InvalidDataException("internal error: the Boundless Black 2 seal didn't come out right");
        string tmp = path + ".weshonator-tmp";
        File.WriteAllBytes(tmp, s);
        File.Copy(tmp, path, true);
        File.Delete(tmp);
        return done.Count == 0 ? "nothing changed" : "saved " + string.Join(", ", done);
    }

    static byte[] BuildMon(Dictionary<string, object> m, Layout l, int tid, int sid, Random rng, bool party)
    {
        bool g5 = l.Gen == 5;
        byte[] raw = Convert.FromBase64String((string)m["raw"]);
        if (raw.Length != l.Stored) throw new InvalidDataException("bad Pokémon data");
        byte[] d = new byte[party ? l.PartySize : l.Stored];
        Array.Copy(raw, d, raw.Length);
        object o;
        Dictionary<string, object> f = m.TryGetValue("fields", out o) ? o as Dictionary<string, object> : null;
        bool fresh = m.TryGetValue("fresh", out o) && o is bool && (bool)o;
        uint iv = BitConverter.ToUInt32(d, g5 ? 0x38 : 0x74);
        if (((iv >> 30) & 1) != 0 && f != null) throw new InvalidDataException("eggs can't be edited");

        if (fresh)
        {   // a new Pokémon from a template: new PID (and EC), not a copy
            byte[] r = new byte[8]; rng.NextBytes(r);
            if (g5) Array.Copy(r, 0, d, 0, 4);
            else { Array.Copy(r, 0, d, 0, 4); Array.Copy(r, 4, d, 0x18, 4); }
        }
        if (f != null)
        {
            int sp = Convert.ToInt32(f["species"]);
            if (sp < 1 || sp > l.MaxSpecies) throw new InvalidDataException("bad species " + sp);
            Put16(d, 8, sp);
            int formAt = g5 ? 0x40 : 0x1D;
            d[formAt] = (byte)((d[formAt] & 7) | (Convert.ToInt32(f["form"]) << 3));
            Put16(d, 0x0A, Convert.ToInt32(f["item"]));
            Put32(d, 0x10, (uint)Convert.ToInt64(f["exp"]));
            int ability = Convert.ToInt32(f["ability"]), abilityNum = Convert.ToInt32(f["abilityNum"]);
            if (ability < 0 || ability > (g5 && l.Bb2 ? 0xFFFF : 255)) throw new InvalidDataException("bad ability " + ability);
            if (g5)
            {
                d[0x15] = (byte)ability; d[0x42] = (byte)((d[0x42] & ~1) | (abilityNum == 4 ? 1 : 0));
                if (l.Bb2 && ability > 255)
                {   // Boundless Black 2: abilities past 255 keep their high byte at 0x47 behind a "B2A" mark (as the game writes it)
                    d[0x44] = (byte)'B'; d[0x45] = (byte)'2'; d[0x46] = (byte)'A'; d[0x47] = (byte)(ability >> 8);
                }
                else if (l.Bb2 && Bb2HighAbility(d)) Array.Clear(d, 0x44, 4);       // back to a plain one
            }
            else { d[0x14] = (byte)ability; d[0x15] = (byte)((d[0x15] & ~7) | (abilityNum == 2 || abilityNum == 4 ? abilityNum : 1)); }
            d[g5 ? 0x41 : 0x1C] = (byte)Convert.ToInt32(f["nature"]);
            int friend = Math.Max(0, Math.Min(255, Convert.ToInt32(f["friendship"])));
            if (g5) d[0x14] = (byte)friend; else { d[0xCA] = (byte)friend; d[0xA2] = (byte)friend; }
            int[] moves = Ints(f["moves"], 4), pp = Ints(f["pp"], 4);
            int mvAt = g5 ? 0x28 : 0x5A, ppAt = g5 ? 0x30 : 0x62, ppUpAt = g5 ? 0x34 : 0x66;
            for (int k = 0; k < 4; k++)
            {
                int old = BitConverter.ToUInt16(d, mvAt + 2 * k);
                Put16(d, mvAt + 2 * k, moves[k]);
                if (moves[k] == 0) { d[ppAt + k] = 0; d[ppUpAt + k] = 0; }
                else if (moves[k] != old) { d[ppAt + k] = (byte)pp[k]; d[ppUpAt + k] = 0; }
            }
            int[] ivs = FromShowdown(Ints(f["ivs"], 6)), evs = FromShowdown(Ints(f["evs"], 6));
            // no legality rules: any EVs up to what the byte holds
            uint newIv = iv & 0xC0000000;
            for (int k = 0; k < 6; k++) newIv |= (uint)Math.Max(0, Math.Min(31, ivs[k])) << (5 * k);
            int evAt = g5 ? 0x18 : 0x1E;
            for (int k = 0; k < 6; k++) d[evAt + k] = (byte)Math.Max(0, Math.Min(255, evs[k]));
            // optional extras (older pages don't send them): gender, ball, PP Ups (PP refilled to match), Pokérus, met level
            if (f.ContainsKey("gender")) d[formAt] = (byte)((d[formAt] & ~6) | ((Convert.ToInt32(f["gender"]) & 3) << 1));
            if (f.ContainsKey("ball")) d[g5 ? 0x83 : 0xDC] = (byte)Math.Max(1, Math.Min(g5 ? 25 : 26, Convert.ToInt32(f["ball"])));
            if (f.ContainsKey("ppUps"))
            {
                int[] ups = Ints(f["ppUps"], 4);
                for (int k = 0; k < 4; k++)
                {
                    if (moves[k] == 0) continue;
                    int u = Math.Max(0, Math.Min(3, ups[k]));
                    if (u == d[ppUpAt + k] && moves[k] == BitConverter.ToUInt16(raw, mvAt + 2 * k)) continue;
                    d[ppUpAt + k] = (byte)u;
                    d[ppAt + k] = (byte)(pp[k] + pp[k] * u / 5);
                }
            }
            if (f.ContainsKey("pokerus")) d[g5 ? 0x82 : 0x2B] = (byte)Convert.ToInt32(f["pokerus"]);
            if (f.ContainsKey("metLevel")) { int at = g5 ? 0x84 : 0xDD; d[at] = (byte)((d[at] & 0x80) | Math.Max(0, Math.Min(100, Convert.ToInt32(f["metLevel"])))); }
            // nickname: set the name; "nicknamed" only when it differs from the species name
            bool nicknamed = Convert.ToBoolean(f["nicknamed"]);
            WriteString(d, g5 ? 0x48 : 0x40, g5 ? 22 : 26, (string)f["nick"], g5 ? 10 : 12, g5 ? 0xFFFF : 0);
            newIv = nicknamed ? newIv | 0x80000000 : newIv & 0x7FFFFFFF;
            Put32(d, g5 ? 0x38 : 0x74, newIv);
            // shiny: change only the PID's upper half, so gender and nature-by-PID stay the same
            int pidAt = g5 ? 0 : 0x18;
            uint pid = BitConverter.ToUInt32(d, pidAt);
            int limit = l.Gen >= 6 ? 16 : 8;
            bool isShiny = ((int)((pid >> 16) ^ (pid & 0xFFFF)) ^ tid ^ sid) < limit, want = Convert.ToBoolean(f["shiny"]);
            if (want != isShiny)
            {
                uint oldPid = pid, baseHi = (uint)((pid & 0xFFFF) ^ tid ^ sid);
                uint hi = want ? baseHi : baseHi ^ 0x8000;
                hi ^= (hi ^ (pid >> 16)) & 1;                        // PID bit 16 kept: Gen 5 picks the ability slot by it on evolving
                pid = (pid & 0xFFFF) | (hi << 16);
                Put32(d, pidAt, pid);
                if (g5) PidMoves.Add(new[] { (long)oldPid, (long)pid });   // the PID is Gen 5's identity: the run's tracker follows it
            }
        }
        // checksum over the stored part
        int sum = 0;
        for (int i = 8; i < l.Stored; i += 2) sum += BitConverter.ToUInt16(d, i);
        Put16(d, 6, sum & 0xFFFF);
        Put16(d, 4, 0);
        if (party && f == null && !fresh && m.TryGetValue("ext", out o) && o is string)
        {   // unchanged party member: keep its battle data (HP, status, stats) exactly as the game left it
            byte[] ext = Convert.FromBase64String((string)o);
            if (ext.Length != l.PartySize - l.Stored) throw new InvalidDataException("bad party data");
            Array.Copy(ext, 0, d, l.Stored, ext.Length);
        }
        else if (party)
        {   // party-only data: level, HP and stats (the game recalculates them too, but shows these first)
            int[] st = m.TryGetValue("stats", out o) && o is ArrayList ? FromShowdown(Ints(o, 6)) : null;
            int level = m.TryGetValue("level", out o) ? Convert.ToInt32(o) : 1;
            if (st == null) throw new InvalidDataException("party Pokémon need their stats");
            int at = g5 ? 0x88 : 0xE8;
            Put32(d, at, 0);                                          // no status condition
            d[at + 4] = (byte)level;
            int hp = g5 ? 6 : 8;                                      // current HP: Gen 5 at +6, Gen 6/7 at +8 (then max HP and the other stats)
            Put16(d, at + hp, st[0]); Put16(d, at + hp + 2, st[0]);    // current HP = max HP
            for (int k = 1; k < 6; k++) Put16(d, at + hp + 2 + 2 * k, st[k]);
        }
        return d;
    }

    // ---------------------------------------------------------------- Pokémon crypto (LCRNG + block shuffle)
    static readonly string[] Orders = { "ABCD", "ABDC", "ACBD", "ACDB", "ADBC", "ADCB", "BACD", "BADC", "BCAD", "BCDA", "BDAC", "BDCA",
                                        "CABD", "CADB", "CBAD", "CBDA", "CDAB", "CDBA", "DABC", "DACB", "DBAC", "DBCA", "DCAB", "DCBA" };

    static void Crypt(byte[] d, int from, int to, uint seed)
    {
        for (int i = from; i < to; i += 2)
        {
            seed = unchecked(seed * 0x41C64E6D + 0x6073);
            ushort v = (ushort)(BitConverter.ToUInt16(d, i) ^ (seed >> 16));
            d[i] = (byte)v; d[i + 1] = (byte)(v >> 8);
        }
    }

    static int Sv(byte[] d, Layout l) { uint k = BitConverter.ToUInt32(d, 0); return (int)(((k >> 13) & 31) % 24); }

    // decrypted stored data (Stored bytes), or null for an empty / broken slot
    static byte[] DecryptAt(byte[] s, int off, Layout l)
    {
        if (BitConverter.ToUInt32(s, off) == 0 && BitConverter.ToUInt16(s, off + 6) == 0) return null;
        byte[] d = new byte[l.Stored];
        Array.Copy(s, off, d, 0, l.Stored);
        int block = l.Gen == 5 ? 32 : 56;
        Crypt(d, 8, l.Stored, l.Gen == 5 ? BitConverter.ToUInt16(d, 6) : BitConverter.ToUInt32(d, 0));
        byte[] o = (byte[])d.Clone();
        string order = Orders[Sv(d, l)];
        for (int k = 0; k < 4; k++) Array.Copy(d, 8 + k * block, o, 8 + "ABCD".IndexOf(order[k]) * block, block);
        int sum = 0;
        for (int i = 8; i < l.Stored; i += 2) sum += BitConverter.ToUInt16(o, i);
        return (ushort)sum == BitConverter.ToUInt16(o, 6) ? o : null;
    }

    // encrypts a decrypted stored/party Pokémon into the save (blank = all zeros, encrypted like the game does)
    static void WriteEncrypted(byte[] s, int off, byte[] plain, Layout l)
    {
        byte[] d = (byte[])plain.Clone();
        int block = l.Gen == 5 ? 32 : 56;
        string order = Orders[Sv(plain, l)];
        for (int k = 0; k < 4; k++) Array.Copy(plain, 8 + "ABCD".IndexOf(order[k]) * block, d, 8 + k * block, block);
        uint pidKey = BitConverter.ToUInt32(plain, 0);
        Crypt(d, 8, l.Stored, l.Gen == 5 ? BitConverter.ToUInt16(plain, 6) : pidKey);
        if (d.Length > l.Stored) Crypt(d, l.Stored, d.Length, pidKey);       // party stats: own stream, seeded by PID / EC
        Array.Copy(d, 0, s, off, d.Length);
    }

    // ---------------------------------------------------------------- save checksums
    static ushort Crc16Ccitt(byte[] s, int off, int len)
    {
        byte top = 0xFF, bot = 0xFF;
        for (int i = off; i < off + len; i++)
        {
            int x = s[i] ^ top;
            x ^= (x >> 4);
            top = (byte)(bot ^ (x >> 3) ^ (x << 4));
            bot = (byte)(x ^ (x << 5));
        }
        return (ushort)((top << 8) | bot);
    }

    static ushort[] crcTable;
    static ushort Crc16Invert(byte[] s, int off, int len)
    {
        if (crcTable == null)
        {
            ushort[] t = new ushort[256];
            for (int i = 0; i < 256; i++) { int c = i; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? (c >> 1) ^ 0xA001 : c >> 1; t[i] = (ushort)c; }
            crcTable = t;
        }
        uint chk = 0xFFFF;
        for (int i = off; i < off + len; i++) chk = crcTable[(byte)(s[i] ^ chk)] ^ (chk >> 8);
        return (ushort)~chk;
    }

    // Gen 6/7: block table ("BEEF") 0x200 before the end; blocks are laid out back to back, each rounded up to 0x200
    static List<int[]> Blocks3ds(byte[] s, Layout l)
    {
        int bo = s.Length - 0x200, off = 0;
        List<int[]> list = new List<int[]>();
        for (int i = 0; i < l.BlockCount; i++)
        {
            int len = BitConverter.ToInt32(s, bo + 0x14 + 8 * i);
            list.Add(new[] { off, len, bo + 0x14 + 8 * i + 6 });
            off += (len + 0x1FF) & ~0x1FF;
        }
        return list;
    }

    static ushort BlockCrc(byte[] s, Layout l, int off, int len) { return l.Gen == 6 ? Crc16Ccitt(s, off, len) : Crc16Invert(s, off, len); }

    static bool BlocksValid(byte[] s, Layout l)
    {
        if (BitConverter.ToUInt32(s, s.Length - 0x200 + 0x10) != 0x42454546) return false;          // "BEEF"
        byte[] c = (byte[])s.Clone();
        if (l.SigAt >= 0) Array.Clear(c, l.SigAt, 0x80);           // signed after the checksums, like PKHeX
        // the party / box / item blocks must be right; a few blocks (signature block) may legitimately differ
        foreach (int[] b in Blocks3ds(c, l))
            if (b[0] <= l.Party && l.Party < b[0] + b[1] || b[0] <= l.Box && l.Box < b[0] + b[1] || b[0] == l.Inventory)
                if (BlockCrc(c, l, b[0], b[1]) != BitConverter.ToUInt16(c, b[2])) return false;
        return true;
    }

    // ---------------------------------------------------------------- Boundless Black 2's seal
    // The hack keeps data of its own ("B2DEXEXT": two 0x20000 slots at 0x80000 / 0xA0000, the newer one – count at +0x14 – in use,
    // each ending in "B2DEX-COMMIT-v1!") and treats the save as missing unless the slot's SHA-256 at +0x34 matches the main save:
    // SHA-256 of "B2DEX-native-v2\0", then for each of the 90 blocks u32 number, u32 size and its bytes, then the checksum table
    // with its footer (0xC4 bytes at 0x36200). The slot's own SHA-256 at +0x54 covers its 0x80-byte header (that field zeroed)
    // and its data (size at +0xC). Read from the hack's code; block offsets and sizes as the game lays them out (from RAM).
    static readonly int[] Bb2Blocks = {
        0x0, 0x3E0, 0x400, 0xFF0, 0x1400, 0xFF0, 0x2400, 0xFF0, 0x3400, 0xFF0, 0x4400, 0xFF0, 0x5400, 0xFF0, 0x6400, 0xFF0, 0x7400, 0xFF0,
        0x8400, 0xFF0, 0x9400, 0xFF0, 0xA400, 0xFF0, 0xB400, 0xFF0, 0xC400, 0xFF0, 0xD400, 0xFF0, 0xE400, 0xFF0, 0xF400, 0xFF0, 0x10400,
        0xFF0, 0x11400, 0xFF0, 0x12400, 0xFF0, 0x13400, 0xFF0, 0x14400, 0xFF0, 0x15400, 0xFF0, 0x16400, 0xFF0, 0x17400, 0xFF0, 0x18400,
        0x9EC, 0x18E00, 0x534, 0x19400, 0xB0, 0x19500, 0xA8, 0x19600, 0x1338, 0x1AA00, 0x7C4, 0x1B200, 0xD54, 0x1C000, 0x94, 0x1C100,
        0x658, 0x1C800, 0xA94, 0x1D300, 0x1AC, 0x1D500, 0x3EC, 0x1D900, 0x5C, 0x1DA00, 0x1E0, 0x1DC00, 0xA8, 0x1DD00, 0x460, 0x1E200,
        0x1400, 0x1F700, 0x2A4, 0x1FA00, 0xE0, 0x1FB00, 0x34C, 0x1FF00, 0x4E0, 0x20400, 0xF8, 0x20500, 0x2FC, 0x20800, 0x94, 0x20900,
        0x35C, 0x20D00, 0x1D4, 0x20F00, 0x1E0, 0x21100, 0xF0, 0x21200, 0x1B4, 0x21400, 0x4DC, 0x21900, 0x34, 0x21A00, 0x3C, 0x21B00,
        0x1AC, 0x21D00, 0xB90, 0x22900, 0xAC, 0x22A00, 0x850, 0x23300, 0x284, 0x23600, 0x10, 0x23700, 0xA8, 0x23800, 0x16C, 0x23A00, 0x80,
        0x23B00, 0xFC, 0x23C00, 0x16A8, 0x25300, 0x498, 0x25800, 0x60, 0x25900, 0xFC, 0x25A00, 0x3E4, 0x25E00, 0xF0, 0x25F00, 0xFF0,
        0x26F00, 0xFF0, 0x27F00, 0xFF0, 0x28F00, 0xFF0, 0x29F00, 0xFF0, 0x2AF00, 0xFF0, 0x2BF00, 0xFF0, 0x2CF00, 0xFF0, 0x2DF00, 0xFF0,
        0x2EF00, 0xFF0, 0x2FF00, 0xFF0, 0x30F00, 0xFF0, 0x31F00, 0xFF0, 0x32F00, 0xFF0, 0x33F00, 0xFF0, 0x34F00, 0xFF0, 0x35F00, 0x290 };

    static byte[] Bb2Seal(byte[] s)
    {
        using (SHA256 h = SHA256.Create())
        {
            byte[] salt = Encoding.ASCII.GetBytes("B2DEX-native-v2\0");
            h.TransformBlock(salt, 0, salt.Length, null, 0);
            for (int i = 0; i < Bb2Blocks.Length / 2; i++)
            {
                byte[] head = new byte[8];
                Put32(head, 0, (uint)i); Put32(head, 4, (uint)Bb2Blocks[2 * i + 1]);
                h.TransformBlock(head, 0, 8, null, 0);
                h.TransformBlock(s, Bb2Blocks[2 * i], Bb2Blocks[2 * i + 1], null, 0);
            }
            h.TransformFinalBlock(s, 0x36200, 0xC4);
            return h.Hash;
        }
    }

    // the slot the game uses: right marks, its own hash right, its seal = this main save; the newer one if both are. -1: none.
    static int Bb2Slot(byte[] s)
    {
        byte[] seal = Bb2Seal(s);
        int best = -1;
        foreach (int sb in new[] { 0x80000, 0xA0000 })
        {
            if (Encoding.ASCII.GetString(s, sb, 8) != "B2DEXEXT" || Encoding.ASCII.GetString(s, sb + 0x1FFF0, 16) != "B2DEX-COMMIT-v1!") continue;
            int size = BitConverter.ToInt32(s, sb + 0xC);
            if (size < 0x80 || size > 0x1FFF0) continue;
            if (!seal.SequenceEqual(s.Skip(sb + 0x34).Take(32)) || !Bb2SlotHash(s, sb, size).SequenceEqual(s.Skip(sb + 0x54).Take(32))) continue;
            if (best < 0 || BitConverter.ToUInt32(s, sb + 0x14) > BitConverter.ToUInt32(s, best + 0x14)) best = sb;
        }
        return best;
    }

    static byte[] Bb2SlotHash(byte[] s, int sb, int size)
    {
        byte[] head = new byte[0x80];
        Array.Copy(s, sb, head, 0, 0x80);
        Array.Clear(head, 0x54, 32);
        using (SHA256 h = SHA256.Create())
        {
            h.TransformBlock(head, 0, 0x80, null, 0);
            h.TransformFinalBlock(s, sb + 0x80, size);
            return h.Hash;
        }
    }

    // after an edit: the slot the game used gets the new main save's seal and its own hash again
    static void Bb2Reseal(byte[] s, int sb)
    {
        Array.Copy(Bb2Seal(s), 0, s, sb + 0x34, 32);
        Array.Copy(Bb2SlotHash(s, sb, BitConverter.ToInt32(s, sb + 0xC)), 0, s, sb + 0x54, 32);
    }

    static bool Gen5BlocksValid(byte[] s, Layout l)
    {
        foreach (int[] b in l.Gen5Blocks)
            if (Crc16Ccitt(s, b[0], b[1]) != BitConverter.ToUInt16(s, b[2])) return false;
        return true;
    }

    static void FixChecksums(byte[] s, Layout l)
    {
        if (l.Gen == 5)
        {
            List<int[]> blocks = new List<int[]>(l.Gen5Blocks);
            int table = l.Gen5Table;                                    // 0x23F00 / 0x25F00 / 0x36200
            for (int b = 0; b < l.Boxes; b++)                          // boxes 25-40 (BB2): entries 73-88 (89 is a hack block)
                blocks.Add(new[] { BoxAt(l, b), 0xFF0, BoxAt(l, b) + 0xFF2, b < 24 ? table + 2 + 2 * b : table + 0x92 + 2 * (b - 24) });
            foreach (int[] b in blocks)
            {
                ushort c = Crc16Ccitt(s, b[0], b[1]);
                Put16(s, b[2], c); Put16(s, b[3], c);
            }
            Put16(s, l.Gen5TableChk, Crc16Ccitt(s, table, l.Gen5TableLen));   // the checksum table's own checksum, last
            // Boundless Black 2: the game keeps its second copy (0xC5000) the same as the first (same save count in both
            // footers) – make it the edited one too, so the game can't fall back to the old data
            if (l.Bb2 && BitConverter.ToUInt32(s, 0x362B4) == BitConverter.ToUInt32(s, 0xC5000 + 0x362B4)
                      && BitConverter.ToUInt32(s, 0x362B8) == 0x362C4 && BitConverter.ToUInt32(s, 0xC5000 + 0x362B8) == 0x362C4)
                Array.Copy(s, 0, s, 0xC5000, 0x362C4);
            return;
        }
        if (l.SigAt >= 0) Array.Clear(s, l.SigAt, 0x80);
        foreach (int[] b in Blocks3ds(s, l)) Put16(s, b[2], BlockCrc(s, l, b[0], b[1]));
        if (l.SigAt >= 0) Sign7(s, l);
    }

    // Sun / Moon / Ultra Sun / Ultra Moon options (config block 11, 4 bytes): bits 0–1 text speed (0 slow, 1 normal, 2 fast),
    // bit 3 battle style (0 switch, 1 set). Checked against real saves: a new game has 0x21, one set to fast + set 0x2A.
    // X / Y: the same u32 in block 23 (0x16200; a Pokémon X save has 0x20021 there, as the game's RAM). Omega Ruby / Alpha Sapphire: block 23 too (0x16C00, 0x20021 in a new save).
    // Returns what changed, "" when it already was like that, or null when the save can't be changed (not Gen 6 / 7 / not saved yet).
    public static string SetOptions7(string path, bool battleSet, bool textFast)
    {
        byte[] s = File.ReadAllBytes(path);
        Layout l;
        try { l = Detect(s); } catch { return null; }
        if (l.Gen != 7 && l.Gen != 6 || !BlocksValid(s, l)) return null;
        int[] b = Blocks3ds(s, l)[l.Gen == 6 ? 23 : 11];
        if (b[1] != 4) return null;
        uint v = BitConverter.ToUInt32(s, b[0]), n = v;
        if (l.Gen == 6 && (v & 0xFFFF9F00u) != 0x20000u) return null;                 // doesn't look like the options
        if (battleSet) n |= 8;
        if (textFast) n = (n & ~3u) | 2;
        if (n == v) return "";
        Put32(s, b[0], n);
        FixChecksums(s, l);
        if (!BlocksValid(s, l)) throw new InvalidDataException("internal error: checksums didn't come out right");
        File.WriteAllBytes(path + ".weshonator-tmp", s);
        File.Copy(path + ".weshonator-tmp", path, true);
        File.Delete(path + ".weshonator-tmp");
        return (battleSet && (v & 8) == 0 ? "battle style Set " : "") + (textFast && (v & 3) != 2 ? "text speed Fast" : "");
    }

    // ---------------------------------------------------------------- Gen 7 save signature (PKHeX MemeCrypto, key 3)
    static void Sign7(byte[] s, Layout l)
    {
        byte[] sig = new byte[0x80];
        using (SHA256 h = SHA256.Create()) Array.Copy(h.ComputeHash(s, l.SigTable, l.SigTableLen), sig, 0x20);
        using (SHA1 h = SHA1.Create()) Array.Copy(h.ComputeHash(sig, 0, 0x78), 0, sig, 0x78, 8);
        byte[] key;
        using (SHA1 h = SHA1.Create())
        {
            byte[] buf = new byte[SaveTables.MemeDer.Length + 0x20];
            Array.Copy(SaveTables.MemeDer, buf, SaveTables.MemeDer.Length);
            Array.Copy(sig, 0, buf, SaveTables.MemeDer.Length, 0x20);
            key = h.ComputeHash(buf).Take(16).ToArray();
        }
        using (Aes aes = new AesManaged { Key = key, Mode = CipherMode.ECB, Padding = PaddingMode.None })
        using (ICryptoTransform enc = aes.CreateEncryptor())
        {
            const int S = 0x20, n = 0x60;
            byte[] temp = new byte[16], nextXor = new byte[16];
            for (int i = 0; i < n; i += 16)
            {
                for (int k = 0; k < 16; k++) sig[S + i + k] ^= temp[k];
                enc.TransformBlock(sig, S + i, 16, sig, S + i);
                Array.Copy(sig, S + i, temp, 0, 16);
            }
            for (int k = 0; k < 16; k++) temp[k] ^= sig[S + k];
            for (int i = 0; i < 16; i += 2)                             // PKHeX's "imperfect ROL" subkey
            {
                byte b1 = temp[i], b2 = temp[i + 1];
                nextXor[i] = (byte)((2 * b1) + (b2 >> 7));
                nextXor[i + 1] = (byte)(2 * b2);
                if (i + 2 < 16) nextXor[i + 1] += (byte)(temp[i + 2] >> 7);
            }
            if ((temp[0] & 0x80) != 0) nextXor[0xF] ^= 0x87;
            for (int i = 0; i < n; i += 16) for (int k = 0; k < 16; k++) sig[S + i + k] ^= nextXor[k];
            Array.Clear(temp, 0, 16);
            for (int i = n - 16; i >= 0; i -= 16)
            {
                Array.Copy(sig, S + i, nextXor, 0, 16);
                enc.TransformBlock(sig, S + i, 16, sig, S + i);
                for (int k = 0; k < 16; k++) sig[S + i + k] ^= temp[k];
                Array.Copy(nextXor, temp, 16);
            }
        }
        sig[0x20] &= 0x7F;
        BigInteger N = Unsigned(SaveTables.MemeDer.Skip(0x18).Take(0x61).ToArray());
        BigInteger D = Unsigned(SaveTables.MemeD);
        BigInteger M = Unsigned(sig.Skip(0x20).Take(0x60).ToArray());
        byte[] r = BigInteger.ModPow(M, D, N).ToByteArray().Reverse().SkipWhile(x => x == 0).ToArray();
        if (r.Length > 0x60) throw new InvalidDataException("signature too long");
        Array.Clear(sig, 0x20, 0x60);
        Array.Copy(r, 0, sig, 0x80 - r.Length, r.Length);              // big-endian, left-padded with zeros
        Array.Copy(sig, 0, s, l.SigAt, 0x80);
    }

    static BigInteger Unsigned(byte[] bigEndian)
    {
        byte[] le = bigEndian.Reverse().Concat(new byte[] { 0 }).ToArray();
        return new BigInteger(le);
    }

    // ---------------------------------------------------------------- self-test (testing only, writes nothing)
    // Re-encrypts every party / box Pokémon, rewrites the bag through the same code paths, recomputes all checksums
    // (and the Gen 7 signature) and compares with the original file: a correct writer reproduces it byte for byte.
    public static string SelfTest(string path, string rom = null)
    {
        byte[] orig = File.ReadAllBytes(path), s = (byte[])orig.Clone();
        Layout l = Detect(s, rom);
        int mons = 0;
        Action<int, int> redo = (off, size) =>
        {
            byte[] st = DecryptAt(s, off, l);
            if (st == null) return;
            byte[] full = new byte[size];
            Array.Copy(st, full, l.Stored);
            if (size > l.Stored)
            {   // party stats: decrypt with their own PID/EC-seeded stream
                byte[] ext = new byte[size];
                Array.Copy(s, off, ext, 0, size);
                Crypt(ext, l.Stored, size, BitConverter.ToUInt32(ext, 0));
                Array.Copy(ext, l.Stored, full, l.Stored, size - l.Stored);
            }
            WriteEncrypted(s, off, full, l);
            mons++;
        };
        for (int i = 0; i < Math.Min(6, (int)s[l.PartyCountAt]); i++) redo(l.Party + i * l.PartySize, l.PartySize);
        for (int b = 0; b < l.Boxes; b++) for (int k = 0; k < 30; k++) redo(BoxAt(l, b) + k * l.Stored, l.Stored);
        int bb2Slot = l.Bb2 ? Bb2Slot(s) : -1;
        if (l.Bb2 && bb2Slot < 0) throw new InvalidDataException("Boundless Black 2 seal doesn't match");
        FixChecksums(s, l);
        if (l.Bb2) Bb2Reseal(s, bb2Slot);
        List<string> diffs = new List<string>();
        for (int i = 0; i < s.Length && diffs.Count < 12; i++)
            if (s[i] != orig[i]) diffs.Add("0x" + i.ToString("X5") + ": " + orig[i].ToString("X2") + "→" + s[i].ToString("X2"));
        int total = 0; for (int i = 0; i < s.Length; i++) if (s[i] != orig[i]) total++;
        return l.Game + ": " + mons + " Pokémon re-encrypted; " + (total == 0 ? "IDENTICAL to the original" : total + " bytes differ: " + string.Join(", ", diffs))
               + "; load: " + (Load(path, rom)["party"] as List<object>).Count + " in party";
    }

    // ---------------------------------------------------------------- helpers
    static bool Bb2HighAbility(byte[] d) { return d[0x44] == 'B' && d[0x45] == '2' && d[0x46] == 'A'; }
    static void Put16(byte[] d, int at, int v) { d[at] = (byte)v; d[at + 1] = (byte)(v >> 8); }
    static void Put32(byte[] d, int at, uint v) { Array.Copy(BitConverter.GetBytes(v), 0, d, at, 4); }
    static int[] Ints(object o, int n)
    {
        int[] r = new int[n];
        ArrayList a = o as ArrayList;
        if (a != null) for (int i = 0; i < n && i < a.Count; i++) r[i] = Convert.ToInt32(a[i]);
        return r;
    }
    // data order HP Atk Def Spe SpA SpD <-> Showdown HP Atk Def SpA SpD Spe
    static int[] Showdown(int[] v) { return new[] { v[0], v[1], v[2], v[4], v[5], v[3] }; }
    static int[] FromShowdown(int[] v) { return new[] { v[0], v[1], v[2], v[5], v[3], v[4] }; }

    static string ReadString(byte[] d, int at, int max, int end)
    {
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < max && at + 2 * i + 1 < d.Length; i++)
        {
            int c = BitConverter.ToUInt16(d, at + 2 * i);
            if (c == end || c == 0 || c == 0xFFFF) break;
            sb.Append(c == 0x246E ? '♀' : c == 0x246D ? '♂' : (char)c);
        }
        return sb.ToString();
    }

    static void WriteString(byte[] d, int at, int bytes, string value, int maxChars, int terminator)
    {
        value = (value ?? "").Trim();
        if (value.Length > maxChars) value = value.Substring(0, maxChars);
        Array.Clear(d, at, bytes);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (terminator == 0xFFFF) c = c == '♀' ? (char)0x246E : c == '♂' ? (char)0x246D : c;   // Gen 5 gender symbols
            Put16(d, at + 2 * i, c);
        }
        if (2 * value.Length + 2 <= bytes) Put16(d, at + 2 * value.Length, terminator);
    }
}
