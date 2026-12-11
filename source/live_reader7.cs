// Weshonator 3000 – reads the running 3DS game's state (Gen 6: X / Y, Omega Ruby / Alpha Sapphire; Gen 7: Sun / Moon, Ultra Sun / Ultra Moon) from the emulator's RAM.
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
    int ItemCount(int item);
    bool TakeItem(int item, int count);                                         // fewer of an item (never all of them)
    string EditMon(uint pid, Func<byte[], PkEdit.Layout, string> change);     // a party Pokémon; null = done, else why not
}

// Where a 3DS Pokémon game keeps what the live reader reads. Gen 7 keeps its save data in the linear heap
// (0x30000000 = FCRAM + 0), block after block: the "anchor" is the party block (6 x 260-byte PK7 + the count at
// +0x618); the other blocks sit at fixed distances from it. Gen 6 (X / Y) keeps it in the game's own heap (0x08000000,
// somewhere in FCRAM: found by the heap's own pointers, see LiveReader7.Calibrate); its anchor is the trainer (MyStatus).
// Sources: souldew's address notes (Citra-Tracker, Pokemon Stream Tool, PKMN-NTR, Multi-PokemonFramework, PokeReader),
// PKHeX's block / bag layouts; what was checked where is noted per game.
class Mem3ds
{
    public string Name; public int Gen = 7, MaxSpecies = 807;
    public uint Anchor;                                       // gen 7: the party block; gen 6: MyStatus (version 1.0)
    public int MyStatus, Boxes, Bag, Money, Config = int.MinValue;   // relative to the anchor
    public int ItemSlots, MedOff, MedSlots;                   // the bag's Items pocket (from Bag) and Medicine pocket
    public uint LiveParty, ZoneAt, BattleAt, TrainerAt, BattleBase, BattleBase2, BattleBase3;
    public int BattlerSize = 816;
    public bool ZoneInSave;                                   // gen 6: the zone is the save data's (moves with the version like it)
    public uint PartyPtrDelta;                                // gen 6: the party order's pointers + this = the Pokémon (ORAS 0x40)
    public uint V15;                                          // gen 6: how far 1.5 moved the save data / live party (0x10)

    // Ultra Sun / Ultra Moon: party block 0x330128E4 (checked in Ultra Moon 1.0); options 0x2B78 past it (checked against a
    // save); live party 0x33F7FA44 (0x1E4 apart, the stored 232 bytes then the encrypted party stats at +0x158); zone u16
    // 0x33F6D74A (after a u16 4); in battle / trainer battle 0x33FC1F65 / 0x33FC1F44; battlers 0x30002770 (816 bytes each,
    // unencrypted: species +4, max HP +6, HP +8, level +0x10, battle slot +0x11 – the opponents from slot 12). Bag as
    // PKHeX's PlayerBag7USUM (Medicine +0xB74). Checked in Ultra Moon (and by souldew in Ultra Sun).
    public static readonly Mem3ds Usum = new Mem3ds { Name = "Ultra Sun / Ultra Moon", MaxSpecies = 807, Anchor = 0x330128E4,
        MyStatus = -0xCC, Boxes = 0x31CC, Bag = -0xFB0, Money = 0x2928 + 4, Config = 0x2B78, ItemSlots = 427, MedOff = 0xB74, MedSlots = 60,
        LiveParty = 0x33F7FA44, ZoneAt = 0x33F6D74A, BattleAt = 0x33FC1F65, TrainerAt = 0x33FC1F44, BattleBase = 0x30002770 };
    // Sun / Moon (1.0 = 1.2): MyStatus 0x330D67D0, bag 0x330D5934, money 0x330D8FC0, box 1 0x330D9838 (PKMN-NTR, MPF,
    // PokeReader agree); the party block MyStatus + 0xCC as in USUM (both 0xC0 long); options at boxes - 0x654 as in USUM
    // (Config, GameTime, BOX keep their size). Live party, zone, battle flags: souldew, checked in Sun 1.0 (US). Bag as
    // PKHeX's PlayerBag7SM (Items 430, Medicine +0xB48, 64 slots). Not checked here (no Sun / Moon to play).
    public static readonly Mem3ds Sm = new Mem3ds { Name = "Sun / Moon", MaxSpecies = 802, Anchor = 0x330D689C,
        MyStatus = -0xCC, Boxes = 0x2F9C, Bag = -0xF68, Money = 0x2724, Config = 0x2948, ItemSlots = 430, MedOff = 0xB48, MedSlots = 64,
        LiveParty = 0x34195E10, ZoneAt = 0x34183CC6, BattleAt = 0x341C8CCD, TrainerAt = 0x341C8CAC, BattleBase = 0x30002770 };
    // X / Y 1.0 (1.5 moves the save data and the live party by +0x10): MyStatus 0x08C79C2C, bag 0x08C67554 (PlayerBag6XY:
    // Items 400 slots of u16 item + u16 count, Medicine +0x968, 64), money 0x08C6A69C, box 1 0x08C861B8, live party
    // 0x08CE1CE8 (0x1E4 apart, as gen 7), options 0x08C7B6C4 (found in a Pokémon Y 1.0 RAM dump: 0x20021, like the save's block 23). Zone u16 0x081828EC; in battle: u32 0x081FB170 = 0x40001; battlers (580 bytes,
    // the gen 7 fields) from 0x08203ED0 in a wild battle, 0x082059E0 in a trainer's, 0x08209D98 in a multi battle (Pokemon
    // Stream Tool). Trainer, money, zone, party and a trainer battle checked in Pokémon Y 1.0 (EU).
    public static readonly Mem3ds Xy = new Mem3ds { Name = "X / Y", Gen = 6, MaxSpecies = 721, Anchor = 0x08C79C2C, V15 = 0x10,
        MyStatus = 0, Boxes = 0x08C861B8 - 0x08C79C2C, Bag = 0x08C67554 - 0x08C79C2C, Money = 0x08C6A69C - 0x08C79C2C,
        ItemSlots = 400, MedOff = 0x968, MedSlots = 64, Config = 0x08C7B6C4 - 0x08C79C2C,
        LiveParty = 0x08CE1CE8, ZoneAt = 0x081828EC, BattleAt = 0x081FB170, BattleBase = 0x08203ED0, BattleBase2 = 0x082059E0, BattleBase3 = 0x08209D98, BattlerSize = 580 };
    // Omega Ruby / Alpha Sapphire 1.0 (1.4 moves the save data and the live party by +0x3FF0, souldew's notes): MyStatus
    // 0x08C7D350, bag 0x08C6AC80 (PlayerBag6AO: Items 400, Medicine +0x970, 64), money 0x08C6DDD0 (the badges right after
    // it), box 1 0x08C9A144 (930 slots), options 0x08C7F914 (0x20021 in a new game, as X / Y), live party 0x08CF727C,
    // battlers from 0x082041FC (wild) / 0x08205D0C (trainer; Pokemon Stream Tool), in battle u32 0x081FB478 = 0x40001
    // (0x40000 outside). The zone: the save data's u16 at 0x08C6A7B2 – it follows every map change and holds in a battle
    // (the live one at 0x08187BD4 reads 0 from the first battle on). Checked in Omega Ruby 1.0 (EU): trainer, money, bag,
    // the starter, Littleroot / its houses / Route 101, the box slots, the first wild battle (Poochyena on Route 101).
    public static readonly Mem3ds Oras = new Mem3ds { Name = "Omega Ruby / Alpha Sapphire", Gen = 6, MaxSpecies = 721, Anchor = 0x08C7D350, V15 = 0x3FF0,
        MyStatus = 0, Boxes = 0x08C9A144 - 0x08C7D350, Bag = 0x08C6AC80 - 0x08C7D350, Money = 0x08C6DDD0 - 0x08C7D350,
        ItemSlots = 400, MedOff = 0x970, MedSlots = 64, Config = 0x08C7F914 - 0x08C7D350,
        LiveParty = 0x08CF727C, PartyPtrDelta = 0x40, ZoneAt = 0x08C6A7B2, ZoneInSave = true, BattleAt = 0x081FB478, BattleBase = 0x082041FC, BattleBase2 = 0x08205D0C,
        BattleBase3 = 0x08205D0C + 0x43B8, BattlerSize = 580 };

    // by title ID (Sun 164800, Moon 175E00, US 1B5000, UM 1B5100, X 055D00, Y 055E00)
    public static Mem3ds For(ulong programId)
    {
        switch ((uint)programId & 0xFFFFFF00u)
        {
            case 0x001B5000: case 0x001B5100: return Usum;
            case 0x00164800: case 0x00175E00: return Sm;
            case 0x00055D00: case 0x00055E00: return Xy;
            case 0x0011C400: case 0x0011C500: return Oras;
        }
        return null;
    }
    public static string GameName(ulong programId)
    {
        switch ((uint)programId & 0xFFFFFF00u)
        {
            case 0x001B5000: return "Ultra Sun"; case 0x001B5100: return "Ultra Moon";
            case 0x00164800: return "Sun"; case 0x00175E00: return "Moon";
            case 0x00055D00: return "X"; case 0x00055E00: return "Y";
            case 0x0011C400: return "Omega Ruby"; case 0x0011C500: return "Alpha Sapphire";
        }
        return null;
    }
}

class LiveReader7 : IGameReader
{
    public readonly Mem3ds M;
    const uint Linear = 0x30000000, Heap6 = 0x08000000;
    readonly IntPtr fcram; readonly long size;
    volatile uint party;                                      // the anchor (gen 7: may be searched for)
    volatile int heap = -1;                                   // gen 6: where the game heap starts in FCRAM (-1 = not found yet)
    uint v15;                                                 // gen 6: 0 on 1.0, 0x10 on 1.5
    DateTime lastSearch = DateTime.MinValue;
    int reads;
    List<LiveMon> lastBoxes = new List<LiveMon>();

    public LiveReader7(IntPtr fcram, long size, Mem3ds m, LiveReader7 before = null)
    {
        this.fcram = fcram; this.size = size; M = m ?? Mem3ds.Usum;
        party = M.Anchor;
        if (before != null && before.M == M) { party = before.party; heap = before.heap; v15 = before.v15; }   // a loaded save state: same RAM layout
        string t = Environment.GetEnvironmentVariable("WESH_PARTYAT");             // testing: start somewhere else
        if (!string.IsNullOrEmpty(t)) party = Convert.ToUInt32(t, 16);
    }

    // before a save state is loaded (FCRAM is freed then): no more searches, and a running one is waited for
    public void Stop()
    {
        stopped = true;
        for (int i = 0; i < 300 && searching; i++) System.Threading.Thread.Sleep(10);
    }

    // a game address -> offset in FCRAM (-1: not there)
    long Off(uint a, int n)
    {
        long o;
        if (M.Gen == 6 && a >= Heap6 && a < 0x10000000) { if (heap < 0) return -1; o = heap + (long)(a - Heap6); }
        else if (a >= Linear) o = a - Linear;
        else if (M.Gen == 6 && a >= 0x14000000 && a < 0x1C000000) o = a - 0x14000000;   // old titles' linear heap
        else return -1;
        return o >= 0 && o + n <= size ? o : -1;
    }
    bool In(uint a, int n) { return Off(a, n) >= 0; }
    uint U32(uint a) { long o = Off(a, 4); return o >= 0 ? (uint)Marshal.ReadInt32(fcram, (int)o) : 0; }
    int U16(uint a) { long o = Off(a, 2); return o >= 0 ? (ushort)Marshal.ReadInt16(fcram, (int)o) : 0; }
    int U8(uint a) { long o = Off(a, 1); return o >= 0 ? Marshal.ReadByte(fcram, (int)o) : 0; }
    byte[] Bytes(uint a, int n) { byte[] b = new byte[n]; long o = Off(a, n); if (o >= 0) Marshal.Copy(fcram + (int)o, b, 0, n); return b; }
    void Write32(uint a, uint v) { long o = Off(a, 4); if (o >= 0) Marshal.WriteInt32(fcram, (int)o, (int)v); }
    uint At(int rel) { return (uint)(party + rel); }

    // the save data is there: gen 7 the party block (a count and a good first Pokémon), gen 6 the trainer's name
    bool SaveOk()
    {
        if (M.Gen == 6)
        {
            if (heap < 0) return false;
            foreach (uint v in new uint[] { v15, M.V15 - v15 })     // the version: where the name is
            {
                int c = U16(M.Anchor + v + 0x48);
                if (c >= 0x20 && c != 0xFFFF && U32(M.Anchor + v) != 0) { v15 = v; party = M.Anchor + v; return true; }
            }
            return false;
        }
        uint n = U32(party + 0x618);
        return n >= 1 && n <= 6 && Mon(Bytes(party, 260), true) != null;
    }

    // gen 7: the party isn't where the game usually keeps it (or there's none yet: a new game): look through the linear
    // heap's first 64 MB. Gen 6: find the game heap in FCRAM first. On a worker thread, every 30 seconds at most, so the
    // game never waits for it.
    volatile bool searching, stopped;
    void Search()
    {
        if (stopped || searching || (DateTime.UtcNow - lastSearch).TotalSeconds < (M.Gen == 6 ? 5 : 30)) return;
        lastSearch = DateTime.UtcNow; searching = true;
        System.Threading.ThreadPool.QueueUserWorkItem(delegate
        {
            try { if (M.Gen == 6) Calibrate(); else FindParty(); }
            catch { }
            finally { searching = false; }
        });
    }
    void FindParty()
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
    // Gen 6: the game heap (0x08000000) is one block of FCRAM, but where depends on the emulator (Azahar takes it from the
    // top of the application region, under the code). Its empty lists point at themselves (a u32 pair of the list's own
    // address), so the distance that most such pairs agree on is where the heap starts. Pokémon Y 1.0 in Azahar: +0x686E000.
    public void Calibrate()
    {
        if (heap >= 0) return;
        Dictionary<long, int> votes = new Dictionary<long, int>();
        const int Chunk = 0x1000000;
        byte[] b = new byte[Chunk + 4];
        for (long at = 0; at + 8 <= size; at += Chunk)
        {
            if (stopped) return;
            int n = (int)Math.Min(Chunk + 4, size - at);
            Marshal.Copy(fcram + (int)at, b, 0, n);
            for (int i = 0; i + 8 <= n; i += 4)
            {
                uint w = BitConverter.ToUInt32(b, i);
                if (w < Heap6 || w >= 0x0A000000 || BitConverter.ToUInt32(b, i + 4) != w) continue;
                long d = at + i - (w - Heap6);
                if (d < 0) continue;
                int c; votes.TryGetValue(d, out c); votes[d] = c + 1;
            }
        }
        if (votes.Count == 0) return;
        List<KeyValuePair<long, int>> ranked = votes.OrderByDescending(v => v.Value).Take(2).ToList();
        KeyValuePair<long, int> best = ranked[0];
        int total = votes.Values.Sum(), second = ranked.Count > 1 ? ranked[1].Value : 0;
        // most pairs agree – or, in a battle (Omega Ruby: 2156 of 6775), far more than on any other distance
        if (best.Value < 100 || (best.Value * 3 < total && best.Value < 8 * second)) { Log.Write("3DS live data: game heap not found yet (" + best.Value + " of " + total + ", next " + second + ")"); return; }
        heap = (int)best.Key;
        Log.Write("3DS live data: " + M.Name + " heap at FCRAM +" + heap.ToString("X") + " (" + best.Value + " of " + total + " pointers agree)");
    }

    // the live party: up to 6 objects; an empty or stale slot ends it. X / Y don't move the objects when the party is
    // reordered: 6 pointers just before them (live - 0x8C) give the order (Pokemon Stream Tool); used when all 6 point at them.
    uint[] PartyAt()
    {
        uint live = M.LiveParty + (M.Gen == 6 ? v15 : 0);
        uint[] at = new uint[6];
        for (int i = 0; i < 6; i++) at[i] = live + (uint)(0x1E4 * i);
        if (M.Gen == 6)
        {
            uint[] p = new uint[6];
            for (int i = 0; i < 6; i++) p[i] = U32(live - 0x8C + (uint)(4 * i)) + M.PartyPtrDelta;   // ORAS: they point 0x40 before
            if (p.All(x => x >= live && x < live + 6 * 0x1E4 && (x - live) % 0x1E4 == 0) && p.Distinct().Count() == 6) at = p;
        }
        return at;
    }
    // a live party object as one PK7: the 232 stored bytes, then the 28 party bytes (kept 0x158 in)
    byte[] PartyRaw(uint a)
    {
        byte[] raw = new byte[260];
        Array.Copy(Bytes(a, 232), raw, 232);
        Array.Copy(Bytes(a + 0x158, 28), 0, raw, 232, 28);
        return raw;
    }
    List<LiveMon> Party(List<LiveMon> boxes) { List<uint> at; return Party(boxes, out at); }
    // at: where each of them is (the party objects in use – the slots after them hold leftovers)
    List<LiveMon> Party(List<LiveMon> boxes, out List<uint> at)
    {
        List<LiveMon> l = new List<LiveMon>();
        at = new List<uint>();
        foreach (uint a in PartyAt())
        {
            byte[] raw = PartyRaw(a);
            LiveMon m = Mon(raw, true);
            if (m == null || m.Species == 0 || m.Species > M.MaxSpecies) break;
            if (boxes.Any(b => b.Pid == m.Pid) || l.Any(p => p.Pid == m.Pid)) break;   // left behind by a deposit
            l.Add(m); at.Add(a);
        }
        return l;
    }

    public LiveState Read()
    {
        LiveState s = new LiveState();
        if (M.Gen == 6 && heap < 0) { Search(); return s; }
        bool saveOk = SaveOk();
        s.Zone = U16(M.ZoneAt + (M.ZoneInSave ? v15 : 0));
        if (reads++ % 4 == 0 && saveOk)
        {   // the PC: 32 boxes x 30 (X / Y: 31)
            int nb = M.Gen == 6 ? 31 : 32;
            List<LiveMon> boxes = new List<LiveMon>();
            byte[] all = Bytes(At(M.Boxes), nb * 30 * 232);
            for (int b = 0; b < nb; b++)
                for (int k = 0; k < 30; k++)
                {
                    int o = (b * 30 + k) * 232;
                    if (BitConverter.ToUInt32(all, o) == 0 && BitConverter.ToUInt16(all, o + 6) == 0) continue;
                    byte[] d = new byte[232];
                    Array.Copy(all, o, d, 0, 232);
                    LiveMon m = Mon(d, false);
                    if (m == null || m.Species == 0 || m.Species > M.MaxSpecies) continue;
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
            if (M.Gen == 6) return s;                               // no Pokémon yet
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
        s.TrainerId = saveOk ? U32(At(M.MyStatus)) : 0;
        if (s.TrainerId == 0 || !s.Party.Concat(s.Boxes).Any(m => m.OtId == s.TrainerId)) s.TrainerId = s.Party[0].OtId;
        s.Balls = saveOk ? Balls() : new List<int>();
        if (saveOk) { int g = U8(At(M.MyStatus) + 5); if (g <= 1) s.PlayerGender = g; }   // MyStatus +5 (PKHeX MyStatus6 / 7)
        s.InBattle = M.Gen == 6 ? U32(M.BattleAt) == 0x40001 : In(M.BattleAt, 1) && U8(M.BattleAt) != 0;
        if (s.InBattle)
        {   // the battlers (unencrypted): the player's from slot 0, the opponents in slots 12+
            if (M.Gen == 7) s.Trainer = U8(M.TrainerAt) != 0;
            // X / Y: the battlers stay in memory after a battle, so an earlier battle's can look good; a trainer battle writes
            // the foe trainer's name over the wild battlers (0x08203F08 = wild + 0x38, Pokemon Stream Tool): look there first then
            uint[] bases = M.Gen == 7 ? new[] { M.BattleBase } : TrainerName() ? new[] { M.BattleBase2, M.BattleBase3, M.BattleBase } : new[] { M.BattleBase, M.BattleBase2, M.BattleBase3 };
            foreach (uint bb in bases)
            {
                byte[] bt = Bytes(bb, M.BattlerSize * 24);
                int count = 24;
                if (M.Gen == 6)                                     // X / Y list the battlers twice (Pokémon Y: player, foe, player, foe)
                    for (int k = 1; k < 24; k++)
                    {
                        bool same = BitConverter.ToUInt16(bt, 4) != 0;
                        for (int b = 0; b < 0x40 && same; b++) same = bt[b] == bt[k * M.BattlerSize + b];
                        if (same) { count = k; break; }
                    }
                for (int i = 0; i < count; i++)
                {
                    int o = i * M.BattlerSize, sp = BitConverter.ToUInt16(bt, o + 4), max = BitConverter.ToUInt16(bt, o + 6), hp = BitConverter.ToUInt16(bt, o + 8), lv = bt[o + 0x10], slot = bt[o + 0x11];
                    if (slot < 12 || slot > 23 || sp == 0 || sp > M.MaxSpecies || max == 0 || max > 999 || hp > max || lv < 1 || lv > 100) continue;
                    if (s.FoeSpecies == 0) { s.FoeSpecies = sp; s.FoeLevel = lv; s.FoeHp = hp; s.FoeMaxHp = max; }
                    s.Foes.Add(new[] { i, sp, lv, hp, max });
                }
                // X / Y: no trainer flag known – a trainer's battlers sit in their own place, so where they are says it
                if (s.Foes.Count > 0) { if (M.Gen == 6) s.Trainer = bb != M.BattleBase; break; }
            }
        }
        return s;
    }

    // X / Y: a foe trainer's name (UTF-16, 2-12 letters, then 0) where the wild battlers start + 0x38
    bool TrainerName()
    {
        byte[] b = Bytes(M.BattleBase + 0x38, 26);
        int n = 0;
        for (; n < 13; n++)
        {
            int c = BitConverter.ToUInt16(b, 2 * n);
            if (c == 0) break;
            if (!(char.IsLetter((char)c) || c == ' ' || c == '.' || c == 0x27 || c == '-' || c == '&')) return false;
        }
        return n >= 2 && n <= 12;
    }

    // ---- the bag: gen 7 slots of one u32 = item (bits 0-9) | count (10-19); gen 6 u16 item + u16 count
    int SlotItem(uint v) { return M.Gen == 6 ? (int)(v & 0xFFFF) : (int)(v & 0x3FF); }
    int SlotCount(uint v) { return M.Gen == 6 ? (int)(v >> 16) : (int)((v >> 10) & 0x3FF); }
    uint Slot(int item, int count) { return M.Gen == 6 ? (uint)item | ((uint)count << 16) : (uint)item | ((uint)count << 10); }

    // the kinds of Poké Ball in the bag (Items pocket)
    List<int> Balls()
    {
        List<int> l = new List<int>();
        byte[] items = Bytes(At(M.Bag), M.ItemSlots * 4);
        for (int i = 0; i < M.ItemSlots; i++)
        {
            uint v = BitConverter.ToUInt32(items, 4 * i);
            int id = SlotItem(v), n = SlotCount(v);
            if (n > 0 && LiveReader.BallIds.Contains(id) && !l.Contains(id)) l.Add(id);
        }
        return l;
    }

    // ---- cheats: the bag (MyItem block) and the money (Misc block) of the save data in RAM, which the game plays from.
    // Rare Candy and the revives go into Medicine, Poké Balls and repels into Items.
    static readonly HashSet<int> Medicine = new HashSet<int>(Enumerable.Range(17, 38).Concat(new[] { 65, 66, 67, 134, 504, 591, 645, 708, 709, 852 }).Concat(Enumerable.Range(565, 7)));
    public bool GiveItem(int item, int count)
    {
        if (!SaveOk() && Party(lastBoxes).Count == 0 || item <= 0 || item > 1023) return false;
        if (M.Gen == 6 && !SaveOk()) return false;
        bool med = Medicine.Contains(item);
        uint at = At(M.Bag) + (med ? (uint)M.MedOff : 0u);
        int slots = med ? M.MedSlots : M.ItemSlots, free = -1;
        count = Math.Max(1, Math.Min(999, count));
        for (int i = 0; i < slots; i++)
        {
            uint v = U32(at + (uint)(4 * i));
            if (SlotItem(v) == item) { Write32(at + (uint)(4 * i), Slot(item, count)); return true; }
            if (v == 0 && free < 0) free = i;
        }
        if (free < 0) return false;
        Write32(at + (uint)(4 * free), Slot(item, count));
        return true;
    }
    public bool TakeItem(int item, int count)
    {
        if (!SaveOk() || count <= 0) return false;
        bool med = Medicine.Contains(item);
        uint at = At(M.Bag) + (med ? (uint)M.MedOff : 0u);
        for (int i = 0; i < (med ? M.MedSlots : M.ItemSlots); i++)
        {
            uint v = U32(at + (uint)(4 * i));
            if (SlotItem(v) != item) continue;
            int n = SlotCount(v) - count;
            if (n < 1) return false;
            Write32(at + (uint)(4 * i), M.Gen == 6 ? Slot(item, n) : (v & ~0xFFC00u) | ((uint)n << 10));   // gen 7 keeps its flag bits
            return true;
        }
        return false;
    }
    // a party Pokémon (by encryption constant) in the game's live party objects – what the game plays from; the save data's
    // party block gets them when the game saves
    public string EditMon(uint pid, Func<byte[], PkEdit.Layout, string> change)
    {
        if (M.Gen == 6 && heap < 0) return "Load your save first";
        List<uint> live;
        Party(lastBoxes, out live);                         // only the party objects in use: never a deposited Pokémon's leftover
        foreach (uint a in live)
        {
            if (U32(a) != pid) continue;
            byte[] raw = PartyRaw(a);
            if (Mon(raw, true) == null) return "Couldn't read it – try again";
            byte[] o = PkEdit.Open(raw, PkEdit.G67);
            if (o == null) return "Couldn't read it – try again";
            string err = change(o, PkEdit.G67);
            if (err != null) return err;
            byte[] w = PkEdit.Close(o, PkEdit.G67);
            long o1 = Off(a, 232), o2 = Off(a + 0x158, 28);
            if (o1 < 0 || o2 < 0) return "Couldn't read it – try again";
            Marshal.Copy(w, 0, fcram + (int)o1, 232);
            Marshal.Copy(w, 232, fcram + (int)o2, 28);
            Mirror(raw, w);
            return null;
        }
        return "It isn't in your party";
    }
    // a menu works on its own copy of the Pokémon (the summary screen: Ultra Moon copies it and writes it back over the party
    // object when it closes, undoing an edit made meanwhile) – every exact copy of the old bytes gets the new ones too, with
    // the party bytes where they follow it (right after, or 0x158 in like the party objects)
    void Mirror(byte[] old, byte[] now)
    {
        uint ec = BitConverter.ToUInt32(old, 0);
        const int Chunk = 0x1000000, Slack = 0x200;
        byte[] b = new byte[Chunk + Slack];
        int copies = 0, parts = 0;
        bool extChanged = !PkEdit.Same(old, 232, now, 232, 28);
        for (long at = 0; at + 28 <= size; at += Chunk)
        {
            int n = (int)Math.Min(Chunk + Slack, size - at);
            Marshal.Copy(fcram + (int)at, b, 0, n);
            for (int i = 0; i + 28 <= n && i < Chunk; i += 4)
            {
                if (i + 232 <= n && BitConverter.ToUInt32(b, i) == ec && PkEdit.Same(b, i, old, 0, 232)) { Marshal.Copy(now, 0, fcram + (int)(at + i), 232); copies++; }
                // the party part (level, HP, stats) on its own: Moon's summary keeps it apart from its copy of the Pokémon and
                // writes it back when it closes. Encrypted with the Pokémon's own key, so a match is that Pokémon's.
                else if (extChanged && PkEdit.Same(b, i, old, 232, 28)) { Marshal.Copy(now, 232, fcram + (int)(at + i), 28); parts++; }
            }
        }
        if (copies + parts > 0) Log.Write("rare candies: " + copies + " more copies of the Pokémon and " + parts + " of its level and stats updated");
    }
    public bool SetMoney(uint money)
    {
        if (!SaveOk() && Party(lastBoxes).Count == 0) return false;
        if (M.Gen == 6 && !SaveOk()) return false;
        Write32(At(M.Money), Math.Min(money, 9999999u));
        return true;
    }
    // the game's options (Config block, u32): bits 0-1 text speed (2 = fast), bit 3 battle style (1 = Set). The game plays
    // from this copy, so it applies at once – also in a new game that hasn't been saved yet. Only written when it looks
    // like the options. X / Y keep the same bits.
    public string SetOptions(bool battleSet, bool textFast)
    {
        if (M.Config == int.MinValue || !SaveOk()) return null;
        uint a = At(M.Config), v = U32(a), n = v;
        if ((v & 0xFFFFFFC0u) != 0x20000u) return null;
        if (battleSet) n |= 8;
        if (textFast) n = (n & ~3u) | 2;
        if (n == v) return "";
        Write32(a, n);
        return (battleSet && (v & 8) == 0 ? "battle style Set " : "") + (textFast && (v & 3) != 2 ? "text speed Fast" : "");
    }
    // where the bag says an item is (for checking a cheat): count, or -1
    public int ItemCount(int item)
    {
        bool med = Medicine.Contains(item);
        uint at = At(M.Bag) + (med ? (uint)M.MedOff : 0u);
        for (int i = 0; i < (med ? M.MedSlots : M.ItemSlots); i++) { uint v = U32(at + (uint)(4 * i)); if (SlotItem(v) == item) return SlotCount(v); }
        return -1;
    }
    // testing: every copy of a Pokémon in FCRAM (its encryption constant, then a valid PK7 – encrypted, or plain with its blocks
    // in order or still shuffled) – where the game keeps the one a menu works on
    public string Copies(uint ec)
    {
        StringBuilder r = new StringBuilder();
        foreach (uint a in PartyAt()) if (U32(a) == ec) r.Append("party object " + a.ToString("X8") + (Mon(PartyRaw(a), true) != null ? " encrypted" : " NOT encrypted") + "; ");
        const int Chunk = 0x1000000;
        byte[] b = new byte[Chunk + 0x200];
        for (long at = 0; at + 0x200 <= size; at += Chunk)
        {
            int n = (int)Math.Min(Chunk + 0x200, size - at);
            Marshal.Copy(fcram + (int)at, b, 0, n);
            for (int i = 0; i + 232 <= n && i < Chunk; i += 4)
            {
                if (BitConverter.ToUInt32(b, i) != ec) continue;
                byte[] d = new byte[232]; Array.Copy(b, i, d, 0, 232);
                ushort chk = BitConverter.ToUInt16(d, 6);
                int sum = 0; for (int k = 8; k < 232; k += 2) sum += BitConverter.ToUInt16(d, k);
                string kind = Mon(d, false) != null ? "encrypted" : (ushort)sum == chk ? "plain" : "?";
                if (kind == "?") continue;
                if (kind == "encrypted") { byte[] pl = PkEdit.Open(d, PkEdit.G67); if (pl != null) kind += " exp " + BitConverter.ToUInt32(pl, 0x10); }
                if (kind == "plain") kind += " species " + BitConverter.ToUInt16(d, 8) + " exp " + BitConverter.ToUInt32(d, 0x10) + " moves " + BitConverter.ToUInt16(d, 0x5A) + "," + BitConverter.ToUInt16(d, 0x5C) + "," + BitConverter.ToUInt16(d, 0x5E) + "," + BitConverter.ToUInt16(d, 0x60);
                r.Append("FCRAM+" + (at + i).ToString("X") + " " + kind + "; ");
            }
        }
        uint pa = PartyAt().FirstOrDefault(x => U32(x) == ec);
        if (pa != 0)
        {   // the party part (level, HP, stats) anywhere, encrypted as in the party object or plain (Moon's summary keeps one)
            byte[] pr = PartyRaw(pa), pp = new byte[28]; Array.Copy(pr, 232, pp, 0, 28);
            byte[] pl = (byte[])pr.Clone(); Crypt(pl, 232, 260, ec); byte[] pq = new byte[28]; Array.Copy(pl, 232, pq, 0, 28);
            for (long at = 0; at + 0x200 <= size; at += Chunk)
            {
                int n = (int)Math.Min(Chunk + 0x200, size - at);
                Marshal.Copy(fcram + (int)at, b, 0, n);
                for (int i = 0; i + 28 <= n && i < Chunk; i += 4)
                {
                    if (PkEdit.Same(b, i, pp, 0, 28)) r.Append("EXT FCRAM+" + (at + i).ToString("X") + "; ");
                    if (PkEdit.Same(b, i, pq, 0, 28)) r.Append("PLAINEXT FCRAM+" + (at + i).ToString("X") + "; ");
                }
            }
        }
        return r.ToString();
    }
    public byte[] Dump(uint a, int n) { return Bytes(a, n); }                  // testing: game memory for offline searching
    // testing: what the reader knows of where things are
    public string Where() { return M.Name + ": anchor " + party.ToString("X8") + (M.Gen == 6 ? ", heap +" + heap.ToString("X") + ", v1." + (v15 == 0 ? "0" : "5") : "") + ", money " + U32(At(M.Money)) +
        ", save ok " + SaveOk() + ", in battle " + U32(M.BattleAt).ToString("X") + ", tid " + (U32(At(M.MyStatus)) & 0xFFFF) + ", name " + Name(At(M.MyStatus) + (M.Gen == 6 ? 0x48u : 0x38u)) +
        (M.Config == int.MinValue ? "" : ", options " + U32(At(M.Config)).ToString("X")) + ", zone " + U16(M.ZoneAt + (M.ZoneInSave ? v15 : 0)); }
    string Name(uint a) { byte[] b = Bytes(a, 26); string s = System.Text.Encoding.Unicode.GetString(b); int z = s.IndexOf('\0'); return z >= 0 ? s.Substring(0, z) : s; }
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
            Met = BitConverter.ToUInt16(o, 0xDA), EggMet = BitConverter.ToUInt16(o, 0xD8), Egg = ((iv >> 30) & 1) != 0, Party = party, Exp = BitConverter.ToUInt32(o, 0x10),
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
            m.Stats = new[] { 0xF2, 0xF4, 0xF6, 0xFA, 0xFC, 0xF8 }.Select(k => (int)BitConverter.ToUInt16(ext, k)).ToArray();   // game order HP Atk Def Spe SpA SpD
            if (m.Level < 1 || m.Level > 100 || m.MaxHp == 0 || m.Hp > m.MaxHp) return null;
        }
        return m;
    }
}
