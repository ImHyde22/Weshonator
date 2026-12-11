// Weshonator 3000 – reads the running game's state from the emulator's RAM (Gen 5, DS main RAM 0x02000000, 4 MB):
// party, PC boxes, the zone the player is in and whether a battle runs. Addresses: NDS-Ironmon-Tracker (community)
// as checked by souldew (addresses.json, live/location.mjs); the Pokémon structs are the save file's (PK5, PKHeX).
// Built with app_launcher.cs (C# 5, .NET Framework 4).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

// Gen 5 game codes. Black 2 / White 2 and the hacks built on them share their engine; Boundless Black 2 (magickappy, a Black 2
// hack, game code IMWE) has every Pokémon up to Gen 9 (species ids past 649 in its own order, names from its text), 40 PC boxes,
// abilities past 255 (PK5 bytes 0x43-0x47 = 01 'B2A' high byte – the BB2 Standalone Save Editor's notes) and a save that the
// game seals with a SHA-256 (so the save file is never edited from outside).
static class Gen5Code
{
    public const string BoundlessId = "boundless-black-2", BoundlessName = "Boundless Black 2";
    public static bool Boundless(string code) { return (code ?? "").StartsWith("IMW"); }
    public static bool B2w2(string code) { code = code ?? ""; return code.StartsWith("IRE") || code.StartsWith("IRD") || Boundless(code); }
    public static int MaxSpecies(string code) { return Boundless(code) ? 1200 : 649; }
}

class LiveMon
{
    public uint Pid, OtId, Exp; public int Species, Form, Level, Hp, MaxHp, Met, EggMet, Item, Nature, Ability; public bool Egg, Party; public string Nick;   // EggMet: where the egg came from (0: not from an egg)
    public int[] Moves = new int[4], Ivs = new int[6], Evs = new int[6];            // IVs / EVs in Showdown order (HP Atk Def SpA SpD Spe)
    public int[] Stats;                                         // party only: the game's stats, Showdown order
    public int Box = -1, Slot = -1;
}

class LiveState
{
    public bool Ok;                                             // a valid party was read
    public List<LiveMon> Party = new List<LiveMon>();
    public List<LiveMon> Boxes = new List<LiveMon>();          // filled every few reads
    public int Zone = -1; public bool InBattle;
    public int LevelCap;                                        // the game's own level cap for Rare Candies (0: none)
    public uint TrainerId;
    public int PlayerGender = -1;                               // 0 boy, 1 girl (3DS games; -1: not known)
    public List<int> Balls;                                     // kinds of Poké Ball in the bag (null: not known)
    public bool Trainer;                                        // the battle is a trainer's (Gen 7)
    public int FoeSpecies, FoeLevel, FoeHp, FoeMaxHp;           // the wild Pokémon in this battle (Gen 7; 0: none)
    public List<int[]> Foes = new List<int[]>();              // every opponent in this battle: battler, species, level, HP, max HP (Gen 7)
}

class LiveReader : IGameReader
{
    const uint Base = 0x02000000, Size = 0x400000;
    readonly IntPtr ram;
    readonly string code;
    readonly bool b2w2, white, boundless;
    readonly int boxCount;                                      // PC boxes (Boundless Black 2: 40)
    int reads;
    List<LiveMon> lastBoxes = new List<LiveMon>();

    readonly byte[] zoneTable;                                  // the ROM's zone headers (48 bytes per zone)
    uint zoneAt;                                                // where the game's copy of the current zone header is
    DateTime lastZoneSearch = DateTime.MinValue;

    public LiveReader(IntPtr mainRam, int size, string gameCode, byte[] zones) : this(mainRam, size, gameCode) { zoneTable = zones; }

    // the game keeps a copy of the current zone's header (the ROM's 48 bytes, the zone id at +0x16): find it once
    // by comparing with the ROM's table (works for every language and ROM hack), then keep reading it there
    bool HeaderAt(uint a, out int zone)
    {
        zone = U16(a + 0x16);
        if (zoneTable == null || zone <= 0 || (zone + 1) * 48 > zoneTable.Length) return false;
        byte[] b = Bytes(a, 48);
        for (int i = 0; i < 48; i++) if (b[i] != zoneTable[zone * 48 + i]) return false;
        return true;
    }
    int ReadZone()
    {
        int z;
        if (zoneAt != 0 && HeaderAt(zoneAt, out z)) return z;
        if ((DateTime.UtcNow - lastZoneSearch).TotalSeconds < 3) return -1;
        lastZoneSearch = DateTime.UtcNow;
        byte[] all = Bytes(Base, (int)Size);
        for (int o = 0; o + 48 <= all.Length; o += 2)
        {
            int zone = all[o + 0x16] | (all[o + 0x17] << 8);
            if (zone <= 0 || (zone + 1) * 48 > zoneTable.Length) continue;
            if (!Match(all, o, zone)) continue;
            // the ROM's whole table may be in RAM too (loaded from the cartridge): its entries have matching neighbours,
            // the game's copy of the current zone stands alone
            bool table = (o >= 48 && zone > 0 && Match(all, o - 48, zone - 1)) || (o + 96 <= all.Length && Match(all, o + 48, zone + 1));
            if (!table) { zoneAt = Base + (uint)o; break; }
        }
        return zoneAt != 0 && HeaderAt(zoneAt, out z) ? z : -1;
    }
    bool Match(byte[] all, int o, int zone)
    {
        if (zone < 0 || (zone + 1) * 48 > zoneTable.Length) return false;
        for (int i = 0; i < 48; i++) if (all[o + i] != zoneTable[zone * 48 + i]) return false;
        return true;
    }

    public LiveReader(IntPtr mainRam, int size, string gameCode)
    {
        if (size < Size) throw new InvalidOperationException("no main RAM from the core");
        ram = mainRam; code = gameCode ?? "";
        b2w2 = Gen5Code.B2w2(code);
        white = code.StartsWith("IRA") || code.StartsWith("IRD");
        boundless = Gen5Code.Boundless(code);
        boxCount = boundless ? 40 : 24;
        battle.MaxSpecies = Gen5Code.MaxSpecies(code);
    }

    readonly Battle5 battle = new Battle5(); bool battleFailed;
    public string BattleInfo { get { return battle.Info; } }          // testing
    public bool In(uint a, int n) { return a >= Base && a + n <= Base + Size; }
    public uint U32(uint a) { return In(a, 4) ? (uint)Marshal.ReadInt32(ram, (int)(a - Base)) : 0; }
    int U16(uint a) { return In(a, 2) ? (ushort)Marshal.ReadInt16(ram, (int)(a - Base)) : 0; }
    public byte[] Bytes(uint a, int n) { byte[] b = new byte[n]; if (In(a, n)) Marshal.Copy(ram + (int)(a - Base), b, 0, n); return b; }

    // the game's save data in RAM: B2/W2 through the pointer at 0x02000024, B/W (English) at a fixed address.
    // ramSave + x = where save-file offset x lives (party: save 0x18E08 ↔ RAM)
    uint SaveBase()
    {
        if (b2w2)
        {
            uint p = U32(0x02000024);
            if ((p & 0xFF000000) != 0x02000000) return 0;
            // Boundless Black 2's game data keeps 0xD0 more bytes before the save (found from the trainer block)
            return Base + (p & 0xFFFFFF) + (boundless ? 0x197F8u : 0x19728u) - 0x18E08;
        }
        return (white ? 0x022349D4u : 0x022349B4u) - 0x18E08;
    }

    // Boundless Black 2's level cap, worked out like its own code (at 0x022141C4): the entry of its table (15 21 28 34 38 45 53 58
    // 74, at 0x022142D0) for the number of badges (save block 0x21100, +4: one bit each), at least the number at 0x0220B776 (above
    // 99: no cap). A Rare Candy only works below the cap. Checked in the game: 0 badges, a candy works at Lv 14, not at 15; 1 badge:
    // at 20, not at 21.
    int BoundlessCap(uint sb)
    {
        byte[] t = Bytes(0x022142D0, 9);
        for (int k = 0; k < 9; k++) if (t[k] < 1 || t[k] > 100 || (k > 0 && t[k] <= t[k - 1])) return 0;     // not the table: no cap known
        uint bits = U32(sb + 0x21104) & 0xFF;
        int n = 0;
        for (int k = 0; k < 8; k++) n += (int)((bits >> k) & 1);
        int over = U16(0x0220B776);
        if (over > 99) return 0;
        int cap = Math.Max(t[n], over);
        return cap >= 1 && cap <= 99 ? cap : 0;
    }

    public LiveState Read()
    {
        LiveState s = new LiveState();
        uint sb = SaveBase();
        if (sb == 0) return s;
        int count = (int)U32(sb + 0x18E04);
        if (count < 1 || count > 6) return s;
        for (int i = 0; i < count; i++)
        {
            LiveMon m = Mon(Bytes(sb + 0x18E08 + (uint)(220 * i), 220), true);
            if (m == null) return s;                              // half-written or not the party: try again next read
            s.Party.Add(m);
        }
        s.Ok = true;
        s.TrainerId = U32(sb + 0x19414);                          // TID + SID (trainer data block +0x14)
        // zone: B2/W2 keep it behind the pointer (child zone; a building's town is the parent at +0x41B44);
        // B/W keep a copy of the zone's header, found by comparing with the ROM's table. Boundless Black 2's bigger save
        // pushes the game's heap 0x10800 further (the same blocks in the same order as Volt White 2's, checked in RAM).
        // Its battle check is Black 2's: the battle overlay has the same code at the same address
        if (b2w2)
        {
            uint p = U32(0x02000024);
            int z = U16(Base + (p & 0xFFFFFF) + (boundless ? 0x5235Cu : 0x41B5Cu));
            s.Zone = zoneTable == null || (z + 1) * 48 <= zoneTable.Length ? z : -1;
        }
        else s.Zone = zoneTable != null ? ReadZone() : -1;
        int flag = U16(b2w2 ? (white ? 0x021B5178u : 0x021B5138u) : (white ? 0x021D07B8u : 0x021D0798u));
        s.InBattle = flag == 0x2100 || flag == 0x2101;
        if (boundless) s.LevelCap = BoundlessCap(sb);
        // the PC: every few reads (720 slots to decrypt)
        if (reads++ % 4 == 0)
        {
            List<LiveMon> boxes = new List<LiveMon>();
            for (int b = 0; b < boxCount; b++)
                for (int k = 0; k < 30; k++)
                {
                    // boxes 25-40 (Boundless Black 2) come after the game's own save blocks, at save 0x25F00
                    byte[] d = Bytes(sb + (b < 24 ? 0x400 + (uint)(0x1000 * b) : 0x25F00 + (uint)(0x1000 * (b - 24))) + (uint)(136 * k), 136);
                    if (BitConverter.ToUInt32(d, 0) == 0 && BitConverter.ToUInt16(d, 6) == 0) continue;
                    LiveMon m = Mon(d, false);
                    if (m == null || m.Species == 0) continue;
                    m.Box = b + 1; m.Slot = k + 1;
                    boxes.Add(m);
                }
            lastBoxes = boxes;
        }
        s.Boxes = lastBoxes;
        try { s.Balls = BagBalls(sb); } catch { }
        try { battle.Read(this, s); } catch (Exception e) { if (!battleFailed) { battleFailed = true; Log.Write("battle reading failed: " + e.Message); } }
        return s;
    }

    // ---- cheats: the bag and the money live in the game's save data in RAM (same layout as the save file) ----
    public bool GiveItem(int item, int count)
    {
        uint sb = SaveBase();
        if (sb == 0 || U32(sb + 0x18E04) < 1 || U32(sb + 0x18E04) > 6) return false;          // no save loaded yet
        SaveTables.Pocket pk = SaveTables.Pockets[b2w2 ? "B2W2" : "BW"].FirstOrDefault(p => p.Legal.Contains((ushort)item));
        if (pk == null) return false;
        uint at = sb + 0x18400 + (uint)pk.Offset;
        int free = -1;
        for (int i = 0; i < pk.Slots; i++)
        {
            int id = U16(at + (uint)(4 * i));
            if (id == item) { Write16(at + (uint)(4 * i) + 2, Math.Min(pk.Max, count)); return true; }
            if (id == 0 && free < 0) free = i;
        }
        if (free < 0) return false;
        Write16(at + (uint)(4 * free), item); Write16(at + (uint)(4 * free) + 2, Math.Min(pk.Max, count));
        return true;
    }
    public bool SetMoney(uint money)
    {
        uint sb = SaveBase();
        if (sb == 0 || U32(sb + 0x18E04) < 1 || U32(sb + 0x18E04) > 6) return false;
        uint at = sb + (b2w2 ? 0x21100u : 0x21200u);
        if (!In(at, 4)) return false;
        Marshal.WriteInt32(ram, (int)(at - Base), (int)money);
        return true;
    }
    public bool TakeItem(int item, int count)
    {
        uint sb = SaveBase();
        if (sb == 0 || count <= 0) return false;
        foreach (SaveTables.Pocket pk in SaveTables.Pockets[b2w2 ? "B2W2" : "BW"])
            for (int i = 0; i < pk.Slots; i++)
            {
                uint at = sb + 0x18400 + (uint)pk.Offset + (uint)(4 * i);
                if (U16(at) != item) continue;
                int n = U16(at + 2) - count;
                if (n < 1) return false;
                Write16(at + 2, n);
                return true;
            }
        return false;
    }
    // a party Pokémon (by PID) in the save data the game plays from: Gen 5 keeps no other copy of the party outside battles
    public string EditMon(uint pid, Func<byte[], PkEdit.Layout, string> change)
    {
        uint sb = SaveBase();
        int count = sb == 0 ? 0 : (int)U32(sb + 0x18E04);
        if (count < 1 || count > 6) return "Load your save first";
        for (int i = 0; i < count; i++)
        {
            uint a = sb + 0x18E08 + (uint)(220 * i);
            if (U32(a) != pid) continue;
            byte[] old = Bytes(a, 220);
            byte[] o = PkEdit.Open(old, PkEdit.G5);
            if (o == null) return "Couldn't read it – try again";
            string err = change(o, PkEdit.G5);
            if (err != null) return err;
            byte[] w = PkEdit.Close(o, PkEdit.G5);
            if (!In(a, 220)) return "Couldn't read it – try again";
            Marshal.Copy(w, 0, ram + (int)(a - Base), 220);
            // a menu's own copy of it (written back when the menu closes) gets the change too
            byte[] all = Bytes(Base, (int)Size);
            // the party part (level, HP, stats) also on its own, wherever it is: encrypted with the Pokémon's key, so a match is its
            int copies = 0, parts = 0;
            bool extChanged = !PkEdit.Same(old, 136, w, 136, 84);
            for (int c = 0; c + 84 <= all.Length; c += 4)
            {
                if (c + 136 <= all.Length && BitConverter.ToUInt32(all, c) == pid && PkEdit.Same(all, c, old, 0, 136)) { Marshal.Copy(w, 0, ram + c, 136); copies++; }
                else if (extChanged && PkEdit.Same(all, c, old, 136, 84)) { Marshal.Copy(w, 136, ram + c, 84); parts++; }
            }
            if (copies + parts > 0) Log.Write("rare candies: " + copies + " more copies of the Pokémon and " + parts + " of its level and stats updated");
            return null;
        }
        return "It isn't in your party";
    }
    // the game's options: one byte at the start of the trainer block (save +0x19400 – B/W and B2/W2): bits 0-1 text speed
    // (0 slow, 1 mid, 2 fast), bit 6 battle style (1 = Set). Found in White by switching them in the options screen (0x01 →
    // 0x42); a Black 2 / White 2-engine save played on Fast + Set has 0x42 there too. The game plays from this copy, so it
    // applies at once; only written when it looks like the options (bits 0-1 not 3, a trainer name after it).
    public string SetOptions(bool battleSet, bool textFast)
    {
        uint sb = SaveBase();
        if (sb == 0 || U32(sb + 0x18E04) < 1 || U32(sb + 0x18E04) > 6) return null;
        uint a = sb + 0x19400;
        if (!In(a, 8)) return null;
        int v = Marshal.ReadByte(ram, (int)(a - Base)), n = v;
        if ((v & 3) == 3 || U16(a + 4) == 0 || U16(a + 4) == 0xFFFF) return null;
        if (battleSet) n |= 0x40;
        if (textFast) n = (n & ~3) | 2;
        if (n == v) return "";
        Marshal.WriteByte(ram, (int)(a - Base), (byte)n);
        return (battleSet && (v & 0x40) == 0 ? "battle style Set " : "") + (textFast && (v & 3) != 2 ? "text speed Fast" : "");
    }
    void Write16(uint a, int v) { if (In(a, 2)) Marshal.WriteInt16(ram, (int)(a - Base), (short)v); }
    public static readonly HashSet<int> BallIds = new HashSet<int>(Enumerable.Range(1, 16).Concat(Enumerable.Range(492, 9)).Concat(new[] { 576, 851 }));
    List<int> BagBalls(uint sb)
    {
        List<int> l = new List<int>();
        foreach (SaveTables.Pocket pk in SaveTables.Pockets[b2w2 ? "B2W2" : "BW"])
            for (int i = 0; i < pk.Slots; i++)
            {
                int id = U16(sb + 0x18400 + (uint)pk.Offset + (uint)(4 * i)), n = U16(sb + 0x18400 + (uint)pk.Offset + (uint)(4 * i) + 2);
                if (n > 0 && BallIds.Contains(id) && !l.Contains(id)) l.Add(id);
            }
        return l;
    }
    // where the bag says an item is (for checking a cheat): count, or -1
    public int ItemCount(int item)
    {
        uint sb = SaveBase();
        if (sb == 0) return -1;
        foreach (SaveTables.Pocket pk in SaveTables.Pockets[b2w2 ? "B2W2" : "BW"])
            for (int i = 0; i < pk.Slots; i++)
                if (U16(sb + 0x18400 + (uint)pk.Offset + (uint)(4 * i)) == item) return U16(sb + 0x18400 + (uint)pk.Offset + (uint)(4 * i) + 2);
        return -1;
    }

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

    // a PK5 (136 stored / 220 party bytes), decrypted and checked; null if the checksum doesn't match
    public static LiveMon Mon(byte[] raw, bool party)
    {
        byte[] d = (byte[])raw.Clone();
        uint pid = BitConverter.ToUInt32(d, 0);
        ushort chk = BitConverter.ToUInt16(d, 6);
        if (BitConverter.ToUInt16(d, 4) != 0 && BitConverter.ToUInt16(d, 4) != 0x0004) { }
        Crypt(d, 8, 136, chk);
        byte[] o = (byte[])d.Clone();
        string order = Orders[(int)(((pid >> 13) & 31) % 24)];
        for (int k = 0; k < 4; k++) Array.Copy(d, 8 + k * 32, o, 8 + "ABCD".IndexOf(order[k]) * 32, 32);
        int sum = 0;
        for (int i = 8; i < 136; i += 2) sum += BitConverter.ToUInt16(o, i);
        if ((ushort)sum != chk) return null;
        uint iv = BitConverter.ToUInt32(o, 0x38);
        LiveMon m = new LiveMon {
            Pid = pid, OtId = BitConverter.ToUInt32(o, 0x0C), Species = BitConverter.ToUInt16(o, 8), Form = o[0x40] >> 3,
            Item = BitConverter.ToUInt16(o, 0x0A), Met = BitConverter.ToUInt16(o, 0x80), EggMet = BitConverter.ToUInt16(o, 0x7E), Egg = ((iv >> 30) & 1) != 0, Party = party };
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < 10; i++) { int c = BitConverter.ToUInt16(o, 0x48 + 2 * i); if (c == 0xFFFF || c == 0) break; sb.Append(c == 0x246E ? '♀' : c == 0x246D ? '♂' : (char)c); }
        m.Nick = sb.ToString();
        m.Exp = BitConverter.ToUInt32(o, 0x10); m.Ability = o[0x15]; m.Nature = o[0x41];
        if (o[0x44] == 'B' && o[0x45] == '2' && o[0x46] == 'A') m.Ability |= o[0x47] << 8;          // Boundless Black 2: abilities past 255
        for (int k = 0; k < 4; k++) m.Moves[k] = BitConverter.ToUInt16(o, 0x28 + 2 * k);
        int[] ivA = new int[6], evA = new int[6];
        for (int k = 0; k < 6; k++) { ivA[k] = (int)((iv >> (5 * k)) & 31); evA[k] = o[0x18 + k]; }
        // data order HP Atk Def Spe SpA SpD -> HP Atk Def SpA SpD Spe
        m.Ivs = new[] { ivA[0], ivA[1], ivA[2], ivA[4], ivA[5], ivA[3] }; m.Evs = new[] { evA[0], evA[1], evA[2], evA[4], evA[5], evA[3] };
        if (party && raw.Length >= 220)
        {
            byte[] ext = (byte[])raw.Clone();
            Crypt(ext, 136, 220, pid);
            m.Level = ext[0x8C]; m.Hp = BitConverter.ToUInt16(ext, 0x8E); m.MaxHp = BitConverter.ToUInt16(ext, 0x90);
            m.Stats = new[] { 0x90, 0x92, 0x94, 0x98, 0x9A, 0x96 }.Select(k => (int)BitConverter.ToUInt16(ext, k)).ToArray();   // game order HP Atk Def Spe SpA SpD
            if (m.Level < 1 || m.Level > 100 || m.MaxHp == 0 || m.Hp > m.MaxHp) return null;
        }
        return m;
    }
}

// Black / White, Black 2 / White 2: who you fight. The game keeps no battle data at a fixed place we know, but while a
// battle runs its heap holds copies of both sides' parties ({ u32 6 or 0, u32 count, count x 220-byte PK5 } – the save's
// party layout): the player's (the team's PIDs) and the opponent's (none of them). Wild Pokémon carry the player's
// trainer ID, a trainer's their own. The copies keep the HP the battle started with; the live HP is in the battle's own
// structs ({ u16 species, u16 max HP, u16 HP, …, u8 level +12 }), 0x0C after a pointer to that Pokémon in its copy.
// Found and checked by souldew (shared/live/parse.mjs battleDS / gen5Structs, Black, White, Black 2); found here once per
// battle (a 4 MB pass, again every second while no opponent is found) and re-read in place. Freed copies of an earlier
// battle stay in RAM: what every copy held when a battle ended is remembered and never taken for the next one's opponent.
// The catching demos (Juniper's Minccino vs a Patrat, Bianca's Lillipup vs a Purrloin, Lv 2) aren't the player's battles.
class Battle5
{
    const uint RamBase = 0x02000000, RamSize = 0x400000, PkSize = 220;
    public int MaxSpecies = 649;                                // the highest species id (Boundless Black 2: more)
    bool on;
    readonly List<uint> copies = new List<uint>();
    readonly HashSet<string> stale = new HashSet<string>();
    readonly Dictionary<uint, uint> structAt = new Dictionary<uint, uint>();   // PID → its battle struct
    DateTime lastScan = DateTime.MinValue, lastStructScan = DateTime.MinValue;
    public string Info = "";                                   // testing: what was found

    List<LiveMon> Copy(LiveReader lr, uint at)
    {
        byte[] h = lr.Bytes(at, 8);
        uint cap = BitConverter.ToUInt32(h, 0), count = BitConverter.ToUInt32(h, 4);
        if (cap != 6 && cap != 0 || count < 1 || count > 6) return null;
        byte[] all = lr.Bytes(at + 8, (int)(PkSize * count));
        List<LiveMon> l = new List<LiveMon>();
        for (int i = 0; i < count; i++)
        {
            byte[] d = new byte[PkSize];
            Array.Copy(all, i * PkSize, d, 0, PkSize);
            LiveMon m = LiveReader.Mon(d, true);
            if (m == null || m.Species == 0 || m.Species > MaxSpecies) return null;
            l.Add(m);
        }
        return l;
    }
    static string Key(uint at, List<LiveMon> l) { return at.ToString("X") + "#" + string.Join(",", l.Select(m => m.Pid.ToString("X") + ":" + m.Hp)); }

    void Scan(LiveReader lr)
    {
        lastScan = DateTime.UtcNow;
        byte[] all = lr.Bytes(RamBase, (int)RamSize);
        copies.Clear();
        for (int o = 0; o + 8 + PkSize <= all.Length && copies.Count < 24; o += 4)
        {
            uint cap = BitConverter.ToUInt32(all, o), count = BitConverter.ToUInt32(all, o + 4);
            if (cap != 6 && cap != 0 || count < 1 || count > 6) continue;
            if (BitConverter.ToUInt32(all, o + 8) == 0 && BitConverter.ToUInt16(all, o + 14) == 0) continue;     // no PID, no checksum
            byte[] d = new byte[PkSize];
            Array.Copy(all, o + 8, d, 0, PkSize);
            LiveMon m = LiveReader.Mon(d, true);
            if (m != null && m.Species > 0 && m.Species <= MaxSpecies) copies.Add(RamBase + (uint)o);
        }
    }

    // the battle structs of the opponent's Pokémon: their live HP. A struct's pointer leads to its Pokémon in one of the
    // battle's copies of the party (there are several), whose first u32 is the PID – that tells whose struct it is
    bool StructOk(LiveReader lr, uint sa, LiveMon m)
    {
        uint p = lr.U32(sa - 0x0C);
        if (!lr.In(p, 4) || lr.U32(p) != m.Pid) return false;
        byte[] b = lr.Bytes(sa, 6);
        int sp = BitConverter.ToUInt16(b, 0), max = BitConverter.ToUInt16(b, 2), hp = BitConverter.ToUInt16(b, 4);
        return sp == m.Species && max > 0 && max <= 999 && hp <= max;
    }
    void Structs(LiveReader lr, List<LiveMon> mons)
    {
        List<LiveMon> missing = mons.Where(m => { uint sa; return !structAt.TryGetValue(m.Pid, out sa) || !StructOk(lr, sa, m); }).ToList();
        foreach (LiveMon m in missing) structAt.Remove(m.Pid);
        if (missing.Count == 0 || (DateTime.UtcNow - lastStructScan).TotalSeconds < 2) return;
        lastStructScan = DateTime.UtcNow;
        const uint from = 0x02200000;
        byte[] heap = lr.Bytes(from, 0x200000);
        for (int o = 0x0C; o + 6 <= heap.Length; o += 2)
        {
            int sp = BitConverter.ToUInt16(heap, o);
            foreach (LiveMon m in missing)
                if (m.Species == sp && !structAt.ContainsKey(m.Pid) && StructOk(lr, from + (uint)o, m)) structAt[m.Pid] = from + (uint)o;
        }
    }

    public void Read(LiveReader lr, LiveState s)
    {
        if (!s.InBattle)
        {
            if (on)
            {   // over: what every copy holds now is the last battle's
                foreach (uint at in copies) { List<LiveMon> l = Copy(lr, at); if (l != null) stale.Add(Key(at, l)); }
                if (stale.Count > 64) stale.Clear();
                on = false; copies.Clear(); structAt.Clear();
            }
            return;
        }
        if (!on) { on = true; copies.Clear(); structAt.Clear(); lastScan = lastStructScan = DateTime.MinValue; }
        Dictionary<uint, int> own = new Dictionary<uint, int>();
        foreach (LiveMon m in s.Party) own[m.Pid] = m.Species;
        Func<LiveMon, bool> ours = m => { int sp; return own.TryGetValue(m.Pid, out sp) && sp == m.Species; };
        List<KeyValuePair<uint, List<LiveMon>>> foreign = new List<KeyValuePair<uint, List<LiveMon>>>();
        for (int pass = 0; pass < 2 && foreign.Count == 0; pass++)
        {
            if (pass == 1 || copies.Count == 0)
            {
                if ((DateTime.UtcNow - lastScan).TotalSeconds < 1) break;
                Scan(lr);
            }
            foreach (uint at in copies)
            {
                List<LiveMon> l = Copy(lr, at);
                if (l == null || stale.Contains(Key(at, l)) || l.Any(ours)) continue;
                foreign.Add(new KeyValuePair<uint, List<LiveMon>>(at, l));
            }
        }
        if (foreign.Count == 0) return;
        // a catching demo: two one-Pokémon parties, a Lv 2 Patrat / Purrloin / Lillipup and the NPC's Minccino / Lillipup
        List<LiveMon> ones = foreign.Where(x => x.Value.Count == 1).Select(x => x.Value[0]).ToList();
        LiveMon demoWild = ones.FirstOrDefault(m => m.Level == 2 && (m.Species == 504 || m.Species == 506 || m.Species == 509));
        if (demoWild != null && ones.Any(m => m != demoWild && m.Level >= 5 && (m.Species == 572 || m.Species == 506))) return;
        KeyValuePair<uint, List<LiveMon>> foe = foreign.OrderByDescending(x => x.Value.Count).First();
        Structs(lr, foe.Value);
        Info = "copies " + copies.Count + ", foreign " + foreign.Count + ", foe copy " + foe.Key.ToString("X8") + ", structs " + string.Join(" ", structAt.Values.Select(v => v.ToString("X8")));
        s.Trainer = !foe.Value.All(m => m.OtId == s.TrainerId);
        for (int i = 0; i < foe.Value.Count; i++)
        {
            LiveMon m = foe.Value[i];
            int hp = m.Hp, max = m.MaxHp; uint sa;
            if (structAt.TryGetValue(m.Pid, out sa))
            {
                byte[] b = lr.Bytes(sa, 14);
                int sp = BitConverter.ToUInt16(b, 0), smax = BitConverter.ToUInt16(b, 2), shp = BitConverter.ToUInt16(b, 4);
                if (sp == m.Species && smax > 0 && shp <= smax) { hp = shp; max = smax; }
            }
            if (s.FoeSpecies == 0) { s.FoeSpecies = m.Species; s.FoeLevel = m.Level; s.FoeHp = hp; s.FoeMaxHp = max; }
            s.Foes.Add(new[] { i, m.Species, m.Level, hp, max });
        }
    }
}

// Changing a party Pokémon in the game's memory (several Rare Candies at once): decrypt, change, fix the checksum, encrypt
// again. Gen 5 PK5: 136 stored bytes keyed by the checksum (block order by the PID) + 84 party bytes keyed by the PID;
// Gen 6 / 7 PK6 / PK7: 232 stored + 28 party bytes, both keyed by the encryption constant (PKHeX's layouts).
static class PkEdit
{
    public class Layout { public int Stored, Block, Moves, Pp, Level, Hp, Stats; public bool Gen5; }
    // party offsets are from the end of the stored part: status u32, level, …, HP, then max HP Atk Def Spe SpA SpD
    public static readonly Layout G5 = new Layout { Stored = 136, Block = 32, Moves = 0x28, Pp = 0x30, Level = 4, Hp = 6, Stats = 8, Gen5 = true };
    public static readonly Layout G67 = new Layout { Stored = 232, Block = 56, Moves = 0x5A, Pp = 0x62, Level = 4, Hp = 8, Stats = 10 };
    const int Exp = 0x10;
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
    static int U16(byte[] d, int o) { return BitConverter.ToUInt16(d, o); }
    public static bool Same(byte[] a, int ai, byte[] b, int bi, int n) { for (int k = 0; k < n; k++) if (a[ai + k] != b[bi + k]) return false; return true; }
    static void Put16(byte[] d, int o, int v) { d[o] = (byte)v; d[o + 1] = (byte)(v >> 8); }

    // the bytes as they are in memory -> plain (blocks in ABCD order, party part decrypted); null if the checksum is wrong
    public static byte[] Open(byte[] raw, Layout l)
    {
        byte[] d = (byte[])raw.Clone();
        uint key = BitConverter.ToUInt32(d, 0);
        ushort chk = BitConverter.ToUInt16(d, 6);
        Crypt(d, 8, l.Stored, l.Gen5 ? chk : key);
        Crypt(d, l.Stored, d.Length, key);
        byte[] o = (byte[])d.Clone();
        string order = Orders[(int)(((key >> 13) & 31) % 24)];
        for (int k = 0; k < 4; k++) Array.Copy(d, 8 + k * l.Block, o, 8 + "ABCD".IndexOf(order[k]) * l.Block, l.Block);
        int sum = 0;
        for (int i = 8; i < l.Stored; i += 2) sum += U16(o, i);
        return (ushort)sum == chk ? o : null;
    }
    // plain -> the bytes for memory, with a new checksum
    public static byte[] Close(byte[] o, Layout l)
    {
        int sum = 0;
        for (int i = 8; i < l.Stored; i += 2) sum += U16(o, i);
        Put16(o, 6, (ushort)sum);
        uint key = BitConverter.ToUInt32(o, 0);
        byte[] d = (byte[])o.Clone();
        string order = Orders[(int)(((key >> 13) & 31) % 24)];
        for (int k = 0; k < 4; k++) Array.Copy(o, 8 + "ABCD".IndexOf(order[k]) * l.Block, d, 8 + k * l.Block, l.Block);
        Crypt(d, 8, l.Stored, l.Gen5 ? (ushort)sum : key);
        Crypt(d, l.Stored, d.Length, key);
        return d;
    }

    // a new level: EXP, level and stats (Showdown order HP Atk Def SpA SpD Spe); HP goes up by what max HP gains, as a Rare
    // Candy does. Fainted Pokémon aren't raised (a Nuzlocke's dead stay dead).
    public static string LevelUp(byte[] o, Layout l, int level, uint exp, int[] sd)
    {
        int e = l.Stored, old = o[e + l.Level], hp = U16(o, e + l.Hp), max = U16(o, e + l.Stats);
        if (sd == null || sd.Length < 6 || sd.Any(x => x < 1 || x > 999)) return "Its stats didn't work out";
        if (level <= old || level > 100) return "It's already level " + old;
        if (hp == 0) return "It has fainted";
        int[] g = { sd[0], sd[1], sd[2], sd[5], sd[3], sd[4] };   // the game's order: HP Atk Def Spe SpA SpD
        o[Exp] = (byte)exp; o[Exp + 1] = (byte)(exp >> 8); o[Exp + 2] = (byte)(exp >> 16); o[Exp + 3] = (byte)(exp >> 24);
        o[e + l.Level] = (byte)level;
        for (int k = 0; k < 6; k++) Put16(o, e + l.Stats + 2 * k, g[k]);
        Put16(o, e + l.Hp, Math.Min(g[0], hp + Math.Max(0, g[0] - max)));
        return null;
    }
    // a move into a slot (0-3) with full PP and no PP Ups
    public static string SetMove(byte[] o, Layout l, int slot, int move, int pp)
    {
        if (slot < 0 || slot > 3 || move <= 0 || move > 1000) return "That move doesn't fit";
        for (int k = 0; k < 4; k++) if (k != slot && U16(o, l.Moves + 2 * k) == move) return "It already knows that move";
        if (slot > 0 && U16(o, l.Moves + 2 * (slot - 1)) == 0) return "That move doesn't fit";   // no gaps
        Put16(o, l.Moves + 2 * slot, move);
        o[l.Pp + slot] = (byte)Math.Max(1, Math.Min(64, pp));
        o[l.Pp + 4 + slot] = 0;
        return null;
    }
}
