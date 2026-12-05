// Weshonator 3000 – reads the running game's state from the emulator's RAM (Gen 5, DS main RAM 0x02000000, 4 MB):
// party, PC boxes, the zone the player is in and whether a battle runs. Addresses: NDS-Ironmon-Tracker (community)
// as checked by souldew (addresses.json, live/location.mjs); the Pokémon structs are the save file's (PK5, PKHeX).
// Built with app_launcher.cs (C# 5, .NET Framework 4).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

class LiveMon
{
    public uint Pid, OtId, Exp; public int Species, Form, Level, Hp, MaxHp, Met, Item, Nature, Ability; public bool Egg, Party; public string Nick;
    public int[] Moves = new int[4], Ivs = new int[6], Evs = new int[6];            // IVs / EVs in Showdown order (HP Atk Def SpA SpD Spe)
    public int Box = -1, Slot = -1;
}

class LiveState
{
    public bool Ok;                                             // a valid party was read
    public List<LiveMon> Party = new List<LiveMon>();
    public List<LiveMon> Boxes = new List<LiveMon>();          // filled every few reads
    public int Zone = -1; public bool InBattle;
    public uint TrainerId;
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
    readonly bool b2w2, white;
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
        b2w2 = code.StartsWith("IRE") || code.StartsWith("IRD");
        white = code.StartsWith("IRA") || code.StartsWith("IRD");
    }

    bool In(uint a, int n) { return a >= Base && a + n <= Base + Size; }
    uint U32(uint a) { return In(a, 4) ? (uint)Marshal.ReadInt32(ram, (int)(a - Base)) : 0; }
    int U16(uint a) { return In(a, 2) ? (ushort)Marshal.ReadInt16(ram, (int)(a - Base)) : 0; }
    byte[] Bytes(uint a, int n) { byte[] b = new byte[n]; if (In(a, n)) Marshal.Copy(ram + (int)(a - Base), b, 0, n); return b; }

    // the game's save data in RAM: B2/W2 through the pointer at 0x02000024, B/W (English) at a fixed address.
    // ramSave + x = where save-file offset x lives (party: save 0x18E08 ↔ RAM)
    uint SaveBase()
    {
        if (b2w2)
        {
            uint p = U32(0x02000024);
            if ((p & 0xFF000000) != 0x02000000) return 0;
            return Base + (p & 0xFFFFFF) + 0x19728 - 0x18E08;
        }
        return (white ? 0x022349D4u : 0x022349B4u) - 0x18E08;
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
        // B/W keep a copy of the zone's header, found by comparing with the ROM's table
        if (b2w2)
        {
            uint p = U32(0x02000024);
            int z = U16(Base + (p & 0xFFFFFF) + 0x41B5C);
            s.Zone = zoneTable == null || (z + 1) * 48 <= zoneTable.Length ? z : -1;
        }
        else s.Zone = zoneTable != null ? ReadZone() : -1;
        int flag = U16(b2w2 ? (white ? 0x021B5178u : 0x021B5138u) : (white ? 0x021D07B8u : 0x021D0798u));
        s.InBattle = flag == 0x2100 || flag == 0x2101;
        // the PC: every few reads (720 slots to decrypt)
        if (reads++ % 4 == 0)
        {
            List<LiveMon> boxes = new List<LiveMon>();
            for (int b = 0; b < 24; b++)
                for (int k = 0; k < 30; k++)
                {
                    byte[] d = Bytes(sb + 0x400 + (uint)(0x1000 * b + 136 * k), 136);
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
    static LiveMon Mon(byte[] raw, bool party)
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
            Item = BitConverter.ToUInt16(o, 0x0A), Met = BitConverter.ToUInt16(o, 0x80), Egg = ((iv >> 30) & 1) != 0, Party = party };
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < 10; i++) { int c = BitConverter.ToUInt16(o, 0x48 + 2 * i); if (c == 0xFFFF || c == 0) break; sb.Append(c == 0x246E ? '♀' : c == 0x246D ? '♂' : (char)c); }
        m.Nick = sb.ToString();
        m.Exp = BitConverter.ToUInt32(o, 0x10); m.Ability = o[0x15]; m.Nature = o[0x41];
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
            if (m.Level < 1 || m.Level > 100 || m.MaxHp == 0 || m.Hp > m.MaxHp) return null;
        }
        return m;
    }
}
