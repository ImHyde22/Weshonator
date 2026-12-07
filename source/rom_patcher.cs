// ROMs tab: patches for every other souldew game, written in place into the ROM souldew built.
//   Max friendship     base friendship (personal byte 0x14) of every species/form -> 255
//   Fast-hatching eggs egg cycles (personal byte 0x13) of every species/form -> 0 (hatches at the next step check)
// Gen 5 (.nds):  personal NARC a/0/1/6, entries 0x3C (B/W) / 0x4C (B2/W2)
// Gen 6/7 (.cxi): personal GARC a/2/1/8 (X/Y, 0x40) / a/1/9/5 (OR/AS, 0x50) / a/0/1/7 (S/M + US/UM, 0x54); its last file is the whole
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

    // randomized runs: the same patch, written into the run's LayeredFS folder (the base game stays untouched).
    // Uses the randomizer's copy of the Pokémon data if it wrote one, else the base game's.
    public static bool PatchMods(string baseCxi, string modRomfs, bool friendship, bool fastEggs, out string message)
    {
        try
        {
            byte[] d; int psize; string file;
            using (FileStream f = new FileStream(baseCxi, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                DexReader.CxiFile c = new DexReader.CxiFile(f);
                file = PersonalFile(c, out psize);
                if (!c.Has(file)) { message = "not X/Y, Omega Ruby/Alpha Sapphire, Sun/Moon or Ultra Sun/Ultra Moon"; return false; }
                string mod = Path.Combine(modRomfs, file.Replace('/', Path.DirectorySeparatorChar));
                d = File.Exists(mod) ? File.ReadAllBytes(mod) : c.File(file);
            }
            List<long> entries = GarcEntries(d, psize, 0);
            if (entries.Count < 600) { message = "couldn't find the Pokémon data"; return false; }
            foreach (long at in entries)
            {
                if (fastEggs) d[at + Cycles] = 0;
                if (friendship) d[at + Friendship] = 255;
            }
            string dest = Path.Combine(modRomfs, file.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            File.WriteAllBytes(dest, d);
            List<string> what = new List<string>();
            if (friendship) what.Add("max friendship");
            if (fastEggs) what.Add("fast-hatching eggs");
            message = string.Join(" + ", what) + " (" + entries.Count + " entries)";
            return true;
        }
        catch (Exception e) { message = e.Message; return false; }
    }

    // X / Y, Sun / Moon, Ultra Sun / Ultra Moon: battles give 1 EXP. Every species' base EXP yield (personal u16 at 0x22) -> 0, so
    // the game's formula leaves only its "+ 1" (times the trainer / Lucky Egg bonuses). EVs come from other bytes and stay.
    // Done in the run's LayeredFS folder (<save>\Azahar\load\mods\<title id>\romfs\a\0\1\7) when the game starts, so it
    // can be switched off again: a file that was there before is kept as .wesh-orig and put back. X / Y: a/2/1/8.
    public const int BaseExp = 0x22;
    // a 3DS game's personal data (one file per species + the whole table last) and its entry size: X / Y a/2/1/8 (0x40),
    // Omega Ruby / Alpha Sapphire a/1/9/5 (0x50: X / Y's + the move tutor bits), Gen 7 a/0/1/7 (0x54)
    public static string PersonalFile(DexReader.CxiFile c, out int size)
    {
        if (c.Title.StartsWith("sango")) { size = 0x50; return "a/1/9/5"; }
        if (c.Title.StartsWith("kujira")) { size = 0x40; return "a/2/1/8"; }
        size = 0x54; return "a/0/1/7";
    }
    public static string LowExp(string rom, string saveDir, bool on)
    {
        try
        {
            string modRoot = Path.Combine(saveDir, "Azahar", "load", "mods");
            using (FileStream f = new FileStream(rom, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                DexReader.CxiFile c = new DexReader.CxiFile(f);
                ulong top = c.ProgramId & 0xFFFFFFFFFFFFFF00UL;
                bool gen7 = top == 0x0004000000164800UL || top == 0x0004000000175E00UL || top == 0x00040000001B5000UL || top == 0x00040000001B5100UL;
                bool xy = top == 0x0004000000055D00UL || top == 0x0004000000055E00UL || top == 0x000400000011C400UL || top == 0x000400000011C500UL;
                int psize;
                string pf = PersonalFile(c, out psize);                       // the personal data: X / Y 0x40 bytes a species, OR / AS 0x50, Gen 7 0x54
                if (!(gen7 || xy) || !c.Has(pf)) return on ? "1 EXP: only X / Y, Omega Ruby / Alpha Sapphire, Sun / Moon and Ultra Sun / Ultra Moon" : null;
                string tid = c.ProgramId.ToString("X16");
                string dir = Directory.Exists(modRoot) ? Directory.GetDirectories(modRoot).FirstOrDefault(x => Path.GetFileName(x).Equals(tid, StringComparison.OrdinalIgnoreCase)) : null;
                if (dir == null) dir = Path.Combine(modRoot, tid);
                string file = Path.Combine(new[] { dir, "romfs" }.Concat(pf.Split('/')).ToArray()), mark = file + ".wesh-1exp", orig = file + ".wesh-orig";
                if (!on)
                {
                    if (!File.Exists(mark)) return null;
                    if (File.Exists(orig)) { File.Copy(orig, file, true); File.Delete(orig); }
                    else if (File.Exists(file)) File.Delete(file);
                    File.Delete(mark);
                    return "1 EXP off: battles give normal EXP again";
                }
                if (File.Exists(mark) && File.Exists(file)) return null;          // on already
                byte[] d;
                if (File.Exists(file)) { File.Copy(file, orig, true); d = File.ReadAllBytes(file); }
                else d = c.File(pf);
                List<long> entries = GarcEntries(d, psize, 0);
                if (entries.Count < 600) return "1 EXP: couldn't find the Pokémon data";
                foreach (long at in entries) { d[at + BaseExp] = 0; d[at + BaseExp + 1] = 0; }
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllBytes(file, d);
                File.WriteAllText(mark, "Weshonator 3000: base EXP 0 for " + entries.Count + " entries (" + DateTime.Now.ToString("s") + ")");
                return "1 EXP on: battles give 1 EXP (" + entries.Count + " entries)";
            }
        }
        catch (Exception e) { return "1 EXP not applied: " + e.Message; }
    }
    // Black / White / Black 2 / White 2: the same (base EXP u16 at personal +0x22, a/0/1/6 – Bulbasaur 64 in White and White 2),
    // written into the run's own copy of the ROM before the game loads (only a run's: never a library ROM). The original
    // values go into <rom>.wesh-1exp, which switching it off puts back.
    public static string LowExpNds(string rom, bool on)
    {
        try
        {
            string mark = rom + ".wesh-1exp";
            if (!Path.GetFullPath(rom).StartsWith(Path.GetFullPath(Paths.OwnRuns), StringComparison.OrdinalIgnoreCase))
                return on ? "1 EXP: only for Weshonator's own runs (they have their own copy of the game)" : null;
            if (!on)
            {
                if (!File.Exists(mark)) return null;
                string[] lines = File.ReadAllLines(mark).Where(l => l.Contains('=')).ToArray();
                using (FileStream f = new FileStream(rom, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                    foreach (string l in lines)
                    {
                        string[] p = l.Split('=');
                        int v = int.Parse(p[1]);
                        f.Position = long.Parse(p[0]);
                        f.Write(new[] { (byte)v, (byte)(v >> 8) }, 0, 2);
                    }
                File.Delete(mark);
                return "1 EXP off: battles give normal EXP again (" + lines.Length + " entries)";
            }
            if (File.Exists(mark)) return null;                                  // on already
            string game;
            List<long> entries = NdsEntries(rom, out game);
            if (entries.Count < 600) return "1 EXP: couldn't find the Pokémon data";
            StringBuilder orig = new StringBuilder("# Weshonator 3000: base EXP before 1 EXP (offset=value), " + DateTime.Now.ToString("s") + "\r\n");
            using (FileStream f = new FileStream(rom, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                byte[] two = new byte[2];
                foreach (long at in entries)
                {
                    f.Position = at + BaseExp;
                    if (f.Read(two, 0, 2) != 2) return "1 EXP: the ROM ends early";
                    orig.Append((at + BaseExp) + "=" + (two[0] | two[1] << 8) + "\r\n");
                }
                File.WriteAllText(mark, orig.ToString());
                foreach (long at in entries) { f.Position = at + BaseExp; f.Write(new byte[2], 0, 2); }
            }
            return "1 EXP on: battles give 1 EXP (" + game + ", " + entries.Count + " entries)";
        }
        catch (Exception e) { return "1 EXP not applied: " + e.Message; }
    }
    // the run's switch, in its 3DS save folder
    public static bool LowExpWanted(string saveDir) { return RunSwitch(saveDir, "lowexp"); }
    public static void SetLowExpWanted(string saveDir, bool on) { SetRunSwitch(saveDir, "lowexp", on); }
    // the run's switches (lowexp, battleset, textfast), one "key=1" line each, in its 3DS save folder
    public static bool RunSwitch(string saveDir, string key)
    {
        try { string f = Path.Combine(saveDir, "weshonator.ini"); return File.Exists(f) && File.ReadAllLines(f).Any(l => l.Trim() == key + "=1"); } catch { return false; }
    }
    // a DS run's in-game switches as NewRun's opts ("set,fast,exp"), to carry them into a partner's run or a new attempt
    public static string DsOpts(string dir)
    {
        List<string> o = new List<string>();
        if (RunSwitch(dir, "battleset")) o.Add("set"); if (RunSwitch(dir, "textfast")) o.Add("fast"); if (RunSwitch(dir, "lowexp")) o.Add("exp");
        try
        {   // and the ROM extras it was made with (SetRomOpts)
            string f = Path.Combine(dir, "weshonator.ini");
            string line = File.Exists(f) ? File.ReadAllLines(f).FirstOrDefault(l => l.Trim().StartsWith("romopts=")) : null;
            if (line != null) o.AddRange(line.Trim().Substring(8).Split(',').Where(t => t.Length > 0 && RomTokens.Contains(t)));
        }
        catch { }
        return string.Join(",", o.ToArray());
    }
    // a plain DS run's ROM extras (NewRun's opts minus the in-game switches), kept as "romopts=…" in its weshonator.ini
    static readonly string[] RomTokens = { "friendship", "eggs", "candies", "vwopts", "legendary", "static", "starter", "gift", "egg", "screen" };
    public static void SetRomOpts(string dir, string opts)
    {
        Directory.CreateDirectory(dir);
        string f = Path.Combine(dir, "weshonator.ini");
        List<string> lines = File.Exists(f) ? File.ReadAllLines(f).Where(l => l.Trim().Length > 0 && !l.Trim().StartsWith("romopts=")).ToList() : new List<string>();
        lines.Add("romopts=" + string.Join(",", (opts ?? "").Split(',').Where(t => RomTokens.Contains(t)).ToArray()));
        File.WriteAllLines(f, lines);
    }
    public static void SetRunSwitch(string saveDir, string key, bool on)
    {
        Directory.CreateDirectory(saveDir);
        string f = Path.Combine(saveDir, "weshonator.ini");
        List<string> lines = File.Exists(f) ? File.ReadAllLines(f).Where(l => l.Trim().Length > 0 && !l.Trim().StartsWith(key + "=")).ToList() : new List<string>();
        lines.Add(key + "=" + (on ? 1 : 0));
        File.WriteAllLines(f, lines);
    }

    // offsets of every personal entry in a GARC held in memory (+ base, for offsets inside a bigger file)
    static List<long> GarcEntries(byte[] d, int size, long baseOff)
    {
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
        if (files.Count < 2 || files[1][1] != size) throw new InvalidDataException("unexpected Pokémon data size");
        List<long> l = new List<long>();
        for (int i = 1; i < files.Count; i++)
        {
            int[] fl = files[i];
            if (fl[1] == size) l.Add(baseOff + fl[0]);
            else if (i == files.Count - 1 && fl[1] > size && fl[1] % size == 0)          // the whole table in one file
                for (int k = 1; k < fl[1] / size; k++) l.Add(baseOff + fl[0] + (long)k * size);
        }
        return l;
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
             : Gen5Code.Boundless(code) ? Gen5Code.BoundlessName : Gen5Code.B2w2(code) ? "Black 2 / White 2" : "Gen 5 game";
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
            int size;
            string file = PersonalFile(c, out size);
            if (!c.Has(file)) throw new InvalidDataException("not X/Y, Omega Ruby/Alpha Sapphire, Sun/Moon or Ultra Sun/Ultra Moon");
            game = c.Title.StartsWith("sango") ? "Omega Ruby / Alpha Sapphire" : c.Title.StartsWith("kujira") ? "X / Y" : "Sun / Moon / Ultra Sun / Ultra Moon";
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
