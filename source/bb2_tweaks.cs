// Boundless Black 2 randomizer, smaller settings: minimum catch rate (personal 0x08; level 5 = the battle code always catches),
// EXP growth rate (personal 0x15), wild Pokémon's held items (personal 0x0C / 0x0E / 0x10: 50 % / 5 % / 1 %; the same item in the
// first two = always), faster text (arm9), every trainer battle a double (trainer data, overlay 36, arm9, text boxes a/0/8/9) and
// in-game trades (a/1/6/3: what you get, what they want, held items; nicknames and the trade people's words follow).
// Code patches are UPR ZX's for Black 2 (gen5_offsets.ini, instant_text/b2_instant_text.ips), each only where the bytes it
// expects are found – the hack kept Black 2's code there.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

static partial class Bb2Randomizer
{
    // arm9 as plain code (unpacked if needed), or null; compEnd: where the module params keep the packed end
    static byte[] Arm9Code(byte[] rom, out int compEnd)
    {
        compEnd = -1;
        int a9 = BitConverter.ToInt32(rom, 0x20), a9size = BitConverter.ToInt32(rom, 0x2C);
        byte[] raw = new byte[a9size];
        Array.Copy(rom, a9, raw, 0, a9size);
        int magic = -1;
        for (int i = 0; i + 8 <= Math.Min(raw.Length, 0x8000) && magic < 0; i += 4)
            if (BitConverter.ToUInt32(raw, i) == 0xDEC00621 && BitConverter.ToUInt32(raw, i + 4) == 0x2106C0DE) magic = i;
        if (magic < 0) return null;
        compEnd = magic - 8;
        return BitConverter.ToUInt32(raw, compEnd) != 0 ? Blz.Decompress(raw) : raw;
    }

    // edit returns false if it found nothing to change; then nothing is written. Stored unpacked (Arm9Unpacked).
    static string Arm9Edit(byte[] rom, Dictionary<int, byte[]> writes, Func<byte[], bool> edit)
    {
        int compEnd;
        byte[] code = Arm9Code(rom, out compEnd);
        if (code == null) return "arm9 not understood";
        byte[] code2 = (byte[])code.Clone();
        if (!edit(code2)) return "code not found";
        return Arm9Unpacked(rom, code2, compEnd, writes);
    }

    // an overlay as plain code, or null
    static byte[] OverlayCode(byte[] rom, Nds nds, int id)
    {
        int ovt = BitConverter.ToInt32(rom, 0x50), ovtSize = BitConverter.ToInt32(rom, 0x54);
        if (ovtSize < (id + 1) * 32 || BitConverter.ToInt32(rom, ovt + id * 32) != id) return null;
        int fid = BitConverter.ToInt32(rom, ovt + id * 32 + 0x18);
        uint flags = BitConverter.ToUInt32(rom, ovt + id * 32 + 0x1C);
        byte[] raw = new byte[nds.FatEnd(fid) - nds.FatStart(fid)];
        Array.Copy(rom, nds.FatStart(fid), raw, 0, raw.Length);
        byte[] code = (flags & 0x01000000) != 0 ? Blz.Decompress(raw) : raw;
        return code.Length == BitConverter.ToInt32(rom, ovt + id * 32 + 8) ? code : null;
    }

    // an overlay edited and stored unpacked: where it is if it fits, else moved (ItemGift.Place)
    static string OverlayEdit(byte[] rom, Nds nds, int id, Dictionary<int, byte[]> writes, Func<byte[], bool> edit)
    {
        byte[] code = OverlayCode(rom, nds, id);
        if (code == null) return "overlay " + id + " not understood";
        byte[] code2 = (byte[])code.Clone();
        if (!edit(code2)) return "code not found in overlay " + id;
        int ovt = BitConverter.ToInt32(rom, 0x50), fid = BitConverter.ToInt32(rom, ovt + id * 32 + 0x18);
        uint flags = BitConverter.ToUInt32(rom, ovt + id * 32 + 0x1C);
        // packed again (checked: it unpacks to the same bytes), so it stays in its place; else stored plain
        byte[] packed = (flags & 0x01000000) != 0 ? BlzPack(code2) : null;
        if (packed != null && !Blz.Decompress(packed).SequenceEqual(code2)) packed = null;
        Dictionary<int, byte[]> moved = ItemGift.Place(rom, fid, packed ?? code2);
        if (moved == null) return "no room for overlay " + id;
        PutPlaced(rom, writes, moved);
        uint nf = packed != null ? (flags & 0xFE000000) | 0x01000000 | (uint)packed.Length : flags & 0xFE000000;
        Put(rom, writes, ovt + id * 32 + 0x1C, BitConverter.GetBytes(nf));
        return null;
    }

    // BLZ packing (the format of packed overlays / arm9, see Blz.Decompress): worked from the end backwards, matches 3-18 bytes from
    // 3-0x1002 bytes further up, 8 tokens per flag byte. Optimal parse (fewest bits). The game unpacks in place, so the lowest part
    // stays plain where the unpacked data would overrun the packed bytes not read yet.
    internal static byte[] BlzPack(byte[] p)
    {
        int n = p.Length;
        byte[] r = new byte[n];
        for (int i = 0; i < n; i++) r[i] = p[n - 1 - i];
        // longest match at each position of r (source earlier in r, distance 3..0x1002)
        int[] best = new int[n], dist = new int[n];
        int[] head = new int[1 << 16], prev = new int[n];
        for (int i = 0; i < head.Length; i++) head[i] = -1;
        for (int i = 0; i < n; i++)
        {
            if (i + 2 < n)
            {
                int h = (r[i] << 8 ^ r[i + 1] << 4 ^ r[i + 2]) & 0xFFFF;
                for (int j = head[h], tries = 0; j >= 0 && i - j <= 0x1002 && tries < 4096; j = prev[j], tries++)
                {
                    if (i - j < 3) continue;
                    int l = 0, max = Math.Min(18, n - i);
                    while (l < max && r[j + l] == r[i + l]) l++;
                    if (l > best[i]) { best[i] = l; dist[i] = i - j; if (l == 18) break; }
                }
                prev[i] = head[h]; head[h] = i;
            }
        }
        Func<int, byte[]> encode = upTo =>
        {
            // r[0 .. upTo) packed; cost in bits, backwards
            long[] cost = new long[upTo + 1];
            int[] take = new int[upTo + 1];
            for (int i = upTo - 1; i >= 0; i--)
            {
                cost[i] = cost[i + 1] + 9; take[i] = 1;
                for (int l = 3; l <= best[i] && i + l <= upTo; l++)
                    if (cost[i + l] + 17 < cost[i]) { cost[i] = cost[i + l] + 17; take[i] = l; }
            }
            List<byte> s = new List<byte>();
            int flagAt = -1, bit = 0;
            for (int i = 0; i < upTo; i += take[i])
            {
                if (bit == 0) { flagAt = s.Count; s.Add(0); bit = 8; }
                bit--;
                if (take[i] >= 3)
                {
                    s[flagAt] |= (byte)(1 << bit);
                    int v = (take[i] - 3) << 12 | (dist[i] - 3);
                    s.Add((byte)(v >> 8)); s.Add((byte)v);
                }
                else s.Add(r[i]);
            }
            return s.ToArray();
        };
        int raw = 0;
        for (int round = 0; round < 64; round++)
        {
            byte[] s = encode(n - raw);
            // the file: plain p[0 .. raw), the stream backwards, 0xFF up to 4 bytes, header
            int body = raw + s.Length, pad = (4 - body % 4) % 4, total = body + pad + 8;
            if (total >= n) return null;                                       // packing doesn't help
            // in-place check: the output must never pass the packed bytes still to read
            int src = body, dst = n, bad = 0;
            for (int k = 0; k < s.Length && bad == 0; )
            {
                int flags = s[k++]; src--;
                for (int b = 0; b < 8 && k < s.Length; b++)
                {
                    if ((flags & 0x80 >> b) != 0) { int l = (s[k] >> 4) + 3; k += 2; src -= 2; dst -= l; }
                    else { k++; src--; dst--; }
                    if (dst < src) { bad = src - dst; break; }
                }
            }
            if (bad == 0)
            {
                byte[] f = new byte[total];
                Array.Copy(p, f, raw);
                for (int k = 0; k < s.Length; k++) f[body - 1 - k] = s[k];
                for (int k = 0; k < pad; k++) f[body + k] = 0xFF;
                BitConverter.GetBytes((uint)(s.Length + pad + 8) | (uint)(pad + 8) << 24).CopyTo(f, total - 8);
                BitConverter.GetBytes(n - total).CopyTo(f, total - 4);
                return f;
            }
            raw += Math.Max(bad, 16);
        }
        return null;
    }

    static int Find(byte[] b, string hex, int from = 0)
    {
        byte[] p = Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(2 * i, 2), 16)).ToArray();
        for (int i = from; i + p.Length <= b.Length; i++)
        {
            int k = 0;
            while (k < p.Length && b[i + k] == p[k]) k++;
            if (k == p.Length) return i;
        }
        return -1;
    }

    // items a wild or traded Pokémon may hold: the bag's items, medicine and berries (no key items, TMs, Mega Stones, Inf. Rare Candy)
    static List<int> HeldPool(byte[] rom, Nds nds, string[] items, bool banBad)
    {
        int[] data = nds.NarcMembers("a/0/2/4");
        System.Text.RegularExpressions.Regex megaName = new System.Text.RegularExpressions.Regex(@"(ite( [XYZG])?|ium Z)$");
        List<int> pool = new List<int>();
        for (int i = 1; i < items.Length && i < data.Length / 2; i++)
        {
            string nm = items[i];
            if (nm == "" || nm == "???" || data[2 * i + 1] - data[2 * i] < 12) continue;
            if (!Enumerable.Range(data[2 * i], 12).Any(k => rom[k] != 0)) continue;
            int pocket = (BitConverter.ToUInt16(rom, data[2 * i] + 8) >> 7) & 0xF;
            if (pocket != 0 && pocket != 1 && pocket != 3) continue;
            if (nm == "Inf. Rare Candy" || (pocket == 0 && nm != "Eviolite" && nm != "Black Augurite" && megaName.IsMatch(nm))) continue;
            if (banBad && (nm.EndsWith(" Mail") || nm.StartsWith("BridgeMail") || nm.EndsWith(" Mulch") || nm.EndsWith(" Shard") || nm.EndsWith(" Flute") ||
                nm == "Honey" || nm.StartsWith("Shoal ") || nm.EndsWith(" Scarf") && nm != "Choice Scarf" && nm != "Silk Scarf" || nm.StartsWith("Data Card") ||
                nm == "Dropped Item" || nm == "Poké Doll" || nm == "Fluffy Tail" || (pocket == 3 && rom[data[2 * i] + 2] == 0))) continue;
            pool.Add(i);
        }
        return pool;
    }

    static readonly string[] GrowthNames = { "MEDIUM_FAST", "ERRATIC", "FLUCTUATING", "MEDIUM_SLOW", "FAST", "SLOW" };     // personal 0x15

    static string PersonalTweaks(byte[] rom, Nds nds, Func<string, string> str, Func<string, bool, bool> flag, List<Mon> all, string[] items,
                                 Random rng, Dictionary<int, byte[]> writes, StringBuilder log)
    {
        int catchLevel = flag("useMinimumCatchRate", false) ? (int)Math.Round(double.Parse(str("minimumCatchRateLevel") ?? "0", System.Globalization.CultureInfo.InvariantCulture)) : 0;
        string curve = flag("standardizeEXPCurves", false) ? str("selectedEXPCurve") ?? "" : "";
        int growth = Array.IndexOf(GrowthNames, curve);
        string curveFor = str("expCurveMod") ?? "ALL";
        bool held = flag("randomizeWildPokemonHeldItems", false), banBad = flag("banBadRandomWildPokemonHeldItems", false);
        if (catchLevel <= 0 && growth < 0 && !held) return null;
        List<string> said = new List<string>();
        if (catchLevel >= 5)
        {   // the battle code's "caught?" check always says yes (UPR: battle overlay 167, 08DB002801D0012000E0 → 0000…)
            string err = OverlayEdit(rom, nds, 167, writes, code =>
            {
                int at = Find(code, "08DB002801D0012000E0");
                if (at < 0) return false;
                code[at] = 0; code[at + 1] = 0;
                return true;
            });
            said.Add(err == null ? "every ball catches" : "catching unchanged (" + err + ")");
        }
        int[] personal = nds.NarcMembers("a/0/1/6");
        Dictionary<int, Mon> byPers = new Dictionary<int, Mon>();
        foreach (Mon m in all) if (!byPers.ContainsKey(m.Pers)) byPers[m.Pers] = m;
        List<int> pool = held ? HeldPool(rom, nds, items, banBad) : new List<int>();
        int[] minRate = { 0, 75, 128, 200, 255 }, minLegend = { 0, 37, 64, 100, 255 };
        int catches = 0, curves = 0, holders = 0;
        if (held) log.Append("\r\n--Wild Pokémon's held items (50 % / 5 %; the same twice = always)--\r\n");
        for (int i = 1; i < personal.Length / 2; i++)
        {
            int at = personal[2 * i];
            if (personal[2 * i + 1] - at < 0x16) continue;
            Mon m; byPers.TryGetValue(i, out m);
            if (m == null || Enumerable.Range(0, 6).All(k => rom[at + k] == 0)) continue;          // empty entries
            if (catchLevel >= 1 && catchLevel <= 4)
            {
                int min = m.Legend ? minLegend[catchLevel] : minRate[catchLevel];
                if (rom[at + 8] < min) { Put(rom, writes, at + 8, new[] { (byte)min }); catches++; }
            }
            if (growth >= 0 && !(curveFor == "LEGENDARIES" && m.Legend) && !(curveFor == "STRONG_LEGENDARIES" && m.Legend && m.Bst >= 670) && rom[at + 0x15] != growth)
            { Put(rom, writes, at + 0x15, new[] { (byte)growth }); curves++; }
            if (held && pool.Count > 0)
            {
                int r = rng.Next(100), common = 0, rare = 0;
                Func<int> one = () => pool[rng.Next(pool.Count)];
                if (r < 40) { }
                else if (r < 65) common = one();
                else if (r < 80) rare = one();
                else if (r < 92) { common = one(); rare = one(); }
                else common = rare = one();
                byte[] b = new byte[6];
                b[0] = (byte)common; b[1] = (byte)(common >> 8); b[2] = (byte)rare; b[3] = (byte)(rare >> 8);
                Put(rom, writes, at + 0x0C, b);
                if (common > 0 || rare > 0)
                {
                    holders++;
                    log.Append(m.Name).Append(": ").Append(common > 0 && common == rare ? "always " + items[common]
                        : string.Join(", ", new[] { common > 0 ? items[common] + " (50 %)" : null, rare > 0 ? items[rare] + " (5 %)" : null }.Where(x => x != null))).Append("\r\n");
                }
            }
        }
        if (catchLevel >= 1 && catchLevel <= 4) said.Add(catches + " catch rates raised");
        if (growth >= 0) said.Add(curves + " EXP growth rates set to " + curve.ToLowerInvariant().Replace('_', ' '));
        if (held) said.Add(holders + " wild Pokémon hold items");
        return string.Join(", ", said);
    }

    // testing (co-op battle research): a ROM copy where every trainer with two or more Pokémon fights a double battle, in place
    public static string TestAllDoubles(string path)
    {
        byte[] rom = File.ReadAllBytes(path);
        Nds nds = new Nds(rom);
        int[] data = nds.NarcMembers("a/0/9/1");
        Dictionary<int, byte[]> writes = new Dictionary<int, byte[]>();
        HashSet<int> were = new HashSet<int>();
        int n = 0;
        for (int i = 1; i < data.Length / 2; i++)
        {
            int at = data[2 * i];
            if (data[2 * i + 1] - at < 13) continue;
            if (rom[at + 2] == 1) { were.Add(i); continue; }
            if (rom[at + 3] < 2) continue;                          // singles, triples and rotations all become doubles
            byte[] d = new byte[data[2 * i + 1] - at];
            Array.Copy(rom, at, d, 0, d.Length);
            d[2] = 1; d[12] |= 0x80;
            Put(rom, writes, at, d);
            n++;
        }
        string err = DoublePatches(rom, nds, were, writes);
        if (err != null) return "FAIL " + err;
        using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Write))
            foreach (KeyValuePair<int, byte[]> w in writes.OrderBy(x => x.Key)) { f.Seek(w.Key, SeekOrigin.Begin); f.Write(w.Value, 0, w.Value.Length); }
        return "OK " + n + " trainers made doubles, " + were.Count + " were doubles";
    }

    // Co-op story fights (Gen 5): these trainers fight double battles, and one with a single Pokémon gets a second – a double
    // against one Pokémon freezes at its send-out with melonDS's JIT off, which co-op needs. The extra one: same level, base
    // stat total close to the first one's, not legendary, never the same species, picked from seed + trainer (the same ROM
    // seed gives the same Pokémon). Its moves: the last four it learns by then (when the team has its own moves), no item.
    // Writes the ROM in place; returns a line for the log.
    static readonly HashSet<int> Legends = new HashSet<int>(new[] { 144, 145, 146, 150, 151, 243, 244, 245, 249, 250, 251 }
        .Concat(Enumerable.Range(377, 10)).Concat(Enumerable.Range(480, 15)).Concat(Enumerable.Range(638, 12)));
    public static string CoopStoryDoubles(string path, IEnumerable<int> ids, long seed)
    {
        byte[] rom = File.ReadAllBytes(path);
        Nds nds = new Nds(rom);
        int[] data = nds.NarcMembers("a/0/9/1"), team = nds.NarcMembers("a/0/9/2"), pers = nds.NarcMembers("a/0/1/6"), learn = nds.NarcMembers("a/0/1/8");
        Func<int[], int, byte[]> member = (m, i) => { byte[] x = new byte[m[2 * i + 1] - m[2 * i]]; Array.Copy(rom, m[2 * i], x, 0, x.Length); return x; };
        Func<int, int> bst = sp => { if (sp <= 0 || 2 * sp + 1 >= pers.Length || pers[2 * sp + 1] - pers[2 * sp] < 6) return 0; int o = pers[2 * sp], s = 0; for (int k = 0; k < 6; k++) s += rom[o + k]; return s; };
        Func<int, int, int[]> movesAt = (sp, lv) =>
        {
            var mv = new List<int>();
            if (2 * sp + 1 >= learn.Length) return new int[0];
            for (int o = learn[2 * sp]; o + 4 <= learn[2 * sp + 1]; o += 4)
            {
                int m = rom[o] | rom[o + 1] << 8, l = rom[o + 2] | rom[o + 3] << 8;
                if (m == 0xFFFF || l > lv) break;
                mv.Remove(m); mv.Add(m);
            }
            return mv.Skip(Math.Max(0, mv.Count - 4)).ToArray();
        };
        HashSet<int> were = new HashSet<int>(Enumerable.Range(1, data.Length / 2 - 1).Where(j => data[2 * j + 1] - data[2 * j] >= 13 && rom[data[2 * j] + 2] == 1));
        Dictionary<int, byte[]> writes = new Dictionary<int, byte[]>(), newTeams = new Dictionary<int, byte[]>();
        int made = 0; var added = new List<string>();
        foreach (int i in ids.Distinct().OrderBy(x => x))
        {
            if (i <= 0 || 2 * i + 1 >= data.Length || 2 * i + 1 >= team.Length) continue;
            byte[] d = member(data, i);
            if (d.Length < 13 || d[2] == 1) continue;                 // a double already
            int fl = d[0], n = d[3], size = 8 + ((fl & 2) != 0 ? 2 : 0) + ((fl & 1) != 0 ? 8 : 0);
            byte[] t = member(team, i);
            if (n < 1 || t.Length < size * n) continue;
            if (n == 1)
            {
                int lv = t[2] | t[3] << 8, sp0 = t[4] | t[5] << 8, b0 = bst(sp0);
                int species = Math.Min(649, pers.Length / 2 - 1);
                var pool = Enumerable.Range(1, species).Where(s => s != sp0 && !Legends.Contains(s) && bst(s) > 0).ToList();
                List<int> near = new List<int>();
                for (int pct = 10; near.Count < 5 && pct <= 100; pct += 5) near = pool.Where(s => Math.Abs(bst(s) - b0) * 100 <= b0 * pct).ToList();
                if (near.Count == 0) near = pool;
                int sp = near[new Random(unchecked((int)(seed * 31 + i))).Next(near.Count)];
                byte[] e = new byte[size];
                Array.Copy(t, 0, e, 0, 2);                            // the same difficulty (IVs) and gender / ability byte
                e[2] = (byte)lv; e[3] = (byte)(lv >> 8); e[4] = (byte)sp; e[5] = (byte)(sp >> 8);
                if ((fl & 1) != 0)
                {
                    int[] mv = movesAt(sp, lv); int mo = 8 + ((fl & 2) != 0 ? 2 : 0);
                    for (int j = 0; j < 4; j++) { int v = j < mv.Length ? mv[j] : 0; e[mo + 2 * j] = (byte)v; e[mo + 2 * j + 1] = (byte)(v >> 8); }
                }
                newTeams[i] = t.Take(size).Concat(e).ToArray();
                d[3] = 2;
                added.Add("#" + i + " + species " + sp + " Lv" + lv);
            }
            d[2] = 1; d[12] |= 0x80;                                  // double battle, with the AI for doubles
            Put(rom, writes, data[2 * i], d);
            made++;
        }
        if (newTeams.Count > 0)
        {
            int fid = nds.FileId("a/0/9/2");
            byte[] narc = new byte[nds.FatEnd(fid) - nds.FatStart(fid)];
            Array.Copy(rom, nds.FatStart(fid), narc, 0, narc.Length);
            var all = new List<byte[]>();
            for (int j = 0; j < team.Length / 2; j++) all.Add(newTeams.ContainsKey(j) ? newTeams[j] : member(team, j));
            Dictionary<int, byte[]> moved = ItemGift.Place(rom, fid, ItemGift.RebuildNarc(narc, all));
            if (moved == null) return "co-op doubles: not done (no room in the ROM for the bigger teams)";
            PutPlaced(rom, writes, moved);
        }
        string err = DoublePatches(rom, nds, were, writes);
        if (err == "code not found") err = null;                     // already in (a ROM that has them)
        if (err != null) return "co-op doubles: not done (" + err + ")";
        using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Write))
            foreach (KeyValuePair<int, byte[]> w in writes.OrderBy(x => x.Key)) { f.Seek(w.Key, SeekOrigin.Begin); f.Write(w.Value, 0, w.Value.Length); }
        return "co-op doubles: " + made + " story fights made doubles" + (added.Count > 0 ? ", a second Pokémon for " + string.Join("; ", added) : "");
    }

    // co-op story fights: two battle-text lines (bank 19 of a/0/0/2) that a co-op game never shows otherwise become the
    // waiting lines the battle patch prints – 0xB8 (Battle Video "too long", playback only) after choosing, 0xB7 (link
    // battle time limit) while the partner sends a Pokémon in. Same number of characters, so nothing in the ROM moves.
    public static string CoopWaitText(string path)
    {
        var lines = new Dictionary<int, string> { { 0xB8, "Waiting for partner...￾Press B to change." },
                                                  { 0xB7, "Waiting for your partner...￾Please wait." } };
        byte[] rom = File.ReadAllBytes(path);
        Nds nds = new Nds(rom);
        int s = nds.FatStart(nds.FileId("a/0/0/2"));
        int o = s + 0x10, fs = BitConverter.ToInt32(rom, o + 12 + 8 * 19);
        o += BitConverter.ToInt32(rom, o + 4); o += BitConverter.ToInt32(rom, o + 4);
        int t0 = o + 8 + fs, sec = t0 + BitConverter.ToInt32(rom, t0 + 12);
        foreach (var kv in lines)
        {
            int at = sec + BitConverter.ToInt32(rom, sec + 4 + 8 * kv.Key), cnt = BitConverter.ToUInt16(rom, sec + 8 + 8 * kv.Key);
            int key = BitConverter.ToUInt16(rom, at + 2 * (cnt - 1)) ^ 0xFFFF;
            for (int j = cnt - 1; j > 0; j--) key = ((key >> 3) | (key << 13)) & 0xFFFF;      // the first character's key
            var chars = kv.Value.Select(c => (int)c).ToList();
            if (chars.Count + 1 > cnt) return "co-op texts: line " + kv.Key.ToString("X") + " too long";
            while (chars.Count < cnt - 1) chars.Add(0x20);
            chars.Add(0xFFFF);
            for (int j = 0; j < cnt; j++)
            {
                int v = chars[j] ^ key;
                rom[at + 2 * j] = (byte)v; rom[at + 2 * j + 1] = (byte)(v >> 8);
                key = ((key << 3) | (key >> 13)) & 0xFFFF;
            }
        }
        File.WriteAllBytes(path, rom);
        return "co-op texts: waiting lines in";
    }

    // Black 2 / White 2 files a battle reads: Pokémon (stats, types, abilities), level-up moves (trainers without their own
    // moves use them), move data, trainers and their teams
    public static readonly string[] BattleFiles = { "a/0/1/6", "a/0/1/8", "a/0/2/1", "a/0/9/1", "a/0/9/2" };
    // these files of donor's game into path's game (each placed where it fits, else after the last file)
    public static string TakeFiles(string path, string donorPath, string[] files)
    {
        byte[] donor = File.ReadAllBytes(donorPath);
        Nds dn = new Nds(donor);
        var took = new List<string>();
        foreach (string f in files)
        {
            byte[] rom = File.ReadAllBytes(path);
            Nds nds = new Nds(rom);
            int did = dn.FileId(f), fid = nds.FileId(f);
            byte[] data = new byte[dn.FatEnd(did) - dn.FatStart(did)];
            Array.Copy(donor, dn.FatStart(did), data, 0, data.Length);
            byte[] mine = new byte[nds.FatEnd(fid) - nds.FatStart(fid)];
            Array.Copy(rom, nds.FatStart(fid), mine, 0, mine.Length);
            if (mine.SequenceEqual(data)) continue;
            Dictionary<int, byte[]> w = ItemGift.Place(rom, fid, data);
            if (w == null) return "battle data: no room in the ROM for " + f;
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Write))
                foreach (KeyValuePair<int, byte[]> x in w.OrderBy(k => k.Key)) { fs.Seek(x.Key, SeekOrigin.Begin); fs.Write(x.Value, 0, x.Value.Length); }
            took.Add(f);
        }
        return "battle data taken over: " + (took.Count == 0 ? "nothing (already the same)" : string.Join(", ", took));
    }

    // every trainer a double battle: the field code (overlay 36) lets one trainer start a double battle and the player have just one
    // Pokémon, the text boxes of the trainers that were doubles already follow (a/0/8/9), and arm9 picks the single trainer's text box –
    // UPR's four Black 2 patches (TrainerOverworldTextBoxPrefix, DoubleBattleLimitPrefix, DoubleBattleGetPointerPrefix + 0xD0C7,
    // TextBoxChoicePrefix). doubles = the trainers that were double battles before. Returns null when all four are in.
    static string DoublePatches(byte[] rom, Nds nds, HashSet<int> doubles, Dictionary<int, byte[]> writes)
    {
        int[] boxes = nds.NarcMembers("a/0/8/9");
        if (boxes.Length < 2) return "no trainer text boxes";
        // check everything first, change nothing unless all four are found
        int ce;
        byte[] ov0 = OverlayCode(rom, nds, 36), a90 = Arm9Code(rom, out ce);
        if (ov0 == null || a90 == null) return "code not understood";
        if (Find(ov0, "0004000C03D10320") <= 0 || Find(ov0, "0224E3E7012817D1") <= 0 || Find(ov0, "0A9906980904090C") <= 0 || Find(a90, "6088A8420AD1A088") <= 0)
            return "code not found";
        string err = OverlayEdit(rom, nds, 36, writes, ov =>
        {
            int a = Find(ov, "0004000C03D10320"), b = Find(ov, "0224E3E7012817D1"), c = Find(ov, "0A9906980904090C");
            if (a <= 0 || b <= 0 || c <= 0) return false;
            a += 8; b += 8; c += 8;
            Func<int, int> rd = o => ov[o] | ov[o + 1] << 8;
            Action<int, int> wr = (o, v) => { ov[o] = (byte)v; ov[o + 1] = (byte)(v >> 8); };
            ov[a - 2] = 0; ov[a] = 2; ov[a + 2] = 24;
            wr(b, 0x46C0); wr(b + 2, 0x46C0);
            wr(c + 16, rd(c + 14)); wr(c + 14, rd(c + 12)); wr(c + 12, rd(c + 10)); wr(c + 10, 0xD0C7); wr(c + 8, 0x2800);
            return true;
        });
        if (err != null) return err;
        err = Arm9Edit(rom, writes, code =>
        {
            int at = Find(code, "6088A8420AD1A088");
            if (at <= 0) return false;
            code[at + 4] = 2;
            return true;
        });
        if (err != null) return "arm9: " + err;
        byte[] tb = new byte[boxes[1] - boxes[0]];
        Array.Copy(rom, boxes[0], tb, 0, tb.Length);
        for (int o = 0; o + 4 <= tb.Length; o += 4)
        {
            if (!doubles.Contains(tb[o] | tb[o + 1] << 8)) continue;
            int t = tb[o + 2] | tb[o + 3] << 8, nt = t == 3 ? 0 : t == 5 ? 2 : t == 6 ? 24 : t;
            tb[o + 2] = (byte)nt; tb[o + 3] = (byte)(nt >> 8);
        }
        Put(rom, writes, boxes[0], tb);
        return null;
    }

    // ---- Gen 5 text files, line by line as plain 16-bit characters (each line XOR-ed with a key that turns 3 bits per character;
    // the key of its first character is kept, so the game reads a rewritten line the same way). Packed lines (0xF100) stay as they are.
    class Text5 { public byte[] Orig; public List<int[]> Lines = new List<int[]>(); public List<int> Keys = new List<int>(); }

    static Text5 ReadText5(byte[] b)
    {
        if (b.Length < 0x10 || BitConverter.ToUInt16(b, 0) != 1) return null;               // one language section only
        Text5 t = new Text5 { Orig = b };
        int count = BitConverter.ToUInt16(b, 2), sec = BitConverter.ToInt32(b, 12);
        for (int i = 0; i < count; i++)
        {
            int off = BitConverter.ToInt32(b, sec + 4 + 8 * i), n = BitConverter.ToUInt16(b, sec + 8 + 8 * i);
            if (n == 0) { t.Lines.Add(new int[0]); t.Keys.Add(0); continue; }
            int[] dec = new int[n];
            int key = BitConverter.ToUInt16(b, sec + off + 2 * (n - 1)) ^ 0xFFFF;
            for (int j = n - 1; j >= 0; j--)
            {
                dec[j] = BitConverter.ToUInt16(b, sec + off + 2 * j) ^ key;
                if (j > 0) key = ((key >> 3) | (key << 13)) & 0xFFFF;
            }
            t.Lines.Add(dec); t.Keys.Add(key);                                            // key: the first character's
        }
        return t;
    }

    static byte[] WriteText5(Text5 t)
    {
        byte[] b = t.Orig;
        int sec = BitConverter.ToInt32(b, 12), count = t.Lines.Count;
        List<byte> data = new List<byte>();
        int table = 4 + 8 * count;
        List<byte> head = new List<byte>();
        for (int i = 0; i < count; i++)
        {
            int[] l = t.Lines[i];
            head.AddRange(BitConverter.GetBytes(table + data.Count));
            head.AddRange(BitConverter.GetBytes((ushort)l.Length));
            head.AddRange(new[] { b[sec + 10 + 8 * i], b[sec + 11 + 8 * i] });
            int key = t.Keys[i];
            foreach (int c in l) { data.AddRange(BitConverter.GetBytes((ushort)(c ^ key))); key = ((key << 3) | (key >> 13)) & 0xFFFF; }
        }
        while (data.Count % 4 != 0) data.Add(0);
        int secSize = 4 + head.Count + data.Count;
        byte[] outB = new byte[sec + secSize];
        Array.Copy(b, outB, sec);
        BitConverter.GetBytes(secSize).CopyTo(outB, 4);                                    // header: total size of the section
        BitConverter.GetBytes(secSize).CopyTo(outB, sec);
        head.CopyTo(outB, sec + 4);
        data.CopyTo(outB, sec + 4 + head.Count);
        return outB;
    }

    // replaces whole words (not inside another word) in a line; true if anything changed
    static bool ReplaceWord(ref int[] line, string from, string to)
    {
        if (line.Length > 0 && line[0] == 0xF100) return false;
        List<int> l = new List<int>(line);
        bool any = false;
        Func<int, bool> letter = c => c < 0xF000 && char.IsLetterOrDigit((char)c);
        for (int i = 0; i + from.Length <= l.Count; i++)
        {
            int k = 0;
            while (k < from.Length && l[i + k] == from[k]) k++;
            if (k < from.Length || (i > 0 && letter(l[i - 1])) || (i + k < l.Count && letter(l[i + k]))) continue;
            l.RemoveRange(i, from.Length);
            l.InsertRange(i, to.Select(c => (int)c));
            i += to.Length - 1;
            any = true;
        }
        if (any) line = l.ToArray();
        return any;
    }

    // ---- in-game trades (a/1/6/3, 108 bytes each): u32 at 4 = the Pokémon you get, 8 = its form, 0x4C = its item, 0x5C = the one
    // they want. Nicknames / trainer names: text a/0/0/2 #37 (two lines per trade). The 24 trades of the two Xtransceiver people
    // (the same trainer name many times) take any Pokémon: only what you get changes there. The trade people's words name both
    // Pokémon: story texts (a/0/0/3) that mention both get the new names.
    static string Trades(byte[] rom, Nds nds, Func<string, string> str, Func<string, bool, bool> flag, List<Mon> all, Dictionary<long, Mon> byKey,
                         string[] items, Random rng, Dictionary<int, byte[]> writes, StringBuilder log)
    {
        string mode = str("inGameTradesMod") ?? "UNCHANGED";
        bool itemsOn = flag("randomizeInGameTradesItems", false);
        if (mode == "UNCHANGED" && !itemsOn) return null;
        int[] tr = nds.NarcMembers("a/1/6/3"), txt = nds.NarcMembers("a/0/0/2"), story = nds.NarcMembers("a/0/0/3");
        if (tr.Length < 2 || txt.Length < 2 * 91) return "trades unchanged (no trade data)";
        Func<int[], int, byte[]> member = (m, i) => { byte[] x = new byte[m[2 * i + 1] - m[2 * i]]; Array.Copy(rom, m[2 * i], x, 0, x.Length); return x; };
        Text5 nick = ReadText5(member(txt, 37));
        string[] species = DexReader.DecodeText5(member(txt, 90));
        Func<int, string> nameOf = sp => sp > 0 && sp < species.Length ? species[sp] : "";
        Func<int[], string> plain = l => new string(l.TakeWhile(c => c != 0xFFFF).Where(c => c < 0xF000).Select(c => (char)c).ToArray());
        int count = tr.Length / 2;
        List<string> ots = Enumerable.Range(0, count).Select(i => nick != null && 2 * i + 1 < nick.Lines.Count ? plain(nick.Lines[2 * i + 1]) : "").ToList();
        List<Mon> pool = all.Where(x => x.Form == 0 && !x.Mega).ToList();
        List<int> held = HeldPool(rom, nds, items, true);
        HashSet<int> used = new HashSet<int>();
        List<string[]> rename = new List<string[]>();                  // old → new names for the trade people's words
        bool nickChanged = false;
        log.Append("\r\n--In-game trades--\r\n");
        int done = 0;
        for (int i = 0; i < count; i++)
        {
            byte[] t = member(tr, i);
            if (t.Length < 0x60) continue;
            int given = BitConverter.ToInt32(t, 4), wanted = BitConverter.ToInt32(t, 0x5C);
            if (given <= 0 || given >= species.Length) continue;
            bool anyone = ots[i] != "" && ots.Count(x => x == ots[i]) >= 6;          // an Xtransceiver trade: any Pokémon goes
            string oldGiven = nameOf(given), oldWanted = nameOf(wanted);
            int newGiven = given, newWanted = wanted;
            if (mode != "UNCHANGED")
            {
                List<Mon> c = pool.Where(x => !used.Contains(x.Sp) && x.Sp != given).ToList();
                if (c.Count == 0) c = pool;
                newGiven = c[rng.Next(c.Count)].Sp; used.Add(newGiven);
                if (mode == "RANDOMIZE_GIVEN_AND_REQUESTED" && !anyone)
                {
                    c = pool.Where(x => !used.Contains(x.Sp) && x.Sp != wanted).ToList();
                    if (c.Count == 0) c = pool;
                    newWanted = c[rng.Next(c.Count)].Sp; used.Add(newWanted);
                }
            }
            BitConverter.GetBytes(newGiven).CopyTo(t, 4);
            if (newGiven != given) BitConverter.GetBytes(0).CopyTo(t, 8);
            BitConverter.GetBytes(newWanted).CopyTo(t, 0x5C);
            int item = BitConverter.ToInt32(t, 0x4C);
            if (itemsOn && held.Count > 0) { item = held[rng.Next(held.Count)]; BitConverter.GetBytes(item).CopyTo(t, 0x4C); }
            Put(rom, writes, tr[2 * i], t);
            done++;
            // a nickname that is just the species' name follows the new species
            if (nick != null && 2 * i < nick.Lines.Count && newGiven != given)
            {
                int[] l = nick.Lines[2 * i];
                if (plain(l) == oldGiven && ReplaceWord(ref l, oldGiven, nameOf(newGiven))) { nick.Lines[2 * i] = l; nickChanged = true; }
            }
            if (!anyone && (newGiven != given || newWanted != wanted)) rename.Add(new[] { oldGiven, nameOf(newGiven), oldWanted, nameOf(newWanted) });
            log.Append(anyone ? "Xtransceiver trade (" + ots[i] + "): " : (nick != null && 2 * i < nick.Lines.Count ? plain(nick.Lines[2 * i]) + " (" + ots[i] + "): " : ""))
               .Append(anyone ? "" : oldWanted + " → " + nameOf(newWanted) + " for ")
               .Append(oldGiven + " → " + nameOf(newGiven)).Append(item > 0 && item < items.Length ? " @" + items[item] : "").Append("\r\n");
        }
        List<string> said = new List<string> { done + " in-game trades" + (mode == "UNCHANGED" ? " got random items" : " randomized") };

        // the words: nickname list and the story texts that name both old Pokémon (placeholders first, so two names can swap)
        Dictionary<int, byte[]> textNarcs = new Dictionary<int, byte[]>();
        List<byte[]> storyNew = null;
        int storyChanged = 0;
        if (rename.Count > 0 && story.Length > 2)
        {
            storyNew = new List<byte[]>();
            for (int f = 0; f < story.Length / 2; f++)
            {
                byte[] raw = member(story, f);
                Text5 t5 = null;
                foreach (string[] rn in rename)
                {
                    if (rn[0] == "" || rn[2] == "") continue;
                    if (t5 == null) { t5 = ReadText5(raw); if (t5 == null) break; }
                    string all5 = string.Join("\n", t5.Lines.Select(plain));
                    if (!all5.Contains(rn[0]) || !all5.Contains(rn[2])) continue;
                    bool ch = false;
                    for (int k = 0; k < t5.Lines.Count; k++)
                    {
                        int[] l = t5.Lines[k];
                        bool a = ReplaceWord(ref l, rn[0], ""), b = ReplaceWord(ref l, rn[2], "");
                        a |= ReplaceWord(ref l, "", rn[1]); b |= ReplaceWord(ref l, "", rn[3]);
                        if (a || b) { t5.Lines[k] = l; ch = true; }
                    }
                    if (ch) { raw = WriteText5(t5); t5 = ReadText5(raw); storyChanged++; }
                }
                storyNew.Add(raw);
            }
        }
        Func<string, int[], List<byte[]>, string> putNarc = (path, members, list) =>
        {
            int fid = nds.FileId(path);
            byte[] narc = new byte[nds.FatEnd(fid) - nds.FatStart(fid)];
            Array.Copy(rom, nds.FatStart(fid), narc, 0, narc.Length);
            Dictionary<int, byte[]> moved = ItemGift.Place(rom, fid, ItemGift.RebuildNarc(narc, list));
            if (moved == null) return "no room";
            PutPlaced(rom, writes, moved);
            return null;
        };
        if (storyChanged > 0)
        {
            string err = putNarc("a/0/0/3", story, storyNew);
            said.Add(err == null ? "the trade people say the new names" : "the trade people's words unchanged (" + err + ")");
        }
        if (nickChanged)
        {
            List<byte[]> l = Enumerable.Range(0, txt.Length / 2).Select(k => k == 37 ? WriteText5(nick) : member(txt, k)).ToList();
            string err = putNarc("a/0/0/2", txt, l);
            if (err != null) said.Add("nicknames unchanged (" + err + ")");
        }
        return string.Join(", ", said);
    }

    // faster text: UPR's b2_instant_text.ips (arm9 0x1E544: two NOPs, 0x1E5FC: bne back) – only if Black 2's bytes are there
    static string FastText(byte[] rom, Func<string, bool, bool> flag, Dictionary<int, byte[]> writes)
    {
        if (!flag("t_FASTEST_TEXT", false)) return null;
        string err = Arm9Edit(rom, writes, code =>
        {
            if (code.Length < 0x1E600 || code[0x1E544] != 0x00 || code[0x1E545] != 0xD0 || code[0x1E546] != 0x81 || code[0x1E547] != 0xE0 ||
                code[0x1E5FC] != 0x02 || code[0x1E5FD] != 0xD1) return false;
            code[0x1E544] = 0xC0; code[0x1E545] = 0x46; code[0x1E546] = 0xC0; code[0x1E547] = 0x46;
            code[0x1E5FC] = 0xC5; code[0x1E5FD] = 0xD1;
            return true;
        });
        return err == null ? "instant text" : "text speed unchanged (" + err + ")";
    }

    // ---------------------------------------------------------------------------------------------
    // Battle music that follows the new Pokémon: UPR ZX's Black 2 music fix (musicfix/black2_musicfix + black2_ovl36_musicfix).
    // Overlay 36 picks special battle music with a chain of species checks; the hook calls this table version of the chain instead
    // (one literal-pool word per special species), and each randomized legendary's / static's old species in it becomes the new one.
    // UPR adds the code at the end of the ITCM autoload block (0x01FF93A0) – Boundless Black 2 has 27 KB of its own code there, so
    // it goes after the last autoload block instead (the hack's, ending at 0x01FFFDA0; the rest of ITCM stays zero in running games).
    const string MusicCode =
        "00B54B4A90424FD04A4A90424CD04A4A904249D0494A90424BD0494A904248D0484A90424AD0484A904247D0474A904244D0474A904246D0464A904234D0464A" +
        "904236D0454A904242D0454A904244D0444A90422DD0444A904243D0434A904245D0434A904242D0424A90423FD0424A904241D0414A90423ED0414A904240D0" +
        "404A904242D0404A904235D03F4A173A904201D1022F3ED03D4A904240D03D4A904224D0002041E03B482880202030603BE03A4828802020306036E038482880" +
        "2020306031E037482880202030602CE0354828802020306027E0304828802420306022E02D482880202030601DE02E4828802320306018E02C48288022203060" +
        "13E02B482880212030600EE0294828802120306009E0284828802120306004E02648288021203060FFE7012002BC0847790100007A0100007B0100007C010000" +
        "7D010000E0010000E1010000E2010000E5010000E6010000E8010000EE0100003B020000640200007D0200007E0200007F020000800200008102000082020000" +
        "8302000084020000850200009D02000086020000870200007304000069040000720400006E04000078040000770400007404000075040000E804000076040000";
    // overlay 36: the start of the species chain (Black 2's bytes) and UPR's hook over it (mov r0,r4; call the code; found -> return)
    const string MusicChain = "99208000844243DC00DBACE0011C82398C421FDC011C82398C4219DA";
    const string MusicHook = "201C00F001F804E0014A10470000{0}002801D004B0F8BDBCE0";

    static byte[] HexBytes(string h) { return Enumerable.Range(0, h.Length / 2).Select(i => Convert.ToByte(h.Substring(2 * i, 2), 16)).ToArray(); }

    // swaps: old species, old form (Kyurem 2 = Black Kyurem, its own entry), new species
    static string StaticMusic(byte[] rom, Nds nds, List<int[]> swaps, Dictionary<int, byte[]> writes)
    {
        byte[] mc = HexBytes(MusicCode);
        int pool = Find(mc, "2648288021203060FFE7012002BC0847") + 16;
        HashSet<int> done = new HashSet<int>();
        foreach (int[] s in swaps)
        {
            int want = s[0] == 646 && s[1] == 2 ? 669 : s[0], at = -1;
            for (int k = pool; k + 4 <= mc.Length && at < 0; k += 4) if (BitConverter.ToInt32(mc, k) == want && !done.Contains(k)) at = k;
            if (at < 0) continue;
            if (want == 669)
            {
                // UPR: Black Kyurem's entry compares 669 - 23 and form 2; for another Pokémon: nop, nop, nop, cmp r0,r2
                mc[at - 254] = 0; mc[at - 253] = 0; mc[at - 252] = 0; mc[at - 251] = 0; mc[at - 250] = 0; mc[at - 249] = 0;
                mc[at - 248] = 0x90; mc[at - 247] = 0x42;
            }
            Array.Copy(BitConverter.GetBytes(s[2]), 0, mc, at, 4);
            done.Add(at);
        }
        if (done.Count == 0) return null;

        byte[] ov = OverlayCode(rom, nds, 36);
        int hook = ov == null ? -1 : Find(ov, MusicChain);
        if (hook < 0 || Find(ov, MusicChain, hook + 1) >= 0) return "Battle music unchanged (overlay 36 isn't Black 2's here).";

        // arm9: the module params (compressed end - 0x14) point at the autoload table (address, size, static init, bss; 16 bytes
        // each) and the start of its data, which lies in table order right before the table
        int compEnd;
        byte[] code = Arm9Code(rom, out compEnd);
        if (code == null) return "Battle music unchanged (arm9 not understood).";
        int par = compEnd - 0x14, ram = BitConverter.ToInt32(rom, 0x28);
        int t0 = BitConverter.ToInt32(code, par) - ram, t1 = BitConverter.ToInt32(code, par + 4) - ram, d0 = BitConverter.ToInt32(code, par + 8) - ram;
        if (t0 <= d0 || t1 != code.Length || (t1 - t0) % 16 != 0) return "Battle music unchanged (autoload table not understood).";
        long sum = 0;
        for (int k = t0; k < t1; k += 16) sum += BitConverter.ToUInt32(code, k + 4);
        int last = t1 - 16;
        uint addr = BitConverter.ToUInt32(code, last), size = BitConverter.ToUInt32(code, last + 4), at9 = addr + size;
        if (d0 + sum != t0 || addr < 0x01FF8000 || at9 + mc.Length > 0x02000000 || BitConverter.ToUInt32(code, last + 12) != 0)
            return "Battle music unchanged (no room in ITCM).";
        byte[] code2 = new byte[code.Length + mc.Length];
        Array.Copy(code, code2, t0);
        Array.Copy(mc, 0, code2, t0, mc.Length);
        Array.Copy(code, t0, code2, t0 + mc.Length, code.Length - t0);
        Array.Copy(BitConverter.GetBytes(t0 + mc.Length + ram), 0, code2, par, 4);
        Array.Copy(BitConverter.GetBytes(t1 + mc.Length + ram), 0, code2, par + 4, 4);
        Array.Copy(BitConverter.GetBytes(size + (uint)mc.Length), 0, code2, last + mc.Length + 4, 4);
        string err = Arm9Unpacked(rom, code2, compEnd, writes);
        if (err != null) return "Battle music unchanged (" + err + ").";

        string lit = BitConverter.ToString(BitConverter.GetBytes(at9 | 1)).Replace("-", "");
        byte[] hk = HexBytes(string.Format(MusicHook, lit));
        err = OverlayEdit(rom, nds, 36, writes, o =>
        {
            int h = Find(o, MusicChain);
            if (h < 0) return false;
            Array.Copy(hk, 0, o, h, hk.Length);
            return true;
        });
        return err == null ? "Battle music follows the new Pokémon (" + done.Count + " legendaries / specials)." : "Battle music unchanged (" + err + ").";
    }

    // ---------------------------------------------------------------------------------------------
    // Starter forms: the gift (script 854 @1549: cmd 0x10C, result var 0x8010, species var 0x8025, form 0, level 5) takes its form from
    // var 0x8026 (first used later in the script), set by each choice: its "set var 0x4030 = choice" (6 bytes) becomes a call (04 00 + s32
    // from the next command) to lines added at the end of the script: set 0x4030 = choice, set 0x8026 = form, return (05 00).
    // forms null = only check that the script is the expected one. The script NARC grows by 42 bytes (344 bytes free after it).
    static readonly int[] StarterChoiceAt = { 1415, 1468, 1502 };
    const int StarterGiftAt = 1549;

    static string StarterFormScript(byte[] rom, Nds nds, int[] forms, Dictionary<int, byte[]> writes)
    {
        int[] m;
        try { m = nds.NarcMembers("a/0/5/6"); } catch { return "no event scripts"; }
        if (m.Length < 2 * 855) return "no starter script";
        byte[] f = new byte[m[2 * 854 + 1] - m[2 * 854]];
        Array.Copy(rom, m[2 * 854], f, 0, f.Length);
        if (f.Length < 1600) return "starter script not as expected";
        for (int i = 0; i < 3; i++)
        {
            int a = StarterChoiceAt[i];
            if (f[a] != 0x28 || f[a + 1] != 0 || f[a + 2] != 0x30 || f[a + 3] != 0x40 || f[a + 4] != i || f[a + 5] != 0) return "starter script not as expected";
        }
        int g = StarterGiftAt;
        if (f[g] != 0x0C || f[g + 1] != 0x01 || f[g + 2] != 0x10 || f[g + 3] != 0x80 || f[g + 4] != 0x25 || f[g + 5] != 0x80 || f[g + 6] != 0 || f[g + 7] != 0)
            return "starter script not as expected";
        if (forms == null) return null;

        List<byte> f2 = new List<byte>(f);
        for (int i = 0; i < 3; i++)
        {
            int a = StarterChoiceAt[i], sub = f2.Count, rel = sub - (a + 6);
            f2.AddRange(new byte[] { 0x28, 0, 0x30, 0x40, (byte)i, 0, 0x28, 0, 0x26, 0x80, (byte)forms[i], (byte)(forms[i] >> 8), 0x05, 0 });
            f2[a] = 0x04; f2[a + 1] = 0;
            byte[] r = BitConverter.GetBytes(rel);
            for (int k = 0; k < 4; k++) f2[a + 2 + k] = r[k];
        }
        f2[g + 6] = 0x26; f2[g + 7] = 0x80;

        int fid = nds.FileId("a/0/5/6");
        byte[] narc = new byte[nds.FatEnd(fid) - nds.FatStart(fid)];
        Array.Copy(rom, nds.FatStart(fid), narc, 0, narc.Length);
        List<byte[]> list = new List<byte[]>();
        for (int i = 0; 2 * i + 1 < m.Length; i++)
        {
            byte[] x = new byte[m[2 * i + 1] - m[2 * i]];
            Array.Copy(rom, m[2 * i], x, 0, x.Length);
            list.Add(i == 854 ? f2.ToArray() : x);
        }
        Dictionary<int, byte[]> moved = ItemGift.Place(rom, fid, ItemGift.RebuildNarc(narc, list));
        if (moved == null) return "no room";
        PutPlaced(rom, writes, moved);
        return null;
    }
}
