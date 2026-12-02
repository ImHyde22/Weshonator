// ROMs tab: patches for every other souldew game, written in place into the ROM souldew built.
//   Max friendship     base friendship (personal byte 0x14) of every species/form -> 255
//   Fast-hatching eggs egg cycles (personal byte 0x13) of every species/form -> 0 (hatches at the next step check)
// Gen 5 (.nds):  personal NARC a/0/1/6, entries 0x3C (B/W) / 0x4C (B2/W2)
// Gen 6/7 (.cxi): personal GARC a/2/1/8 (X/Y, 0x40) / a/0/1/7 (S/M + US/UM, 0x54); its last file is the whole
//                 table in one piece, which is patched too.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

static class RomPatcher
{
    const int Cycles = 0x13, Friendship = 0x14;

    // dryRun: change nothing, only report what would change
    public static bool Patch(string path, bool friendship, bool fastEggs, bool candies, bool dryRun, out string message)
    {
        bool nds = path.EndsWith(".nds", StringComparison.OrdinalIgnoreCase);
        if (!friendship && !fastEggs && !(candies && nds)) { message = "nothing to do"; return false; }
        string candyNote = "";
        if (candies && nds)                                  // first, so a ROM it can't do still gets the rest
        {
            byte[] rom = File.ReadAllBytes(path);
            string why;
            Dictionary<int, byte[]> gift = ItemGift.BuildForGame(rom, 50, 999, out why);
            if (gift == null) candyNote = " (no Rare Candies: " + why + ")";
            else if (!dryRun)
            {
                using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                    foreach (KeyValuePair<int, byte[]> c in gift.OrderBy(x => x.Key))
                    {
                        if (c.Key > f.Length)
                        {
                            f.Position = f.Length;
                            byte[] fill = Enumerable.Repeat((byte)0xFF, (int)(c.Key - f.Length)).ToArray();
                            f.Write(fill, 0, fill.Length);
                        }
                        f.Position = c.Key;
                        f.Write(c.Value, 0, c.Value.Length);
                    }
                candyNote = " + 999 Rare Candies after the starter";
            }
            else candyNote = " (Rare Candies: hook found)";
        }
        if (!friendship && !fastEggs)
        {
            message = "Gen 5" + candyNote;
            return !candyNote.StartsWith(" (no");
        }
        List<long> entries;                                   // absolute offset of every personal entry
        string game;
        try
        {
            if (path.EndsWith(".nds", StringComparison.OrdinalIgnoreCase)) entries = NdsEntries(path, out game);
            else if (path.EndsWith(".cxi", StringComparison.OrdinalIgnoreCase)) entries = CxiEntries(path, out game);
            else { message = "not an .nds or .cxi ROM"; return false; }
        }
        catch (Exception e) { message = e.Message; return false; }
        if (entries == null || entries.Count < 600) { message = "couldn't find the Pokémon data"; return false; }

        int changed = 0;
        Dictionary<int, int> cyc = new Dictionary<int, int>(), fr = new Dictionary<int, int>();
        using (FileStream f = new FileStream(path, FileMode.Open, dryRun ? FileAccess.Read : FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            byte[] two = new byte[2];
            foreach (long at in entries)
            {
                f.Position = at + Cycles;
                if (f.Read(two, 0, 2) != 2) { message = "ROM ends early"; return false; }
                cyc[two[0]] = (cyc.ContainsKey(two[0]) ? cyc[two[0]] : 0) + 1;
                fr[two[1]] = (fr.ContainsKey(two[1]) ? fr[two[1]] : 0) + 1;
                byte c = fastEggs ? (byte)0 : two[0], h = friendship ? (byte)255 : two[1];
                if (c == two[0] && h == two[1]) continue;
                changed++;
                if (dryRun) continue;
                f.Position = at + Cycles;
                f.Write(new[] { c, h }, 0, 2);
            }
        }
        // sanity: most species have 20 egg cycles and 70 base friendship in every one of these games
        if (dryRun)
        {
            message = game + ": " + entries.Count + " entries, " + changed + " would change; cycles " + Top(cyc) + "; friendship " + Top(fr) + candyNote;
            return true;
        }
        List<string> what = new List<string>();
        if (friendship) what.Add("max friendship");
        if (fastEggs) what.Add("fast-hatching eggs");
        message = game + ": " + string.Join(" + ", what) + (changed == 0 ? " (already set)" : "") + candyNote;
        return true;
    }

    static string Top(Dictionary<int, int> h)
    {
        return string.Join(" ", h.OrderByDescending(x => x.Value).Take(4).Select(x => x.Key + "×" + x.Value));
    }

    static List<long> NdsEntries(string path, out string game)
    {
        byte[] rom = File.ReadAllBytes(path);
        string code = Encoding.ASCII.GetString(rom, 0x0C, 4);
        game = code.StartsWith("IRA") || code.StartsWith("IRB") ? "Black / White"
             : code.StartsWith("IRE") || code.StartsWith("IRD") ? "Black 2 / White 2" : "Gen 5 game";
        int[] m = new Nds(rom).NarcMembers("a/0/1/6");
        List<long> l = new List<long>();
        int size = m[3] - m[2];                                 // entry 1 (Bulbasaur) sets the size
        if (size != 0x3C && size != 0x4C) throw new InvalidDataException("unexpected Pokémon data (not a Gen 5 game?)");
        for (int i = 1; i < m.Length / 2; i++)
            if (m[2 * i + 1] - m[2 * i] == size) l.Add(m[2 * i]);
        return l;
    }

    static List<long> CxiEntries(string path, out string game)
    {
        using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            DexReader.CxiFile c = new DexReader.CxiFile(f);
            if (c.Title.StartsWith("sango")) throw new InvalidDataException("Omega Ruby / Alpha Sapphire isn't supported yet");
            bool xy = c.Title.StartsWith("kujira");
            string file = xy ? "a/2/1/8" : "a/0/1/7";
            if (!c.Has(file)) throw new InvalidDataException("not X/Y, Sun/Moon or Ultra Sun/Ultra Moon");
            game = xy ? "X / Y" : "Sun / Moon / Ultra Sun / Ultra Moon";
            long[] e = c.Entry(file);
            byte[] d = new byte[e[1]];
            f.Position = e[0];
            int got = 0;
            while (got < d.Length) { int r = f.Read(d, got, d.Length - got); if (r <= 0) throw new EndOfStreamException(); got += r; }
            if (Encoding.ASCII.GetString(d, 0, 4) != "CRAG") throw new InvalidDataException("Pokémon data isn't a GARC");
            int pos = BitConverter.ToInt32(d, 4), dataOff = BitConverter.ToInt32(d, 0x10);
            int fato = BitConverter.ToInt32(d, pos + 4), count = BitConverter.ToUInt16(d, pos + 8);
            int fatb = pos + fato;
            List<int[]> files = new List<int[]>();               // [start, length] inside the GARC
            for (int i = 0; i < count; i++)
            {
                int p = fatb + 12 + BitConverter.ToInt32(d, pos + 12 + 4 * i);
                if (BitConverter.ToUInt32(d, p) == 0) { files.Add(new[] { 0, 0 }); continue; }
                int s = BitConverter.ToInt32(d, p + 4), en = BitConverter.ToInt32(d, p + 8);
                files.Add(new[] { dataOff + s, en - s });
            }
            int size = xy ? 0x40 : 0x54;
            if (files.Count < 2 || files[1][1] != size) throw new InvalidDataException("unexpected Pokémon data size");
            List<long> l = new List<long>();
            for (int i = 1; i < files.Count; i++)
            {
                int[] fl = files[i];
                if (fl[1] == size) l.Add(e[0] + fl[0]);
                else if (i == files.Count - 1 && fl[1] > size && fl[1] % size == 0)          // the whole table in one file
                    for (int k = 1; k < fl[1] / size; k++) l.Add(e[0] + fl[0] + (long)k * size);
            }
            return l;
        }
    }
}
