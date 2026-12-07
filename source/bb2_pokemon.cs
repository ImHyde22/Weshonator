// Boundless Black 2 randomizer, the Pokémon themselves: evolutions (a/0/1/9), abilities and TM / tutor compatibility (personal data
// a/0/1/6), level-up moves (a/0/1/8) and the TM moves (a table in arm9). Everything is rewritten in place, same sizes – except arm9,
// which is stored unpacked (see Arm9Unpacked).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

static partial class Bb2Randomizer
{
    // writes a change and keeps the ROM copy in memory up to date (later steps read it)
    static void Put(byte[] rom, Dictionary<int, byte[]> writes, int at, byte[] b)
    {
        writes[at] = b;
        if (at + b.Length <= rom.Length) Array.Copy(b, 0, rom, at, b.Length);
    }

    // a rebuilt / moved file (ItemGift.Place): older small writes inside its new range are dropped – they're in the rebuilt
    // bytes already, and once members shift (a NARC that grew in place) they'd land on the wrong bytes (writes go in key order)
    static void PutPlaced(byte[] rom, Dictionary<int, byte[]> writes, Dictionary<int, byte[]> placed)
    {
        foreach (KeyValuePair<int, byte[]> w in placed)
        {
            int start = w.Key, end = w.Key + w.Value.Length;
            foreach (int k in writes.Keys.Where(k => k > start && k < end).ToList()) writes.Remove(k);
            Put(rom, writes, w.Key, w.Value);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Evolutions: 7 x (method u16, value u16, target u16 = species | form << 11) per species.
    // Methods: Black 2's 1-27 plus the hack's own: 32/33 level day/night, 34 level + a type in the party, 35 level in rain,
    // 36/37 friendship day/night, 38 steps, 39 friendship, 41 item (Peat Block), 42 Sylveon, 43 level at dusk, 44 item → form, 45 by nature.
    static readonly HashSet<int> LevelValue = new HashSet<int> { 4, 9, 10, 11, 12, 13, 14, 15, 23, 24, 32, 33, 35, 43, 45 };

    static string EvoText(int m, int v, string[] items)
    {
        Func<string> item = () => v > 0 && v < items.Length ? items[v] : "an item";
        switch (m)
        {
            case 1: case 39: return "friendship"; case 2: case 36: return "friendship (day)"; case 3: case 37: return "friendship (night)";
            case 4: return "Lv " + v; case 5: return "trade"; case 6: return "trade holding " + item(); case 7: return "trade";
            case 8: case 44: case 41: return item(); case 17: return item() + " (male)"; case 18: return item() + " (female)";
            case 19: return "level up holding " + item() + " (day)"; case 20: return "level up holding " + item() + " (night)";
            case 21: return "level up knowing a move"; case 22: return "level up with a Pokémon in the party";
            case 32: return "Lv " + v + " (day)"; case 33: return "Lv " + v + " (night)"; case 43: return "Lv " + v + " (dusk)";
            case 34: return "Lv " + (v & 0xFF) + " with a type in the party"; case 35: return "Lv " + v + " in the rain";
            case 38: return v + " steps"; case 42: return "friendship + a Fairy move";
            default: return m == 4 && v == 1 ? "next level-up" : LevelValue.Contains(m) ? "Lv " + v : "special";
        }
    }

    static string Evolutions(byte[] rom, Nds nds, Func<string, string> str, Func<string, bool, bool> flag, List<Mon> all,
                             Dictionary<long, Mon> byKey, Dictionary<string, object> evos, string[] items, Random rng,
                             Dictionary<int, byte[]> writes, StringBuilder log)
    {
        int[] ev = nds.NarcMembers("a/0/1/9");
        int n = ev.Length / 2;
        int[][] t = new int[n][];                                  // per species: 21 values (7 x method, value, target)
        for (int i = 0; i < n; i++)
        {
            t[i] = new int[21];
            if (ev[2 * i + 1] - ev[2 * i] < 42) continue;
            for (int k = 0; k < 21; k++) t[i][k] = BitConverter.ToUInt16(rom, ev[2 * i] + 2 * k);
        }
        int[][] before = t.Select(x => (int[])x.Clone()).ToArray();
        string mode = str("evolutionsMod") ?? "UNCHANGED";
        bool easier = flag("changeImpossibleEvolutions", false) || flag("makeEvolutionsEasier", false);
        bool noTime = flag("removeTimeBasedEvolutions", false);
        bool instant = flag("makeEvolutionsEasier", false);
        int fixedTrade = 0, fixedTime = 0, randomized = 0;
        Func<int[], int> free = x => { for (int k = 0; k < 7; k++) if (x[3 * k] == 0) return k; return -1; };

        // ---- random evolutions first (the fixes below then work on whatever is there)
        if (mode == "RANDOM" || mode == "RANDOM_EVERY_LEVEL")
        {
            bool similar = flag("evosSimilarStrength", false), sameType = flag("evosSameTyping", false), three = flag("evosMaxThreeStages", false);
            bool force = flag("evosForceChange", false), altForms = flag("evosAllowAltFormes", false);
            List<Mon> pool = all.Where(x => !x.Mega && (x.Form == 0 || altForms)).ToList();
            Func<int, Mon> monOf = key => { Mon m; return byKey.TryGetValue((long)(key & 0x7FF) << 16 | (uint)(key >> 11), out m) ? m : null; };
            if (mode == "RANDOM_EVERY_LEVEL")
            {
                foreach (Mon m in all.Where(x => x.Form == 0 && x.Sp < n))
                {
                    Mon to = pool[rng.Next(pool.Count)];
                    for (int tries = 0; tries < 20 && to.Sp == m.Sp; tries++) to = pool[rng.Next(pool.Count)];
                    int[] x = t[m.Sp];
                    Array.Clear(x, 0, 21);
                    x[0] = 4; x[1] = 1; x[2] = to.Sp | to.Form << 11;
                    randomized++;
                }
            }
            else
            {
                // new graph: no loops; with "at most 3 stages" no chain longer than 2 steps. Each edge is checked against the edges placed
                // before it, so every chain is checked by its last edge.
                Dictionary<int, List<int>> down = new Dictionary<int, List<int>>();
                Dictionary<int, int> up = new Dictionary<int, int>();
                Func<int, int> depthUp = s => { int d = 0; while (up.ContainsKey(s) && d < 10) { s = up[s]; d++; } return d; };
                Func<int, int> depthDown = null;
                depthDown = s => { List<int> l; return down.TryGetValue(s, out l) && l.Count > 0 ? 1 + l.Max(c => depthDown(c)) : 0; };
                Func<int, int, bool> reaches = (a, b) => { int s = a, d = 0; while (d++ < 10) { if (s == b) return true; if (!up.ContainsKey(s)) return false; s = up[s]; } return false; };
                for (int sp = 1; sp < n; sp++)
                {
                    Mon from = monOf(sp);
                    if (from == null && sp >= 1222) continue;
                    for (int k = 0; k < 7; k++)
                    {
                        int[] x = t[sp];
                        if (x[3 * k] == 0 || x[3 * k + 2] == 0) continue;
                        Mon old = monOf(x[3 * k + 2]);
                        IEnumerable<Mon> c = pool.Where(m => m.Sp != sp && !up.ContainsKey(m.Sp) && !reaches(sp, m.Sp));
                        if (force && old != null) c = c.Where(m => m.Sp != old.Sp);
                        if (sameType && from != null) c = c.Where(m => m.Types.Intersect(from.Types).Any());
                        if (three) c = c.Where(m => depthUp(sp) + 1 + depthDown(m.Sp) <= 2);
                        // two evolutions of one Pokémon go to different Pokémon
                        HashSet<int> sib = new HashSet<int>(Enumerable.Range(0, 7).Where(j => j != k && x[3 * j] != 0).Select(j => x[3 * j + 2] & 0x7FF));
                        c = c.Where(m => !sib.Contains(m.Sp));
                        List<Mon> cl = c.ToList();
                        if (similar && old != null)
                        {
                            List<Mon> near = new List<Mon>();
                            for (int pct = 10; near.Count < 3 && pct <= 100; pct += 5) near = cl.Where(m => Math.Abs(m.Bst - old.Bst) * 100 <= old.Bst * pct).ToList();
                            if (near.Count > 0) cl = near;
                        }
                        if (cl.Count == 0) continue;                       // keeps its evolution
                        Mon to = cl[rng.Next(cl.Count)];
                        x[3 * k + 2] = to.Sp | to.Form << 11;
                        up[to.Sp] = sp;
                        List<int> l; if (!down.TryGetValue(sp, out l)) down[sp] = l = new List<int>(); l.Add(to.Sp);
                        randomized++;
                    }
                }
            }
        }

        // ---- evolutions that can't happen in a one-player game: trades
        if (easier)
        {
            List<int> tradeFor = Enumerable.Range(1, n - 1).Where(sp => Enumerable.Range(0, 7).Any(k => t[sp][3 * k] == 7)).ToList();
            for (int sp = 1; sp < n; sp++)
            {
                int[] x = t[sp];
                for (int k = 0; k < 7; k++)
                {
                    int m = x[3 * k];
                    if (m == 5 || m == 6 || m == 7)
                    {   // trades – plain, holding an item, Karrablast / Shelmet: with "easier" (SoulLink Nuzlocke) the next level-up,
                        // no item and no partner Pokémon; "impossible evolutions" only: UPR's way (Lv 37 / level up holding the item /
                        // level up with the other one in the party)
                        // (only when it's the Pokémon's one evolution – a branch like Slowpoke's would otherwise always win)
                        if (instant && Enumerable.Range(0, 7).Count(j => x[3 * j] != 0) == 1) { x[3 * k] = 4; x[3 * k + 1] = 1; }
                        else if (m == 5) { x[3 * k] = 4; x[3 * k + 1] = 37; }
                        else if (m == 7)
                        {
                            int other = tradeFor.FirstOrDefault(o => o != sp);
                            if (other > 0) { x[3 * k] = 22; x[3 * k + 1] = other; } else { x[3 * k] = 4; x[3 * k + 1] = 37; }
                        }
                        else
                        {
                            int f = free(x);
                            x[3 * k] = 19;
                            if (f >= 0) { x[3 * f] = 20; x[3 * f + 1] = x[3 * k + 1]; x[3 * f + 2] = x[3 * k + 2]; }
                        }
                        fixedTrade++;
                    }
                    else if (LevelValue.Contains(m) && m != 45 && instant)
                    {   // fully evolved by Lv 40 (UPR's condenseLevelEvolutions(40, 30)): a middle stage by Lv 30, the last by Lv 40
                        int to = x[3 * k + 2] & 0x7FF;
                        bool middle = to > 0 && to < n && Enumerable.Range(0, 7).Any(j => t[to][3 * j] != 0);
                        int cap = middle ? 30 : 40;
                        if (x[3 * k + 1] > cap) x[3 * k + 1] = cap;
                    }
                }
            }
        }

        // ---- no day / night evolutions
        if (noTime)
        {
            for (int sp = 1; sp < n; sp++)
            {
                int[] x = t[sp];
                Func<int[], bool> has = ms => Enumerable.Range(0, 7).Any(k => ms.Contains(x[3 * k]));
                bool split = has(new[] { 2, 36, 32 }) && has(new[] { 3, 37, 33, 43 });
                for (int k = 0; k < 7; k++)
                {
                    int m = x[3 * k], v = x[3 * k + 1];
                    if (m == 2 || m == 3 || m == 36 || m == 37 || m == 32 || m == 33 || m == 43)
                    {
                        bool day = m == 2 || m == 36 || m == 32;
                        if (split && !day) { x[3 * k] = 8; x[3 * k + 1] = m == 43 ? 108 : 81; }          // night: Moon Stone, dusk: Dusk Stone
                        else if (split && m != 32) { x[3 * k] = 8; x[3 * k + 1] = 80; }                     // friendship by day: Sun Stone
                        else if (m == 2 || m == 3) x[3 * k] = 1;
                        else if (m == 36 || m == 37) x[3 * k] = 39;
                        else x[3 * k] = 4;                                                                  // level by day / night / dusk
                        fixedTime++;
                    }
                    else if (m == 19 || m == 20)
                    {   // holding an item by day / night: both
                        int other = m == 19 ? 20 : 19;
                        bool paired = Enumerable.Range(0, 7).Any(j => x[3 * j] == other && x[3 * j + 1] == v && x[3 * j + 2] == x[3 * k + 2]);
                        int f = free(x);
                        if (!paired && f >= 0) { x[3 * f] = other; x[3 * f + 1] = v; x[3 * f + 2] = x[3 * k + 2]; fixedTime++; }
                    }
                }
            }
        }

        // ---- write, the new table into evos (trainers' "fully evolved" and the follow-evolutions settings use it), spoiler
        int changed = 0;
        log.Append("\r\n--Evolutions--\r\n");
        for (int sp = 1; sp < n; sp++)
        {
            if (t[sp].SequenceEqual(before[sp])) continue;
            byte[] b = new byte[42];
            for (int k = 0; k < 21; k++) { b[2 * k] = (byte)t[sp][k]; b[2 * k + 1] = (byte)(t[sp][k] >> 8); }
            Put(rom, writes, ev[2 * sp], b);
            changed++;
            List<int[]> list = new List<int[]>();
            List<string> shown = new List<string>();
            for (int k = 0; k < 7; k++)
            {
                int m = t[sp][3 * k], v = t[sp][3 * k + 1], to = t[sp][3 * k + 2];
                if (m == 0 || to == 0) continue;
                list.Add(new[] { m, v, to, LevelValue.Contains(m) ? v : 0 });
                Mon tm; string tn = byKey.TryGetValue((long)(to & 0x7FF) << 16 | (uint)(to >> 11), out tm) ? tm.Name : "#" + to;
                shown.Add(tn + " (" + EvoText(m, v, items) + ")");
            }
            if (sp <= 1085) { if (list.Count > 0) evos[sp.ToString()] = list; else evos.Remove(sp.ToString()); }
            Mon fm; string fn = byKey.TryGetValue((long)sp << 16, out fm) ? fm.Name : "#" + sp;
            if (shown.Count > 0) log.Append(fn).Append(" → ").Append(string.Join(", ", shown.Distinct())).Append("\r\n");
        }
        if (changed == 0) return "evolutions unchanged";
        return changed + " evolutions changed" + (randomized > 0 ? " (" + randomized + " random)" : "") +
               (fixedTrade > 0 ? ", " + fixedTrade + " trade evolutions by level" : "") + (fixedTime > 0 ? ", " + fixedTime + " without day / night" : "");
    }

    // ---------------------------------------------------------------------------------------------
    // evolution families (by the current evos): species → its first stage, and the stage list from there
    static Dictionary<int, int> Prevos(Dictionary<string, object> evos)
    {
        Dictionary<int, int> pre = new Dictionary<int, int>();
        foreach (KeyValuePair<string, object> e in evos)
            foreach (int[] x in (List<int[]>)e.Value)
            {
                int to = x[2] & 0x7FF;
                if (x[2] >> 11 == 0 && to > 0 && to != int.Parse(e.Key) && !pre.ContainsKey(to)) pre[to] = int.Parse(e.Key);
            }
        return pre;
    }

    // species in an order where each comes after the one it evolves from
    static List<int> FamilyOrder(IEnumerable<int> species, Dictionary<int, int> pre)
    {
        Func<int, int> depth = sp => { int d = 0; HashSet<int> seen = new HashSet<int>(); while (pre.ContainsKey(sp) && seen.Add(sp) && d < 10) { sp = pre[sp]; d++; } return d; };
        return species.OrderBy(depth).ThenBy(s => s).ToList();
    }

    // ---------------------------------------------------------------------------------------------
    // Abilities: personal 0x18-0x1A (low byte), Boundless Black 2 keeps bit 8 in 0x35-0x37 (marked "B2" at 0x39).
    static readonly string[] NeverAbilities = { "Multitype", "Zen Mode", "Stance Change", "Schooling", "Disguise", "Battle Bond", "Power Construct",
        "Shields Down", "RKS System", "Comatose", "Gulp Missile", "Ice Face", "Hunger Switch", "Zero to Hero", "Commander", "Tera Shift",
        "Poison Puppeteer", "As One", "Forecast", "Flower Gift", "Illusion", "Imposter", "Protosynthesis", "Quark Drive", "Embody Aspect",
        "Mind's Eye", "Tera Shell", "Teraform Zero", "Wonder Skin", "Neutralizing Gas", "Trace", "Receiver", "Power of Alchemy" };
    static readonly string[] TrapAbilities = { "Shadow Tag", "Arena Trap" };
    static readonly string[] HarmfulAbilities = { "Truant", "Slow Start", "Defeatist", "Klutz", "Stall" };
    static readonly string[] WeakAbilities = { "Run Away", "Pickup", "Honey Gather", "Illuminate", "Ball Fetch", "Plus", "Minus", "Anticipation",
        "Forewarn", "Frisk", "Friend Guard", "Telepathy", "Healer", "Symbiosis", "Battery", "Power Spot", "Stench", "Cute Charm", "Pickpocket",
        "Oblivious", "Big Pecks", "Hyper Cutter", "Keen Eye", "Leaf Guard", "Shield Dust", "Steadfast", "Tangled Feet", "Rivalry", "Aroma Veil",
        "Sweet Veil", "Flower Veil", "Curious Medicine", "Mummy", "Wandering Spirit", "Lingering Aroma", "Cud Chew", "Costar" };

    static string Abilities(byte[] rom, Nds nds, Func<string, bool, bool> flag, List<object> mons, Dictionary<string, object> forms, string[] abilities,
                            List<Mon> all, Dictionary<long, Mon> byKey, Dictionary<string, object> evos, Random rng, Dictionary<int, byte[]> writes, StringBuilder log)
    {
        int[] personal = nds.NarcMembers("a/0/1/6");
        Func<int, bool> high = i => rom[personal[2 * i] + 0x39] == 'B' && rom[personal[2 * i] + 0x3A] == '2';
        Func<int, int, int> get = (i, k) => rom[personal[2 * i] + 0x18 + k] | (high(i) ? (rom[personal[2 * i] + 0x35 + k] & 1) << 8 : 0);
        // the abilities some Pokémon has: those work in this game
        HashSet<int> real = new HashSet<int>();
        for (int i = 1; i < personal.Length / 2; i++)
            if (personal[2 * i + 1] - personal[2 * i] >= 0x3B) for (int k = 0; k < 3; k++) { int a = get(i, k); if (a > 0) real.Add(a); }
        Func<string[], HashSet<int>> ids = names => new HashSet<int>(names.Select(nm => Array.FindIndex(abilities, a => Norm(a) == Norm(nm))).Where(x => x > 0));
        HashSet<int> banned = ids(NeverAbilities);
        if (!flag("allowWonderGuard", true)) banned.UnionWith(ids(new[] { "Wonder Guard" }));
        if (flag("banTrappingAbilities", true)) banned.UnionWith(ids(TrapAbilities));
        if (flag("banNegativeAbilities", true)) banned.UnionWith(ids(HarmfulAbilities));
        if (flag("banBadAbilities", false)) banned.UnionWith(ids(WeakAbilities));
        List<int> pool = real.Where(a => !banned.Contains(a) && a < abilities.Length && abilities[a] != "").OrderBy(a => a).ToList();
        if (pool.Count < 20) return "abilities unchanged (too few to pick from)";
        bool follow = flag("abilitiesFollowEvolutions", true), followMega = flag("abilitiesFollowMegaEvolutions", false), two = flag("ensureTwoAbilities", false);

        Dictionary<int, int> pre = Prevos(evos);
        Dictionary<int, int[]> picked = new Dictionary<int, int[]>();
        Func<int[]> fresh = () =>
        {
            int a = pool[rng.Next(pool.Count)], b = pool[rng.Next(pool.Count)], h = pool[rng.Next(pool.Count)];
            for (int tries = 0; tries < 20 && b == a; tries++) b = pool[rng.Next(pool.Count)];
            for (int tries = 0; tries < 20 && (h == a || h == b); tries++) h = pool[rng.Next(pool.Count)];
            return new[] { a, two || rng.Next(3) > 0 ? b : a, h };
        };
        // base species, each after the one it evolves from
        List<int> order = FamilyOrder(all.Where(m => m.Form == 0).Select(m => m.Sp), pre);
        foreach (int sp in order)
        {
            int p; int[] got;
            picked[sp] = follow && pre.TryGetValue(sp, out p) && picked.TryGetValue(p, out got) ? got : fresh();
        }
        // forms: Megas keep their Mega ability (or follow the base form's with the setting), other forms get their own
        Dictionary<int, int[]> byPers = new Dictionary<int, int[]>(picked);
        foreach (Mon m in all.Where(x => x.Form > 0))
        {
            if (m.Mega && !followMega) continue;
            byPers[m.Pers] = m.Mega ? picked[m.Sp] : fresh();
        }
        // looks-only forms (not in all) share the base form's
        foreach (KeyValuePair<string, object> kv in forms)
        {
            int sp = int.Parse(kv.Key); int[] got;
            if (!picked.TryGetValue(sp, out got)) continue;
            foreach (int pers in (int[])kv.Value) if (!byPers.ContainsKey(pers) && !all.Any(x => x.Pers == pers)) byPers[pers] = got;
        }
        int changed = 0;
        log.Append("\r\n--Abilities--\r\n");
        foreach (KeyValuePair<int, int[]> kv in byPers.OrderBy(x => x.Key))
        {
            int i = kv.Key;
            if (i <= 0 || 2 * i + 1 >= personal.Length || personal[2 * i + 1] - personal[2 * i] < 0x3B) continue;
            bool hi = high(i);
            int at = personal[2 * i];
            byte[] lo = new byte[3], up = new byte[3];
            for (int k = 0; k < 3; k++)
            {
                int a = kv.Value[k];
                if (a > 0xFF && !hi) a = get(i, k);                        // can't store it here: keep
                lo[k] = (byte)a;
                up[k] = (byte)((rom[at + 0x35 + k] & ~1) | (a >> 8));
            }
            Put(rom, writes, at + 0x18, lo);
            if (hi) Put(rom, writes, at + 0x35, up);
            object[] o = i < mons.Count ? mons[i] as object[] : null;
            if (o != null) o[3] = kv.Value.Select(a => a > 0 && a < abilities.Length ? abilities[a] : "").ToArray();
            changed++;
            Mon mm = all.FirstOrDefault(x => x.Pers == i);
            if (mm != null) log.Append(mm.Name).Append(": ").Append(string.Join(" / ", kv.Value.Distinct().Select(a => abilities[a]))).Append("\r\n");
        }
        return changed + " Pokémon got random abilities";
    }

    // ---------------------------------------------------------------------------------------------
    // moves: [name, type, category (0 status), power, accuracy, pp, priority, ...] from the dex
    static readonly int[] BrokenMoves = { 49, 82, 12, 32, 90, 329 };       // Sonic Boom, Dragon Rage, Guillotine, Horn Drill, Fissure, Sheer Cold
    static readonly int[] FieldMoves = { 15, 19, 57, 70, 148, 91, 100, 127, 249, 291, 230, 135, 208, 431, 250, 432, 290 };

    // moves that work in this game: learned by level, TM or tutor by someone
    static HashSet<int> RealMoves(List<object> mons, List<object[]> tms, List<object[]> tutors)
    {
        HashSet<int> s = new HashSet<int>();
        foreach (object o in mons)
        {
            object[] m = o as object[];
            if (m == null) continue;
            int[] lv = (int[])m[4];
            for (int j = 1; j < lv.Length; j += 2) s.Add(lv[j]);
        }
        foreach (object[] t in tms) s.Add(Convert.ToInt32(t[1]));
        foreach (object[] t in tutors) foreach (int mv in (int[])t[1]) s.Add(mv);
        s.Remove(0); s.Remove(165);                                     // Struggle
        return s;
    }

    static string Movesets(byte[] rom, Nds nds, Func<string, string> str, Func<string, bool, bool> flag, List<object> mons, List<object> moves,
                           HashSet<int> real, List<Mon> all, Random rng, Dictionary<int, byte[]> writes, StringBuilder log)
    {
        string mode = str("movesetsMod") ?? "UNCHANGED";
        bool guaranteed = flag("startWithGuaranteedMoves", false);
        if (mode == "UNCHANGED" && !guaranteed) return null;
        int guaranteeN = (int)double.Parse(str("guaranteedMoveCount") ?? "2", System.Globalization.CultureInfo.InvariantCulture);
        int goodPct = flag("movesetsForceGoodDamaging", false) ? (int)double.Parse(str("movesetsGoodDamagingPercent") ?? "0", System.Globalization.CultureInfo.InvariantCulture) : 0;
        bool reorder = flag("reorderDamagingMoves", false), noBroken = flag("blockBrokenMovesetMoves", false) || flag("blockBrokenMoves", false);
        Func<int, object[]> mv = i => i < moves.Count ? moves[i] as object[] : null;
        Func<int, int> power = i => { object[] m = mv(i); return m == null ? 0 : Convert.ToInt32(m[3]); };
        Func<int, int> typeOf = i => { object[] m = mv(i); return m == null ? -1 : Convert.ToInt32(m[1]); };
        Func<int, bool> damaging = i => { object[] m = mv(i); return m != null && Convert.ToInt32(m[2]) != 0 && power(i) > 1; };
        List<int> pool = real.Where(i => !(noBroken && BrokenMoves.Contains(i)) && mv(i) != null).OrderBy(i => i).ToList();
        List<int> good = pool.Where(i => damaging(i) && power(i) >= 75).ToList();

        int[] learn = nds.NarcMembers("a/0/1/8");
        int changed = 0;
        log.Append("\r\n--Level-up moves--\r\n");
        for (int i = 1; i < learn.Length / 2 && i < mons.Count; i++)
        {
            object[] m = mons[i] as object[];
            int at = learn[2 * i], len = learn[2 * i + 1] - at;
            List<int[]> e = new List<int[]>();                                    // [move, level]
            for (int k = 0; k + 3 < len; k += 4)
            {
                int a = BitConverter.ToUInt16(rom, at + k), l = BitConverter.ToUInt16(rom, at + k + 2);
                if (a == 0xFFFF) break;
                e.Add(new[] { a, l });
            }
            if (m == null || e.Count == 0) continue;
            int[] types = (int[])m[2];
            if (mode == "METRONOME_ONLY") foreach (int[] x in e) x[0] = 118;
            else if (mode != "UNCHANGED")
            {
                HashSet<int> used = new HashSet<int>();
                foreach (int[] x in e)
                {
                    List<int> from = goodPct > 0 && rng.Next(100) < goodPct ? good : pool;
                    if (mode == "RANDOM_PREFER_SAME_TYPE" && rng.Next(2) == 0)
                    {
                        List<int> same = from.Where(q => types.Contains(typeOf(q))).ToList();
                        if (same.Count > 0) from = same;
                    }
                    int pick = from[rng.Next(from.Count)];
                    for (int tries = 0; tries < 30 && used.Contains(pick); tries++) pick = from[rng.Next(from.Count)];
                    used.Add(pick); x[0] = pick;
                }
                // something to attack with from level 1
                if (!e.Any(x => x[1] <= 1 && damaging(x[0])))
                {
                    List<int> weak = pool.Where(q => damaging(q) && power(q) <= 50 && !used.Contains(q)).ToList();
                    if (weak.Count > 0) e[0][0] = weak[rng.Next(weak.Count)];
                }
                if (reorder)
                {   // the damaging moves, weakest first
                    List<int[]> d = e.Where(x => damaging(x[0])).ToList();
                    List<int> sorted = d.Select(x => x[0]).OrderBy(power).ToList();
                    for (int k = 0; k < d.Count; k++) d[k][0] = sorted[k];
                }
            }
            if (guaranteed)
                for (int k = 0; k < Math.Min(guaranteeN, e.Count); k++) e[k][1] = Math.Min(e[k][1], 1);
            byte[] b = new byte[e.Count * 4];
            for (int k = 0; k < e.Count; k++) { b[4 * k] = (byte)e[k][0]; b[4 * k + 1] = (byte)(e[k][0] >> 8); b[4 * k + 2] = (byte)e[k][1]; b[4 * k + 3] = (byte)(e[k][1] >> 8); }
            bool same0 = true;
            for (int k = 0; k < b.Length && same0; k++) same0 = rom[at + k] == b[k];
            if (same0) continue;
            Put(rom, writes, at, b);
            m[4] = e.SelectMany(x => new[] { x[1], x[0] }).ToArray();          // the dex's order: level, move
            changed++;
            Mon mm = all.FirstOrDefault(x => x.Pers == i);
            if (mm != null) log.Append(mm.Name).Append(": ").Append(string.Join(", ", e.Select(x => "Lv" + x[1] + " " + (mv(x[0]) != null ? (string)mv(x[0])[0] : "#" + x[0])))).Append("\r\n");
        }
        return changed + " level-up movesets changed";
    }

    // ---------------------------------------------------------------------------------------------
    // TMs: the table sits in arm9 (after the item ids 0x387 0x388: TM01-92, HM01-06, TM93-95), arm9 is packed (BLZ). It's stored
    // unpacked in its place: the room after it holds only the DSi mode's checksums of the ROM, wrong anyway once anything changes.
    static string TmMoves(byte[] rom, Func<string, string> str, Func<string, bool, bool> flag, List<object> moves, HashSet<int> real,
                          List<object[]> tms, Random rng, Dictionary<int, byte[]> writes, StringBuilder log, out int[] newTms)
    {
        newTms = tms.Select(t => Convert.ToInt32(t[1])).ToArray();
        if ((str("tmsMod") ?? "UNCHANGED") != "RANDOM") return null;
        if (newTms.Length != 101) return "TMs unchanged (table not found)";
        int a9 = BitConverter.ToInt32(rom, 0x20), a9size = BitConverter.ToInt32(rom, 0x2C);
        byte[] raw = new byte[a9size];
        Array.Copy(rom, a9, raw, 0, a9size);
        int magic = -1;
        for (int i = 0; i + 8 <= Math.Min(raw.Length, 0x8000) && magic < 0; i += 4)
            if (BitConverter.ToUInt32(raw, i) == 0xDEC00621 && BitConverter.ToUInt32(raw, i + 4) == 0x2106C0DE) magic = i;
        if (magic < 0) return "TMs unchanged (arm9 not understood)";
        int compEnd = magic - 8;                                         // module params: compressed static end
        byte[] code = BitConverter.ToUInt32(raw, compEnd) != 0 ? Blz.Decompress(raw) : raw;
        int at = -1;
        byte[] mark = { 0x87, 0x03, 0x88, 0x03 };
        for (int i = 0; i + 4 + 202 <= code.Length && at < 0; i++)
            if (code[i] == mark[0] && code[i + 1] == mark[1] && code[i + 2] == mark[2] && code[i + 3] == mark[3]) at = i + 4;
        if (at < 0) return "TMs unchanged (table not found in arm9)";
        int[] table = new int[101];
        for (int k = 0; k < 101; k++) table[k] = BitConverter.ToUInt16(code, at + 2 * k);
        // table order: TM01-92 (0-91), HM01-06 (92-97), TM93-95 (98-100); tms list: TM01-95 then HM01-06
        Func<int, int> slot = k => k < 92 ? k : k < 95 ? k + 6 : k - 3;      // tms index → table index
        int[] dexTms = newTms;
        if (Enumerable.Range(0, 101).Any(k => table[slot(k)] != dexTms[k])) return "TMs unchanged (table differs from the dex)";

        bool keepField = flag("keepFieldMoveTMs", true), noBroken = flag("blockBrokenTMMoves", false) || flag("blockBrokenMoves", false);
        int goodPct = flag("tmsForceGoodDamaging", false) ? (int)double.Parse(str("tmsGoodDamagingPercent") ?? "0", System.Globalization.CultureInfo.InvariantCulture) : 0;
        Func<int, object[]> mv = i => i < moves.Count ? moves[i] as object[] : null;
        Func<int, bool> goodMove = i => { object[] m = mv(i); return m != null && Convert.ToInt32(m[2]) != 0 && Convert.ToInt32(m[3]) >= 75; };
        int[] cur = newTms;
        HashSet<int> hms = new HashSet<int>(Enumerable.Range(95, 6).Select(k => cur[k]));
        List<int> pool = real.Where(i => !hms.Contains(i) && mv(i) != null && !(noBroken && BrokenMoves.Contains(i))).ToList();
        HashSet<int> used = new HashSet<int>();
        for (int k = 0; k < 95; k++) if (keepField && FieldMoves.Contains(newTms[k])) used.Add(newTms[k]);
        log.Append("\r\n--TM moves--\r\n");
        for (int k = 0; k < 95; k++)
        {
            if (keepField && FieldMoves.Contains(newTms[k])) { log.Append("TM" + (k + 1).ToString("00") + " " + mv(newTms[k])[0] + " (kept)\r\n"); continue; }
            List<int> from = goodPct > 0 && rng.Next(100) < goodPct ? pool.Where(goodMove).ToList() : pool;
            List<int> left = from.Where(i => !used.Contains(i)).ToList();
            if (left.Count == 0) left = pool.Where(i => !used.Contains(i)).ToList();
            int pick = left[rng.Next(left.Count)];
            used.Add(pick);
            newTms[k] = pick;
            log.Append("TM" + (k + 1).ToString("00") + " " + mv(pick)[0] + "\r\n");
        }
        byte[] code2 = (byte[])code.Clone();
        for (int k = 0; k < 101; k++) { code2[at + 2 * slot(k)] = (byte)newTms[k]; code2[at + 2 * slot(k) + 1] = (byte)(newTms[k] >> 8); }
        string err = Arm9Unpacked(rom, code2, compEnd, writes);
        if (err != null) { newTms = tms.Select(t => Convert.ToInt32(t[1])).ToArray(); return "TMs unchanged (" + err + ")"; }
        for (int k = 0; k < 101; k++) tms[k][1] = newTms[k];
        return "95 TMs randomized";
    }

    // stores arm9 unpacked at its place: module params' compressed end = 0 (the game then doesn't unpack it), header size and CRC
    static string Arm9Unpacked(byte[] rom, byte[] code, int compEnd, Dictionary<int, byte[]> writes)
    {
        int a9 = BitConverter.ToInt32(rom, 0x20), oldSize = BitConverter.ToInt32(rom, 0x2C);
        int twl = (rom[0x12] & 2) != 0 ? BitConverter.ToUInt16(rom, 0x90) * 0x80000 : 0;
        byte[] c = (byte[])code.Clone();
        Array.Clear(c, compEnd, 4);
        // nothing but the DSi checksum tables may lie in the new room (and never the DSi part)
        int newEnd = a9 + c.Length + 12;
        if (twl > 0 && newEnd > twl) return "no room for the unpacked arm9";
        int fat = BitConverter.ToInt32(rom, 0x48), files = BitConverter.ToInt32(rom, 0x4C) / 8;
        for (int i = 0; i < files; i++)
        {
            int s = BitConverter.ToInt32(rom, fat + 8 * i);
            if (s >= a9 && s < newEnd) return "a file lies after arm9";
        }
        foreach (int h in new[] { 0x30, 0x40, 0x48, 0x50, 0x58, 0x1C0, 0x1D0 })
        {
            int s = BitConverter.ToInt32(rom, h);
            if (s > a9 && s < newEnd) return "something lies after arm9";
        }
        byte[] footer = new byte[12];
        Array.Copy(rom, a9 + oldSize, footer, 0, 12);                    // nitrocode, module params offset, 0
        Put(rom, writes, a9, c);
        if (BitConverter.ToUInt32(footer, 0) == 0xDEC00621) Put(rom, writes, a9 + c.Length, footer);
        byte[] header = new byte[0x15E];
        Array.Copy(rom, header, header.Length);
        Array.Copy(BitConverter.GetBytes(c.Length), 0, header, 0x2C, 4);
        if (BitConverter.ToInt32(rom, 0x80) < newEnd) Array.Copy(BitConverter.GetBytes(newEnd), 0, header, 0x80, 4);
        Put(rom, writes, 0x2C, header.Skip(0x2C).Take(4).ToArray());
        Put(rom, writes, 0x80, header.Skip(0x80).Take(4).ToArray());
        int crc = ItemGift.Crc16(header);
        Put(rom, writes, 0x15E, new[] { (byte)(crc & 0xFF), (byte)(crc >> 8) });
        return null;
    }

    // ---------------------------------------------------------------------------------------------
    // TM / HM and tutor compatibility: personal 0x28.. (101 bits, TM01-92, HM01-06, TM93-95), tutors 0x38 (special) and 0x3C + 4 * town
    static string Compatibility(byte[] rom, Nds nds, Func<string, string> str, Func<string, bool, bool> flag, List<object> mons, List<object> moves,
                                List<object[]> tms, List<object[]> tutors, int[] newTms, List<Mon> all, Dictionary<string, object> evos,
                                Random rng, Dictionary<int, byte[]> writes, StringBuilder log)
    {
        string tmMode = str("tmsHmsCompatibilityMod") ?? "UNCHANGED", tuMode = str("moveTutorsCompatibilityMod") ?? "UNCHANGED";
        bool fullHm = flag("fullHMCompat", false), tmSanity = flag("tmLevelUpMoveSanity", false), tuSanity = flag("tutorLevelUpMoveSanity", false);
        bool tmFollow = flag("tmsFollowEvolutions", false), tuFollow = flag("tutorFollowEvolutions", false);
        if (tmMode == "UNCHANGED" && tuMode == "UNCHANGED" && !fullHm && !tmSanity && !tuSanity) return null;
        int[] personal = nds.NarcMembers("a/0/1/6");
        Func<int, int> typeOf = i => i < moves.Count && moves[i] is object[] ? Convert.ToInt32(((object[])moves[i])[1]) : -1;
        // bit positions: TM table order (tms index k → bit)
        Func<int, int> tmBit = k => k < 92 ? k : k < 95 ? k + 6 : k - 3;
        List<int[]> tutorGroups = new List<int[]>();                    // [byte offset, count, first index in the flat tutor list]
        {
            int[] offs = { 0x38, 0x3C, 0x40, 0x44, 0x48 };
            int idx = 0;
            for (int g = 0; g < tutors.Count && g < offs.Length; g++) { int cnt = ((int[])tutors[g][1]).Length; tutorGroups.Add(new[] { offs[g], cnt, idx }); idx += cnt; }
        }
        int[] tutorMoves = tutors.SelectMany(t => (int[])t[1]).ToArray();
        Dictionary<int, int> pre = Prevos(evos);
        Func<string, int, int, bool> decide = (mode, move, i) =>
        {
            object[] m = mons[i] as object[];
            int[] types = m != null ? (int[])m[2] : new int[0];
            int ty = typeOf(move);
            if (mode == "FULL") return true;
            if (mode == "COMPLETELY_RANDOM") return rng.Next(2) == 0;
            // same type likelier
            int pct = types.Contains(ty) ? 90 : ty == 0 ? 50 : 25;
            return rng.Next(100) < pct;
        };
        Dictionary<int, bool[]> tmPick = new Dictionary<int, bool[]>(), tuPick = new Dictionary<int, bool[]>();
        List<int> order = FamilyOrder(Enumerable.Range(1, Math.Min(personal.Length / 2, mons.Count) - 1), pre);
        int changed = 0;
        foreach (int i in order)
        {
            int at = personal[2 * i];
            if (personal[2 * i + 1] - at < 0x4C || mons[i] == null) continue;
            object[] m = (object[])mons[i];
            if (((int[])m[1]).Sum() == 0) continue;
            HashSet<int> byLevel = new HashSet<int>();
            int[] lv = (int[])m[4];
            for (int j = 1; j < lv.Length; j += 2) byLevel.Add(lv[j]);
            byte[] p = new byte[0x4C];
            Array.Copy(rom, at, p, 0, p.Length);
            byte[] old = (byte[])p.Clone();
            Func<int, bool> getBit = b => (p[b / 8] >> (b % 8) & 1) == 1;
            Action<int, bool> setBit = (b, on) => { if (on) p[b / 8] |= (byte)(1 << (b % 8)); else p[b / 8] &= (byte)~(1 << (b % 8)); };
            int prev; bool[] inherit;
            // TMs / HMs
            bool[] tmNow = new bool[101];
            for (int k = 0; k < 101; k++)
            {
                int bit = 0x28 * 8 + tmBit(k);
                bool on = getBit(bit);
                bool hm = k >= 95;
                if (tmMode != "UNCHANGED" && !hm) on = decide(tmMode, newTms[k], i);
                if (tmMode != "UNCHANGED" && hm && tmMode == "FULL") on = true;
                if (tmFollow && pre.TryGetValue(i, out prev) && tmPick.TryGetValue(prev, out inherit) && inherit[k]) on = true;
                if (hm && fullHm) on = true;
                if (tmSanity && byLevel.Contains(newTms[k])) on = true;
                tmNow[k] = on;
                setBit(bit, on);
            }
            tmPick[i] = tmNow;
            // tutors
            bool[] tuNow = new bool[tutorMoves.Length];
            foreach (int[] g in tutorGroups)
                for (int k = 0; k < g[1]; k++)
                {
                    int bit = g[0] * 8 + k, flat = g[2] + k;
                    bool on = getBit(bit);
                    if (tuMode != "UNCHANGED") on = decide(tuMode, tutorMoves[flat], i);
                    if (tuFollow && pre.TryGetValue(i, out prev) && tuPick.TryGetValue(prev, out inherit) && inherit[flat]) on = true;
                    if (tuSanity && byLevel.Contains(tutorMoves[flat])) on = true;
                    tuNow[flat] = on;
                    setBit(bit, on);
                }
            tuPick[i] = tuNow;
            if (p.SequenceEqual(old)) continue;
            Put(rom, writes, at + 0x28, p.Skip(0x28).Take(0x24).ToArray());
            changed++;
        }
        log.Append("\r\n--TM and tutor compatibility--\r\n").Append(changed).Append(" Pokémon changed").Append("\r\n");
        return changed + " Pokémon's TM / tutor compatibility changed";
    }
}
