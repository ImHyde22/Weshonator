// Weshonator 3000 – fast-forward "music" for DS games (Black / White, Black 2 / White 2 and their ROM hacks): the game's
// music at normal speed while the game runs fast, with the game's own sound muted (the 3DS games: FastMusic in fast_sound.cs).
//
// DS music isn't recorded sound: a sound archive in the ROM (SDAT) holds sequences (SSEQ: notes and commands, like MIDI),
// instrument banks (SBNK) and wave archives (SWAR: PCM8 / PCM16 / IMA-ADPCM samples); the game's sound driver plays them on
// the DS's 16 sound channels. So this is that driver again (DsSeqSynth: the sequencer, envelopes, LFO, portamento, PSG and
// noise channels, as the Nitro SDK's SND library does them, 192 updates a second), fed from the ROM.
//
// Which sequence plays, and where it is: the game asks the driver for its whole state every frame (NNS_SndUpdateDriverInfo),
// so main RAM has two copies of it – 16 channels, 16 players, 32 tracks. A player's tracks point into the sequence the game
// loaded into RAM (byte for byte the ROM's file: that names it), with their read position, wait, loops, volume, program…
// DsMusic copies all of it into a DsSeqSynth, the sounding notes too, and carries on from there. While fast-forward runs
// it keeps looking: another sequence (battle, new area) is blended over to, the game's own fades and muted tracks are
// followed. Only sequences named SEQ_BGM… (and Boundless Black 2's own SEQ_MUSIC_…) are played – no jingles, no sound effects, no cries.
// Built with app_launcher.cs (C# 5, .NET Framework 4).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

// what the emulator needs from a fast-forward music player (FastMusic: 3DS, DsMusic: DS)
interface IFastMusic
{
    bool Ready { get; }                         // the game's music files are indexed
    bool Found { get; }                         // the game's sound state was found in RAM
    string Status { get; }
    string NowPlaying { get; }
    void Tick();                                // every game tick
    bool Begin();                               // fast-forward starts: carry on with what the game plays
    void Check();                               // a few times a second while fast
    void Pull(short[] dst, int n);              // n stereo frames at normal speed
    void End();
}

// ------------------------------------------------------------------------------------------------ the sound archive
class DsSdat
{
    public class Seq { public int Id, File, Bank, Vol, Prio, Player; public string Name = ""; }
    public readonly string Rom;
    public readonly long At, Size;                              // the SDAT in the ROM
    public readonly List<Seq> Seqs = new List<Seq>();
    readonly byte[] info, fat;
    readonly int[] recOff = new int[8];
    readonly int[] recEnd = new int[8];

    // where info record `rec`'s entry `id` (`size` bytes) is, or -1. Standard: count, then an offset per entry. Boundless Black 2's
    // sound archive (the tool that built it marks INFO with "B2CT") packs the tracks, banks and wave archives instead: count, u16,
    // u16 first id with an entry, then the entries from that id on, back to back (nothing before it) – told apart by the size.
    int Entry(int rec, int id, int size)
    {
        int r = recOff[rec], n = I32(info, r);
        if (id < 0 || id >= n) return -1;
        int first = U16(info, r + 6);
        if (first <= n && recEnd[rec] - r == 8 + (n - first) * size)
            return id < first ? -1 : r + 8 + (id - first) * size;
        int p = I32(info, r + 4 + 4 * id);
        return p <= 0 || p + size > info.Length ? -1 : p;
    }

    static int I32(byte[] b, long o) { return BitConverter.ToInt32(b, (int)o); }
    static int U16(byte[] b, long o) { return BitConverter.ToUInt16(b, (int)o); }
    static byte[] Read(FileStream fs, long off, long len)
    {
        if (off < 0 || len < 0 || len > 64 << 20 || off + len > fs.Length) throw new InvalidDataException("bad offset in the ROM");
        byte[] b = new byte[len];
        fs.Seek(off, SeekOrigin.Begin);
        int got = 0; while (got < b.Length) { int r = fs.Read(b, got, b.Length - got); if (r <= 0) throw new EndOfStreamException(); got += r; }
        return b;
    }

    // the first *.sdat in the ROM's file system
    static bool Find(FileStream fs, out long off, out long size)
    {
        off = size = 0;
        byte[] h = Read(fs, 0, 0x200);
        byte[] fnt = Read(fs, (uint)I32(h, 0x40), (uint)I32(h, 0x44)), fatb = Read(fs, (uint)I32(h, 0x48), (uint)I32(h, 0x4C));
        Stack<int> dirs = new Stack<int>(); dirs.Push(0xF000);
        for (int guard = 0; dirs.Count > 0 && guard < 0x2000; guard++)
        {
            int e = (dirs.Pop() & 0xFFF) * 8;
            if (e + 8 > fnt.Length) continue;
            int pos = I32(fnt, e), id = U16(fnt, e + 4);
            while (pos >= 0 && pos < fnt.Length)
            {
                int len = fnt[pos++]; if (len == 0) break;
                int nl = len & 0x7F; if (pos + nl + 2 > fnt.Length) break;
                bool sd = nl > 5 && Encoding.ASCII.GetString(fnt, pos + nl - 5, 5).ToLowerInvariant() == ".sdat";
                pos += nl;
                if ((len & 0x80) != 0) { dirs.Push(U16(fnt, pos)); pos += 2; continue; }
                if (sd && 8 * id + 8 <= fatb.Length)
                {
                    off = (uint)I32(fatb, 8 * id); size = (uint)I32(fatb, 8 * id + 4) - off;
                    if (size > 0x40 && off + size <= fs.Length) return true;
                }
                id++;
            }
        }
        return false;
    }

    public static DsSdat Open(string rom)
    {
        using (FileStream fs = new FileStream(rom, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            long off, size;
            if (!Find(fs, out off, out size)) return null;
            byte[] h = Read(fs, off, 0x40);
            if (Encoding.ASCII.GetString(h, 0, 4) != "SDAT") return null;
            return new DsSdat(rom, fs, off, size, h);
        }
    }

    DsSdat(string rom, FileStream fs, long off, long size, byte[] h)
    {
        Rom = rom; At = off; Size = size;
        int symbOff = I32(h, 0x10), symbLen = I32(h, 0x14), infoOff = I32(h, 0x18), infoLen = I32(h, 0x1C), fatOff = I32(h, 0x20), fatLen = I32(h, 0x24);
        info = Read(fs, off + infoOff, infoLen);
        fat = Read(fs, off + fatOff, fatLen);
        byte[] symb = symbOff > 0 && symbLen > 0x40 ? Read(fs, off + symbOff, symbLen) : null;
        for (int i = 0; i < 8; i++) recOff[i] = I32(info, 8 + 4 * i);
        for (int i = 0; i < 8; i++) recEnd[i] = i < 7 && recOff[i + 1] > recOff[i] ? recOff[i + 1] : info.Length;
        int n = I32(info, recOff[0]);
        int names = symb == null ? 0 : I32(symb, 8), nn = names > 0 ? I32(symb, names) : 0;
        for (int i = 0; i < n; i++)
        {
            int p = Entry(0, i, 12);
            if (p < 0) continue;
            Seq s = new Seq { Id = i, File = U16(info, p), Bank = U16(info, p + 4), Vol = info[p + 6], Prio = info[p + 7], Player = info[p + 9] };
            if (i < nn)
            {
                int np = I32(symb, names + 4 + 4 * i);
                if (np > 0 && np < symb.Length) { int z = Array.IndexOf(symb, (byte)0, np); if (z > np) s.Name = Encoding.ASCII.GetString(symb, np, z - np); }
            }
            Seqs.Add(s);
        }
    }

    // a bank: its file and its (up to four) wave archives' files (-1: none)
    public int[] Bank(int id)
    {
        int p = Entry(2, id, 12);
        if (p < 0) return null;
        int[] r = new int[5];
        r[0] = U16(info, p);
        for (int k = 0; k < 4; k++)
        {
            int w = U16(info, p + 4 + 2 * k), wp = w == 0xFFFF ? -1 : Entry(3, w, 4);
            r[1 + k] = wp >= 0 ? U16(info, wp) : -1;
        }
        return r;
    }

    // a player's channels (bit per DS sound channel; 0: all)
    public int PlayerChannels(int id)
    {
        int p = Entry(4, id, 8);
        if (p < 0) return 0xFFFF;
        int m = U16(info, p + 2);
        return m == 0 ? 0xFFFF : m;
    }

    public int FileSize(int fid) { return 12 + 16 * fid + 16 <= fat.Length ? I32(fat, 12 + 16 * fid + 4) : 0; }
    public byte[] FileData(FileStream fs, int fid)
    {
        if (fid < 0 || 12 + 16 * fid + 16 > fat.Length) throw new InvalidDataException("no such sound file");
        long o = (uint)I32(fat, 12 + 16 * fid), len = (uint)I32(fat, 12 + 16 * fid + 4);
        if (o + len > Size) throw new InvalidDataException("bad sound file");
        return Read(fs, At + o, len);
    }
    public byte[] FileData(int fid)
    {
        using (FileStream fs = new FileStream(Rom, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) return FileData(fs, fid);
    }
}

// one sample, decoded
class DsWave
{
    public short[] Pcm; public int LoopStart, Length; public bool Loop;
    public int Time, LoopStartW, LenW, Format;                  // as in the file (the driver's copy of them names the wave)

    static readonly int[] Steps = {
        7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130, 143, 157, 173, 190,
        209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796, 876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272,
        2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899, 15289, 16818, 18500,
        20350, 22385, 24623, 27086, 29794, 32767 };
    static readonly int[] IndexStep = { -1, -1, -1, -1, 2, 4, 6, 8 };

    // b: a wave archive, o: where the wave's 12 bytes of info start (the sample data follows)
    public static DsWave Decode(byte[] b, int o, int end)
    {
        if (o < 0 || o + 12 > b.Length) return null;
        DsWave w = new DsWave { Format = b[o], Loop = b[o + 1] != 0, Time = BitConverter.ToUInt16(b, o + 4), LoopStartW = BitConverter.ToUInt16(b, o + 6), LenW = BitConverter.ToInt32(b, o + 8) };
        long bytes = ((long)w.LoopStartW + (uint)w.LenW) * 4;
        int d = o + 12;
        if (bytes > end - d) bytes = end - d;
        if (bytes <= 0 || w.Time == 0 || w.Format > 2) return null;
        if (w.Format == 0)
        {
            w.Pcm = new short[bytes];
            for (int i = 0; i < bytes; i++) w.Pcm[i] = (short)((sbyte)b[d + i] << 8);
            w.LoopStart = w.LoopStartW * 4;
        }
        else if (w.Format == 1)
        {
            w.Pcm = new short[bytes / 2];
            Buffer.BlockCopy(b, d, w.Pcm, 0, w.Pcm.Length * 2);
            w.LoopStart = w.LoopStartW * 2;
        }
        else
        {   // IMA-ADPCM as the DS decodes it: a 4-byte header (first sample, step index), low nibble first
            if (bytes < 4) return null;
            w.Pcm = new short[(bytes - 4) * 2];
            int s = BitConverter.ToInt16(b, d), idx = Math.Min(88, b[d + 2] & 0x7F), k = 0;
            for (int i = 4; i < bytes; i++)
                for (int half = 0; half < 2; half++)
                {
                    int nib = half == 0 ? b[d + i] & 15 : b[d + i] >> 4, step = Steps[idx], diff = step >> 3;
                    if ((nib & 1) != 0) diff += step >> 2;
                    if ((nib & 2) != 0) diff += step >> 1;
                    if ((nib & 4) != 0) diff += step;
                    if ((nib & 8) != 0) { s -= diff; if (s < -0x7FFF) s = -0x7FFF; } else { s += diff; if (s > 0x7FFF) s = 0x7FFF; }
                    idx += IndexStep[nib & 7]; if (idx < 0) idx = 0; else if (idx > 88) idx = 88;
                    w.Pcm[k++] = (short)s;
                }
            w.LoopStart = Math.Max(0, (w.LoopStartW * 4 - 4) * 2);
        }
        w.Length = w.Pcm.Length;
        if (w.LoopStart >= w.Length) w.Loop = false;
        return w;
    }
}

class DsInst { public int Type, Wave, War, Root, A, D, S, R, Pan; }

// a bank with its wave archives, ready to play
class DsBank
{
    readonly byte[] b; readonly int count;
    public readonly DsWave[][] Waves = new DsWave[4][];
    public int FileSize { get { return b.Length; } }

    public DsBank(DsSdat sdat, FileStream fs, int[] files)
    {
        b = sdat.FileData(fs, files[0]);
        if (b.Length < 0x3C || Encoding.ASCII.GetString(b, 0, 4) != "SBNK") throw new InvalidDataException("not a bank");
        count = Math.Min(BitConverter.ToInt32(b, 0x38), (b.Length - 0x3C) / 4);
        for (int k = 0; k < 4; k++)
        {
            Waves[k] = new DsWave[0];
            if (files[1 + k] < 0) continue;
            byte[] w = sdat.FileData(fs, files[1 + k]);
            if (w.Length < 0x3C || Encoding.ASCII.GetString(w, 0, 4) != "SWAR") continue;
            int n = Math.Min(BitConverter.ToInt32(w, 0x38), (w.Length - 0x3C) / 4);
            Waves[k] = new DsWave[Math.Max(0, n)];
            for (int i = 0; i < n; i++)
            {
                int o = BitConverter.ToInt32(w, 0x3C + 4 * i), end = i + 1 < n ? BitConverter.ToInt32(w, 0x3C + 4 * i + 4) : w.Length;
                if (end <= o || end > w.Length) end = w.Length;
                Waves[k][i] = DsWave.Decode(w, o, end);
            }
        }
    }

    // the instrument a program plays for a key (drum sets and key splits pick by key); null: none
    public DsInst Read(int program, int key)
    {
        if (program < 0 || program >= count) return null;
        int type = b[0x3C + program * 4], off = BitConverter.ToUInt16(b, 0x3C + program * 4 + 1);
        if (type == 16)
        {
            if (off + 2 > b.Length) return null;
            int lo = b[off], hi = b[off + 1];
            if (key < lo || key > hi) return null;
            off += 2 + (key - lo) * 12;
            if (off + 12 > b.Length) return null;
            type = b[off]; off += 2;
        }
        else if (type == 17)
        {
            if (off + 8 > b.Length) return null;
            int i = 0;
            while (key > b[off + i]) if (++i >= 8) return null;
            off += 8 + i * 12;
            if (off + 12 > b.Length) return null;
            type = b[off]; off += 2;
        }
        if (type < 1 || type > 3 || off + 10 > b.Length) return null;
        return new DsInst { Type = type, Wave = BitConverter.ToUInt16(b, off), War = BitConverter.ToUInt16(b, off + 2), Root = b[off + 4],
                            A = b[off + 5], D = b[off + 6], S = b[off + 7], R = b[off + 8], Pan = b[off + 9] };
    }
}

// ------------------------------------------------------------------------------------------------ the driver
class DsTrack
{
    public bool Active, NoteWait = true, Muted, Tie, NoteFinishWait, Porta, Cmp = true;
    public int PanRange = 127, Program, Volume = 127, Expr = 127, PitchBend, BendRange = 2, Pan, ExtPan, ExtFader, ExtPitch;
    public int Attack = 255, Decay = 255, Sustain = 255, Release = 255, Prio = 64, Transpose, PortaKey = 60, PortaTime, SweepPitch;
    public int ModTarget, ModSpeed = 16, ModDepth, ModRange = 1, ModDelay, ChannelMask = 0xFFFF;
    public int Wait, Cur, Depth;
    public readonly int[] Stack = new int[3], LoopCount = new int[3];
    public DsChan Chans;                                        // its sounding notes, the newest first
}

class DsChan
{
    public int Index; public bool Active;
    public int Type;                                            // 0 sample, 1 PSG (square wave), 2 noise
    public int EnvStatus, EnvAtt, Attack, Sustain, Decay, Release;   // 0 attack, 1 decay, 2 sustain, 3 release
    public int Key, Root, Velocity, InitPan, Prio, Length;
    public int UserDecay, UserDecay2, UserPitch, UserPan, PanRange = 127;
    public int SweepPitch, SweepCounter, SweepLength; public bool AutoSweep;
    public int LfoTarget, LfoSpeed, LfoDepth, LfoRange, LfoDelay, LfoDelayCounter, LfoCounter;
    public DsTrack Owner; public DsChan Next;
    public DsWave Wave; public int Duty, Lfsr;
    public double Pos, Step;
    public float L, R, TL, TR, Amp; public int Ramp; public bool Fresh;
}

// plays one sequence as the DS's sound driver does (Nitro SDK SND: SND_SeqMain + SND_ExChannelMain every 5.2 ms)
class DsSeqSynth : MusicPlayer
{
    const double Clock = 16756991.0;                            // the sound timers' clock (half the bus clock)
    const double UpdateS = 2728 * 64 / 33513982.0;              // the driver's alarm: 5.2095 ms
    const int RampLen = 32;                                     // a new volume comes in over 1 ms (no clicks)
    public const float Gain = 1f;                               // synth units -> the core's output (see DsMusic.Level)

    static readonly short[] Db = new short[128], Sq = new short[128];
    static readonly float[] AmpOf = new float[724];
    static readonly sbyte[] Sin = new sbyte[128];
    static readonly byte[] AttackTable = { 0, 1, 5, 14, 26, 38, 51, 63, 73, 84, 92, 100, 109, 116, 123, 127, 132, 137, 143, 0 };
    static readonly int[] Order = { 4, 5, 6, 7, 2, 0, 3, 1, 8, 9, 10, 11, 14, 12, 15, 13 };
    static DsSeqSynth()
    {
        Db[0] = Sq[0] = -32768;
        for (int i = 1; i < 128; i++)
        {
            Db[i] = (short)Math.Round(200 * Math.Log10(i / 127.0));
            Sq[i] = (short)Math.Max(-722, Math.Round(400 * Math.Log10(i / 127.0)));
        }
        for (int x = -723; x <= 0; x++)
        {   // the hardware's 7-bit volume with its divider (1, 2, 4, 16), as SND_CalcChannelVolume picks them
            int mult = x < -240 ? 16 : x < -120 ? 4 : x < -60 ? 2 : 1;
            AmpOf[x + 723] = (float)(Math.Min(127, Math.Round(127 * Math.Pow(10, x / 200.0) * mult)) / (128.0 * mult));
        }
        for (int i = 0; i < 128; i++) Sin[i] = (sbyte)Math.Round(Math.Sin(2 * Math.PI * i / 128) * 127);
    }
    public static int Decibel(int v) { return Db[Math.Max(0, Math.Min(127, v))]; }
    public static int AttackOf(int a) { return a < 109 ? 255 - a : AttackTable[Math.Min(19, 127 - Math.Min(127, a))]; }
    public static int ReleaseOf(int v) { return v >= 127 ? 0xFFFF : v == 126 ? 0x3C00 : v < 50 ? v * 2 + 1 : 0x1E00 / (126 - v); }

    readonly byte[] d; readonly int bas; readonly DsBank bank; readonly int outRate; readonly double updateLen;
    public int Tempo = 120, TempoRatio = 256, TempoCounter = 240, Volume = 127, ExtFader, Prio = 64;
    public readonly DsTrack[] Tracks = new DsTrack[16];         // null: the sequence didn't ask for that track
    public readonly DsChan[] Ch = new DsChan[16];
    readonly short[] vars = new short[32];
    uint rnd = 0x12345678;
    double untilUpdate;
    public bool Stopped;
    public long Ticks;
    public int Notes, Lost, VarCmds;                            // testing

    public DsSeqSynth(int id, byte[] seq, DsBank bank, int outRate)
    {
        Track = id; d = seq; this.bank = bank; this.outRate = outRate;
        bas = seq.Length >= 0x1C ? BitConverter.ToInt32(seq, 0x18) : 0x1C;
        if (bas < 0x10 || bas >= seq.Length) bas = Math.Min(0x1C, seq.Length);
        updateLen = UpdateS * outRate;
        for (int i = 0; i < 16; i++) Ch[i] = new DsChan { Index = i };
        for (int i = 0; i < 32; i++) vars[i] = -1;
    }
    public int Base { get { return bas; } }
    public int DataLength { get { return d.Length; } }

    // from the sequence's start (testing; the game's players are copied from RAM instead – DsMusic)
    public void StartFromBeginning(int channelMask)
    {
        Tracks[0] = new DsTrack { Active = true, Cur = bas, ChannelMask = channelMask };
        if (bas + 3 <= d.Length && d[bas] == 0xFE)
        {
            int mask = BitConverter.ToUInt16(d, bas + 1);
            Tracks[0].Cur += 3;
            for (int i = 1; i < 16; i++) if ((mask & (1 << i)) != 0) Tracks[i] = new DsTrack { ChannelMask = channelMask };
        }
    }

    // ---- notes
    void Unlink(DsChan c)
    {
        DsTrack t = c.Owner;
        if (t == null) return;
        if (t.Chans == c) t.Chans = c.Next;
        else for (DsChan p = t.Chans; p != null; p = p.Next) if (p.Next == c) { p.Next = c.Next; break; }
        c.Owner = null; c.Next = null;
    }
    void Free(DsChan c) { Unlink(c); c.Active = false; c.Prio = 0; c.Amp = 0; }

    // the channel a new note gets: the least important one of those allowed (then the quietest), if the note is at least as important
    int Alloc(int mask, int prio)
    {
        DsChan best = null;
        for (int i = 0; i < 16; i++)
        {
            DsChan c = Ch[Order[i]];
            if ((mask & (1 << c.Index)) == 0) continue;
            if (best == null) { best = c; continue; }
            if (c.Prio > best.Prio) continue;
            if (c.Prio == best.Prio && c.Amp >= best.Amp) continue;
            best = c;
        }
        if (best == null || prio < best.Prio) return -1;
        if (best.Active && best.EnvStatus != 3) Lost++;
        Free(best);
        return best.Index;
    }

    public DsWave Wave(int war, int wave)
    {
        if (war < 0 || war >= 4 || wave < 0 || wave >= bank.Waves[war].Length) return null;
        return bank.Waves[war][wave];
    }

    void PlayNote(DsTrack t, int key, int vel, int len)
    {
        DsChan c = null;
        if (t.Tie) { c = t.Chans; if (c != null) { c.Key = key; c.Velocity = vel; } }
        if (c == null)
        {
            DsInst ins = bank.Read(t.Program, key);
            if (ins == null) return;
            int allowed; DsWave w = null;
            if (ins.Type == 1) { allowed = 0xFFFF; w = Wave(ins.War, ins.Wave); if (w == null) return; }
            else if (ins.Type == 2) allowed = 0x3F00;
            else allowed = 0xC000;
            int ci = Alloc(allowed & t.ChannelMask, Math.Min(255, Prio + t.Prio));
            if (ci < 0) return;
            c = Ch[ci] = new DsChan { Index = ci };
            int rel = ins.R, l = t.Tie ? -1 : len;
            if (rel == 0xFF) { l = -1; rel = 0; }
            c.Active = true; c.Fresh = true; c.Type = ins.Type - 1; c.Wave = w; c.Duty = ins.Wave & 7; c.Lfsr = 0x7FFF;
            c.EnvAtt = -92544; c.EnvStatus = 0; c.Length = l; c.AutoSweep = true;
            c.Key = key; c.Root = ins.Root; c.Velocity = vel; c.InitPan = ins.Pan - 0x40;
            c.Attack = AttackOf(ins.A); c.Decay = ReleaseOf(ins.D); c.Sustain = ins.S; c.Release = ReleaseOf(rel);
            c.Prio = Math.Min(255, Prio + t.Prio);
            c.Owner = t; c.Next = t.Chans; t.Chans = c;
            Notes++;
        }
        if (t.Attack != 255) c.Attack = AttackOf(t.Attack);
        if (t.Decay != 255) c.Decay = ReleaseOf(t.Decay);
        if (t.Sustain != 255) c.Sustain = t.Sustain;
        if (t.Release != 255) c.Release = ReleaseOf(t.Release);
        c.SweepPitch = t.SweepPitch;
        if (t.Porta) c.SweepPitch += (short)((t.PortaKey - key) << 6);
        if (t.PortaTime == 0) { c.SweepLength = len; c.AutoSweep = false; }
        else c.SweepLength = (t.PortaTime * t.PortaTime * Math.Abs(c.SweepPitch)) >> 11;
        c.SweepCounter = 0;
    }

    // a track's volume, pitch bend and pan go to its notes; a note whose time is up starts its release
    void UpdateTrack(DsTrack t, bool periodic)
    {
        int vol = Sq[t.Volume & 127] + Sq[t.Expr & 127] + Sq[Volume & 127], fader = t.ExtFader + ExtFader;
        int pitch = ((t.PitchBend * (t.BendRange << 6)) >> 7) + t.ExtPitch;
        int pan = t.Pan;
        if (t.PanRange != 127) pan = (pan * t.PanRange + 0x40) >> 7;
        pan += t.ExtPan;
        if (vol < -0x8000) vol = -0x8000;
        if (fader < -0x8000) fader = -0x8000;
        pan = Math.Max(-128, Math.Min(127, pan));
        for (DsChan c = t.Chans; c != null; c = c.Next)
        {
            c.UserDecay2 = fader;
            if (c.EnvStatus == 3) continue;
            c.UserDecay = vol; c.UserPitch = pitch; c.UserPan = pan; c.PanRange = t.PanRange;
            c.LfoTarget = t.ModTarget; c.LfoSpeed = t.ModSpeed; c.LfoDepth = t.ModDepth; c.LfoRange = t.ModRange; c.LfoDelay = t.ModDelay;
            if (c.Length == 0 && periodic) { c.Prio = 1; c.EnvStatus = 3; }
        }
    }

    // lets a track's notes go (release: -1 = as the instrument says)
    void ReleaseAll(DsTrack t, int release)
    {
        UpdateTrack(t, false);
        for (DsChan c = t.Chans; c != null; c = c.Next)
            if (c.Active) { if (release >= 0) c.Release = ReleaseOf(release & 0xFF); c.Prio = 1; c.EnvStatus = 3; }
    }
    void FreeAll(DsTrack t) { while (t.Chans != null) Unlink(t.Chans); }
    void CloseTrack(DsTrack t) { ReleaseAll(t, -1); FreeAll(t); t.Active = false; }

    // the game muted a track (or brought it back) from outside the sequence
    public void SetMuted(DsTrack t, bool on)
    {
        if (t.Muted == on) return;
        t.Muted = on;
        if (on) { ReleaseAll(t, -1); FreeAll(t); }
    }

    // ---- the sequence
    int rdU8(DsTrack t) { return t.Cur < d.Length ? d[t.Cur++] : 0xFF; }
    int rdU16(DsTrack t) { int a = rdU8(t); return a | rdU8(t) << 8; }
    int rdU24(DsTrack t) { int a = rdU16(t); return a | rdU8(t) << 16; }
    int rdVar(DsTrack t) { int v = 0; for (int i = 0; i < 4; i++) { int b = rdU8(t); v = v << 7 | (b & 0x7F); if ((b & 0x80) == 0) break; } return v; }
    int Random() { rnd = rnd * 1664525 + 1013904223; return (int)(rnd >> 16); }
    // an argument: its normal kind (0 byte, 1 16-bit, 2 variable length), or random in a range (3), or a variable (4)
    int Arg(DsTrack t, int kind)
    {
        switch (kind)
        {
            case 0: return rdU8(t);
            case 1: return rdU16(t);
            case 2: return rdVar(t);
            case 3: { int lo = (short)rdU16(t), hi = (short)rdU16(t); return lo + ((Random() * (hi - lo + 1)) >> 16); }
            default: { int v = rdU8(t); VarCmds++; return v < 32 ? vars[v] : 0; }
        }
    }

    // one tick of a track; true: it ended
    bool StepTrack(DsTrack t)
    {
        for (DsChan c = t.Chans; c != null; c = c.Next)
        {
            if (c.Length > 0) c.Length--;
            if (!c.AutoSweep && c.SweepCounter < c.SweepLength) c.SweepCounter++;
        }
        if (t.NoteFinishWait) { if (t.Chans != null) return false; t.NoteFinishWait = false; }
        if (t.Wait > 0 && --t.Wait > 0) return false;
        for (int guard = 0; t.Wait == 0 && !t.NoteFinishWait; guard++)
        {
            if (guard > 4000 || t.Cur < bas || t.Cur >= d.Length) return true;     // broken data: the track ends
            bool run = true; int kind = -1;
            int cmd = rdU8(t);
            if (cmd == 0xA2) { cmd = rdU8(t); run = t.Cmp; VarCmds++; }
            if (cmd == 0xA0) { cmd = rdU8(t); kind = 3; }
            if (cmd == 0xA1) { cmd = rdU8(t); kind = 4; }
            if (cmd < 0x80)
            {
                int vel = rdU8(t), len = Arg(t, kind < 0 ? 2 : kind), key = cmd + t.Transpose;
                if (!run) continue;
                key = Math.Max(0, Math.Min(127, key));
                if (!t.Muted) PlayNote(t, key, vel & 127, len > 0 ? len : -1);
                t.PortaKey = key;
                if (t.NoteWait) { t.Wait = len; if (len == 0) t.NoteFinishWait = true; }
                continue;
            }
            switch (cmd & 0xF0)
            {
                case 0x80:
                {
                    int a = Arg(t, kind < 0 ? 2 : kind);
                    if (!run) break;
                    if (cmd == 0x80) t.Wait = a; else if (cmd == 0x81 && a < 0x10000) t.Program = a;
                    break;
                }
                case 0x90:
                    if (cmd == 0x93)
                    {
                        int tn = rdU8(t), off = rdU24(t);
                        if (!run) break;
                        DsTrack nt = tn < 16 ? Tracks[tn] : null;
                        if (nt != null && nt != t)
                        {
                            if (nt.Active) CloseTrack(nt);
                            DsTrack f = new DsTrack { Active = true, Cur = bas + off, ChannelMask = nt.ChannelMask, Muted = nt.Muted, ExtFader = nt.ExtFader, ExtPan = nt.ExtPan, ExtPitch = nt.ExtPitch };
                            Tracks[tn] = f;
                        }
                    }
                    else if (cmd == 0x94) { int off = rdU24(t); if (run) t.Cur = bas + off; }
                    else if (cmd == 0x95) { int off = rdU24(t); if (run && t.Depth < 3) { t.Stack[t.Depth++] = t.Cur; t.Cur = bas + off; } }
                    break;
                case 0xB0:
                {
                    int vn = rdU8(t), a = (short)Arg(t, kind < 0 ? 1 : kind);
                    VarCmds++;
                    if (!run || vn >= 32) break;
                    int v = vars[vn];
                    switch (cmd)
                    {
                        case 0xB0: v = a; break;
                        case 0xB1: v += a; break;
                        case 0xB2: v -= a; break;
                        case 0xB3: v *= a; break;
                        case 0xB4: if (a != 0) v /= a; break;
                        case 0xB5: v = a >= 0 ? v << a : v >> -a; break;
                        case 0xB6: { bool neg = a < 0; if (neg) a = -a; int r = (Random() * (a + 1)) >> 16; v = neg ? -r : r; break; }
                        case 0xB8: t.Cmp = v == a; break;
                        case 0xB9: t.Cmp = v >= a; break;
                        case 0xBA: t.Cmp = v > a; break;
                        case 0xBB: t.Cmp = v <= a; break;
                        case 0xBC: t.Cmp = v < a; break;
                        case 0xBD: t.Cmp = v != a; break;
                    }
                    vars[vn] = (short)v;
                    break;
                }
                case 0xC0:
                case 0xD0:
                {
                    int a = Arg(t, kind < 0 ? 0 : kind);
                    if (!run) break;
                    switch (cmd)
                    {
                        case 0xC0: t.Pan = (a & 0xFF) - 0x40; break;
                        case 0xC1: t.Volume = a & 127; break;
                        case 0xC2: Volume = a & 127; break;
                        case 0xC3: t.Transpose = (sbyte)a; break;
                        case 0xC4: t.PitchBend = (sbyte)a; break;
                        case 0xC5: t.BendRange = a & 0xFF; break;
                        case 0xC6: t.Prio = a & 0xFF; break;
                        case 0xC7: t.NoteWait = (a & 1) != 0; break;
                        case 0xC8: t.Tie = (a & 1) != 0; ReleaseAll(t, -1); FreeAll(t); break;
                        case 0xC9: t.PortaKey = (a & 0xFF) + t.Transpose; t.Porta = true; break;
                        case 0xCA: t.ModDepth = a & 0xFF; break;
                        case 0xCB: t.ModSpeed = a & 0xFF; break;
                        case 0xCC: t.ModTarget = a & 0xFF; break;
                        case 0xCD: t.ModRange = a & 0xFF; break;
                        case 0xCE: t.Porta = (a & 1) != 0; break;
                        case 0xCF: t.PortaTime = a & 0xFF; break;
                        case 0xD0: t.Attack = a & 0xFF; break;
                        case 0xD1: t.Decay = a & 0xFF; break;
                        case 0xD2: t.Sustain = a & 0xFF; break;
                        case 0xD3: t.Release = a & 0xFF; break;
                        case 0xD4: if (t.Depth < 3) { t.Stack[t.Depth] = t.Cur; t.LoopCount[t.Depth] = a & 0xFF; t.Depth++; } break;
                        case 0xD5: t.Expr = a & 127; break;
                        case 0xD7: SetMuted(t, (a & 0xFF) != 0); break;
                    }
                    break;
                }
                case 0xE0:
                {
                    int a = (short)Arg(t, kind < 0 ? 1 : kind);
                    if (!run) break;
                    if (cmd == 0xE0) t.ModDelay = a & 0xFFFF; else if (cmd == 0xE1) Tempo = a & 0xFFFF; else if (cmd == 0xE3) t.SweepPitch = a;
                    break;
                }
                case 0xF0:
                    if (cmd == 0xFE) { rdU16(t); break; }
                    if (!run) break;
                    if (cmd == 0xFC)
                    {
                        if (t.Depth == 0) break;
                        int count = t.LoopCount[t.Depth - 1];
                        if (count != 0 && --count == 0) { t.Depth--; break; }
                        t.LoopCount[t.Depth - 1] = count; t.Cur = t.Stack[t.Depth - 1];
                    }
                    else if (cmd == 0xFD) { if (t.Depth > 0) t.Cur = t.Stack[--t.Depth]; }
                    else if (cmd == 0xFF) return true;
                    break;
            }
        }
        return false;
    }

    void Stop() { foreach (DsTrack t in Tracks) if (t != null && t.Active) CloseTrack(t); Stopped = true; }

    // one channel, once per update: envelope, portamento, vibrato -> its volume, pan and speed
    void ChanMain(DsChan c)
    {
        int vol = Sq[c.Velocity & 127], pitch = (c.Key - c.Root) * 64;
        switch (c.EnvStatus)
        {
            case 0: c.EnvAtt = -((-c.EnvAtt * c.Attack) >> 8); if (c.EnvAtt == 0) c.EnvStatus = 1; break;
            case 1: { int sus = Sq[c.Sustain & 127] << 7; c.EnvAtt -= c.Decay; if (c.EnvAtt <= sus) { c.EnvAtt = sus; c.EnvStatus = 2; } break; }
            case 3: c.EnvAtt -= c.Release; break;
        }
        vol += c.EnvAtt >> 7;
        if (c.SweepPitch != 0 && c.SweepCounter < c.SweepLength)
        {
            pitch += (int)((long)c.SweepPitch * (c.SweepLength - c.SweepCounter) / c.SweepLength);
            if (c.AutoSweep) c.SweepCounter++;
        }
        vol += c.UserDecay + c.UserDecay2; pitch += c.UserPitch;
        long lfo = 0;
        if (c.LfoDepth != 0 && c.LfoDelayCounter >= c.LfoDelay) lfo = (long)Sin[(c.LfoCounter >> 8) & 127] * c.LfoRange * c.LfoDepth;
        if (lfo != 0) lfo = (c.LfoTarget == 1 ? lfo * 60 : lfo << 6) >> 14;
        if (c.LfoDelayCounter < c.LfoDelay) c.LfoDelayCounter++;
        else
        {
            int tmp = (c.LfoCounter + (c.LfoSpeed << 6)) >> 8;
            while (tmp >= 0x80) tmp -= 0x80;
            c.LfoCounter = ((c.LfoCounter + (c.LfoSpeed << 6)) & 0xFF) | tmp << 8;
        }
        int pan = 0;
        if (c.LfoTarget == 0) pitch += (int)lfo; else if (c.LfoTarget == 1) { if (vol > -0x8000) vol += (int)lfo; } else if (c.LfoTarget == 2) pan += (int)lfo;
        pan += c.InitPan;
        if (c.PanRange != 127) pan = (pan * c.PanRange + 0x40) >> 7;
        pan += c.UserPan;
        if (c.EnvStatus == 3 && vol <= -723) { Free(c); return; }
        c.Amp = AmpOf[Math.Max(-723, Math.Min(0, vol)) + 723];
        pan = Math.Max(0, Math.Min(127, pan + 0x40));
        if (pan == 127) pan = 128;
        c.TL = c.Amp * (128 - pan) / 128f; c.TR = c.Amp * pan / 128f;
        if (c.Fresh) { c.L = c.TL; c.R = c.TR; c.Fresh = false; c.Ramp = 0; } else c.Ramp = RampLen;
        // the channel's timer, a whole number of clock cycles as on the DS
        double ratio = Math.Pow(2, -pitch / 768.0);
        if (c.Type == 0)
        {
            int timer = Math.Max(0x10, Math.Min(0xFFFF, (int)(c.Wave.Time * ratio)));
            c.Step = Clock / timer / outRate;
        }
        else
        {
            int timer = Math.Max(0x10, Math.Min(0xFFFF, (int)(8006 * ratio)));
            if (c.Type == 1) timer = Math.Max(0x10, timer & 0xFFFC);
            c.Step = Clock / timer / outRate;
        }
    }

    void Update()
    {
        if (!Stopped)
        {
            int ticks = 0;
            while (TempoCounter >= 240) { TempoCounter -= 240; ticks++; }
            for (int i = 0; i < ticks && !Stopped; i++)
            {
                bool any = false;
                for (int k = 0; k < 16; k++)
                {
                    DsTrack t = Tracks[k];
                    if (t == null || !t.Active) continue;
                    if (StepTrack(t)) CloseTrack(t); else any = true;
                    t = Tracks[k];
                }
                Ticks++;
                if (!any) Stop();
            }
            TempoCounter += (Tempo * TempoRatio) >> 8;
            foreach (DsTrack t in Tracks) if (t != null && t.Active) UpdateTrack(t, true);
        }
        bool sounding = false;
        foreach (DsChan c in Ch) if (c.Active) { ChanMain(c); sounding |= c.Active; }
        if (Stopped && !sounding) Done = true;
    }

    void MixChan(DsChan c, float[] mix, int at, int m, float ga, float gb)
    {
        float gs = (gb - ga) / m, g = ga, l = c.L, r = c.R;
        double pos = c.Pos, st = c.Step;
        int ramp = c.Ramp; float dl = ramp > 0 ? (c.TL - l) / ramp : 0, dr = ramp > 0 ? (c.TR - r) / ramp : 0;
        if (c.Type == 0)
        {
            short[] pcm = c.Wave.Pcm; int len = c.Wave.Length, ls = c.Wave.LoopStart; bool loop = c.Wave.Loop;
            for (int k = 0; k < m; k++)
            {
                int ip = (int)pos;
                if (ip >= len)
                {
                    if (!loop) { c.Pos = pos; Free(c); return; }
                    pos -= (len - ls) * Math.Floor((pos - ls) / (len - ls)); ip = (int)pos;
                    if (ip >= len) ip = ls;
                }
                float s = pcm[ip];
                if (ramp > 0) { l += dl; r += dr; if (--ramp == 0) { l = c.TL; r = c.TR; } }
                mix[2 * (at + k)] += s * l * g; mix[2 * (at + k) + 1] += s * r * g;
                g += gs; pos += st;
            }
        }
        else if (c.Type == 1)
        {
            int high = 7 - c.Duty;                                  // duty 0: one step of eight is high, … 6: seven are; 7: none
            for (int k = 0; k < m; k++)
            {
                float s = c.Duty < 7 && ((int)pos & 7) >= high ? 32767f : -32767f;
                if (ramp > 0) { l += dl; r += dr; if (--ramp == 0) { l = c.TL; r = c.TR; } }
                mix[2 * (at + k)] += s * l * g; mix[2 * (at + k) + 1] += s * r * g;
                g += gs; pos += st; if (pos >= 8) pos -= 8 * Math.Floor(pos / 8);
            }
        }
        else
        {
            int x = c.Lfsr; float s = (x & 0x8000) != 0 ? -32767f : 32767f;
            for (int k = 0; k < m; k++)
            {
                if (ramp > 0) { l += dl; r += dr; if (--ramp == 0) { l = c.TL; r = c.TR; } }
                mix[2 * (at + k)] += s * l * g; mix[2 * (at + k) + 1] += s * r * g;
                g += gs; pos += st;
                while (pos >= 1)
                {   // 15-bit noise: the bit shifted out decides the level
                    pos -= 1;
                    bool carry = (x & 1) != 0; x = (x & 0x7FFF) >> 1;
                    if (carry) { x ^= 0x6000; x |= 0x8000; s = -32767f; } else s = 32767f;
                }
            }
            c.Lfsr = x;
        }
        c.Pos = pos; c.L = l; c.R = r; c.Ramp = ramp;
    }

    public override void MixInto(float[] mix, int n, float g0, float g1)
    {
        int i = 0;
        while (i < n && !Done)
        {
            if (untilUpdate <= 0) { Update(); untilUpdate += updateLen; }
            int m = Math.Min(n - i, Math.Max(1, (int)Math.Ceiling(untilUpdate)));
            float ga = (g0 + (g1 - g0) * i / n) * Gain, gb = (g0 + (g1 - g0) * (i + m) / n) * Gain;
            for (int k = 0; k < 16; k++) if (Ch[k].Active) MixChan(Ch[k], mix, i, m, ga, gb);
            untilUpdate -= m; i += m;
        }
    }

    public int Sounding { get { int n = 0; foreach (DsChan c in Ch) if (c.Active) n++; return n; } }
}

// ------------------------------------------------------------------------------------------------ the game's music
class DsMusic : IFastMusic
{
    const uint RamBase = 0x02000000;
    // the driver state the game keeps a copy of (SNDDriverInfo): 16 channels of 0x54 bytes, 16 players of 0x24, 32 tracks of
    // 0x40, the alarms, the channels' registers, then where the real one is in the sound CPU's memory
    const int ChanSize = 0x54, PlayerSize = 0x24, TrackSize = 0x40, PlayersAt = 16 * ChanSize, TracksAt = PlayersAt + 16 * PlayerSize,
              WorkAddrAt = 0x11C0, InfoSize = 0x11E0;

    class SeqFile { public int File; public byte[] Data; public List<DsSdat.Seq> Seqs = new List<DsSdat.Seq>(); public string Name; }
    class Cand { public int Player; public bool Paused; public SeqFile File; public long Ticks = -1; }
    class Voice { public DsSeqSynth Synth; public int Player; public SeqFile File; public float Gain; public bool Fading; public int Missing; }

    readonly string rom; readonly Func<IntPtr> ramFn; readonly int ramSize, outRate;
    DsSdat sdat;
    Dictionary<ulong, List<SeqFile>> byKey;
    readonly Dictionary<int, DsBank> banks = new Dictionary<int, DsBank>();
    readonly List<int> bankOrder = new List<int>();
    volatile bool ready, failed;
    string status = "not started";
    int driver = -1;                                            // where a copy of the driver state is in main RAM
    int shared = -1;                                            // and the work area the driver shares with the game: per player 16 variables + a tick counter
    DateTime nextScan = DateTime.MinValue, badUntil = DateTime.MinValue;
    readonly Dictionary<uint, KeyValuePair<ulong, SeqFile>> seen = new Dictionary<uint, KeyValuePair<ulong, SeqFile>>();   // sequences in RAM, by address
    const int YoungTicks = 96;                                  // a sequence that began this recently (two beats) is played from its start
    const int SharedSize = 0x280;
    readonly byte[] drv = new byte[InfoSize], shr = new byte[SharedSize];
    readonly List<Voice> voices = new List<Voice>();
    bool playing;
    public string Last = "";                                    // testing: what the last start did
    public bool testDetail; public double ScanMs; bool logged;
    public double LoadMs;                                       // testing: the slowest start

    public bool Ready { get { return ready && !failed; } }
    public bool Found { get { return driver >= 0; } }
    public string Status { get { return status; } }
    public string NowPlaying { get { string s = string.Join(" + ", voices.Where(v => !v.Fading).Select(v => v.File.Name)); return s == "" ? "-" : s; } }

    public DsMusic(string romPath, Func<IntPtr> mainRam, int size, int outRate)
    {
        rom = romPath; ramFn = mainRam; ramSize = size; this.outRate = outRate;
        Thread t = new Thread(Build) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "music index" };
        t.Start();
    }

    // …BGM… names; Boundless Black 2 adds its own music as SEQ_MUSIC_…
    static bool IsBgm(DsSdat.Seq s) { return s.Name.IndexOf("BGM", StringComparison.OrdinalIgnoreCase) >= 0 || s.Name.StartsWith("SEQ_MUSIC_", StringComparison.OrdinalIgnoreCase); }

    // does this ROM have music this can play? (a sound archive whose sequences have names, some of them …BGM…)
    public static bool Has(string romPath)
    {
        try { DsSdat s = DsSdat.Open(romPath); return s != null && s.Seqs.Any(IsBgm); }
        catch { return false; }
    }

    static ulong KeyOf(byte[] b, int at, int size)
    {
        ulong h = 14695981039346656037UL;
        for (int i = 0x1C, e = Math.Min(size, 0x11C); i < e; i++) h = (h ^ b[at + i]) * 1099511628211UL;
        return h ^ (ulong)size << 40;
    }

    // every music sequence's file, by its size and first bytes (in the background: a second or so)
    void Build()
    {
        try
        {
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            DsSdat s = DsSdat.Open(rom);
            if (s == null) throw new InvalidDataException("no sound archive in this game");
            Dictionary<int, SeqFile> files = new Dictionary<int, SeqFile>();
            Dictionary<ulong, List<SeqFile>> k = new Dictionary<ulong, List<SeqFile>>();
            using (FileStream fs = new FileStream(rom, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16))
                foreach (DsSdat.Seq q in s.Seqs.Where(IsBgm))
                {
                    SeqFile f;
                    if (!files.TryGetValue(q.File, out f))
                    {
                        int size = s.FileSize(q.File);
                        if (size < 0x20 || size > 4 << 20) continue;
                        byte[] data = s.FileData(fs, q.File);
                        if (Encoding.ASCII.GetString(data, 0, 4) != "SSEQ") continue;
                        files[q.File] = f = new SeqFile { File = q.File, Data = data, Name = q.Name };
                        ulong key = KeyOf(data, 0, data.Length);
                        List<SeqFile> l;
                        if (!k.TryGetValue(key, out l)) k[key] = l = new List<SeqFile>();
                        l.Add(f);
                    }
                    f.Seqs.Add(q);
                }
            if (files.Count == 0) throw new InvalidDataException("no music sequences in this game");
            sdat = s; byKey = k; ready = true;
            status = files.Count + " music sequences (" + sw.ElapsedMilliseconds + " ms)";
            Log.Write("fast-forward music: " + status);
        }
        catch (Exception e) { failed = true; status = "off: " + e.Message; Log.Write("fast-forward music off: " + e.Message); }
    }

    // ---- the game's RAM
    static uint U32(byte[] b, int o) { return BitConverter.ToUInt32(b, o); }
    static int U16(byte[] b, int o) { return BitConverter.ToUInt16(b, o); }
    static int S16(byte[] b, int o) { return BitConverter.ToInt16(b, o); }

    // the players of a driver state: sixteen of them in a row, each with its number in its second byte
    static bool PlayersAtOk(byte[] b, int o)
    {
        for (int i = 0; i < 16; i++)
        {
            int p = o + i * PlayerSize;
            if (b[p + 1] != i || b[p] > 7 || b[p + 2] != 0 || b[p + 3] != 0) return false;
        }
        return true;
    }

    // the shared work area: 0x20 bytes, then 16 players of (16 variables, all -1 unless a sequence set one, + a tick counter), 16 more variables
    static bool SharedOk(byte[] b, int o)
    {
        if (U32(b, o + 4) > 0xFFFF) return false;                   // a bit per playing player
        int free = 0;
        for (int i = 0; i <= 16; i++)
        {
            int v = o + 0x20 + i * 0x24, k = 0;
            while (k < 32 && b[v + k] == 0xFF) k++;
            if (k == 32) free++;
            if (i < 16 && U32(b, v + 32) > 0x0FFFFFFF) return false;
        }
        return free >= 13;
    }

    void Scan()
    {
        IntPtr ram = ramFn();
        if (ram == IntPtr.Zero || ramSize < InfoSize) return;
        System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
        byte[] b = new byte[ramSize];
        Marshal.Copy(ram, b, 0, ramSize);
        if (driver < 0)
            for (int o = PlayersAt; o + InfoSize - PlayersAt <= ramSize; o += 4)
            {
                if (b[o + 1] != 0 || b[o + PlayerSize + 1] != 1 || !PlayersAtOk(b, o)) continue;
                uint w = U32(b, o - PlayersAt + WorkAddrAt);
                if (w >> 24 != 2 && w >> 24 != 3) continue;             // the real one: in main RAM or the sound CPU's own
                driver = o - PlayersAt;
                break;
            }

        if (driver >= 0 && shared < 0)
            for (int o = 0; o + SharedSize <= ramSize; o += 4)
            {
                if (U32(b, o + 0x20) != 0xFFFFFFFF && U32(b, o + 0x44) != 0xFFFFFFFF) continue;
                if (!SharedOk(b, o)) continue;
                shared = o;
                break;
            }
        ScanMs = sw.Elapsed.TotalMilliseconds;
        if (driver >= 0 && !logged)
        {
            logged = true;
            Log.Write("fast-forward music: the game's sound state is at " + (RamBase + (uint)driver).ToString("X8") + (shared >= 0 ? ", its tick counters at " + (RamBase + (uint)shared).ToString("X8") : "") +
                      " (" + ScanMs.ToString("0.0") + " ms)");
        }
    }

    bool ReadDriver()
    {
        IntPtr ram = ramFn();
        if (driver < 0 || ram == IntPtr.Zero) return false;
        Marshal.Copy(new IntPtr(ram.ToInt64() + driver), drv, 0, InfoSize);
        if (shared >= 0)
        {
            Marshal.Copy(new IntPtr(ram.ToInt64() + shared), shr, 0, SharedSize);
            if (!SharedOk(shr, 0)) shared = -1;
        }
        if (PlayersAtOk(drv, PlayersAt)) return true;
        driver = -1; nextScan = DateTime.MinValue;                  // gone (another game state): look again
        return false;
    }

    byte[] Ram(uint addr, int len)
    {
        IntPtr ram = ramFn();
        long off = (long)addr - RamBase;
        if (ram == IntPtr.Zero || off < 0 || off + len > ramSize) return null;
        byte[] b = new byte[len];
        Marshal.Copy(new IntPtr(ram.ToInt64() + off), b, 0, len);
        return b;
    }

    // the players that play music now: their first track's sequence data is one of the ROM's music files
    List<Cand> Players()
    {
        List<Cand> r = new List<Cand>();
        for (int p = 0; p < 16; p++)
        {
            int po = PlayersAt + p * PlayerSize;
            if ((drv[po] & 1) == 0) continue;
            int tr = -1;
            for (int k = 0; k < 16 && tr < 0; k++) if (drv[po + 8 + k] < 32) tr = drv[po + 8 + k];
            if (tr < 0) continue;
            uint bas = U32(drv, TracksAt + tr * TrackSize + 0x24);
            byte[] h = Ram(bas - 0x1C, 0x11C);                     // the file's header and its first bytes
            if (h == null || h[0] != 'S' || h[1] != 'S' || h[2] != 'E' || h[3] != 'Q' || U32(h, 0x18) != 0x1C) continue;
            int size = (int)U32(h, 8);
            if (size < 0x20 || size > 4 << 20) continue;
            ulong key = KeyOf(h, 0, size);
            KeyValuePair<ulong, SeqFile> known;
            SeqFile sf = null;
            if (seen.TryGetValue(bas, out known) && known.Key == key) sf = known.Value;
            else
            {   // new at this address: all of it has to be the ROM's file
                List<SeqFile> l;
                byte[] f = byKey.TryGetValue(key, out l) ? Ram(bas - 0x1C, size) : null;
                if (f != null) sf = l.FirstOrDefault(x => x.Data.Length == size && Same(x.Data, f));
                if (seen.Count > 64) seen.Clear();
                seen[bas] = new KeyValuePair<ulong, SeqFile>(key, sf);
            }
            if (sf == null) continue;
            Cand c = new Cand { Player = p, Paused = (drv[po] & 4) != 0, File = sf };
            if (shared >= 0) c.Ticks = U32(shr, 0x20 + p * 0x24 + 0x20);
            r.Add(c);
        }
        return r;
    }
    static bool Same(byte[] a, byte[] b) { for (int i = 0x1C; i < a.Length; i++) if (a[i] != b[i]) return false; return true; }

    DsBank BankFor(int id)
    {
        DsBank b;
        if (banks.TryGetValue(id, out b)) { bankOrder.Remove(id); bankOrder.Add(id); return b; }
        int[] files = sdat.Bank(id);
        if (files == null) return null;
        using (FileStream fs = new FileStream(rom, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16)) b = new DsBank(sdat, fs, files);
        banks[id] = b; bankOrder.Add(id);
        while (bankOrder.Count > 8) { banks.Remove(bankOrder[0]); bankOrder.RemoveAt(0); }      // a few MB of samples each at most
        return b;
    }

    // a synth that carries on where the game's player is: tempo, every track's place and settings, the notes that sound
    Voice Start(Cand c)
    {
        System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
        int po = PlayersAt + c.Player * PlayerSize;
        // which of the sequences that share this file: the one whose bank is the size of the bank the player uses
        DsSdat.Seq seq = c.File.Seqs[0];
        if (c.File.Seqs.Count > 1)
        {
            byte[] bh = Ram(U32(drv, po + 0x20), 12);
            if (bh != null && bh[0] == 'S' && bh[1] == 'B')
                foreach (DsSdat.Seq q in c.File.Seqs) { int[] bf = sdat.Bank(q.Bank); if (bf != null && sdat.FileSize(bf[0]) == (int)U32(bh, 8)) { seq = q; break; } }
        }
        DsBank bank = BankFor(seq.Bank);
        if (bank == null) return null;
        DsSeqSynth s = new DsSeqSynth(seq.Id, c.File.Data, bank, outRate);
        s.Prio = drv[po + 4]; s.Volume = drv[po + 5] & 127; s.ExtFader = S16(drv, po + 6);
        s.Tempo = U16(drv, po + 0x18); s.TempoRatio = U16(drv, po + 0x1A); s.TempoCounter = U16(drv, po + 0x1C);
        int[] slot = new int[32]; for (int i = 0; i < 32; i++) slot[i] = -1;
        uint seqBase = 0;
        bool young = c.Ticks >= 0 && c.Ticks <= YoungTicks;
        if (young)
        {   // it has only just begun: from its start, so its first notes aren't lost
            int t0 = -1; for (int k = 0; k < 16 && t0 < 0; k++) if (drv[po + 8 + k] < 32) t0 = drv[po + 8 + k];
            int to = TracksAt + t0 * TrackSize;
            s.Volume = 127; s.Tempo = 120; s.TempoCounter = 240;
            s.StartFromBeginning((drv[to] & 128) != 0 ? U16(drv, to + 0x1E) : 0xFFFF);
        }
        for (int k = 0; k < 16 && !young; k++)
        {
            int ti = drv[po + 8 + k];
            if (ti >= 32) continue;
            int to = TracksAt + ti * TrackSize, fl = drv[to];
            DsTrack t = new DsTrack();
            s.Tracks[k] = t; slot[ti] = k;
            t.Active = (fl & 1) != 0; t.NoteWait = (fl & 2) != 0; t.Muted = (fl & 4) != 0; t.Tie = (fl & 8) != 0;
            t.NoteFinishWait = (fl & 16) != 0; t.Porta = (fl & 32) != 0; t.Cmp = (fl & 64) != 0;
            t.PanRange = drv[to + 1]; t.Program = U16(drv, to + 2); t.Volume = drv[to + 4] & 127; t.Expr = drv[to + 5] & 127;
            t.PitchBend = (sbyte)drv[to + 6]; t.BendRange = drv[to + 7]; t.Pan = (sbyte)drv[to + 8]; t.ExtPan = (sbyte)drv[to + 9];
            t.ExtFader = S16(drv, to + 0xA); t.ExtPitch = S16(drv, to + 0xC);
            t.Attack = drv[to + 0xE]; t.Decay = drv[to + 0xF]; t.Sustain = drv[to + 0x10]; t.Release = drv[to + 0x11];
            t.Prio = drv[to + 0x12]; t.Transpose = (sbyte)drv[to + 0x13]; t.PortaKey = drv[to + 0x14]; t.PortaTime = drv[to + 0x15];
            t.SweepPitch = S16(drv, to + 0x16);
            t.ModTarget = drv[to + 0x18]; t.ModSpeed = drv[to + 0x19]; t.ModDepth = drv[to + 0x1A]; t.ModRange = drv[to + 0x1B]; t.ModDelay = U16(drv, to + 0x1C);
            t.ChannelMask = (fl & 128) != 0 ? U16(drv, to + 0x1E) : 0xFFFF;
            t.Wait = (int)U32(drv, to + 0x20);
            if (!t.Active) continue;
            uint bas = U32(drv, to + 0x24);
            if (seqBase == 0) seqBase = bas;
            long cur = (long)U32(drv, to + 0x28) - bas + s.Base;
            if (bas != seqBase || cur < s.Base || cur >= s.DataLength) { t.Active = false; continue; }   // not in this sequence
            t.Cur = (int)cur;
            t.Depth = Math.Min(3, (int)drv[to + 0x3B]);
            for (int i = 0; i < 3; i++)
            {
                long st = (long)U32(drv, to + 0x2C + 4 * i) - bas + s.Base;
                t.Stack[i] = st >= s.Base && st < s.DataLength ? (int)st : s.DataLength;
                t.LoopCount[i] = drv[to + 0x38 + i];
            }
        }
        // the notes that sound: a track's channels (a chain, the newest first). A looping sample carries on from its loop,
        // square waves and noise from anywhere; a sample that plays once is left out (where it is can't be told)
        int notes = 0, left = 0;
        uint work = U32(drv, WorkAddrAt);
        for (int ti = 0; ti < 32 && !young; ti++)
        {
            if (slot[ti] < 0) continue;
            DsTrack t = s.Tracks[slot[ti]];
            if (!t.Active) continue;
            DsChan tail = null;
            uint cp = U32(drv, TracksAt + ti * TrackSize + 0x3C);
            for (int guard = 0; cp != 0 && guard < 16; guard++)
            {
                long ci = ((long)cp - work) / ChanSize;
                if (cp < work || ci >= 16 || ((long)cp - work) % ChanSize != 0) break;
                int co = (int)ci * ChanSize;
                cp = U32(drv, co + 0x50);
                if ((drv[co + 3] & 1) == 0 || s.Ch[ci].Active) continue;
                DsChan n = new DsChan { Index = (int)ci, Active = true, Fresh = true, Type = drv[co + 1], Lfsr = 0x7FFF };
                if (n.Type > 2) continue;
                if (n.Type == 0)
                {
                    int time = U16(drv, co + 0x3C), ls = U16(drv, co + 0x3E), len = (int)U32(drv, co + 0x40), fmt = drv[co + 0x38];
                    DsWave w = null;
                    foreach (DsWave[] arc in bank.Waves)
                    {
                        foreach (DsWave x in arc) if (x != null && x.Time == time && x.LoopStartW == ls && x.LenW == len && x.Format == fmt) { w = x; break; }
                        if (w != null) break;
                    }
                    if (w == null || !w.Loop) { left++; continue; }
                    n.Wave = w; n.Pos = w.LoopStart;
                }
                else if (n.Type == 1) n.Duty = (int)U32(drv, co + 0x44) & 7;
                n.EnvStatus = Math.Min(3, (int)drv[co + 2]); n.AutoSweep = (drv[co + 3] & 4) != 0;
                n.PanRange = drv[co + 4]; n.Root = drv[co + 5]; n.UserDecay2 = S16(drv, co + 6); n.Key = drv[co + 8]; n.Velocity = drv[co + 9] & 127;
                n.InitPan = (sbyte)drv[co + 0xA]; n.UserPan = (sbyte)drv[co + 0xB]; n.UserDecay = S16(drv, co + 0xC); n.UserPitch = S16(drv, co + 0xE);
                n.EnvAtt = (int)U32(drv, co + 0x10); n.SweepCounter = (int)U32(drv, co + 0x14); n.SweepLength = (int)U32(drv, co + 0x18);
                n.Attack = drv[co + 0x1C]; n.Sustain = drv[co + 0x1D]; n.Decay = U16(drv, co + 0x1E); n.Release = U16(drv, co + 0x20); n.Prio = drv[co + 0x22];
                n.LfoTarget = drv[co + 0x28]; n.LfoSpeed = drv[co + 0x29]; n.LfoDepth = drv[co + 0x2A]; n.LfoRange = drv[co + 0x2B]; n.LfoDelay = U16(drv, co + 0x2C);
                n.LfoDelayCounter = U16(drv, co + 0x2E); n.LfoCounter = U16(drv, co + 0x30); n.SweepPitch = S16(drv, co + 0x32); n.Length = (int)U32(drv, co + 0x34);
                s.Ch[ci] = n; n.Owner = t;
                if (tail == null) t.Chans = n; else tail.Next = n;
                tail = n; notes++;
            }
        }
        double ms = sw.Elapsed.TotalMilliseconds; if (ms > LoadMs) LoadMs = ms;
        Last = seq.Name + " (player " + c.Player + (young ? ", from its start" : ", " + s.Tracks.Count(x => x != null && x.Active) + " tracks, tempo " + s.Tempo + ", " + notes + " notes carried on, " + left + " left out") +
               (c.Ticks >= 0 ? ", tick " + c.Ticks : "") + ", " + ms.ToString("0.0") + " ms)";
        Voice v = new Voice { Synth = s, Player = c.Player, File = c.File, Gain = young ? 1 : 0 };   // from its start: no fading in
        Sync(v);
        return v;
    }

    // what the game does to a playing sequence from outside: its volume (fades), tempo ratio, muted tracks, track volume / pan / pitch
    void Sync(Voice v)
    {
        int po = PlayersAt + v.Player * PlayerSize;
        DsSeqSynth s = v.Synth;
        s.ExtFader = S16(drv, po + 6); s.TempoRatio = U16(drv, po + 0x1A);
        // every track turned down by the same amount: the game making room for a cry or a jingle – those aren't played
        // here, so the music stays as it is. Some tracks only: the music itself changes (layers), and this follows
        int duck = int.MinValue; bool same = true;
        for (int k = 0; k < 16; k++)
        {
            int ti = drv[po + 8 + k];
            if (ti >= 32 || (drv[TracksAt + ti * TrackSize] & 1) == 0) continue;
            int f = S16(drv, TracksAt + ti * TrackSize + 0xA);
            if (duck == int.MinValue) duck = f; else if (f != duck) same = false;
        }
        if (!same || duck == int.MinValue) duck = 0;
        for (int k = 0; k < 16; k++)
        {
            int ti = drv[po + 8 + k];
            DsTrack t = s.Tracks[k];
            if (ti >= 32 || t == null) continue;
            int to = TracksAt + ti * TrackSize;
            s.SetMuted(t, (drv[to] & 4) != 0);
            t.ExtPan = (sbyte)drv[to + 9]; t.ExtFader = S16(drv, to + 0xA) - duck; t.ExtPitch = S16(drv, to + 0xC);
        }
    }

    // looks at the game: new music is started (the old fades out), music that plays on is kept in step with the game's fades.
    // Every tick while fast; `check` (a few times a second) also counts how long a sequence has been gone
    void Refresh(bool check)
    {
        if (!ReadDriver()) { foreach (Voice v in voices) if (!v.Fading && check && ++v.Missing >= 3) v.Fading = true; return; }
        List<Cand> all = Players();
        bool anyPlaying = all.Any(c => !c.Paused);
        foreach (Voice v in voices)
        {
            if (v.Fading) continue;
            Cand c = all.FirstOrDefault(x => x.Player == v.Player && x.File == v.File);
            if (c != null && !c.Paused) { Sync(v); v.Missing = 0; }
            else if (c != null && !anyPlaying) v.Missing = 0;          // paused for a jingle: this carries on
            else if (anyPlaying || (check && ++v.Missing >= 3)) v.Fading = true;
        }
        foreach (Cand c in all)
        {
            if (c.Paused || voices.Any(v => !v.Fading && v.Player == c.Player && v.File == c.File)) continue;
            if (DateTime.UtcNow < badUntil) break;
            try { Voice v = Start(c); if (v != null) voices.Add(v); }
            catch (Exception e) { Log.Write("fast-forward music: " + c.File.Name + ": " + e.Message); badUntil = DateTime.UtcNow.AddSeconds(5); }
        }
    }

    public void Tick()
    {
        if (!Ready) return;
        if (driver < 0 || shared < 0)
        {
            if (DateTime.UtcNow >= nextScan)
            {
                nextScan = DateTime.UtcNow.AddSeconds(driver < 0 ? 2 : 10);   // no sound state yet (the game is starting): later
                Scan();
            }
            if (driver < 0) return;
        }
        if (playing) Refresh(false);
    }

    // true: the game's sound state is there – what plays is carried on (nothing, when the game plays no music)
    public bool Begin()
    {
        voices.Clear(); playing = false;
        if (!Ready || !ReadDriver()) return false;
        playing = true;
        Refresh(true);
        return true;
    }

    public void Check() { if (playing) Refresh(true); }
    public void End() { voices.Clear(); playing = false; }

    // how loud the synth's sum is next to the core's output: the DS's master volume (127 of 128). Measured against the
    // game's own music in White and White 2: within 0.1 dB
    public const float Level = 127f / 128;

    public void Pull(short[] dst, int n)
    {
        float[] mix = new float[n * 2];
        float dIn = (float)n / (outRate * 0.12f), dOut = (float)n / (outRate * 0.35f);
        for (int i = voices.Count - 1; i >= 0; i--)
        {
            Voice v = voices[i];
            float g1 = v.Fading ? Math.Max(0, v.Gain - dOut) : Math.Min(1, v.Gain + dIn);
            v.Synth.MixInto(mix, n, v.Gain * Level, g1 * Level);
            v.Gain = g1;
            if ((v.Fading && g1 <= 0) || v.Synth.Done) voices.RemoveAt(i);
        }
        for (int i = 0; i < n * 2; i++) dst[i] = (short)Math.Max(-32768, Math.Min(32767, mix[i]));
    }

    // ---- testing
    // a sequence from its start, by name or number, as the game would start it
    public DsSeqSynth FromStart(string which)
    {
        int id;
        DsSdat.Seq q = int.TryParse(which, out id) ? sdat.Seqs.FirstOrDefault(x => x.Id == id) : sdat.Seqs.FirstOrDefault(x => x.Name == which);
        if (q == null) return null;
        DsSeqSynth s = new DsSeqSynth(q.Id, sdat.FileData(q.File), BankFor(q.Bank), outRate);
        s.Prio = q.Prio; s.ExtFader = DsSeqSynth.Decibel(q.Vol);
        s.StartFromBeginning(sdat.PlayerChannels(q.Player));
        return s;
    }
    public IEnumerable<string> Names { get { return sdat.Seqs.Where(IsBgm).Select(x => x.Name); } }
    public string Describe()
    {
        if (!ReadDriver()) return "no sound state";
        return string.Join(", ", Players().Select(c =>
        {
            int po = PlayersAt + c.Player * PlayerSize, muted = 0, quiet = 0;
            for (int k = 0; k < 16; k++)
            {
                int ti = drv[po + 8 + k];
                if (ti >= 32) continue;
                if ((drv[TracksAt + ti * TrackSize] & 4) != 0) muted |= 1 << k;
                if (S16(drv, TracksAt + ti * TrackSize + 0xA) != 0) quiet |= 1 << k;
            }
            return "player " + c.Player + (c.Paused ? " (paused) " : " ") + c.File.Name + (testDetail ? " fader " + S16(drv, po + 6) : "") + (U16(drv, po + 0x1A) != 256 ? " tempo x" + U16(drv, po + 0x1A) / 256.0 : "") +
                   (muted != 0 ? " muted " + muted.ToString("X") : "") + (quiet != 0 ? " track volumes " + quiet.ToString("X") : "");
        }));
    }
}

// testing (--live-test): WESH_MUSICFF="from:to:speed" plays the fast-forward music as the emulator would from frame `from`
// to frame `to` at that speed (1: in step with the game) into <png>.ff.wav and notes what played when;
// WESH_SEQ="name,name…" (or "all") renders sequences from their start (the first into <png>.seq.wav)
class DsMusicTest
{
    readonly DsMusic m; readonly string png; readonly int rate, from, to, speed; readonly double fps;
    readonly List<short> pcm = new List<short>();
    readonly StringBuilder log = new StringBuilder();
    double frac; string last = null, lastGame = null; bool begun;
    readonly System.Diagnostics.Stopwatch work = new System.Diagnostics.Stopwatch();
    int calls;

    public static DsMusicTest FromEnv(string rom, Func<IntPtr> ram, int ramSize, double rate, double fps, string png)
    {
        string ff = Environment.GetEnvironmentVariable("WESH_MUSICFF"), seq = Environment.GetEnvironmentVariable("WESH_SEQ");
        if (string.IsNullOrEmpty(ff) && string.IsNullOrEmpty(seq) && Environment.GetEnvironmentVariable("WESH_MUSIC") != "1") return null;
        if (!rom.EndsWith(".nds", StringComparison.OrdinalIgnoreCase)) return null;
        return new DsMusicTest(rom, ram, ramSize, (int)Math.Round(rate), fps, png, ff);
    }

    DsMusicTest(string rom, Func<IntPtr> ram, int ramSize, int rate, double fps, string png, string ff)
    {
        this.png = png; this.rate = rate; this.fps = fps;
        from = to = -1; speed = 1;
        if (!string.IsNullOrEmpty(ff)) { string[] p = ff.Split(':'); from = int.Parse(p[0]); to = int.Parse(p[1]); speed = Math.Max(1, int.Parse(p[2])); }
        log.AppendLine("music: has " + DsMusic.Has(rom));
        m = new DsMusic(rom, ram, ramSize, rate);
        for (int k = 0; k < 600 && !m.Ready; k++) Thread.Sleep(50);
    }

    static void Wav(string path, short[] all, int rate)
    {
        using (BinaryWriter w = new BinaryWriter(File.Create(path)))
        {
            w.Write(0x46464952); w.Write(36 + all.Length * 2); w.Write(0x45564157); w.Write(0x20746D66); w.Write(16); w.Write((short)1); w.Write((short)2);
            w.Write(rate); w.Write(rate * 4); w.Write((short)4); w.Write((short)16); w.Write(0x61746164); w.Write(all.Length * 2);
            byte[] b = new byte[all.Length * 2]; Buffer.BlockCopy(all, 0, b, 0, b.Length); w.Write(b);
        }
    }

    // after every frame of the game
    public void Frame(int i)
    {
        if (i < from || i >= to || !m.Ready) return;
        work.Start(); calls++;
        if (!begun)
        {
            for (int k = 0; k < 4 && !m.Found; k++) { m.Tick(); if (!m.Found) Thread.Sleep(10); }
            begun = m.Begin();
            string audio = Environment.GetEnvironmentVariable("WESH_AUDIOOUT");
            log.AppendLine("music: frame " + i + " begun " + begun + ", the game's sound so far " + (!string.IsNullOrEmpty(audio) && File.Exists(audio) ? new FileInfo(audio).Length / 4 : 0) + " frames; " + m.Describe());
        }
        else
        {
            if ((i - from) % speed == 0) m.Tick();                    // the emulator's tick: `speed` frames of the game
            if ((i - from) % (15 * speed) == 0) { if (begun) m.Check(); else begun = m.Begin(); }
        }
        frac += rate / fps / speed;
        int n = (int)frac; frac -= n;
        short[] buf = new short[n * 2];
        if (begun) m.Pull(buf, n);
        pcm.AddRange(buf);
        work.Stop();
        string now = m.NowPlaying;
        if (now != last) { log.AppendLine("music: frame " + i + " (" + (pcm.Count / 2.0 / rate).ToString("0.00") + " s): " + now + " <- " + m.Last); last = now; }
        string game = m.Describe();
        if (game != lastGame) { log.AppendLine("  game: frame " + i + ": " + game); lastGame = game; }
    }

    public string Finish()
    {
        try
        {
            if (from >= 0)
            {
                Wav(png + ".ff.wav", pcm.ToArray(), rate);
                log.AppendLine("music: " + m.Status + "; found " + m.Found + "; " + (pcm.Count / 2.0 / rate).ToString("0.0") + " s written, " +
                               (work.Elapsed.TotalMilliseconds / Math.Max(1, calls)).ToString("0.000") + " ms of work per frame, search " + m.ScanMs.ToString("0.0") + " ms, slowest start " + m.LoadMs.ToString("0.0") + " ms");
            }
            else if (Environment.GetEnvironmentVariable("WESH_MUSIC") == "1")
            {   // as for the 3DS games: what plays at the end, ten seconds of it
                for (int k = 0; k < 4 && !m.Found; k++) m.Tick();
                bool b = m.Begin();
                short[] all = new short[rate * 2 * 10], part = new short[rate / 10 * 2];
                for (int k = 0; k < 100; k++) { m.Pull(part, part.Length / 2); Array.Copy(part, 0, all, k * part.Length, part.Length); if (k % 3 == 0) m.Check(); }
                log.AppendLine("music: " + m.Status + "; found " + m.Found + ", begun " + b + ", playing " + m.NowPlaying + " <- " + m.Last + "; " + m.Describe());
                Wav(png + ".music.wav", all, rate);
            }
            string seq = Environment.GetEnvironmentVariable("WESH_SEQ");
            if (!string.IsNullOrEmpty(seq) && m.Ready)
            {
                bool first = true;
                foreach (string name in seq == "all" ? m.Names.ToArray() : seq.Split(','))
                {
                    DsSeqSynth s = m.FromStart(name);
                    if (s == null) { log.AppendLine("seq " + name + ": none"); continue; }
                    int secs = seq == "all" ? 60 : 40;
                    float[] mix = new float[rate * 2 * secs];
                    System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                    s.MixInto(mix, rate * secs, DsMusic.Level, DsMusic.Level);
                    double sum = 0, peak = 0; foreach (float x in mix) { sum += (double)x * x; peak = Math.Max(peak, Math.Abs(x)); }
                    log.AppendLine("seq " + name + ": " + s.Ticks + " ticks, " + s.Notes + " notes, " + s.Lost + " cut off, " + s.VarCmds + " variable commands, rms " +
                                   Math.Sqrt(sum / mix.Length).ToString("0") + ", peak " + peak.ToString("0") + (s.Done ? ", ended" : "") + ", " + sw.ElapsedMilliseconds + " ms");
                    if (first) Wav(png + ".seq.wav", mix.Select(x => (short)Math.Max(-32768, Math.Min(32767, x))).ToArray(), rate);
                    first = false;
                }
            }
        }
        catch (Exception e) { log.AppendLine("music FAIL " + e); }
        return log.ToString();
    }
}
