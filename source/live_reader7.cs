// Weshonator 3000 – reads the running 3DS game's state (Gen 7: Sun / Moon, Ultra Sun / Ultra Moon) from the emulator's RAM.
// The Azahar core publishes only a few regions at load (SET_MEMORY_MAPS: the stack, VRAM), before the game sets up its
// heaps. The stack's memory is a piece of the emulated FCRAM, which the core keeps as one block (256 MB + the C++ heap's
// block header): Windows tells us where that block starts and how big it is, so we can read all of FCRAM. The linear
// heap (0x30000000, also 0x14000000 on old titles) maps straight onto FCRAM, and that's where Gen 7 keeps its game data.
// Built with app_launcher.cs (C# 5, .NET Framework 4).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

class MemRegion { public uint Start, Len; public IntPtr Ptr; }

static class Fcram
{
    [StructLayout(LayoutKind.Sequential)]
    struct Mbi { public IntPtr BaseAddress, AllocationBase; public uint AllocationProtect, Pad; public IntPtr RegionSize; public uint State, Protect, Type, Pad2; }
    [DllImport("kernel32.dll")] static extern IntPtr VirtualQuery(IntPtr address, out Mbi info, IntPtr length);

    // FCRAM's start and size from a pointer into it (a page-aligned piece of FCRAM, like the stack's backing memory)
    public static bool Find(IntPtr inside, out IntPtr start, out long size)
    {
        start = IntPtr.Zero; size = 0;
        if (IntPtr.Size != 8 || inside == IntPtr.Zero) return false;
        Mbi m;
        IntPtr mbi = (IntPtr)Marshal.SizeOf(typeof(Mbi));
        if (VirtualQuery(inside, out m, mbi) == IntPtr.Zero || m.State != 0x1000) return false;     // committed
        // the whole allocation: reserved guard pages, then the committed block (Windows may list it in pieces)
        long alloc = m.AllocationBase.ToInt64(), region = 0, end = 0;
        for (long a = alloc; ; )
        {
            if (VirtualQuery((IntPtr)a, out m, mbi) == IntPtr.Zero || m.AllocationBase.ToInt64() != alloc) break;
            long next = a + m.RegionSize.ToInt64();
            if (m.State == 0x1000) { if (region == 0 || a != end) { if (inside.ToInt64() >= a) region = a; else break; } end = next; }
            else if (region != 0) break;
            a = next;
        }
        if (region == 0 || inside.ToInt64() >= end) return false;
        long head = (inside.ToInt64() - region) & 0xFFF;                                // the heap block's header before the data
        start = (IntPtr)(region + head); size = end - region - head;
        if (size > 0x10000000) size = 0x10000000;
        return size >= 0x8000000;
    }

    // Loading a save state makes Azahar build its whole system anew, FCRAM too: a new block, maybe somewhere else, and the
    // old one freed (reading it crashed the game a few seconds after a quick load). The core doesn't send its memory map
    // again, so FCRAM is looked for: a private block of the old size whose heap header sits where the old one's did.
    // inside: a pointer the old block held (the stack's) – a new block that holds it too wins.
    public static bool Relocate(IntPtr oldStart, long oldSize, IntPtr inside, out IntPtr start, out long size, out int found)
    {
        start = IntPtr.Zero; size = 0; found = 0;
        if (IntPtr.Size != 8) return false;
        long head = oldStart.ToInt64() & 0xFFF;
        IntPtr mbi = (IntPtr)Marshal.SizeOf(typeof(Mbi));
        List<long> hits = new List<long>();
        long a = 0x10000, runStart = 0, runEnd = 0, runAlloc = -1;
        Action endRun = () =>
        {
            long len = runEnd - runStart - head;
            if (runAlloc >= 0 && len >= oldSize && len < oldSize + 0x100000) hits.Add(runStart + head);
        };
        while (a < 0x7FFFFFFF0000L)
        {
            Mbi m;
            if (VirtualQuery((IntPtr)a, out m, mbi) == IntPtr.Zero) break;
            long next = m.BaseAddress.ToInt64() + m.RegionSize.ToInt64();
            if (next <= a) break;
            bool committedPrivate = m.State == 0x1000 && m.Type == 0x20000;                    // MEM_COMMIT, MEM_PRIVATE
            if (committedPrivate && runAlloc == m.AllocationBase.ToInt64() && runEnd == a) runEnd = next;
            else
            {
                endRun();
                if (committedPrivate) { runAlloc = m.AllocationBase.ToInt64(); runStart = a; runEnd = next; } else runAlloc = -1;
            }
            a = next;
        }
        endRun();
        found = hits.Count;
        if (hits.Count == 0) return false;
        long pick = hits.Count == 1 ? hits[0] : -1;
        long p = inside.ToInt64();
        foreach (long h in hits) if (p >= h && p < h + oldSize) pick = h;
        if (pick < 0) return false;                               // several blocks like it, none known: better none than a wrong one
        start = (IntPtr)pick; size = oldSize;
        return true;
    }
}

// what the emulator asks of a game's live reader (Gen 5: LiveReader, Gen 7: LiveReader7)
interface IGameReader
{
    LiveState Read();
    bool GiveItem(int item, int count);
    bool SetMoney(uint money);
}

// Ultra Sun / Ultra Moon. The game keeps its save data in the linear heap, block after block (the save file's blocks
// without their 0x200 padding): the boxes and the trainer are read there (party block at 0x330128E4 on Ultra Moon; the
// others at fixed distances; searched for if it's elsewhere). The party itself is read from the game's live Pokémon
// objects (0x33F7FA44, 0x1E4 apart, the stored 232 bytes then the encrypted party stats at +0x158), the zone the player
// stands in (u16 at 0x33F6D74A, after a u16 4 on Route 1; the ROM's zone table names it), the in-battle and trainer-
// battle flags (0x33FC1F65 / 0x33FC1F44) and the battlers (0x30002770, 816 bytes each, unencrypted: species +4, max HP
// +6, HP +8, level +0x10, battle slot +0x11 – the opponents from slot 12): addresses as souldew's address notes list them (Citra-Tracker, Pokemon Stream Tool, souldew's own
// scans in Ultra Sun), checked here in Ultra Moon.
class LiveReader7 : IGameReader
{
    const uint Linear = 0x30000000;
    const uint PartyAt = 0x330128E4;                          // party block: 6 x 260-byte PK7 + the count (u32 at +0x618)
    const int MyStatus = -0xCC, Boxes = 0x31CC;               // other blocks, relative to the party
    const uint LiveParty = 0x33F7FA44, ZoneAt = 0x33F6D74A, BattleAt = 0x33FC1F65, TrainerAt = 0x33FC1F44, BattleBase = 0x30002770;
    readonly IntPtr fcram; readonly long size;
    volatile uint party = PartyAt;
    DateTime lastSearch = DateTime.MinValue;
    int reads;
    List<LiveMon> lastBoxes = new List<LiveMon>();

    public LiveReader7(IntPtr fcram, long size)
    {
        this.fcram = fcram; this.size = size;
        string t = Environment.GetEnvironmentVariable("WESH_PARTYAT");             // testing: start somewhere else
        if (!string.IsNullOrEmpty(t)) party = Convert.ToUInt32(t, 16);
    }

    // before a save state is loaded (FCRAM is freed then): no more searches, and a running one is waited for
    public void Stop()
    {
        stopped = true;
        for (int i = 0; i < 300 && searching; i++) System.Threading.Thread.Sleep(10);
    }

    bool In(uint a, int n) { return a >= Linear && (long)(a - Linear) + n <= size; }
    uint U32(uint a) { return In(a, 4) ? (uint)Marshal.ReadInt32(fcram, (int)(a - Linear)) : 0; }
    int U16(uint a) { return In(a, 2) ? (ushort)Marshal.ReadInt16(fcram, (int)(a - Linear)) : 0; }
    byte[] Bytes(uint a, int n) { byte[] b = new byte[n]; if (In(a, n)) Marshal.Copy(fcram + (int)(a - Linear), b, 0, n); return b; }

    bool PartyOk(uint at)
    {
        uint n = U32(at + 0x618);
        return n >= 1 && n <= 6 && Mon(Bytes(at, 260), true) != null;
    }

    // the party isn't where Ultra Moon keeps it (or there's none yet: a new game): look through the linear heap's first
    // 64 MB on a worker thread, every 30 seconds at most, so the game never waits for it
    volatile bool searching, stopped;
    void Search()
    {
        if (stopped || searching || (DateTime.UtcNow - lastSearch).TotalSeconds < 30) return;
        lastSearch = DateTime.UtcNow; searching = true;
        System.Threading.ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                int len = (int)Math.Min(size, 0x4000000);
                byte[] all = new byte[len];
                Marshal.Copy(fcram, all, 0, len);
                byte[] slot = new byte[260];
                for (int o = 0; o + 0x61C <= len; o += 4)
                {
                    uint n = BitConverter.ToUInt32(all, o + 0x618);
                    if (n < 1 || n > 6 || BitConverter.ToUInt16(all, o + 6) == 0) continue;
                    Array.Copy(all, o, slot, 0, 260);
                    LiveMon m = Mon(slot, true);
                    if (m == null || m.Species == 0) continue;
                    party = Linear + (uint)o;
                    Log.Write("3DS live data: party found at " + party.ToString("X8"));
                    return;
                }
            }
            catch { }
            finally { searching = false; }
        });
    }

    // the live party: up to 6 objects; an empty or stale slot ends it
    List<LiveMon> Party(List<LiveMon> boxes)
    {
        List<LiveMon> l = new List<LiveMon>();
        for (int i = 0; i < 6; i++)
        {
            uint a = LiveParty + (uint)(0x1E4 * i);
            byte[] raw = new byte[260];
            Array.Copy(Bytes(a, 232), raw, 232);
            Array.Copy(Bytes(a + 0x158, 28), 0, raw, 232, 28);
            LiveMon m = Mon(raw, true);
            if (m == null || m.Species == 0) break;
            if (boxes.Any(b => b.Pid == m.Pid) || l.Any(p => p.Pid == m.Pid)) break;   // left behind by a deposit
            l.Add(m);
        }
        return l;
    }

    public LiveState Read()
    {
        LiveState s = new LiveState();
        bool saveOk = PartyOk(party);
        if (reads++ % 4 == 0 && saveOk)
        {   // the PC: 32 boxes x 30
            List<LiveMon> boxes = new List<LiveMon>();
            byte[] all = Bytes((uint)(party + Boxes), 32 * 30 * 232);
            for (int b = 0; b < 32; b++)
                for (int k = 0; k < 30; k++)
                {
                    int o = (b * 30 + k) * 232;
                    if (BitConverter.ToUInt32(all, o) == 0 && BitConverter.ToUInt16(all, o + 6) == 0) continue;
                    byte[] d = new byte[232];
                    Array.Copy(all, o, d, 0, 232);
                    LiveMon m = Mon(d, false);
                    if (m == null || m.Species == 0) continue;
                    m.Box = b + 1; m.Slot = k + 1;
                    boxes.Add(m);
                }
            lastBoxes = boxes;
        }
        s.Boxes = lastBoxes;
        // the party: the game's live Pokémon objects (a new game's save data has no party until the first save)
        s.Party = Party(lastBoxes);
        if (s.Party.Count == 0)
        {
            if (!saveOk) { Search(); return s; }                    // not playing yet, or kept elsewhere (another version)
            int count = (int)U32(party + 0x618);
            for (int i = 0; i < count; i++)
            {
                LiveMon m = Mon(Bytes(party + (uint)(260 * i), 260), true);
                if (m == null) return s;                            // half-written: next read
                s.Party.Add(m);
            }
        }
        s.Ok = s.Party.Count > 0;
        // the trainer: TID + SID from the save data; a new game before its first save: the starter's (always the player's)
        s.TrainerId = U32((uint)(party + MyStatus));
        if (s.TrainerId == 0 || !s.Party.Concat(s.Boxes).Any(m => m.OtId == s.TrainerId)) s.TrainerId = s.Party[0].OtId;
        s.Zone = U16(ZoneAt);
        s.Balls = Balls();
        s.InBattle = In(BattleAt, 1) && Marshal.ReadByte(fcram, (int)(BattleAt - Linear)) != 0;
        if (s.InBattle)
        {   // the battlers (unencrypted, 816 bytes each from 0x30002770): the opponents sit in slots 12+
            s.Trainer = In(TrainerAt, 1) && Marshal.ReadByte(fcram, (int)(TrainerAt - Linear)) != 0;
            byte[] bt = Bytes(BattleBase, 816 * 24);
            for (int i = 0; i < 24; i++)
            {
                int o = i * 816, sp = BitConverter.ToUInt16(bt, o + 4), max = BitConverter.ToUInt16(bt, o + 6), hp = BitConverter.ToUInt16(bt, o + 8), lv = bt[o + 0x10], slot = bt[o + 0x11];
                if (slot < 12 || sp == 0 || sp > 807 || max == 0 || max > 999 || hp > max || lv < 1 || lv > 100) continue;
                if (s.FoeSpecies == 0) { s.FoeSpecies = sp; s.FoeLevel = lv; s.FoeHp = hp; s.FoeMaxHp = max; }
                s.Foes.Add(new[] { i, sp, lv, hp, max });
            }
        }
        return s;
    }

    // the kinds of Poké Ball in the bag (Items pocket)
    List<int> Balls()
    {
        List<int> l = new List<int>();
        byte[] items = Bytes((uint)(party + Bag), 427 * 4);
        for (int i = 0; i < 427; i++)
        {
            uint v = BitConverter.ToUInt32(items, 4 * i);
            int id = (int)(v & 0x3FF), n = (int)((v >> 10) & 0x3FF);
            if (n > 0 && LiveReader.BallIds.Contains(id) && !l.Contains(id)) l.Add(id);
        }
        return l;
    }

    // ---- cheats: the bag (MyItem block) and the money (Misc block) of the save data in RAM, which the game plays from.
    // Pockets as PKHeX's PlayerBag7USUM: slots of one u32 = item (bits 0-9) | count (10-19). Rare Candy and the revives
    // go into Medicine, Poké Balls and repels into Items.
    const int Bag = -0xFB0, Misc = 0x2928;                     // relative to the party block
    static readonly HashSet<int> Medicine = new HashSet<int>(Enumerable.Range(17, 38).Concat(new[] { 65, 66, 67, 134, 504, 591, 645, 708, 709, 852 }).Concat(Enumerable.Range(565, 7)));
    public bool GiveItem(int item, int count)
    {
        if ((!PartyOk(party) && Party(lastBoxes).Count == 0) || item <= 0 || item > 1023) return false;
        bool med = Medicine.Contains(item);
        uint at = (uint)(party + Bag) + (med ? 0xB74u : 0u);
        int slots = med ? 60 : 427, free = -1;
        count = Math.Max(1, Math.Min(999, count));
        for (int i = 0; i < slots; i++)
        {
            uint v = U32(at + (uint)(4 * i));
            if ((v & 0x3FF) == item) { Write32(at + (uint)(4 * i), (v & ~(0x3FFu << 10)) | ((uint)count << 10)); return true; }
            if (v == 0 && free < 0) free = i;
        }
        if (free < 0) return false;
        Write32(at + (uint)(4 * free), (uint)item | ((uint)count << 10));
        return true;
    }
    public bool SetMoney(uint money)
    {
        if (!PartyOk(party) && Party(lastBoxes).Count == 0) return false;
        Write32((uint)(party + Misc) + 4, Math.Min(money, 9999999u));
        return true;
    }
    // the game's options (Config block, u32 right after FieldMenu: 0x2B78 past the party block on Ultra Moon; checked
    // against a save): bits 0-1 text speed (2 = fast), bit 3 battle style (1 = Set). The game plays from this copy, so
    // it applies at once – also in a new game that hasn't been saved yet. Only written when it looks like the options.
    const int Config = 0x2B78;
    public string SetOptions(bool battleSet, bool textFast)
    {
        if (!PartyOk(party)) return null;
        uint a = (uint)(party + Config), v = U32(a), n = v;
        if ((v & 0xFFFFFFC0u) != 0x20000u) return null;
        if (battleSet) n |= 8;
        if (textFast) n = (n & ~3u) | 2;
        if (n == v) return "";
        Write32(a, n);
        return (battleSet && (v & 8) == 0 ? "battle style Set " : "") + (textFast && (v & 3) != 2 ? "text speed Fast" : "");
    }
    void Write32(uint a, uint v) { if (In(a, 4)) Marshal.WriteInt32(fcram, (int)(a - Linear), (int)v); }
    // where the bag says an item is (for checking a cheat): count, or -1
    public int ItemCount(int item)
    {
        bool med = Medicine.Contains(item);
        uint at = (uint)(party + Bag) + (med ? 0xB74u : 0u);
        for (int i = 0; i < (med ? 60 : 427); i++) { uint v = U32(at + (uint)(4 * i)); if ((v & 0x3FF) == item) return (int)((v >> 10) & 0x3FF); }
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

    // a PK7 (232 stored / 260 party bytes; PKHeX's layout), decrypted and checked; null if the checksum doesn't match.
    // Pid holds the encryption constant: it never changes and tells two Pokémon apart.
    public static LiveMon Mon(byte[] raw, bool party)
    {
        byte[] d = (byte[])raw.Clone();
        uint ec = BitConverter.ToUInt32(d, 0);
        ushort chk = BitConverter.ToUInt16(d, 6);
        Crypt(d, 8, 232, ec);
        byte[] o = (byte[])d.Clone();
        string order = Orders[(int)(((ec >> 13) & 31) % 24)];
        for (int k = 0; k < 4; k++) Array.Copy(d, 8 + k * 56, o, 8 + "ABCD".IndexOf(order[k]) * 56, 56);
        int sum = 0;
        for (int i = 8; i < 232; i += 2) sum += BitConverter.ToUInt16(o, i);
        if ((ushort)sum != chk) return null;
        int species = BitConverter.ToUInt16(o, 0x08);
        if (species > 1000) return null;
        uint iv = BitConverter.ToUInt32(o, 0x74);
        LiveMon m = new LiveMon {
            Pid = ec, OtId = BitConverter.ToUInt32(o, 0x0C), Species = species, Form = o[0x1D] >> 3, Item = BitConverter.ToUInt16(o, 0x0A),
            Met = BitConverter.ToUInt16(o, 0xDA), Egg = ((iv >> 30) & 1) != 0, Party = party, Exp = BitConverter.ToUInt32(o, 0x10),
            Ability = o[0x14], Nature = o[0x1C] };
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < 12; i++) { int c = BitConverter.ToUInt16(o, 0x40 + 2 * i); if (c == 0) break; sb.Append((char)c); }
        m.Nick = sb.ToString();
        for (int k = 0; k < 4; k++) m.Moves[k] = BitConverter.ToUInt16(o, 0x5A + 2 * k);
        int[] ivA = new int[6], evA = new int[6];
        for (int k = 0; k < 6; k++) { ivA[k] = (int)((iv >> (5 * k)) & 31); evA[k] = o[0x1E + k]; }
        // data order HP Atk Def Spe SpA SpD -> HP Atk Def SpA SpD Spe
        m.Ivs = new[] { ivA[0], ivA[1], ivA[2], ivA[4], ivA[5], ivA[3] }; m.Evs = new[] { evA[0], evA[1], evA[2], evA[4], evA[5], evA[3] };
        if (party)
        {
            if (raw.Length < 260) return null;
            byte[] ext = (byte[])raw.Clone();
            Crypt(ext, 232, 260, ec);                               // the party stats: their own key stream from the start
            m.Level = ext[0xEC]; m.Hp = BitConverter.ToUInt16(ext, 0xF0); m.MaxHp = BitConverter.ToUInt16(ext, 0xF2);
            if (m.Level < 1 || m.Level > 100 || m.MaxHp == 0 || m.Hp > m.MaxHp) return null;
        }
        return m;
    }
}
