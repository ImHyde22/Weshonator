// Weshonator 3000 – reads the PC boxes from a souldew run's in-game save (as of the last time you saved in
// the game). Gen 5 (.sav next to the ROM) and Gen 6/7 (the run's Azahar save folder: ctr\saves\<sha1("run-<id>-<slot>")>).
// Pokémon data is stored encrypted (LCRNG XOR + block shuffle) – the same scheme PKHeX documents.
// Built with app_launcher.cs (C# 5, .NET Framework 4).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

static class SaveReader
{
    static readonly string[] Orders = { "ABCD", "ABDC", "ACBD", "ACDB", "ADBC", "ADCB", "BACD", "BADC", "BCAD", "BCDA", "BDAC", "BDCA",
                                        "CABD", "CADB", "CBAD", "CBDA", "CDAB", "CDBA", "DABC", "DACB", "DBAC", "DBCA", "DCAB", "DCBA" };

    // The save file of a run: Gen 5 keeps "<rom name>.sav" in the run folder; 3DS games have their own Azahar SD card.
    public static string FindSave(string runDir, string runId, string slot, string romPath)
    {
        if (romPath != null && romPath.EndsWith(".nds", StringComparison.OrdinalIgnoreCase))
        {
            string sav = Path.ChangeExtension(romPath, ".sav");
            return File.Exists(sav) ? sav : null;
        }
        string key;
        using (SHA1 h = SHA1.Create())
            key = BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes("run-" + runId + "-" + slot))).Replace("-", "").ToLowerInvariant().Substring(0, 16);
        string sd = Path.Combine(Paths.SoulLink, "ctr", "saves", key, "Azahar", "sdmc", "Nintendo 3DS");
        string own = Path.Combine(Paths.Home, "3ds", runId, "Azahar", "sdmc", "Nintendo 3DS");      // Weshonator's own 3DS runs
        if (runDir != null && runDir.StartsWith(Paths.OwnRuns, StringComparison.OrdinalIgnoreCase)) sd = own;
        if (!Directory.Exists(sd)) return null;
        return Directory.GetFiles(sd, "main", SearchOption.AllDirectories)
                        .Where(p => p.Replace('\\', '/').Contains("/title/00040000/"))
                        .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
    }

    // every Pokémon in the PC: box, slot, species, form, nickname, exp, ability, nature, item, moves, IVs/EVs (Showdown order)
    public static List<Dictionary<string, object>> ReadBoxes(string path)
    {
        byte[] s = File.ReadAllBytes(path);
        int start, boxes, boxSize, size;
        bool gen5;
        switch (s.Length)
        {
            case 0x80000: gen5 = true; start = 0x400; boxes = 24; boxSize = 0x1000; size = 136; break;    // Black/White, B2/W2
            case 0x100000: gen5 = true; start = 0x400; boxes = 40; boxSize = 0x1000; size = 136; break;   // Boundless Black 2 (25-40 from 0x25F00)
            case 0x65600: gen5 = false; start = 0x22600; boxes = 31; boxSize = 30 * 232; size = 232; break; // X/Y
            case 0x76000: gen5 = false; start = 0x33000; boxes = 31; boxSize = 30 * 232; size = 232; break; // Omega Ruby / Alpha Sapphire
            case 0x6BE00: gen5 = false; start = 0x4E00; boxes = 32; boxSize = 30 * 232; size = 232; break;  // Sun/Moon
            case 0x6CC00: gen5 = false; start = 0x5200; boxes = 32; boxSize = 30 * 232; size = 232; break;  // Ultra Sun/Moon
            default: throw new InvalidDataException("unknown save size " + s.Length);
        }
        List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
        for (int b = 0; b < boxes; b++)
            for (int k = 0; k < 30; k++)
            {
                int off = (s.Length == 0x100000 && b >= 24 ? 0x25F00 + (b - 24) * boxSize : start + b * boxSize) + k * size;
                if (off + size > s.Length) continue;
                Dictionary<string, object> p = gen5 ? Pk5(s, off) : Pk67(s, off);
                if (p == null) continue;
                p["box"] = b + 1; p["slot"] = k + 1;
                list.Add(p);
            }
        return list;
    }

    static byte[] Decrypt(byte[] s, int off, int size, uint seed, int sv, int blockSize)
    {
        byte[] d = new byte[size];
        Array.Copy(s, off, d, 0, size);
        for (int i = 8; i < size; i += 2)
        {
            seed = unchecked(seed * 0x41C64E6D + 0x6073);
            ushort v = (ushort)(BitConverter.ToUInt16(d, i) ^ (seed >> 16));
            d[i] = (byte)v; d[i + 1] = (byte)(v >> 8);
        }
        byte[] o = (byte[])d.Clone();
        string order = Orders[sv];
        for (int k = 0; k < 4; k++)
            Array.Copy(d, 8 + k * blockSize, o, 8 + "ABCD".IndexOf(order[k]) * blockSize, blockSize);
        return o;
    }

    static bool ChecksumOk(byte[] d, int end, ushort chk)
    {
        int sum = 0;
        for (int i = 8; i < end; i += 2) sum += BitConverter.ToUInt16(d, i);
        return (ushort)sum == chk;
    }

    // stats order in the data: HP Atk Def Spe SpA SpD -> HP Atk Def SpA SpD Spe
    static int[] Showdown(int[] v) { return new[] { v[0], v[1], v[2], v[4], v[5], v[3] }; }
    static int[] Ivs(uint w) { int[] v = new int[6]; for (int i = 0; i < 6; i++) v[i] = (int)((w >> (5 * i)) & 31); return Showdown(v); }

    static Dictionary<string, object> Pk5(byte[] s, int off)
    {
        uint pid = BitConverter.ToUInt32(s, off);
        ushort chk = BitConverter.ToUInt16(s, off + 6);
        if (pid == 0 && chk == 0) return null;
        byte[] d = Decrypt(s, off, 136, chk, (int)(((pid & 0x3E000) >> 13) % 24), 32);
        if (!ChecksumOk(d, 136, chk)) return null;
        int sp = BitConverter.ToUInt16(d, 8);
        uint iv = BitConverter.ToUInt32(d, 0x38);
        if (sp == 0 || (iv & 0x40000000) != 0) return null;                  // empty or an egg
        return Make(pid.ToString("x8"), sp, d[0x40] >> 3, Nick(d, 0x48, 11, 0xFFFF), BitConverter.ToInt32(d, 0x10),
                    d[0x15] | (d[0x44] == 'B' && d[0x45] == '2' && d[0x46] == 'A' ? d[0x47] << 8 : 0), d[0x41], BitConverter.ToUInt16(d, 0x0A), Moves(d, 0x28), Ivs(iv),
                    Showdown(new int[] { d[0x18], d[0x19], d[0x1A], d[0x1B], d[0x1C], d[0x1D] }));
    }

    static Dictionary<string, object> Pk67(byte[] s, int off)
    {
        uint ec = BitConverter.ToUInt32(s, off);
        ushort chk = BitConverter.ToUInt16(s, off + 6);
        if (ec == 0 && chk == 0) return null;
        byte[] d = Decrypt(s, off, 232, ec, (int)(((ec >> 13) & 31) % 24), 56);
        if (!ChecksumOk(d, 232, chk)) return null;
        int sp = BitConverter.ToUInt16(d, 8);
        uint iv = BitConverter.ToUInt32(d, 0x74);
        if (sp == 0 || (iv & 0x40000000) != 0) return null;
        return Make(BitConverter.ToUInt32(d, 0x18).ToString("x8"), sp, d[0x1D] >> 3, Nick(d, 0x40, 12, 0), BitConverter.ToInt32(d, 0x10),
                    d[0x14], d[0x1C], BitConverter.ToUInt16(d, 0x0A), Moves(d, 0x5A), Ivs(iv),
                    Showdown(new int[] { d[0x1E], d[0x1F], d[0x20], d[0x21], d[0x22], d[0x23] }));
    }

    static int[] Moves(byte[] d, int at) { return Enumerable.Range(0, 4).Select(k => (int)BitConverter.ToUInt16(d, at + 2 * k)).Where(m => m > 0).ToArray(); }

    static string Nick(byte[] d, int at, int max, int end)
    {
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < max; i++)
        {
            int c = BitConverter.ToUInt16(d, at + 2 * i);
            if (c == end || c == 0 || c == 0xFFFF) break;
            sb.Append((char)c);
        }
        return sb.ToString();
    }

    static Dictionary<string, object> Make(string pid, int sp, int form, string nick, int exp, int ability, int nature, int item, int[] moves, int[] ivs, int[] evs)
    {
        return new Dictionary<string, object> {
            { "key", "pc-" + pid }, { "species", sp }, { "form", form }, { "nick", nick }, { "exp", exp }, { "ability", ability },
            { "nature", nature }, { "item", item }, { "moves", moves }, { "ivs", ivs }, { "evs", evs } };
    }
}
