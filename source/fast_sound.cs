// Weshonator 3000 – what fast-forward sounds like, besides "stretch" (all of it, squeezed – TimeStretch in emulator.cs):
//   chunks: the game's own sound at normal speed; every few seconds it skips ahead (a short blend) to catch up (LagPlayer)
//   music:  the game's music at normal speed, played from the game's own music files, with the game muted (FastMusic –
//           3DS games: their music is BCSTM streams (X / Y: AAC files). Which one plays, and where, is read from the game's
//           stream buffer in FCRAM: the blocks (AAC frames) there are byte for byte the file's, so the first 16 bytes of
//           each identify it)
// Built with app_launcher.cs (C# 5, .NET Framework 4).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

// ------------------------------------------------------------------------------------------------ chunks
class LagPlayer
{
    readonly int rate, cap;                     // stereo frames
    readonly short[] ring;
    long written, read, fadeFrom;
    int fadeLeft, fadeLen;
    const double MaxLagS = 7, BackS = 0.3, FadeS = 0.3;

    public LagPlayer(int rate) { this.rate = rate; cap = rate * 12; ring = new short[cap * 2]; }
    public void Reset() { written = read = 0; fadeLeft = 0; }

    public void Append(IntPtr src, int frames)
    {
        int at = 0;
        while (at < frames)
        {
            int idx = (int)((written + at) % cap), n = Math.Min(frames - at, cap - idx);
            Marshal.Copy(src + at * 4, ring, idx * 2, n * 2);
            at += n;
        }
        written += frames;
        if (written - read > cap - rate) { read = written - (long)(BackS * rate); fadeLeft = 0; }   // way behind (shouldn't happen)
    }

    public void Pull(short[] dst, int n)
    {
        for (int i = 0; i < n; i++)
        {
            if (fadeLeft == 0 && written - read > MaxLagS * rate)
            {   // too far behind the game: blend over to just behind where it is now
                fadeFrom = read; read = written - (long)(BackS * rate);
                fadeLen = fadeLeft = (int)(FadeS * rate);
            }
            float l = 0, r = 0;
            if (read < written) { int k = (int)(read % cap) * 2; l = ring[k]; r = ring[k + 1]; read++; }
            if (fadeLeft > 0)
            {
                float t = (float)fadeLeft / fadeLen;       // 1 -> 0: the old part fades out, the new one in
                int k = (int)(fadeFrom % cap) * 2;
                l = l * (1 - t) + ring[k] * t; r = r * (1 - t) + ring[k + 1] * t;
                fadeFrom++; fadeLeft--;
            }
            dst[2 * i] = (short)l; dst[2 * i + 1] = (short)r;
        }
    }
}

// ------------------------------------------------------------------------------------------------ BCSTM (3DS music)
class Bcstm
{
    public int Codec, Channels, Rate, LoopStart, Frames, BlockCount, BlockSize, BlockSamples, LastSamples, LastPadded;
    public bool Loop;
    public long Data, Seek = -1;                // offsets in the file: the sample data, the per-block history (SEEK)
    public short[][] Coefs;

    static int I32(byte[] b, long o) { return BitConverter.ToInt32(b, (int)o); }
    static int U16(byte[] b, long o) { return BitConverter.ToUInt16(b, (int)o); }

    // needs only the file's start (header + INFO)
    public static Bcstm Parse(byte[] b)
    {
        if (b.Length < 0x40 || Encoding.ASCII.GetString(b, 0, 4) != "CSTM") return null;
        long info = -1, seek = -1, data = -1;
        int nb = U16(b, 0x10);
        for (int i = 0; i < nb; i++)
        {
            int t = U16(b, 0x14 + i * 12), off = I32(b, 0x14 + i * 12 + 4);
            if (t == 0x4000) info = off; else if (t == 0x4001) seek = off; else if (t == 0x4002) data = off;
        }
        if (info < 0 || data < 0) return null;
        long bas = info + 8, si = bas + I32(b, bas + 4);
        Bcstm h = new Bcstm();
        h.Codec = b[si]; h.Loop = b[si + 1] != 0; h.Channels = b[si + 2];
        h.Rate = I32(b, si + 4); h.LoopStart = I32(b, si + 8); h.Frames = I32(b, si + 12); h.BlockCount = I32(b, si + 16);
        h.BlockSize = I32(b, si + 20); h.BlockSamples = I32(b, si + 24); h.LastSamples = I32(b, si + 32); h.LastPadded = I32(b, si + 36);
        h.Data = data + 8 + I32(b, si + 52);
        if (seek >= 0) h.Seek = seek + 8;
        if (h.Channels < 1 || h.BlockCount < 1 || h.BlockSize <= 0 || h.BlockSamples <= 0) return null;
        h.Coefs = new short[h.Channels][];
        if (h.Codec == 2)
        {
            long ct = bas + I32(b, bas + 20);
            if (I32(b, ct) < h.Channels) return null;
            for (int c = 0; c < h.Channels; c++)
            {
                long ci = ct + I32(b, ct + 4 + c * 8 + 4), ai = ci + I32(b, ci + 4);
                h.Coefs[c] = new short[16];
                for (int k = 0; k < 16; k++) h.Coefs[c][k] = BitConverter.ToInt16(b, (int)(ai + 2 * k));
            }
        }
        return h;
    }

    public long Block(int i, int c) { return Data + (long)i * BlockSize * Channels + (long)c * (i == BlockCount - 1 ? LastPadded : BlockSize); }
    public int SamplesIn(int i) { return i == BlockCount - 1 ? LastSamples : BlockSamples; }
}

// one music track being played at normal speed
abstract class MusicPlayer
{
    public int Track;
    public float Vol = 1;                       // how loud the game plays it (from the sound archive)
    public bool Done;
    // adds n stereo frames times gain (from..to, ramped) to mix
    public abstract void MixInto(float[] mix, int n, float g0, float g1);
}

// plays one BCSTM from a block on, looping like the game does
class TrackPlayer : MusicPlayer
{
    readonly byte[] f; readonly Bcstm h;
    readonly short[][] buf; int block = -1, pos, len;
    readonly short[] yn1, yn2;
    readonly double step; double frac; float pl, pr, nl, nr;   // resampling to the output rate (most are the same)

    public TrackPlayer(int track, byte[] file, Bcstm hdr, int startBlock, int outRate)
    {
        Track = track; f = file; h = hdr;
        buf = new short[h.Channels][]; for (int c = 0; c < h.Channels; c++) buf[c] = new short[h.BlockSamples];
        yn1 = new short[h.Channels]; yn2 = new short[h.Channels];
        step = (double)h.Rate / outRate;
        SeekTo(Math.Max(0, Math.Min(h.BlockCount - 1, startBlock)), 0);
        NextSource(); NextSource();
    }

    void SeekTo(int b, int skip)
    {
        for (int c = 0; c < h.Channels; c++)
        {   // the SEEK block has the two samples before every block, per channel
            long s = h.Seek + ((long)b * h.Channels + c) * 4;
            if (h.Seek >= 0 && s + 4 <= f.Length) { yn1[c] = BitConverter.ToInt16(f, (int)s); yn2[c] = BitConverter.ToInt16(f, (int)s + 2); }
            else { yn1[c] = 0; yn2[c] = 0; }
        }
        Decode(b);
        pos = Math.Min(skip, len);
    }

    void Decode(int b)
    {
        block = b; len = h.SamplesIn(b);
        for (int c = 0; c < h.Channels; c++)
        {
            long p = h.Block(b, c);
            short[] o = buf[c], co = h.Coefs[c];
            int y1 = yn1[c], y2 = yn2[c];
            if (h.Codec == 2)                                          // 8-byte frames: predictor/scale, then 14 nibbles
                for (int i = 0; i < len; )
                {
                    if (p >= f.Length) { o[i++] = 0; continue; }
                    int ps = f[p++], scale = 1 << (ps & 15), ci = (ps >> 4) & 7, c1 = co[ci * 2], c2 = co[ci * 2 + 1];
                    for (int k = 0; k < 14 && i < len; k++)
                    {
                        if (p >= f.Length) break;
                        int nib = (k & 1) == 0 ? f[p] >> 4 : f[p++] & 15;
                        if (nib >= 8) nib -= 16;
                        int v = ((nib * scale) << 11) + 1024 + c1 * y1 + c2 * y2 >> 11;
                        v = Math.Max(-32768, Math.Min(32767, v));
                        y2 = y1; y1 = v; o[i++] = (short)v;
                    }
                }
            else if (h.Codec == 1)
                for (int i = 0; i < len; i++) o[i] = p + 2 * i + 1 < f.Length ? BitConverter.ToInt16(f, (int)(p + 2 * i)) : (short)0;
            else
                for (int i = 0; i < len; i++) o[i] = p + i < f.Length ? (short)((sbyte)f[p + i] << 8) : (short)0;
            yn1[c] = (short)y1; yn2[c] = (short)y2;
        }
    }

    void NextSource()
    {
        pl = nl; pr = nr;
        if (Done) { nl = nr = 0; return; }
        if (pos >= len || (long)block * h.BlockSamples + pos >= h.Frames)
        {
            if ((long)(block + 1) * h.BlockSamples < h.Frames && block + 1 < h.BlockCount) { Decode(block + 1); pos = 0; }
            else if (h.Loop) SeekTo(h.LoopStart / h.BlockSamples, h.LoopStart % h.BlockSamples);
            else { Done = true; nl = nr = 0; return; }
            if (pos >= len) { Done = true; nl = nr = 0; return; }
        }
        nl = buf[0][pos]; nr = buf[h.Channels > 1 ? 1 : 0][pos];
        pos++;
    }

    public override void MixInto(float[] mix, int n, float g0, float g1)
    {
        for (int i = 0; i < n; i++)
        {
            float g = g0 + (g1 - g0) * i / n, t = (float)frac;
            mix[2 * i] += (pl + (nl - pl) * t) * g; mix[2 * i + 1] += (pr + (nr - pr) * t) * g;
            frac += step;
            while (frac >= 1) { frac -= 1; NextSource(); }
        }
    }
}

// plays a decoded track (X / Y's AAC) from a sample on, looping between the game's loop points
class PcmPlayer : MusicPlayer
{
    readonly short[] pcm; readonly int ch; readonly long frames, loopStart, loopEnd;
    readonly double step; double pos;
    public PcmPlayer(int track, short[] samples, int channels, int rate, long start, long loopStart, long loopEnd, int outRate)
    {
        Track = track; pcm = samples; ch = Math.Max(1, channels); frames = pcm.Length / ch;
        this.loopStart = loopStart; this.loopEnd = loopEnd > loopStart && loopEnd <= frames ? loopEnd : -1;
        step = (double)rate / outRate;
        pos = start;
        if (this.loopEnd > 0) while (pos >= this.loopEnd) pos -= this.loopEnd - loopStart;
        if (pos >= frames) Done = true;
    }
    float At(long i, int c) { return i < frames ? pcm[i * ch + (c < ch ? c : 0)] : 0f; }
    public override void MixInto(float[] mix, int n, float g0, float g1)
    {
        for (int i = 0; i < n && !Done; i++)
        {
            float g = g0 + (g1 - g0) * i / n;
            long k = (long)pos; float t = (float)(pos - k);
            long k2 = k + 1; if (loopEnd > 0 && k2 >= loopEnd) k2 = loopStart;
            mix[2 * i] += (At(k, 0) + (At(k2, 0) - At(k, 0)) * t) * g;
            mix[2 * i + 1] += (At(k, 1) + (At(k2, 1) - At(k, 1)) * t) * g;
            pos += step;
            if (loopEnd > 0 && pos >= loopEnd) pos -= loopEnd - loopStart;
            else if (pos >= frames) Done = true;
        }
    }
}

// the 3DS game's music: which BCSTM / AAC file plays (and where), found in FCRAM; plays it at normal speed
class FastMusic : IFastMusic
{
    struct Key : IEquatable<Key>
    {
        public ulong A, B;
        public bool Equals(Key o) { return A == o.A && B == o.B; }
        public override int GetHashCode() { return (int)(A ^ (A >> 29) ^ (B * 0x9E3779B1)); }
    }
    class Track { public string Path; public long Off, Size; public Bcstm H; public float Vol = DefaultVol; public bool Aac; public long LoopStart, LoopEnd = -1; }
    const float DefaultVol = 0.4f;               // a track the sound archive doesn't list (most are 0.25-0.6)
    struct Hit { public long Addr; public int Track, Block, Ch; }

    readonly string rom; readonly IntPtr fc; readonly long fcSize; readonly int outRate;
    readonly List<Track> tracks = new List<Track>();
    Dictionary<Key, int> keys;                  // block start -> track << 16 | block << 4 | channel (AAC: frame start -> track << 16 | frame)
    bool hasBcstm, hasAac;
    ulong[] bloom;                              // quick "maybe" for a block start: bit per low 24 bits
    volatile bool ready, failed;
    public string Status { get; private set; }
    long ring = -1;                             // where in FCRAM the stream buffer is (centre of the hits)
    long scanAt = -1; List<Hit> scanHits; DateTime nextScan = DateTime.MinValue;
    const int Window = 0x40000;
    MusicPlayer cur, old; float curGain, oldGain;
    volatile MusicPlayer ready2;                // an AAC track decoded on its own thread: Pull takes it over
    volatile int decoding = -1;
    readonly Dictionary<int, short[]> decoded = new Dictionary<int, short[]>();   // the last few AAC tracks, decoded
    readonly List<int> decodedOrder = new List<int>();
    int decodedRate = 48000, decodedCh = 2;
    readonly Dictionary<int, int[]> decodedFmt = new Dictionary<int, int[]>();     // track → rate, channels
    int lastTrack = -1, sameCount; string lastSig; DateTime sigSince;
    public bool Playing { get { return cur != null; } }
    public string NowPlaying { get { MusicPlayer c = cur ?? ready2; return c == null ? (decoding >= 0 ? "decoding " + tracks[decoding].Path : "-") : tracks[c.Track].Path; } }   // testing
    public bool Found { get { return ring >= 0; } }

    public FastMusic(string romPath, IntPtr fcram, long size, int outRate)
    {
        rom = romPath; fc = fcram; fcSize = size; this.outRate = outRate; Status = "not started";
        Thread t = new Thread(Build) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "music index" };
        t.Start();
    }

    // every block's first 16 bytes, from every BCSTM in the game (a second or two, in the background)
    void Build()
    {
        try
        {
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            Dictionary<Key, int> k = new Dictionary<Key, int>();
            HashSet<Key> dup = new HashSet<Key>();
            using (FileStream fs = new FileStream(rom, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16))
            {
                DexReader.CxiFile cxi = new DexReader.CxiFile(fs);
                Dictionary<string, long[]> loops;
                Dictionary<string, float> vols = Volumes(fs, cxi, out loops);
                byte[] key = new byte[16];
                foreach (string p in cxi.Paths.Where(x => x.EndsWith(".bcstm", StringComparison.OrdinalIgnoreCase)).OrderBy(x => x))
                {
                    long[] e = cxi.Entry(p);
                    byte[] head = new byte[(int)Math.Min(e[1], 0x1000)];
                    fs.Seek(e[0], SeekOrigin.Begin); ReadAll(fs, head);
                    Bcstm h = Bcstm.Parse(head);
                    if (h == null || h.Codec != 2 || tracks.Count >= 0x7FFF) continue;
                    int ti = tracks.Count;
                    float vol;
                    tracks.Add(new Track { Path = p, Off = e[0], Size = e[1], H = h, Vol = vols.TryGetValue(System.IO.Path.GetFileName(p).ToLowerInvariant(), out vol) ? vol : DefaultVol });
                    for (int b = 0; b < h.BlockCount && b < 4096; b++)
                        for (int c = 0; c < h.Channels && c < 16; c++)
                        {
                            long at = h.Block(b, c);
                            if (at + 16 > e[1]) continue;
                            fs.Seek(e[0] + at, SeekOrigin.Begin); ReadAll(fs, key);
                            if (key.Count(x => x == 0) > 8) continue;            // silence: the same in many places
                            Key kk = new Key { A = BitConverter.ToUInt64(key, 0), B = BitConverter.ToUInt64(key, 8) };
                            if (k.ContainsKey(kk)) dup.Add(kk); else k[kk] = ti << 16 | b << 4 | c;
                        }
                }
                // X / Y: AAC (ADTS) files; every frame starts with its 7-9 byte header, so the frame's first 16 bytes identify it
                foreach (string p in cxi.Paths.Where(x => x.EndsWith(".aac", StringComparison.OrdinalIgnoreCase)).OrderBy(x => x))
                {
                    long[] e = cxi.Entry(p);
                    if (e[1] < 64 || e[1] > 64 << 20 || tracks.Count >= 0x7FFF) continue;
                    byte[] f = new byte[e[1]];
                    fs.Seek(e[0], SeekOrigin.Begin); ReadAll(fs, f);
                    int ti = tracks.Count, frame = 0;
                    string name = System.IO.Path.GetFileName(p).ToLowerInvariant();
                    float vol; long[] lp;
                    Track tr = new Track { Path = p, Off = e[0], Size = e[1], Aac = true, Vol = vols.TryGetValue(name, out vol) ? vol : DefaultVol };
                    if (loops.TryGetValue(name, out lp)) { tr.LoopStart = lp[0]; tr.LoopEnd = lp[1]; }
                    tracks.Add(tr);
                    for (int o = 0; o + 16 <= f.Length && frame < 0x10000; frame++)
                    {
                        if (f[o] != 0xFF || (f[o + 1] & 0xF6) != 0xF0) break;
                        int len = (f[o + 3] & 3) << 11 | f[o + 4] << 3 | f[o + 5] >> 5;
                        if (len < 7) break;
                        Key kk = new Key { A = BitConverter.ToUInt64(f, o), B = BitConverter.ToUInt64(f, o + 8) };
                        if (k.ContainsKey(kk)) dup.Add(kk); else k[kk] = ti << 16 | frame;
                        o += len;
                    }
                    hasAac = true;
                }
                hasBcstm = tracks.Any(x => !x.Aac);
            }
            foreach (Key d in dup) k.Remove(d);
            ulong[] bl = new ulong[1 << 18];
            foreach (Key kk in k.Keys) { int bit = (int)(kk.A & 0xFFFFFF); bl[bit >> 6] |= 1UL << (bit & 63); }
            keys = k; bloom = bl; ready = true;
            Status = tracks.Count + " music files (" + tracks.Count(x => x.Vol != DefaultVol) + " with their volume), " + k.Count + " blocks (" + sw.ElapsedMilliseconds + " ms)";
            Log.Write("fast-forward music: " + Status);
        }
        catch (Exception e) { failed = true; Status = "off: " + e.Message; Log.Write("fast-forward music off: " + e.Message); }
    }
    // how loud the game plays each stream: the sound archive (BCSAR) lists every sound with its file and a volume
    // (0-127, 127 = as recorded). Checked in Ultra Moon: a route theme with volume 38 plays at 0.299 of the file.
    // X / Y's AAC streams also have their loop points there (in samples): stream info + 0x11 loop flag, +0x14 start, +0x18 end
    static Dictionary<string, float> Volumes(FileStream fs, DexReader.CxiFile cxi, out Dictionary<string, long[]> loops)
    {
        Dictionary<string, float> v = new Dictionary<string, float>();
        loops = new Dictionary<string, long[]>();
        try
        {
            string sar = cxi.Paths.FirstOrDefault(x => x.EndsWith(".bcsar", StringComparison.OrdinalIgnoreCase));
            if (sar == null) return v;
            long[] e = cxi.Entry(sar);
            byte[] h = new byte[0x40]; fs.Seek(e[0], SeekOrigin.Begin); ReadAll(fs, h);
            if (Encoding.ASCII.GetString(h, 0, 4) != "CSAR") return v;
            long infoAt = -1; int infoLen = 0;
            for (int i = 0; i < BitConverter.ToUInt16(h, 0x10) && 0x14 + i * 12 + 12 <= h.Length; i++)
                if (BitConverter.ToUInt16(h, 0x14 + i * 12) == 0x2001) { infoAt = BitConverter.ToUInt32(h, 0x14 + i * 12 + 4); infoLen = BitConverter.ToInt32(h, 0x14 + i * 12 + 8); }
            if (infoAt < 0 || infoLen <= 0 || infoLen > 64 << 20) return v;
            byte[] b = new byte[infoLen]; fs.Seek(e[0] + infoAt, SeekOrigin.Begin); ReadAll(fs, b);
            const int bas = 8;
            int sounds = -1, files = -1;
            for (int i = 0; i < 8; i++)
            {
                int t = BitConverter.ToUInt16(b, bas + i * 8), o = BitConverter.ToInt32(b, bas + i * 8 + 4);
                if (t == 0x2100) sounds = bas + o; else if (t == 0x2106) files = bas + o;
            }
            if (sounds < 0 || files < 0) return v;
            Dictionary<int, string> names = new Dictionary<int, string>();
            int nf = BitConverter.ToInt32(b, files);
            for (int i = 0; i < nf; i++)
            {
                int en = files + BitConverter.ToInt32(b, files + 4 + i * 8 + 4);
                if (BitConverter.ToUInt16(b, en) != 0x220D) continue;                   // external file: its name follows
                int p = en + BitConverter.ToInt32(b, en + 4), z = Array.IndexOf(b, (byte)0, p);
                if (z > p) names[i] = Encoding.ASCII.GetString(b, p, z - p).Replace('\\', '/');
            }
            int ns = BitConverter.ToInt32(b, sounds);
            for (int i = 0; i < ns; i++)
            {
                int en = sounds + BitConverter.ToInt32(b, sounds + 4 + i * 8 + 4);
                string n;
                if (!names.TryGetValue(BitConverter.ToInt32(b, en), out n)) continue;
                n = System.IO.Path.GetFileName(n).ToLowerInvariant();
                if (!v.ContainsKey(n)) v[n] = Math.Min(127, (int)b[en + 8]) / 127f;
                if (n.EndsWith(".aac") && !loops.ContainsKey(n) && BitConverter.ToUInt16(b, en + 0xC) == 0x2201)
                {
                    int si = en + BitConverter.ToInt32(b, en + 0x10);
                    if (si + 0x1C <= b.Length && b[si + 0x11] != 0 && (BitConverter.ToInt32(b, si + 0xC) & 6) == 6)
                    {
                        long ls = BitConverter.ToInt32(b, si + 0x14), le = BitConverter.ToInt32(b, si + 0x18);
                        if (ls >= 0 && le > ls) loops[n] = new[] { ls, le };
                    }
                }
            }
        }
        catch (Exception x) { Log.Write("fast-forward music: no volumes (" + x.Message + ")"); }
        return v;
    }

    static void ReadAll(FileStream fs, byte[] b) { int got = 0; while (got < b.Length) { int r = fs.Read(b, got, b.Length - got); if (r <= 0) throw new EndOfStreamException(); got += r; } }

    public bool Ready { get { return ready && !failed; } }

    // looks for hits in [from, from+len) of FCRAM
    void Scan(long from, long len, List<Hit> hits)
    {
        from &= ~15L; if (from < 0) { len += from; from = 0; }
        len = Math.Min(len, fcSize - from); if (len < 16) return;
        byte[] b = new byte[len];
        Marshal.Copy(new IntPtr(fc.ToInt64() + from), b, 0, (int)len);
        ulong[] bl = bloom;
        int v;
        if (hasBcstm)
            for (int i = 0; i + 16 <= len; i += 16)
            {
                ulong a = BitConverter.ToUInt64(b, i);
                int bit = (int)(a & 0xFFFFFF);
                if ((bl[bit >> 6] & (1UL << (bit & 63))) == 0) continue;
                if (!keys.TryGetValue(new Key { A = a, B = BitConverter.ToUInt64(b, i + 8) }, out v) || tracks[v >> 16].Aac) continue;
                hits.Add(new Hit { Addr = from + i, Track = v >> 16, Block = (v >> 4) & 0xFFF, Ch = v & 15 });
            }
        if (hasAac)                                                      // AAC frames aren't aligned: every ADTS sync word
            for (int i = 0; i + 16 <= len; i++)
            {
                if (b[i] != 0xFF || (b[i + 1] & 0xF6) != 0xF0) continue;
                if (!keys.TryGetValue(new Key { A = BitConverter.ToUInt64(b, i), B = BitConverter.ToUInt64(b, i + 8) }, out v) || !tracks[v >> 16].Aac) continue;
                hits.Add(new Hit { Addr = from + i, Track = v >> 16, Block = v & 0xFFFF, Ch = 0 });
            }
    }

    // every game tick: finds the stream buffer, a slice of FCRAM at a time (2 MB a tick – about two seconds in all)
    public void Tick()
    {
        if (!Ready || ring >= 0) return;
        if (scanAt < 0)
        {
            if (DateTime.UtcNow < nextScan) return;
            scanAt = 0; scanHits = new List<Hit>();
        }
        Scan(scanAt, 2 << 20, scanHits);
        scanAt += 2 << 20;
        if (scanAt < fcSize) return;
        scanAt = -1;
        // the buffer: the 256 KB with the most hits
        List<Hit> h = scanHits.OrderBy(x => x.Addr).ToList();
        int best = 0, bi = -1;
        for (int i = 0, j = 0; i < h.Count; i++)
        {
            while (h[i].Addr - h[j].Addr > Window) j++;
            if (i - j + 1 > best) { best = i - j + 1; bi = i; }
        }
        if (best >= 2) { ring = h[bi].Addr - Window / 2; Log.Write("fast-forward music: stream buffer at FCRAM +" + ring.ToString("X") + " (" + best + " blocks of " + tracks[h[bi].Track].Path + ")"); }
        else nextScan = DateTime.UtcNow.AddSeconds(5);                           // no music yet (title screen): later
    }

    // what plays now: track and block (-1 = nothing found)
    bool Detect(out int track, out int block, out string sig)
    {
        track = -1; block = 0; sig = "";
        if (ring < 0) return false;
        List<Hit> hits = new List<Hit>();
        Scan(ring - Window, Window * 3, hits);
        if (hits.Count == 0) return false;
        track = hits.GroupBy(x => x.Track).OrderByDescending(g => g.Count()).First().Key;
        int t = track;
        List<int> bl = hits.Where(x => x.Track == t && x.Ch == 0).Select(x => x.Block).Distinct().OrderBy(x => x).ToList();
        if (bl.Count == 0) bl = hits.Where(x => x.Track == t).Select(x => x.Block).Distinct().OrderBy(x => x).ToList();
        // the longest run of blocks in a row: the game plays its first while the rest wait
        int runStart = bl[0], runLen = 1, bestStart = bl[0], bestLen = 1;
        for (int i = 1; i < bl.Count; i++)
        {
            if (bl[i] == bl[i - 1] + 1) runLen++; else { runStart = bl[i]; runLen = 1; }
            if (runLen > bestLen) { bestLen = runLen; bestStart = runStart; }
        }
        block = bestStart;
        sig = t + ":" + string.Join(",", bl);
        return true;
    }

    // fast-forward starts: carry on with what the game plays, from where it is
    public bool Begin()
    {
        old = null; cur = null; ready2 = null; lastTrack = -1; sameCount = 0; lastSig = null;
        int t, b; string sig;
        if (!Detect(out t, out b, out sig)) { if (ring >= 0) { ring = -1; nextScan = DateTime.MinValue; } return false; }
        Start(t, b, true);
        lastSig = sig; sigSince = DateTime.UtcNow;
        return true;
    }

    // a few times a second while fast: a new track (battle, new area), or the music stopped
    public void Check()
    {
        int t, b; string sig;
        if (!Detect(out t, out b, out sig))
        {
            if (++sameCount > 8 && ring >= 0) { ring = -1; nextScan = DateTime.MinValue; }   // the buffer moved: look again
            return;
        }
        if (sig != lastSig) { lastSig = sig; sigSince = DateTime.UtcNow; }
        else if (cur != null && (DateTime.UtcNow - sigSince).TotalSeconds > 3) { FadeOut(); return; }   // the game's music stopped
        if (cur != null && t == cur.Track || decoding == t) { lastTrack = t; sameCount = 0; return; }
        if (t == lastTrack) sameCount++; else { lastTrack = t; sameCount = 1; }
        if (sameCount >= 2 || cur == null) Start(t, b, false);
    }

    void Start(int t, int b, bool first)
    {
        try
        {
            Track tr = tracks[t];
            if (tr.Aac) { StartAac(t, b); return; }
            byte[] f = new byte[tr.Size];
            using (FileStream fs = new FileStream(rom, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            { fs.Seek(tr.Off, SeekOrigin.Begin); ReadAll(fs, f); }
            Bcstm h = Bcstm.Parse(f) ?? tr.H;
            old = cur; oldGain = curGain;
            cur = new TrackPlayer(t, f, h, b, outRate) { Vol = tr.Vol }; curGain = 0;
            sameCount = 0;
        }
        catch (Exception e) { Log.Write("fast-forward music: " + e.Message); }
    }

    // X / Y: decode the AAC file (Windows' decoder, well under a second) on its own thread, then carry on from where the game
    // is by then: frame b when it was found + the time the decoding took
    void StartAac(int t, int frame)
    {
        Track tr = tracks[t];
        decoding = t; sameCount = 0;
        DateTime asked = DateTime.UtcNow;
        Thread th = new Thread(() =>
        {
            try
            {
                short[] pcm; int[] fmt = null;
                lock (decoded) { decoded.TryGetValue(t, out pcm); decodedFmt.TryGetValue(t, out fmt); }
                int myRate = fmt != null ? fmt[0] : decodedRate, myCh = fmt != null ? fmt[1] : decodedCh;   // each track keeps its own
                if (pcm == null)
                {
                    byte[] f = new byte[tr.Size];
                    using (FileStream fs = new FileStream(rom, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) { fs.Seek(tr.Off, SeekOrigin.Begin); ReadAll(fs, f); }
                    int rate, ch;
                    pcm = AacDecoder.Decode(f, out rate, out ch);
                    if (pcm == null) { failed = true; Status = "off: AAC can't be decoded on this Windows"; return; }
                    decodedRate = myRate = rate; decodedCh = myCh = ch;
                    lock (decoded)
                    {
                        decoded[t] = pcm; decodedFmt[t] = new[] { rate, ch }; decodedOrder.Remove(t); decodedOrder.Add(t);
                        while (decodedOrder.Count > 4) { decoded.Remove(decodedOrder[0]); decodedFmt.Remove(decodedOrder[0]); decodedOrder.RemoveAt(0); }   // about 30 MB each at most
                    }
                }
                long start = (long)frame * 1024 + (long)((DateTime.UtcNow - asked).TotalSeconds * myRate);
                if (decoding == t) ready2 = new PcmPlayer(t, pcm, myCh, myRate, start, tr.LoopStart, tr.LoopEnd, outRate) { Vol = tr.Vol };
            }
            catch (Exception e) { Log.Write("fast-forward music: " + e.Message); }
            finally { if (decoding == t) decoding = -1; }
        }) { IsBackground = true, Name = "music decode" };
        th.Start();
    }

    void FadeOut() { if (cur != null) { old = cur; oldGain = curGain; cur = null; } }
    public void End() { cur = null; old = null; ready2 = null; decoding = -1; }

    // n stereo frames at normal speed (blends: the old track out, the new one in, over about a third of a second)
    public void Pull(short[] dst, int n)
    {
        float[] mix = new float[n * 2];
        float d = (float)n / (outRate * 0.35f);
        MusicPlayer nw = ready2;
        if (nw != null) { ready2 = null; old = cur; oldGain = curGain; cur = nw; curGain = 0; }
        if (old != null) { float g1 = Math.Max(0, oldGain - d); old.MixInto(mix, n, oldGain * old.Vol, g1 * old.Vol); oldGain = g1; if (g1 <= 0) old = null; }
        if (cur != null) { float g1 = Math.Min(1, curGain + d); cur.MixInto(mix, n, curGain * cur.Vol, g1 * cur.Vol); curGain = g1; if (cur.Done) cur = null; }
        for (int i = 0; i < n * 2; i++) dst[i] = (short)Math.Max(-32768, Math.Min(32767, mix[i]));
    }
}
