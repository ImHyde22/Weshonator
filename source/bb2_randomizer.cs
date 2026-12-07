// Boundless Black 2 (IMWE): Weshonator's own randomizer. UPR can't load the hack (1085 species, forms from 1222, abilities past
// 255), so a Boundless Black 2 run is randomized here, with UPR's setting names (the page's New run looks the same).
// Done so far: trainers (a/0/9/1-2, see Trainers); starters, legendaries, fixed battles, gifts and eggs (event scripts, see Table); wild Pokémon (a/1/2/7), incl. alternate forms and Megas as wild Pokémon ("species | form << 11" in a slot;
// a caught Mega stays one – checked in the game). Mega forms get their real Mega ability (the hack keeps the base form's).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

static partial class Bb2Randomizer
{
    // what this randomizer does already; the page greys out the rest for Boundless Black 2
    public static readonly string[] Supported = { "wildPokemonMod", "wildPokemonRestrictionMod", "blockWildLegendaries", "wildLevelModifier",
                                                  "wildLevelsModified", "useTimeBasedEncounters", "allowWildAltFormes", "banIrregularAltFormes",
                                                  "startersMod", "staticPokemonMod", "staticLevelModifier", "staticLevelModified", "limit600", "allowStaticAltFormes",
                                                  "trainersMod", "rivalCarriesStarterThroughout", "trainersUsePokemonOfSimilarStrength", "trainersBlockLegendaries",
                                                  "trainersLevelModified", "trainersLevelModifier", "trainersForceFullyEvolved", "trainersForceFullyEvolvedLevel",
                                                  "trainersBlockEarlyWonderGuard", "allowTrainerAlternateFormes", "trainersMatchTypingDistribution", "swapTrainerMegaEvos",
                                                  "trainersMegaForms", "additionalBossTrainerPokemon", "additionalImportantTrainerPokemon",
                                                  "additionalRegularTrainerPokemon", "randomizeHeldItemsForBossTrainerPokemon",
                                                  "randomizeHeldItemsForImportantTrainerPokemon", "randomizeHeldItemsForRegularTrainerPokemon",
                                                  "consumableItemsOnlyForTrainerPokemon", "sensibleItemsOnlyForTrainerPokemon",
                                                  "highestLevelOnlyGetsItemsForTrainerPokemon", "betterTrainerMovesets", "doubleBattleMode",
                                                  "useMinimumCatchRate", "minimumCatchRateLevel", "standardizeEXPCurves", "selectedEXPCurve", "expCurveMod",
                                                  "randomizeWildPokemonHeldItems", "banBadRandomWildPokemonHeldItems", "t_FASTEST_TEXT", "inGameTradesMod",
                                                  "randomizeInGameTradesItems", "allowStarterAltFormes", "correctStaticMusic",
                                                  "evolutionsMod", "changeImpossibleEvolutions", "makeEvolutionsEasier", "removeTimeBasedEvolutions", "evosSimilarStrength",
                                                  "evosSameTyping", "evosMaxThreeStages", "evosForceChange", "evosAllowAltFormes",
                                                  "abilitiesMod", "allowWonderGuard", "abilitiesFollowEvolutions", "abilitiesFollowMegaEvolutions", "banTrappingAbilities",
                                                  "banNegativeAbilities", "banBadAbilities", "ensureTwoAbilities",
                                                  "movesetsMod", "startWithGuaranteedMoves", "guaranteedMoveCount", "movesetsGoodDamagingPercent", "movesetsForceGoodDamaging",
                                                  "reorderDamagingMoves", "blockBrokenMovesetMoves",
                                                  "tmsMod", "tmsHmsCompatibilityMod", "moveTutorsCompatibilityMod", "keepFieldMoveTMs", "fullHMCompat", "tmLevelUpMoveSanity",
                                                  "tmsFollowEvolutions", "tmsGoodDamagingPercent", "tmsForceGoodDamaging", "blockBrokenTMMoves", "tutorLevelUpMoveSanity",
                                                  "tutorFollowEvolutions",
                                                  "fieldItemsMod", "banBadRandomFieldItems", "shopItemsMod", "banBadRandomShopItems",
                                                  "banRegularShopItems", "banOPShopItems", "guaranteeEvolutionItems", "guaranteeXItems", "balanceShopPrices" };

    class Mon { public int Sp, Form, Pers, Bst, Nat; public int[] Types; public string Name; public bool Legend, Mega; }

    // the official Megas and Primals: species, form, name, Mega ability (null = keep the hack's; Legends Z-A's Megas have none)
    static readonly object[][] Megas = {
        new object[] { 3, 1, "Mega Venusaur", "Thick Fat" }, new object[] { 6, 1, "Mega Charizard X", "Tough Claws" },
        new object[] { 6, 2, "Mega Charizard Y", "Drought" }, new object[] { 9, 1, "Mega Blastoise", "Mega Launcher" },
        new object[] { 15, 1, "Mega Beedrill", "Adaptability" }, new object[] { 18, 1, "Mega Pidgeot", "No Guard" },
        new object[] { 26, 2, "Mega Raichu X", null }, new object[] { 26, 3, "Mega Raichu Y", null },
        new object[] { 65, 1, "Mega Alakazam", "Trace" }, new object[] { 80, 2, "Mega Slowbro", "Shell Armor" },
        new object[] { 94, 1, "Mega Gengar", "Shadow Tag" }, new object[] { 115, 1, "Mega Kangaskhan", "Parental Bond" },
        new object[] { 127, 1, "Mega Pinsir", "Aerilate" }, new object[] { 130, 1, "Mega Gyarados", "Mold Breaker" },
        new object[] { 142, 1, "Mega Aerodactyl", "Tough Claws" }, new object[] { 150, 1, "Mega Mewtwo X", "Steadfast" },
        new object[] { 150, 2, "Mega Mewtwo Y", "Insomnia" }, new object[] { 181, 1, "Mega Ampharos", "Mold Breaker" },
        new object[] { 208, 1, "Mega Steelix", "Sand Force" }, new object[] { 212, 1, "Mega Scizor", "Technician" },
        new object[] { 214, 1, "Mega Heracross", "Skill Link" }, new object[] { 229, 1, "Mega Houndoom", "Solar Power" },
        new object[] { 248, 1, "Mega Tyranitar", "Sand Stream" }, new object[] { 254, 1, "Mega Sceptile", "Lightning Rod" },
        new object[] { 257, 1, "Mega Blaziken", "Speed Boost" }, new object[] { 260, 1, "Mega Swampert", "Swift Swim" },
        new object[] { 282, 1, "Mega Gardevoir", "Pixilate" }, new object[] { 302, 1, "Mega Sableye", "Magic Bounce" },
        new object[] { 303, 1, "Mega Mawile", "Huge Power" }, new object[] { 306, 1, "Mega Aggron", "Filter" },
        new object[] { 308, 1, "Mega Medicham", "Pure Power" }, new object[] { 310, 1, "Mega Manectric", "Intimidate" },
        new object[] { 319, 1, "Mega Sharpedo", "Strong Jaw" }, new object[] { 323, 1, "Mega Camerupt", "Sheer Force" },
        new object[] { 334, 1, "Mega Altaria", "Pixilate" }, new object[] { 354, 1, "Mega Banette", "Prankster" },
        new object[] { 359, 1, "Mega Absol", "Magic Bounce" }, new object[] { 359, 2, "Mega Absol Z", null },
        new object[] { 362, 1, "Mega Glalie", "Refrigerate" }, new object[] { 373, 1, "Mega Salamence", "Aerilate" },
        new object[] { 376, 1, "Mega Metagross", "Tough Claws" }, new object[] { 380, 1, "Mega Latias", "Levitate" },
        new object[] { 381, 1, "Mega Latios", "Levitate" }, new object[] { 382, 1, "Primal Kyogre", "Primordial Sea" },
        new object[] { 383, 1, "Primal Groudon", "Desolate Land" }, new object[] { 384, 1, "Mega Rayquaza", "Delta Stream" },
        new object[] { 428, 1, "Mega Lopunny", "Scrappy" }, new object[] { 445, 1, "Mega Garchomp", "Sand Force" },
        new object[] { 445, 2, "Mega Garchomp Z", null }, new object[] { 448, 1, "Mega Lucario", "Adaptability" },
        new object[] { 448, 2, "Mega Lucario Z", null }, new object[] { 460, 1, "Mega Abomasnow", "Snow Warning" },
        new object[] { 475, 1, "Mega Gallade", "Inner Focus" }, new object[] { 531, 1, "Mega Audino", "Healer" },
        new object[] { 717, 6, "Mega Floette", null } };
    // (species in Boundless Black 2's numbering; Diancie is 967 there)
    static readonly object[][] MegasHack = { new object[] { 967, 1, "Mega Diancie", "Magic Bounce" } };

    // forms that only exist in battle, need an item or a move to stay, or are only looks – never wild
    static readonly Dictionary<int, int[]> NoWild = new Dictionary<int, int[]> {
        { 351, null }, { 421, null }, { 487, null }, { 493, null }, { 647, null }, { 648, null }, { 555, new[] { 1, 3 } },
        { 712, new[] { 2, 3 } }, { 865, null }, { 873, null }, { 890, null }, { 903, null }, { 928, null }, { 938, null },
        { 939, null }, { 945, null }, { 970, null }, { 1003, null }, { 1004, null }, { 1008, null }, { 1051, null },
        { 1054, new[] { 3 } }, { 1084, null } };

    // legendaries and mythicals (national numbers), Ultra Beasts and the Paradox legendaries included
    static bool LegendaryNat(int n)
    {
        int[][] r = { new[] { 144, 146 }, new[] { 150, 151 }, new[] { 243, 245 }, new[] { 249, 251 }, new[] { 377, 386 }, new[] { 480, 494 },
                      new[] { 638, 649 }, new[] { 716, 721 }, new[] { 772, 773 }, new[] { 785, 809 }, new[] { 888, 898 }, new[] { 905, 905 },
                      new[] { 1001, 1004 }, new[] { 1007, 1010 }, new[] { 1014, 1017 }, new[] { 1020, 1025 } };
        return r.Any(x => n >= x[0] && n <= x[1]);
    }

    static string Norm(string s) { return new string((s ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray()); }

    static readonly string[] Seasons = { "Spring", "Summer", "Autumn", "Winter" };
    static readonly string[] SetNames = { "Grass", "Dark grass", "Rustling grass", "Surfing", "Surfing (ripples)", "Fishing", "Fishing (ripples)" };
    static readonly int[] SetSizes = { 12, 12, 12, 5, 5, 5, 5 };

    // randomizes the ROM at path in place; the spoiler log goes to logPath. Returns a one-line summary.
    public static string Run(string path, Dictionary<string, object> upr, long seed, string logPath)
    {
        Func<string, string> str = k => { object v; return upr != null && upr.TryGetValue(k, out v) && v != null ? Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) : null; };
        Func<string, bool, bool> flag = (k, d) => { string v = str(k); return v == null ? d : v == "true" || v == "True"; };
        Dictionary<string, object> dex = DexReader.Extract(path);
        List<object> mons = (List<object>)dex["mons"];
        Dictionary<string, object> forms = (Dictionary<string, object>)dex["forms"];
        string[] abilities = (string[])dex["abilities"];
        int[] nat = dex.ContainsKey("nat") ? (int[])dex["nat"] : new int[0];
        int count = Convert.ToInt32(dex["count"]);

        byte[] rom = File.ReadAllBytes(path);
        Nds nds = new Nds(rom);
        int[] personal = nds.NarcMembers("a/0/1/6"), enc = nds.NarcMembers("a/1/2/7");
        Dictionary<int, byte[]> writes = new Dictionary<int, byte[]>();
        StringBuilder log = new StringBuilder();
        log.Append("Weshonator's Boundless Black 2 randomizer, seed ").Append(seed).Append("\r\n\r\n");

        // ---- Mega abilities into the Mega forms' data
        Dictionary<long, string> megaName = new Dictionary<long, string>();
        int abilityFixes = 0;
        foreach (object[] m in Megas.Concat(MegasHack))
        {
            int sp = (int)m[0], form = (int)m[1];
            object fl;
            if (!forms.TryGetValue(sp.ToString(), out fl) || ((int[])fl).Length < form) continue;
            int pers = ((int[])fl)[form - 1];
            object[] b = mons[sp] as object[], f = pers < mons.Count ? mons[pers] as object[] : null;
            if (b == null || f == null || ((int[])f[1]).Sum() - ((int[])b[1]).Sum() < 100) continue;   // not a Mega here
            megaName[(long)sp << 16 | (uint)form] = (string)m[2];
            if (m[3] == null) continue;
            int ab = Array.FindIndex(abilities, a => Norm(a) == Norm((string)m[3]));
            if (ab <= 0 || ab > 0x1FF) continue;
            int at = personal[2 * pers];
            if (personal[2 * pers + 1] - at < 0x3B) continue;
            bool high = rom[at + 0x39] == 'B' && rom[at + 0x3A] == '2';
            if (ab > 0xFF && !high) continue;
            byte[] p = new byte[0x3B];
            Array.Copy(rom, at, p, 0, p.Length);
            for (int k = 0; k < 3; k++)
            {
                p[0x18 + k] = (byte)(ab & 0xFF);
                if (high) p[0x35 + k] = (byte)((p[0x35 + k] & ~1) | (ab >> 8));
            }
            Put(rom, writes, at + 0x18, p.Skip(0x18).Take(3).ToArray());
            if (high) Put(rom, writes, at + 0x35, p.Skip(0x35).Take(3).ToArray());
            abilityFixes++;
        }

        // ---- the Pokémon that may appear: every species (1-649 and the hack's 710-1085) and, if allowed, their forms
        bool altForms = flag("allowWildAltFormes", true), noIrregular = flag("banIrregularAltFormes", false);
        List<Mon> all = new List<Mon>();
        Dictionary<long, Mon> byKey = new Dictionary<long, Mon>();
        Dictionary<int, int> megaCount = new Dictionary<int, int>();       // a second Mega of a species without a name: "Mega Venusaur 2"
        Func<int, int, int, Mon> make = (sp, form, pers) =>
        {
            object[] o = pers < mons.Count ? mons[pers] as object[] : null;
            if (o == null || string.IsNullOrEmpty(o[0] as string)) return null;
            object[] b = (object[])mons[sp];
            int n = sp < nat.Length && nat[sp] > 0 ? nat[sp] : sp;
            Mon x = new Mon { Sp = sp, Form = form, Pers = pers, Bst = ((int[])o[1]).Sum(), Types = ((int[])o[2]).Distinct().ToArray(), Nat = n, Legend = LegendaryNat(n) };
            int diff = x.Bst - ((int[])b[1]).Sum();
            string mn = null;
            x.Mega = form > 0 && (megaName.TryGetValue((long)sp << 16 | (uint)form, out mn) || (pers >= 1222 && diff == 100));
            int nth = 0;
            if (x.Mega) { megaCount.TryGetValue(sp, out nth); megaCount[sp] = ++nth; }
            // a form the dex names ("Venusaur (Gigantamax)") keeps that name
            x.Name = x.Mega ? (mn ?? (((string)o[0]).Contains("(") ? (string)o[0] : "Mega " + b[0] + (nth > 1 ? " " + nth : ""))) : (string)o[0];
            return x;
        };
        for (int sp = 1; sp <= Math.Min(count, mons.Count - 1); sp++)
        {
            if (sp > 649 && sp < 710) continue;                     // the original game's spare entries
            if (sp > 649 && (sp >= nat.Length || nat[sp] == 0)) continue;
            Mon b = make(sp, 0, sp);
            if (b == null) continue;
            all.Add(b); byKey[(long)sp << 16] = b;
            object fl;
            if (!forms.TryGetValue(sp.ToString(), out fl)) continue;
            int[] list = (int[])fl;
            object[] bo = (object[])mons[sp];
            for (int k = 0; k < list.Length; k++)
            {
                int form = k + 1;
                int[] no;
                if (NoWild.TryGetValue(sp, out no) && (no == null || no.Contains(form))) continue;
                Mon f = make(sp, form, list[k]);
                if (f == null) continue;
                object[] fo = (object[])mons[list[k]];
                bool looksOnly = ((int[])fo[1]).SequenceEqual((int[])bo[1]) && ((int[])fo[2]).SequenceEqual((int[])bo[2]) && ((string[])fo[3]).SequenceEqual((string[])bo[3]);
                byKey[(long)sp << 16 | (uint)form] = f;
                if (looksOnly) continue;
                all.Add(f);
            }
        }
        bool noLegends = flag("blockWildLegendaries", false);
        List<Mon> pool = all.Where(x => (x.Form == 0 || (altForms && !(x.Mega && noIrregular))) && !(noLegends && x.Legend)).ToList();
        if (pool.Count < 20) throw new InvalidDataException("too few Pokémon to pick from");

        // ---- the Pokémon themselves (bb2_pokemon.cs): before the wild / trainer Pokémon, whose moves and evolutions follow them
        Random prng = new Random((int)(seed ^ (seed >> 32)) ^ 0x2B2B2B);
        Dictionary<string, object> evosD = (Dictionary<string, object>)dex["evos"];
        string[] itemNames = (string[])dex["items"];
        List<object> moveList = (List<object>)dex["moves"];
        List<object[]> tmList = (List<object[]>)dex["tms"], tutorList = (List<object[]>)dex["tutors"];
        List<string> monParts = new List<string>();
        Action<string> part = s => { if (!string.IsNullOrEmpty(s)) monParts.Add(s); };
        part(Evolutions(rom, nds, str, flag, all, byKey, evosD, itemNames, prng, writes, log));
        if ((str("abilitiesMod") ?? "UNCHANGED") == "RANDOMIZE") part(Abilities(rom, nds, flag, mons, forms, abilities, all, byKey, evosD, prng, writes, log));
        HashSet<int> realMoves = RealMoves(mons, tmList, tutorList);
        part(Movesets(rom, nds, str, flag, mons, moveList, realMoves, all, prng, writes, log));
        int[] newTms;
        part(TmMoves(rom, str, flag, moveList, realMoves, tmList, prng, writes, log, out newTms));
        part(Compatibility(rom, nds, str, flag, mons, moveList, tmList, tutorList, newTms, all, evosD, prng, writes, log));
        part(Items(rom, nds, str, flag, itemNames, tmList, prng, writes, log));
        part(PersonalTweaks(rom, nds, str, flag, all, itemNames, prng, writes, log));
        part(FastText(rom, flag, writes));

        // ---- wild Pokémon
        string mode = str("wildPokemonMod") ?? "UNCHANGED", restrict = str("wildPokemonRestrictionMod") ?? "NONE";
        bool seasons = flag("useTimeBasedEncounters", false);
        int lvMod = flag("wildLevelsModified", false) ? Math.Max(-50, Math.Min(50, (int)Math.Round(double.Parse(str("wildLevelModifier") ?? "0", System.Globalization.CultureInfo.InvariantCulture)))) : 0;
        Random rng = new Random((int)(seed ^ (seed >> 32)));
        List<Mon> bag = new List<Mon>();                            // Catch 'em all: everyone once before anyone twice
        Dictionary<long, Mon> global = new Dictionary<long, Mon>();
        HashSet<Mon> globalUsed = new HashSet<Mon>();
        HashSet<Mon> none = new HashSet<Mon>();
        Func<Mon, int, HashSet<Mon>, Mon> pick = (old, type, used) =>      // used: taken already (area / global mapping: one to one)
        {
            IEnumerable<Mon> c = pool;
            if (type >= 0) c = c.Where(x => x.Types.Contains(type));
            if (used.Count > 0 && c.Any(x => !used.Contains(x))) c = c.Where(x => !used.Contains(x));
            if (restrict == "SIMILAR_STRENGTH" && old != null)
            {
                List<Mon> near = new List<Mon>();
                for (int pct = 10; near.Count < 3 && pct <= 100; pct += 5)
                    near = c.Where(x => Math.Abs(x.Bst - old.Bst) * 100 <= old.Bst * pct).ToList();
                if (near.Count > 0) c = near;
            }
            List<Mon> cl = c.ToList();
            if (cl.Count == 0) cl = pool;
            if (restrict == "CATCH_EM_ALL")
            {
                HashSet<Mon> cs = new HashSet<Mon>(cl);
                List<Mon> left = bag.Where(cs.Contains).ToList();
                if (left.Count == 0) { bag.AddRange(cl); left = cl; }
                Mon got = left[rng.Next(left.Count)];
                bag.Remove(got);
                return got;
            }
            return cl[rng.Next(cl.Count)];
        };
        if (restrict == "CATCH_EM_ALL") bag.AddRange(pool);
        int changed = 0;
        log.Append("--Wild Pokémon--\r\n");
        for (int file = 0; file < enc.Length / 2; file++)
        {
            int s0 = enc[2 * file], len = enc[2 * file + 1] - s0;
            if (len < 232 || len % 232 != 0) continue;
            int nSeasons = len / 232;
            for (int season = 0; season < nSeasons; season++)
            {
                int at = s0 + season * 232;
                byte[] t = new byte[232];
                bool wildChange = mode != "UNCHANGED" || lvMod != 0;
                if (season > 0 && !seasons && wildChange) Array.Copy(rom, s0, t, 0, 232);       // one set for the whole year: spring's
                else
                {
                    Array.Copy(rom, at, t, 0, 232);
                    if (mode != "UNCHANGED" || lvMod != 0)
                    {
                        int type = restrict == "TYPE_THEME_AREAS" ? rng.Next(18) : -1;
                        Dictionary<long, Mon> area = new Dictionary<long, Mon>();
                        for (int slot = 0; slot < 56; slot++)
                        {
                            int o = 8 + 4 * slot, v = t[o] | t[o + 1] << 8;
                            if ((v & 0x7FF) == 0) continue;
                            if (mode != "UNCHANGED")
                            {
                                long key = (long)(v & 0x7FF) << 16 | (uint)(v >> 11);
                                Mon old; byKey.TryGetValue(key, out old);
                                Mon now;
                                if (mode == "GLOBAL_MAPPING") { if (!global.TryGetValue(key, out now)) { global[key] = now = pick(old, type, globalUsed); globalUsed.Add(now); } }
                                else if (mode == "AREA_MAPPING") { if (!area.TryGetValue(key, out now)) { area[key] = now = pick(old, type, new HashSet<Mon>(area.Values)); } }
                                else now = pick(old, type, none);
                                int nv = now.Sp | now.Form << 11;
                                t[o] = (byte)nv; t[o + 1] = (byte)(nv >> 8);
                            }
                            if (lvMod != 0)
                                for (int k = 2; k < 4; k++) t[o + k] = (byte)Math.Max(1, Math.Min(100, (int)Math.Round(t[o + k] * (100 + lvMod) / 100.0)));
                        }
                    }
                }
                bool same = true;
                for (int i = 0; i < 232 && same; i++) same = rom[at + i] == t[i];
                if (!same) { writes[at] = t; changed++; }
                if (season == 0) Array.Copy(t, 0, rom, s0, 232);         // later seasons copy the new spring
                // spoiler
                if (season > 0 && !seasons) continue;
                int slotAt = 0;
                for (int set = 0; set < 7; set++)
                {
                    List<string> e = new List<string>();
                    for (int k = 0; k < SetSizes[set]; k++)
                    {
                        int o = 8 + 4 * (slotAt + k), v = t[o] | t[o + 1] << 8;
                        if ((v & 0x7FF) == 0) continue;
                        Mon m; byKey.TryGetValue((long)(v & 0x7FF) << 16 | (uint)(v >> 11), out m);
                        string nm = m != null ? m.Name : "#" + (v & 0x7FF) + (v >> 11 > 0 ? "-" + (v >> 11) : "");
                        e.Add(nm + " Lv" + t[o + 2] + (t[o + 3] != t[o + 2] ? "-" + t[o + 3] : ""));
                    }
                    slotAt += SetSizes[set];
                    if (e.Count == 0) continue;
                    log.Append("Wild table ").Append(file).Append(nSeasons > 1 && seasons ? " (" + Seasons[season] + ")" : "").Append(", ")
                       .Append(SetNames[set]).Append(": ").Append(string.Join(", ", e)).Append("\r\n");
                }
            }
        }
        int[] starters = { 495, 498, 501 };
        string specials = Specials(rom, nds, upr, str, flag, all, byKey, (Dictionary<string, object>)dex["evos"], rng, writes, log, starters);
        string trainers = Trainers(rom, nds, str, flag, all, byKey, mons, moveList, tmList, (Dictionary<string, object>)dex["evos"], starters, rng, writes, log);
        string trades = Trades(rom, nds, str, flag, all, byKey, itemNames, rng, writes, log);
        if (!string.IsNullOrEmpty(trades)) monParts.Add(trades);
        if (abilityFixes > 0) log.Append("\r\n--Mega abilities--\r\n").Append(abilityFixes).Append(" Mega forms got their Mega ability.\r\n");

        // ---- write: only the changed bytes, into the file in place (same sizes, nothing moves)
        using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
            foreach (KeyValuePair<int, byte[]> w in writes.OrderBy(x => x.Key))
            {
                f.Seek(w.Key, SeekOrigin.Begin);
                f.Write(w.Value, 0, w.Value.Length);
            }
        File.WriteAllText(logPath, log.ToString(), new UTF8Encoding(false));
        return "Boundless Black 2: " + (mode == "UNCHANGED" ? "wild Pokémon unchanged" : "wild Pokémon " + mode.ToLowerInvariant().Replace('_', ' ')) +
               ", " + changed + " tables changed, pool " + pool.Count + (abilityFixes > 0 ? ", " + abilityFixes + " Mega abilities" : "") + "; " + specials + "; " + trainers +
               (monParts.Count > 0 ? "; " + string.Join("; ", monParts) : "");
    }

    // ---- starters, legendaries, other fixed battles, gifts and eggs: they sit in the event scripts (a/0/5/6) of v1.0.9.
    // file, offset of the command, command, original species, kind, group (a choice: its Pokémon stay different from each other)
    //   0174 wild battle (species, level, flag)   0297 wild battle (species, level, form, flag)   010C/010E gift (var, species, form, level)
    //   010F egg (var, species, 0)   02EA gift (var, species, level)   0028 set var (var, species)   0057 name into a text buffer (n, species)
    const string Table =
        "32,711,0174,480,legendary,;32,1067,0174,648,legendary,;54,217,010F,440,egg,;192,3982,0297,570,static,;208,1450,02EA,570,gift,;" +
        "304,1500,0174,381,legendary,;304,1531,0174,380,legendary,;306,88,0174,518,static,;308,591,0174,1032,legendary,;310,1797,0174,1047,legendary,;" +
        "312,187,0174,251,legendary,;316,525,0174,1015,legendary,;356,83,0174,1012,legendary,;364,48,0174,637,static,;364,62,0174,637,static,;" +
        "384,1461,010C,25,gift,pika384;384,1582,010C,25,gift,pika384;384,1703,010C,25,gift,pika384;384,1824,010C,25,gift,pika384;" +
        "384,1945,010C,25,gift,pika384;384,2066,010C,25,gift,pika384;384,2187,010C,25,gift,pika384;384,2308,010C,25,gift,pika384;" +
        "390,883,0174,145,legendary,;394,111,0174,1070,legendary,;396,843,0174,641,legendary,;406,161,0174,972,legendary,;416,125,0174,1071,legendary,;" +
        "426,958,0174,644,legendary,;426,989,0174,643,legendary,;426,1835,0174,643,legendary,;464,400,0174,144,legendary,;464,1135,010C,1041,gift,;" +
        "474,893,0174,494,legendary,;478,1155,0174,649,legendary,;480,268,0174,593,static,;480,348,0174,593,static,;494,1607,0174,966,legendary,;" +
        "496,883,0174,382,legendary,;498,1392,0174,22,static,;510,3569,0174,1048,legendary,;526,634,010C,129,gift,;526,1313,0174,488,legendary,;" +
        "650,91,0174,150,legendary,;652,1535,0174,630,static,;664,949,010E,585,gift,;664,994,010E,585,gift,;664,1039,010E,585,gift,;" +
        "664,1084,010E,585,gift,;670,317,0174,1004,legendary,;676,1181,0174,959,legendary,;684,473,0174,481,legendary,;684,751,0174,385,legendary,;" +
        "690,695,0174,642,legendary,;692,489,0174,1014,legendary,;730,413,0174,640,legendary,;730,445,0174,640,legendary,;740,306,0174,638,legendary,;" +
        "740,338,0174,638,legendary,;748,179,0174,1030,legendary,;752,1615,0174,645,legendary,;752,1839,0174,969,legendary,;770,741,0174,961,legendary,;" +
        "792,1789,010C,1052,gift,;880,2851,010E,443,gift,gibledratini;880,2882,010E,147,gift,gibledratini;880,3439,010C,1069,gift,;880,3988,010C,1069,gift,;" +
        "916,745,0174,1016,legendary,;922,328,0174,146,legendary,;922,736,0174,143,static,;930,2617,010F,490,egg,;948,1167,0174,639,legendary,;" +
        "948,1199,0174,639,legendary,;950,285,0174,482,legendary,;988,894,010E,133,gift,;1008,139,0174,1065,legendary,;1014,261,0174,383,legendary,;" +
        "1018,166,0174,486,legendary,;1026,850,0174,491,legendary,;1030,683,0174,558,static,;1032,880,0174,484,legendary,;1064,816,0174,483,legendary,;" +
        "1068,535,0174,485,legendary,;1080,535,0174,485,legendary,;1102,1459,0174,628,static,;1122,2019,0174,1013,legendary,;1136,202,010C,25,gift,;" +
        "1168,77,0297,612,static,;1176,207,0174,1051,legendary,;1186,139,0174,967,legendary,;1208,3561,0297,646,legendary,;1208,3604,0297,646,legendary,;" +
        "1208,4000,0174,646,legendary,;1222,323,0174,377,legendary,;1224,323,0174,378,legendary,;1226,323,0174,379,legendary,;1228,2331,0174,647,legendary,;" +
        "1228,2543,0174,1003,legendary,;1242,196,02EA,751,gift,;1284,3784,010C,25,gift,;1289,224,0174,492,legendary,;1297,164,0174,1078,legendary,;" +
        "1305,128,0174,1084,legendary,;1307,78,0297,248,static,;1311,210,0174,1039,legendary,;1313,210,0174,1038,legendary,;1315,210,0174,974,legendary,;" +
        "1317,210,0174,1017,legendary,;1319,1214,0297,487,legendary,;1323,83,0174,971,legendary,;1327,425,0174,965,legendary,;1329,228,0174,151,legendary,;" +
        "1351,513,0174,243,legendary,;1355,1359,0174,244,legendary,;1363,3359,0174,1083,legendary,;1367,238,0174,185,static,;1371,4219,010C,717,gift,;" +
        "1375,545,0174,1063,legendary,;1383,1259,0297,1008,legendary,;1389,293,0174,130,static,;1389,925,0174,960,legendary,;1389,1318,0174,1062,legendary,;" +
        "1393,1112,0174,1082,legendary,;1441,1188,0174,1064,legendary,;1469,549,0174,1021,legendary,;1513,154,0174,131,static,;1523,7208,0174,1000,legendary,;" +
        "1523,7812,0297,968,legendary,;1531,212,0174,1085,legendary,;1541,700,0174,1029,legendary,;1551,190,010C,133,gift,;1601,3864,0174,110,static,;" +
        "1601,3954,0174,101,static,;1601,4044,0174,76,static,;1601,4134,0174,101,static,;1601,4224,0174,76,static,;1601,4314,0174,101,static,;" +
        "1601,4404,0174,101,static,;1601,4494,0174,110,static,;1601,4584,0174,110,static,;1601,4674,0174,76,static,;1601,4764,0174,76,static,;" +
        "1601,4854,0174,110,static,;1601,4944,0174,101,static,;1601,5034,0174,101,static,;1601,5124,0174,110,static,;1601,5214,0174,76,static,;" +
        "1603,785,0174,101,static,;1603,908,0174,101,static,;1603,1031,0174,101,static,;1619,644,0174,245,legendary,;1639,416,0174,1080,legendary,;" +
        "1647,617,0297,1008,legendary,;1649,1680,010C,147,gift,;1715,2519,0174,250,legendary,;1723,263,0174,1006,legendary,;1725,891,0297,145,legendary,;" +
        "1727,486,0297,146,legendary,;1731,360,010C,236,gift,;1737,384,0297,1081,legendary,;1765,230,0297,144,legendary,;1771,159,0297,493,legendary,;" +
        "1771,1148,0297,493,legendary,;1773,97,0174,1007,legendary,;1775,256,0297,386,legendary,;1779,72,0297,384,legendary,;1789,64,0174,249,legendary,;" +
        "854,1427,0028,495,starter,starter;854,1480,0028,498,starter,starter;854,1514,0028,501,starter,starter;1253,1500,0028,408,gift,fossil;" +
        "1253,1531,0028,410,gift,fossil;1253,1562,0028,138,gift,fossil;1253,1593,0028,140,gift,fossil;1253,1624,0028,142,gift,fossil;1253,1655,0028,347,gift,fossil;" +
        "1253,1686,0028,345,gift,fossil;1253,1717,0028,564,gift,fossil;1253,1748,0028,566,gift,fossil;464,527,0028,1002,legendary,sunmoon;" +
        "464,556,0028,1001,legendary,sunmoon;478,2760,0028,1001,legendary,sunmoon;478,2779,0028,1002,legendary,sunmoon;1717,687,0028,251,gift,list1717;" +
        "1717,706,0028,265,gift,list1717;1717,725,0028,276,gift,list1717;1717,744,0028,277,gift,list1717;1717,769,0028,275,gift,list1717;" +
        "1717,788,0028,540,gift,list1717;1717,807,0028,538,gift,list1717;1717,832,0028,220,gift,list1717;1717,851,0028,297,gift,list1717;" +
        "1717,870,0028,287,gift,list1717;1717,889,0028,270,gift,list1717;1717,1208,0028,63,gift,list1717;1717,1233,0028,23,gift,list1717;" +
        "1717,1258,0028,147,gift,list1717;1717,1283,0028,633,gift,list1717;1717,1308,0028,942,gift,list1717;1717,1327,0028,1027,gift,list1717;" +
        "1487,408,0028,179,egg,egg1487;1487,462,0028,194,egg,egg1487;1487,516,0028,218,egg,egg1487;854,1433,0057,495,starter,starter;" +
        "854,1438,0057,495,starter,starter;854,1486,0057,498,starter,starter;854,1491,0057,498,starter,starter;854,1520,0057,501,starter,starter;" +
        "854,1525,0057,501,starter,starter;854,2035,0057,495,starter,starter;854,2065,0057,498,starter,starter;854,2076,0057,501,starter,starter;" +
        "854,2902,0057,498,starter,starter;854,2932,0057,501,starter,starter;854,2962,0057,495,starter,starter;854,3797,0057,495,starter,starter;" +
        "854,3827,0057,498,starter,starter;854,3838,0057,501,starter,starter;854,4244,0057,495,starter,starter;854,4274,0057,498,starter,starter;" +
        "854,4285,0057,501,starter,starter";

    class Spot { public int File, At, Op, Sp, Form, Level; public string Kind, Group, Key; }

    static string Specials(byte[] rom, Nds nds, Dictionary<string, object> upr, Func<string, string> str, Func<string, bool, bool> flag,
                           List<Mon> all, Dictionary<long, Mon> byKey, Dictionary<string, object> evos, Random rng, Dictionary<int, byte[]> writes, StringBuilder log,
                           int[] starters)
    {
        string starterMode = str("startersMod") ?? "UNCHANGED", staticMode = str("staticPokemonMod") ?? "UNCHANGED";
        if (starterMode == "UNCHANGED" && staticMode == "UNCHANGED") return "starters and specials unchanged";
        int[] scripts = nds.NarcMembers("a/0/5/6");
        Func<int, int> u16 = o => rom[o] | rom[o + 1] << 8;
        List<Spot> spots = new List<Spot>();
        foreach (string row in Table.Split(';'))
        {
            string[] c = row.Split(',');
            int file = int.Parse(c[0]), off = int.Parse(c[1]), op = Convert.ToInt32(c[2], 16), sp = int.Parse(c[3]);
            if (2 * file + 1 >= scripts.Length) return "specials not changed: not Boundless Black 2 v1.0.9";
            int at = scripts[2 * file] + off;
            int spAt = op == 0x0174 || op == 0x0297 ? at + 2 : op == 0x0057 ? at + 3 : at + 4;
            bool opOk = op == 0x0057 ? rom[at] == 0x57 && rom[at + 1] == 0 : u16(at) == op;
            if (!opOk || u16(spAt) != sp) return "specials not changed: not Boundless Black 2 v1.0.9 (" + file + "@" + off + ")";
            Spot s = new Spot { File = file, At = at, Op = op, Sp = sp, Kind = c[4], Group = c[5] };
            s.Form = op == 0x0297 ? u16(at + 6) : op == 0x010C || op == 0x010E ? u16(at + 6) : 0;
            s.Level = op == 0x0174 || op == 0x0297 ? u16(at + 4) : op == 0x010C || op == 0x010E ? u16(at + 8) : op == 0x02EA ? u16(at + 6) : 0;
            // the same Pokémon: a legendary everywhere (same form), the rest within its script; a choice by its group
            s.Key = s.Group != "" ? s.Group + "/" + sp : s.Kind == "legendary" ? "L/" + sp + "/" + (op == 0x0297 ? s.Form : 0) : file + "/" + sp;
            spots.Add(s);
        }

        bool forms = flag("allowStaticAltFormes", false), noIrregular = flag("banIrregularAltFormes", false), no600 = flag("limit600", false);
        // starter forms: the gift script gets a form per choice (StarterFormScript); not with "two evolutions" (evolutions are by species)
        bool starterForms = flag("allowStarterAltFormes", false) && starterMode != "RANDOM_WITH_TWO_EVOLUTIONS" && StarterFormScript(rom, nds, null, null) == null;
        int lvMod = flag("staticLevelModified", false) ? Math.Max(-50, Math.Min(50, (int)Math.Round(double.Parse(str("staticLevelModifier") ?? "0", System.Globalization.CultureInfo.InvariantCulture)))) : 0;
        HashSet<int> hasPre = new HashSet<int>();
        foreach (KeyValuePair<string, object> e in evos) foreach (int[] x in (List<int[]>)e.Value) hasPre.Add(x[2]);
        Func<int, bool> twoEvos = sp =>
        {
            object a; if (hasPre.Contains(sp) || !evos.TryGetValue(sp.ToString(), out a)) return false;
            return ((List<int[]>)a).Any(x => evos.ContainsKey(x[2].ToString()));
        };
        HashSet<int> usedSp = new HashSet<int>();                    // starters, gifts and eggs stay different from each other
        Dictionary<string, Mon> picks = new Dictionary<string, Mon>();
        Dictionary<string, HashSet<Mon>> groupUsed = new Dictionary<string, HashSet<Mon>>();
        foreach (Spot s in spots)
        {
            if (picks.ContainsKey(s.Key)) continue;
            bool starter = s.Kind == "starter";
            if (starter ? starterMode == "UNCHANGED" : staticMode == "UNCHANGED") continue;
            Mon old; byKey.TryGetValue((long)s.Sp << 16 | (uint)(s.Op == 0x0297 || s.Op == 0x010C || s.Op == 0x010E ? s.Form : 0), out old);
            if (old == null) byKey.TryGetValue((long)s.Sp << 16, out old);
            bool formOk = starter ? starterForms : forms && (s.Op == 0x0297 || s.Op == 0x010C || s.Op == 0x010E) && s.Group == "";
            IEnumerable<Mon> c = all.Where(x => x.Sp != s.Sp && (x.Form == 0 || (formOk && !(x.Mega && noIrregular))));
            if (starter)
                c = starterMode == "RANDOM_WITH_TWO_EVOLUTIONS" ? c.Where(x => x.Form == 0 && twoEvos(x.Sp)) : c.Where(x => !x.Legend);
            else if (staticMode == "RANDOM_MATCHING") c = c.Where(x => x.Legend == (s.Kind == "legendary"));
            if (no600 && !(staticMode == "RANDOM_MATCHING" && s.Kind == "legendary")) c = c.Where(x => x.Bst < 600);
            if (s.Kind != "legendary") c = c.Where(x => !usedSp.Contains(x.Sp));
            HashSet<Mon> gu;
            if (s.Group != "" && groupUsed.TryGetValue(s.Group, out gu)) c = c.Where(x => !gu.Contains(x) && !gu.Any(y => y.Sp == x.Sp));
            List<Mon> cl = c.ToList();
            if (!starter && staticMode == "SIMILAR_STRENGTH" && old != null)
            {
                List<Mon> near = new List<Mon>();
                for (int pct = 10; near.Count < 3 && pct <= 100; pct += 5) near = cl.Where(x => Math.Abs(x.Bst - old.Bst) * 100 <= old.Bst * pct).ToList();
                if (near.Count > 0) cl = near;
            }
            if (cl.Count == 0) continue;
            Mon got = cl[rng.Next(cl.Count)];
            picks[s.Key] = got;
            if (s.Kind != "legendary") usedSp.Add(got.Sp);
            if (s.Group != "") { if (!groupUsed.TryGetValue(s.Group, out gu)) groupUsed[s.Group] = gu = new HashSet<Mon>(); gu.Add(got); }
        }

        // write
        Action<int, int> put = (o, v) => { writes[o] = new[] { (byte)(v & 0xFF), (byte)(v >> 8) }; rom[o] = (byte)v; rom[o + 1] = (byte)(v >> 8); };
        Func<int, int> lv = l => l <= 0 || l > 100 || lvMod == 0 ? l : Math.Max(1, Math.Min(100, (int)Math.Round(l * (100 + lvMod) / 100.0)));
        foreach (Spot s in spots)
        {
            Mon m;
            if (!picks.TryGetValue(s.Key, out m)) continue;
            switch (s.Op)
            {
                case 0x0174: put(s.At + 2, m.Sp); put(s.At + 4, lv(s.Level)); break;
                case 0x0297: put(s.At + 2, m.Sp); put(s.At + 4, lv(s.Level)); put(s.At + 6, m.Form); break;
                case 0x010C: case 0x010E: put(s.At + 4, m.Sp); put(s.At + 6, m.Form); put(s.At + 8, lv(s.Level)); break;
                case 0x02EA: put(s.At + 4, m.Sp); put(s.At + 6, lv(s.Level)); break;
                case 0x010F: put(s.At + 4, m.Sp); break;
                case 0x0028: put(s.At + 4, m.Sp); break;
                case 0x0057: put(s.At + 3, m.Sp); break;
            }
        }

        // the starter selection screen: its Snivy / Tepig / Oshawott table is in overlay 316, which is compressed (the table split up) –
        // stored uncompressed instead (12 KB, after the used part of the ROM), with the new starters' pictures and colours
        string screen = "";
        Mon[] st = new[] { 495, 498, 501 }.Select(x => { Mon m; picks.TryGetValue("starter/" + x, out m); return m; }).ToArray();
        for (int i = 0; i < 3; i++) if (st[i] != null) starters[i] = st[i].Sp;                 // for the rivals (Trainers)
        string formSaid = "";
        if (st.Any(x => x != null && x.Form != 0))
        {
            string err = StarterFormScript(rom, nds, st.Select(x => x != null ? x.Form : 0).ToArray(), writes);
            formSaid = err == null ? "The starters' forms are given as shown." : "Starters' forms not given (" + err + ") – you get their usual form.";
        }
        if (st.All(x => x != null))
        {
            screen = StarterScreen(rom, nds, st.Select(x => x.Sp).ToArray(), st.Select(x => x.Form).ToArray(), writes);
            if (screen.StartsWith("Starter screen")) StarterTypes(rom, nds, st.Select(x => x.Types[0]).ToArray(), writes);
        }

        // battle music: a Pokémon that replaces a legendary / special static gets its battle theme (StaticMusic)
        string music = null;
        if (flag("correctStaticMusic", false))
        {
            List<int[]> swaps = new List<int[]>();
            HashSet<string> seen = new HashSet<string>();
            foreach (Spot s in spots)
            {
                Mon m;
                if ((s.Kind == "legendary" || s.Kind == "static") && picks.TryGetValue(s.Key, out m) && seen.Add(s.Key))
                    swaps.Add(new[] { s.Sp, s.Op == 0x0297 ? s.Form : 0, m.Sp });
            }
            music = StaticMusic(rom, nds, swaps, writes);
        }

        log.Append("\r\n--Starters, legendaries, statics, gifts & eggs--\r\n");
        if (screen != "") log.Append(screen).Append("\r\n");
        if (formSaid != "") log.Append(formSaid).Append("\r\n");
        if (music != null) log.Append(music).Append("\r\n");
        foreach (IGrouping<string, Spot> g in spots.GroupBy(x => x.Key))
        {
            Spot s = g.First();
            Mon m, old;
            if (!picks.TryGetValue(s.Key, out m)) continue;
            if (!byKey.TryGetValue((long)s.Sp << 16 | (uint)(s.Op == 0x0297 ? s.Form : 0), out old)) byKey.TryGetValue((long)s.Sp << 16, out old);
            string lvs = string.Join("/", g.Where(x => x.Level > 0 && x.Level <= 100).Select(x => lv(x.Level)).Distinct());
            log.Append(s.Kind.PadRight(10)).Append(" ").Append(((old != null ? old.Name : "#" + s.Sp) + (lvs != "" ? " Lv" + lvs : "")).PadRight(28))
               .Append(" -> ").Append(m.Name).Append("  (script ").Append(string.Join(", ", g.Select(x => x.File).Distinct())).Append(")\r\n");
            if (s.Kind == "starter") log.Append("Set starter ").Append(new[] { 495, 498, 501 }.ToList().IndexOf(s.Sp) + 1).Append(" to ").Append(m.Name).Append("\r\n");
        }
        return picks.Count + " starters/specials randomized" + (screen.StartsWith("Starter screen") ? ", starter screen updated" : "") +
               (music != null ? ", " + music.ToLowerInvariant().TrimEnd('.') : "");
    }

    // ---- trainers: a/0/9/1 (20 bytes each: [0] 1 = own moves, 2 = held items; [1] class; [3] how many Pokémon) and a/0/9/2 (their
    // Pokémon: strength, gender/ability, level u16, species u16, form u16, then item u16 if [0] & 2, then 4 moves u16 if [0] & 1),
    // the same layout as Black 2, species up to 1085 and forms (e.g. Elesa's Alolan Raichu) included. Names: text a/0/0/2 #382,
    // classes #383. Every team keeps its size, so it's rewritten in place.
    // Rivals: a trainer that comes in a few versions (one for each starter the player can take, like Hugh and Bianca) has a
    // Snivy / Tepig / Oshawott-line Pokémon: it becomes the randomized starter of that line, at the same evolution stage.
    // Bosses' Mega Stone holders: "Swap Mega-evolvables" on = another Pokémon that can Mega Evolve, with its stone; off = it stays.
    static readonly string[] BossClasses = { "Leader", "Elite Four", "Champion", "Subway Boss" };

    static string Trainers(byte[] rom, Nds nds, Func<string, string> str, Func<string, bool, bool> flag, List<Mon> all, Dictionary<long, Mon> byKey,
                           List<object> mons, List<object> moveList, List<object[]> tmList, Dictionary<string, object> evos, int[] starters, Random rng,
                           Dictionary<int, byte[]> writes, StringBuilder log)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        string mode = str("trainersMod") ?? "UNCHANGED";
        int lvMod = flag("trainersLevelModified", false) ? Math.Max(-50, Math.Min(50, (int)Math.Round(double.Parse(str("trainersLevelModifier") ?? "0", inv)))) : 0;
        Func<string, int> extra = k => { double v; return double.TryParse(str(k) ?? "0", System.Globalization.NumberStyles.Float, inv, out v) ? Math.Max(0, Math.Min(5, (int)Math.Round(v))) : 0; };
        int addBoss = extra("additionalBossTrainerPokemon"), addImp = extra("additionalImportantTrainerPokemon"), addReg = extra("additionalRegularTrainerPokemon");
        bool heldBoss = flag("randomizeHeldItemsForBossTrainerPokemon", false), heldImp = flag("randomizeHeldItemsForImportantTrainerPokemon", false),
             heldReg = flag("randomizeHeldItemsForRegularTrainerPokemon", false);
        bool consumable = flag("consumableItemsOnlyForTrainerPokemon", false), sensible = flag("sensibleItemsOnlyForTrainerPokemon", false),
             topOnly = flag("highestLevelOnlyGetsItemsForTrainerPokemon", false), better = flag("betterTrainerMovesets", false);
        bool doubleAll = flag("doubleBattleMode", false);
        if (mode == "UNCHANGED" && lvMod == 0 && addBoss + addImp + addReg == 0 && !heldBoss && !heldImp && !heldReg && !better && !doubleAll) return "trainers unchanged";
        int[] data = nds.NarcMembers("a/0/9/1"), team = nds.NarcMembers("a/0/9/2"), text = nds.NarcMembers("a/0/0/2");
        if (team.Length < data.Length || data.Length < 800 || text.Length < 2 * 384) return "trainers not changed (no trainer data)";
        Func<int[], int, byte[]> member = (m, i) => { byte[] b = new byte[m[2 * i + 1] - m[2 * i]]; Array.Copy(rom, m[2 * i], b, 0, b.Length); return b; };
        string[] names = DexReader.DecodeText5(member(text, 382)), classes = DexReader.DecodeText5(member(text, 383));
        string[] items = DexReader.DecodeText5(member(text, 64));
        int count = data.Length / 2;
        // Mega Stones: the hack's bosses hold one for their Mega (Elesa's Eelektross: Eelektrossite). Matched by name: the first 5
        // letters of the species, "ite" at the end (+ X / Y): Charizardite X, Scraftinite, Starminite, Scolipite …
        Dictionary<int, Mon> stoneMega = new Dictionary<int, Mon>();
        foreach (Mon m in all.Where(x => x.Mega))
        {
            Mon b; if (!byKey.TryGetValue((long)m.Sp << 16, out b)) continue;
            string bn = Norm(b.Name), xy = m.Name.EndsWith(" X") ? "x" : m.Name.EndsWith(" Y") ? "y" : "";
            if (bn.Length < 4) continue;
            for (int it = 1; it < items.Length; it++)
            {
                string inn = Norm(items[it]);
                if (inn.StartsWith(bn.Substring(0, Math.Min(5, bn.Length))) && inn.EndsWith("ite" + xy) && !(xy == "" && (inn.EndsWith("itex") || inn.EndsWith("itey"))) && !stoneMega.ContainsKey(it))
                { stoneMega[it] = m; break; }
            }
        }
        bool swapMegas = flag("swapTrainerMegaEvos", false);
        Func<int, string> nameOf = i => i < names.Length ? names[i] : "";
        Func<int, string> classOf = c => c < classes.Length ? classes[c] : "";

        // evolutions: stage (0 = first) and the next ones
        Dictionary<int, int> pre = new Dictionary<int, int>();
        foreach (KeyValuePair<string, object> e in evos)
            foreach (int[] x in (List<int[]>)e.Value) if (x[2] > 0 && !pre.ContainsKey(x[2])) pre[x[2]] = int.Parse(e.Key);
        Func<int, int> root = sp => { for (int g = 0; g < 4 && pre.ContainsKey(sp); g++) sp = pre[sp]; return sp; };
        Func<int, int> stage = sp => { int s = 0; for (; s < 4 && pre.ContainsKey(sp); s++) sp = pre[sp]; return s; };
        Func<int, List<int>> next = sp =>
        {
            object a;
            return evos.TryGetValue(sp.ToString(), out a) ? ((List<int[]>)a).Select(x => x[2]).Where(t => byKey.ContainsKey((long)t << 16)).Distinct().ToList() : new List<int>();
        };
        Func<Mon, int, Mon> evolveTo = (m, st) =>
        {
            if (m.Form != 0) return m;
            int sp = m.Sp;
            for (int s = stage(sp); s < st; s++) { List<int> nx = next(sp); if (nx.Count == 0) break; sp = nx[rng.Next(nx.Count)]; }
            return byKey[(long)sp << 16];
        };

        bool forms = flag("allowTrainerAlternateFormes", true), noLegend = flag("trainersBlockLegendaries", false), similar = flag("trainersUsePokemonOfSimilarStrength", false);
        bool keepTypes = flag("trainersMatchTypingDistribution", false), noWonderGuard = flag("trainersBlockEarlyWonderGuard", true), rival = flag("rivalCarriesStarterThroughout", true);
        bool fully = flag("trainersForceFullyEvolved", false);
        int fullLv = (int)Math.Round(double.Parse(str("trainersForceFullyEvolvedLevel") ?? "45", inv));
        // Megas and Gigantamax forms (+100 forms) only with their own setting: then they're Mega from the start of the battle, no stone
        bool megaForms = flag("trainersMegaForms", false);
        List<Mon> pool = all.Where(x => (x.Form == 0 || (x.Mega ? megaForms : forms)) && !(noLegend && x.Legend)).ToList();
        Func<Mon, object[]> data5 = m => m.Pers < mons.Count ? mons[m.Pers] as object[] : null;
        Func<Mon, bool> wonderGuard = m => { object[] o = data5(m); return o != null && ((string[])o[3]).Contains("Wonder Guard"); };
        // the last 4 moves it learns by this level (a form without its own list: the base form's)
        Func<Mon, int, int[]> movesAt = (m, l) =>
        {
            object[] o = data5(m);
            int[] ls = o != null ? (int[])o[4] : new int[0];
            if (ls.Length == 0 && m.Form != 0) { object[] b = m.Sp < mons.Count ? mons[m.Sp] as object[] : null; if (b != null) ls = (int[])b[4]; }
            List<int> mv = new List<int>();
            for (int j = 0; j + 1 < ls.Length; j += 2) if (ls[j] <= l && ls[j + 1] > 0) { mv.Remove(ls[j + 1]); mv.Add(ls[j + 1]); }
            return mv.Skip(Math.Max(0, mv.Count - 4)).ToArray();
        };

        // ---- smarter movesets ("Better movesets"): from what it learns by this level and its TMs (only up to a power that fits the
        // level, so early trainers don't get Hyper Beam), the strongest move of its own type first, then other types, one helpful
        // status move, then the next strongest
        int[] personal = nds.NarcMembers("a/0/1/6");
        Func<int, object[]> mv5 = mv => mv > 0 && mv < moveList.Count ? moveList[mv] as object[] : null;
        Func<int, int> mType = mv => { object[] o = mv5(mv); return o != null ? Convert.ToInt32(o[1]) : -1; };
        Func<int, int> mCat = mv => { object[] o = mv5(mv); return o != null ? Convert.ToInt32(o[2]) : 0; };
        Func<int, int> mPow = mv => { object[] o = mv5(mv); return o != null ? Convert.ToInt32(o[3]) : 0; };
        Func<int, string> mName = mv => { object[] o = mv5(mv); return o != null ? Norm((string)o[0]) : ""; };
        HashSet<string> noMove = new HashSet<string> { "explosion", "selfdestruct", "memento", "finalgambit", "healingwish", "lunardance", "dreameater",
            "focuspunch", "lastresort", "belch", "synchronoise", "snore", "naturalgift", "fling", "spitup", "skydrop", "struggle", "mistyexplosion",
            "return", "frustration", "hiddenpower" };
        HashSet<string> slowMove = new HashSet<string> { "hyperbeam", "gigaimpact", "blastburn", "frenzyplant", "hydrocannon", "roaroftime", "rockwrecker",
            "prismaticlaser", "eternabeam", "solarbeam", "solarblade", "skyattack", "razorwind", "skullbash", "futuresight", "doomdesire", "meteorbeam", "geomancy" };
        string[] setupPhys = { "swordsdance", "dragondance", "bulkup", "shiftgear", "coil", "honeclaws", "bellydrum" };
        string[] setupSpec = { "nastyplot", "calmmind", "quiverdance", "tailglow", "geomancy" };
        HashSet<string> goodStatus = new HashSet<string> { "shellsmash", "toxic", "willowisp", "thunderwave", "glare", "spore", "sleeppowder", "hypnosis", "yawn",
            "recover", "roost", "softboiled", "slackoff", "synthesis", "moonlight", "morningsun", "milkdrink", "wish", "protect", "detect", "stealthrock",
            "spikes", "toxicspikes", "leechseed", "substitute", "reflect", "lightscreen", "tailwind", "agility", "rockpolish", "irondefense", "cosmicpower",
            "amnesia", "encore", "taunt", "strengthsap", "shoreup", "darkvoid", "stickyweb" };
        Func<Mon, int[]> statsOf = m => { object[] o = data5(m); return o != null ? (int[])o[1] : new int[6]; };
        Func<Mon, int, int[]> bestMoves = (m, l) =>
        {
            object[] o = data5(m);
            int[] ls = o != null ? (int[])o[4] : new int[0];
            if (ls.Length == 0 && m.Form != 0) { object[] b = m.Sp < mons.Count ? mons[m.Sp] as object[] : null; if (b != null) ls = (int[])b[4]; }
            HashSet<int> cand = new HashSet<int>();
            // moves it learns on the way (level 2+) are fine; its level-1 moves (an evolution's, like Talonflame's Flare Blitz)
            // and TMs only up to a power that fits the level
            Func<int, bool> fits = mv => mCat(mv) == 0 || mPow(mv) <= 40 + 2 * l;
            for (int j = 0; j + 1 < ls.Length; j += 2) if (ls[j] <= l && ls[j + 1] > 0 && (ls[j] > 1 || fits(ls[j + 1]))) cand.Add(ls[j + 1]);
            int pa = m.Pers < personal.Length / 2 ? personal[2 * m.Pers] : -1;
            if (pa > 0 && personal[2 * m.Pers + 1] - pa >= 0x38)
                for (int k = 0; k < tmList.Count && k < 95; k++)                     // TMs only, not the HMs (Surf, Fly…)
                {
                    int bit = 0x28 * 8 + (k < 92 ? k : k + 6), tm = Convert.ToInt32(tmList[k][1]);
                    if ((rom[pa + bit / 8] >> (bit % 8) & 1) == 1 && tm > 0 && fits(tm)) cand.Add(tm);
                }
            cand.RemoveWhere(x => mv5(x) == null || noMove.Contains(mName(x)));
            int[] st = statsOf(m);
            int atk = Math.Max(1, st[1]), spa = Math.Max(1, st[3]);
            Func<int, double> score = mv =>
            {
                object[] x = mv5(mv);
                int cat = mCat(mv), pw = mPow(mv), acc = Convert.ToInt32(x[4]);
                if (cat == 0) return -1;
                if (pw <= 1) pw = Math.Min(80, Math.Max(40, l));                    // level-based damage (Seismic Toss) or varying power
                double s = pw * (acc <= 0 || acc > 100 ? 100 : acc) / 100.0;
                if (m.Types.Contains(mType(mv))) s *= 1.5;
                s *= Math.Min(1.3, Math.Max(0.6, cat == 1 ? atk / (double)spa : spa / (double)atk));
                if (slowMove.Contains(mName(mv))) s *= 0.55;
                return s;
            };
            List<int> dmg = cand.Where(x => score(x) > 0).OrderByDescending(score).ThenBy(x => x).ToList();
            List<int> got = new List<int>();
            foreach (int x in dmg) { if (got.Count >= 3) break; if (!got.Any(y => mType(y) == mType(x))) got.Add(x); }
            string[] setup = atk >= spa ? setupPhys : setupSpec;
            List<int> stat = cand.Where(x => mCat(x) == 0 && (setup.Contains(mName(x)) || goodStatus.Contains(mName(x)))).OrderBy(x => x).ToList();
            List<int> setups = stat.Where(x => setup.Contains(mName(x))).ToList();
            if (got.Count > 0 && (setups.Count > 0 || stat.Count > 0)) got.Add(setups.Count > 0 ? setups[rng.Next(setups.Count)] : stat[rng.Next(stat.Count)]);
            foreach (int x in dmg.Concat(cand.OrderBy(x => x))) { if (got.Count >= 4) break; if (!got.Contains(x)) got.Add(x); }
            return got.Count > 0 ? got.Take(4).ToArray() : movesAt(m, l);
        };

        // ---- held items: from the game's own item data (a/0/2/4: byte 2 = what it does when held, u16 at 8 bits 7-10 = bag pocket)
        int[] idata = nds.NarcMembers("a/0/2/4");
        Func<int, bool> itemKnown = i => i > 0 && i < items.Length && i < idata.Length / 2 && items[i] != "" && items[i] != "???" && idata[2 * i + 1] - idata[2 * i] >= 12;
        Dictionary<string, int> itemId = new Dictionary<string, int>();
        for (int i = 1; i < items.Length; i++) if (itemKnown(i) && !itemId.ContainsKey(Norm(items[i]))) itemId[Norm(items[i])] = i;
        Func<int, int> iPocket = i => (BitConverter.ToUInt16(rom, idata[2 * i] + 8) >> 7) & 0xF;
        Dictionary<int, int> boostType = new Dictionary<int, int>();             // type boosters, Plates and Gems: item → type
        string[][] boosters = {
            new[] { "silkscarf" }, new[] { "blackbelt", "fistplate" }, new[] { "sharpbeak", "skyplate" }, new[] { "poisonbarb", "toxicplate" },
            new[] { "softsand", "earthplate" }, new[] { "hardstone", "stoneplate", "rockincense" }, new[] { "silverpowder", "insectplate" },
            new[] { "spelltag", "spookyplate" }, new[] { "metalcoat", "ironplate" }, new[] { "charcoal", "flameplate" },
            new[] { "mysticwater", "splashplate", "seaincense", "waveincense" }, new[] { "miracleseed", "meadowplate", "roseincense" },
            new[] { "magnet", "zapplate" }, new[] { "twistedspoon", "mindplate", "oddincense" }, new[] { "nevermeltice", "icicleplate" },
            new[] { "dragonfang", "dracoplate" }, new[] { "blackglasses", "dreadplate" }, new[] { "pixieplate" } };
        for (int ty = 0; ty < boosters.Length; ty++)
        {
            foreach (string nm in boosters[ty]) { int id; if (itemId.TryGetValue(nm, out id)) boostType[id] = ty; }
            int gem; if (itemId.TryGetValue(Norm(TypeNames[ty]) + "gem", out gem)) boostType[gem] = ty;
        }
        string[] lasting = { "leftovers", "lifeorb", "choiceband", "choicespecs", "choicescarf", "expertbelt", "muscleband", "wiseglasses", "scopelens",
            "razorclaw", "kingsrock", "razorfang", "brightpowder", "quickclaw", "shellbell", "rockyhelmet", "widelens", "zoomlens", "metronome", "assaultvest",
            "eviolite", "blacksludge", "lightclay", "bigroot", "bindingband", "gripclaw", "damprock", "heatrock", "smoothrock", "icyrock", "focusband",
            "laxincense", "shedshell", "safetygoggles", "protectivepads", "heavydutyboots", "utilityumbrella" };
        string[] usedUp = { "whiteherb", "mentalherb", "powerherb", "focussash", "airballoon", "redcard", "ejectbutton", "absorbbulb", "cellbattery",
            "weaknesspolicy", "electricseed", "psychicseed", "mistyseed", "grassyseed", "luminousmoss", "snowball", "adrenalineorb", "roomservice",
            "throatspray", "ejectpack", "blunderpolicy", "berryjuice" };
        HashSet<string> noBerry = new HashSet<string> { "pomegberry", "kelpsyberry", "qualotberry", "hondewberry", "grepaberry", "tamatoberry" };
        List<int> lastingIds = lasting.Where(itemId.ContainsKey).Select(x => itemId[x]).Concat(boostType.Keys.Where(x => !items[x].EndsWith(" Gem"))).Distinct().ToList();
        List<int> usedUpIds = usedUp.Where(itemId.ContainsKey).Select(x => itemId[x]).Concat(boostType.Keys.Where(x => items[x].EndsWith(" Gem")))
            .Concat(Enumerable.Range(1, items.Length - 1).Where(i => itemKnown(i) && iPocket(i) == 3 && rom[idata[2 * i] + 2] != 0 && !noBerry.Contains(Norm(items[i]))))
            .Distinct().ToList();
        Func<int[], string[], bool> hasMove = (mv, nms) => mv.Any(x => nms.Contains(mName(x)));
        // "Sensible items": only what this Pokémon can use (a type booster for a move of that type, Eviolite before its last stage …)
        Func<int, Mon, int[], bool> sensibleFor = (it, m, mv) =>
        {
            int ty; if (boostType.TryGetValue(it, out ty)) return mv.Any(x => mCat(x) != 0 && mType(x) == ty);
            int[] st = statsOf(m);
            int dmgMoves = mv.Count(x => mCat(x) != 0);
            switch (Norm(items[it]))
            {
                case "eviolite": return m.Form == 0 && next(m.Sp).Count > 0;
                case "blacksludge": return m.Types.Contains(3);
                case "choiceband": case "muscleband": return st[1] >= st[3] && (Norm(items[it]) == "muscleband" || dmgMoves >= 3);
                case "choicespecs": case "wiseglasses": return st[3] >= st[1] && (Norm(items[it]) == "wiseglasses" || dmgMoves >= 3);
                case "choicescarf": return dmgMoves >= 3;
                case "assaultvest": return dmgMoves == mv.Length;
                case "lightclay": return hasMove(mv, new[] { "reflect", "lightscreen", "auroraveil" });
                case "bigroot": return hasMove(mv, new[] { "gigadrain", "drainpunch", "leechlife", "hornleech", "leechseed", "absorb", "megadrain", "drainingkiss", "oblivionwing", "paraboliccharge" });
                case "bindingband": case "gripclaw": return hasMove(mv, new[] { "wrap", "bind", "firespin", "whirlpool", "sandtomb", "clamp", "magmastorm", "infestation" });
                case "damprock": return hasMove(mv, new[] { "raindance" });
                case "heatrock": return hasMove(mv, new[] { "sunnyday" });
                case "smoothrock": return hasMove(mv, new[] { "sandstorm" });
                case "icyrock": return hasMove(mv, new[] { "hail", "snowscape" });
                case "powerherb": return hasMove(mv, new[] { "solarbeam", "solarblade", "skyattack", "razorwind", "skullbash", "geomancy", "meteorbeam" });
                case "roomservice": return hasMove(mv, new[] { "trickroom" });
                case "electricseed": case "psychicseed": case "mistyseed": case "grassyseed": case "throatspray": case "laxincense": case "shedshell":
                case "protectivepads": case "utilityumbrella": case "metronome": case "absorbbulb": case "cellbattery": case "luminousmoss": case "snowball":
                    return false;
                default: return true;
            }
        };
        Func<Mon, int[], int> heldFor = (m, mv) =>
        {
            List<int> c = consumable ? usedUpIds : lastingIds.Concat(usedUpIds).ToList();
            if (sensible) c = c.Where(x => sensibleFor(x, m, mv)).ToList();
            return c.Count > 0 ? c[rng.Next(c.Count)] : 0;
        };

        // type themes: per person (class + name), gym leaders / Elite Four / Champion each a different type
        bool themeAll = mode == "TYPE_THEMED", themeBosses = themeAll || mode == "TYPE_THEMED_ELITE4_GYMS";
        int types = Math.Max(18, all.SelectMany(x => x.Types).DefaultIfEmpty(0).Max() + 1);
        List<int> bossTypes = Enumerable.Range(0, types).OrderBy(x => rng.Next()).ToList();
        Dictionary<string, int> theme = new Dictionary<string, int>();
        int bossThemes = 0;
        List<Mon> bag = new List<Mon>();                            // spread evenly: everyone once before anyone twice
        bool spread = mode == "DISTRIBUTED" || mode == "MAINPLAYTHROUGH";
        Func<Mon, int, int, HashSet<Mon>, Mon> pick = (old, level, type, used) =>
        {
            IEnumerable<Mon> c = pool;
            if (type >= 0) c = c.Where(x => x.Types.Contains(type));
            else if (keepTypes && old != null) c = c.Where(x => x.Types.Intersect(old.Types).Any());
            if (noWonderGuard && level < 30) c = c.Where(x => !wonderGuard(x));
            if (c.Any(x => !used.Contains(x) && !used.Any(y => y.Sp == x.Sp))) c = c.Where(x => !used.Contains(x) && !used.Any(y => y.Sp == x.Sp));
            List<Mon> cl = c.ToList();
            if (similar && old != null)
            {
                List<Mon> near = new List<Mon>();
                for (int pct = 10; near.Count < 3 && pct <= 100; pct += 5) near = cl.Where(x => Math.Abs(x.Bst - old.Bst) * 100 <= old.Bst * pct).ToList();
                if (near.Count > 0) cl = near;
            }
            if (cl.Count == 0) cl = pool;
            if (spread)
            {
                HashSet<Mon> cs = new HashSet<Mon>(cl);
                List<Mon> left = bag.Where(cs.Contains).ToList();
                if (left.Count == 0) { bag.AddRange(cl); left = cl; }
                Mon got = left[rng.Next(left.Count)];
                bag.Remove(got);
                return got;
            }
            return cl[rng.Next(cl.Count)];
        };

        int[] starterRoots = { 495, 498, 501 };
        Dictionary<string, Mon> personMap = new Dictionary<string, Mon>();          // important people keep their picks across battles
        int changed = 0;
        Dictionary<int, byte[]> newTeams = new Dictionary<int, byte[]>(), heads = new Dictionary<int, byte[]>();
        log.Append("\r\n--Trainers--\r\n");
        for (int i = 1; i < count; i++)
        {
            byte[] d = member(data, i);
            if (d.Length < 20) continue;
            int fl = d[0], n = d[3], size = 8 + ((fl & 2) != 0 ? 2 : 0) + ((fl & 1) != 0 ? 8 : 0);
            byte[] t = member(team, i);
            if (n == 0 || t.Length < n * size) continue;
            string cls = classOf(d[1]), name = nameOf(i), person = cls + "/" + name;
            bool boss = BossClasses.Contains(cls);
            // the same person in a few versions next to each other (a rival's three, one per starter)
            bool versions = Enumerable.Range(i - 2, 5).Any(j => j != i && j > 0 && j < count && nameOf(j) == name && rom[data[2 * j] + 1] == d[1]);
            // important: rivals (in a few versions), story people with their own name (Pokémon Trainer – PK MN in the game's glyphs –, Team Plasma's leaders, Kahunas,
            // Captains) and anyone already picked for as important
            bool story = (cls == "Pokémon Trainer" || cls == "⒆⒇ Trainer" || cls == "Team Plasma" || cls == "Kahuna" || cls == "Captain") &&
                         name != "" && name != "Grunt" && !name.StartsWith("-");
            bool important = boss || versions || story || personMap.Keys.Any(k => k.StartsWith(person + "|"));
            int type = -1;
            if (mode != "UNCHANGED" && (themeAll || (themeBosses && boss)))
                if (!theme.TryGetValue(person, out type))
                    theme[person] = type = boss ? bossTypes[bossThemes++ % bossTypes.Count] : rng.Next(types);
            byte[] before = (byte[])t.Clone();
            HashSet<Mon> used = new HashSet<Mon>();
            List<string> shown = new List<string>();
            for (int k = 0; k < n; k++)
            {
                int o = k * size, level = t[o + 2] | t[o + 3] << 8, sp = t[o + 4] | t[o + 5] << 8, form = t[o + 6] | t[o + 7] << 8;
                Mon old; if (!byKey.TryGetValue((long)sp << 16 | (uint)form, out old)) byKey.TryGetValue((long)sp << 16, out old);
                int nl = lvMod == 0 || level <= 0 || level > 100 ? level : Math.Max(1, Math.Min(100, (int)Math.Round(level * (100 + lvMod) / 100.0)));
                Mon now = old;
                int item = (fl & 2) != 0 ? t[o + 8] | t[o + 9] << 8 : 0;
                Mon stoneFor;
                bool megaSlot = item > 0 && stoneMega.TryGetValue(item, out stoneFor) && stoneFor.Sp == sp;
                if (megaSlot && mode != "UNCHANGED" && !swapMegas && megaForms)
                {   // stone Megas off, stone-free Megas on: a normal slot, and the stone goes
                    megaSlot = false;
                    t[o + 8] = 0; t[o + 9] = 0;
                }
                Mon keptMega;
                if (megaSlot && mode != "UNCHANGED" && swapMegas && important && personMap.TryGetValue(person + "|mega" + item, out keptMega) && !used.Any(y => y.Sp == keptMega.Sp))
                {   // the same person's Mega again (a rematch): same Pokémon, same stone
                    now = byKey[(long)keptMega.Sp << 16];
                    int st = stoneMega.First(x => x.Value == keptMega).Key;          // keptMega: the Mega form (X / Y kept too)
                    t[o + 8] = (byte)st; t[o + 9] = (byte)(st >> 8);
                }
                else if (megaSlot && mode != "UNCHANGED" && swapMegas)
                {   // another Pokémon that can Mega Evolve, with its stone
                    List<KeyValuePair<int, Mon>> c = stoneMega.Where(x => byKey.ContainsKey((long)x.Value.Sp << 16)).ToList();
                    Func<KeyValuePair<int, Mon>, Mon> baseOf = x => byKey[(long)x.Value.Sp << 16];
                    IEnumerable<KeyValuePair<int, Mon>> cc = c.Where(x => !(noLegend && x.Value.Legend) && !used.Any(y => y.Sp == x.Value.Sp));
                    if (type >= 0 && cc.Any(x => baseOf(x).Types.Contains(type))) cc = cc.Where(x => baseOf(x).Types.Contains(type));
                    List<KeyValuePair<int, Mon>> cl = cc.ToList();
                    if (similar && old != null)
                    {
                        List<KeyValuePair<int, Mon>> near = new List<KeyValuePair<int, Mon>>();
                        for (int pct = 10; near.Count < 3 && pct <= 100; pct += 5) near = cl.Where(x => Math.Abs(baseOf(x).Bst - old.Bst) * 100 <= old.Bst * pct).ToList();
                        if (near.Count > 0) cl = near;
                    }
                    if (cl.Count > 0)
                    {
                        KeyValuePair<int, Mon> got = cl[rng.Next(cl.Count)];
                        now = baseOf(got);
                        t[o + 8] = (byte)got.Key; t[o + 9] = (byte)(got.Key >> 8);
                        if (important) personMap[person + "|mega" + item] = got.Value;
                    }
                }
                else if (megaSlot) { }                                                  // stays: the hack's Mega for this boss
                else if (mode != "UNCHANGED" && old != null)
                {
                    int si = Array.IndexOf(starterRoots, root(sp));
                    string pk = person + "|" + sp + "." + form;
                    if (rival && versions && si >= 0 && form == 0) { Mon st; if (byKey.TryGetValue((long)starters[si] << 16, out st)) now = evolveTo(st, stage(sp)); }
                    else if (important && personMap.TryGetValue(pk, out now) && !used.Any(y => y.Sp == now.Sp)) { }
                    else { now = pick(old, nl, type, used); if (important) personMap[pk] = now; }
                    if (fully && nl >= fullLv) now = evolveTo(now, 9);
                }
                if (now == null) continue;
                used.Add(now);
                t[o + 2] = (byte)nl; t[o + 3] = (byte)(nl >> 8);
                t[o + 4] = (byte)now.Sp; t[o + 5] = (byte)(now.Sp >> 8);
                t[o + 6] = (byte)now.Form; t[o + 7] = (byte)(now.Form >> 8);
                if ((fl & 1) != 0 && now != old)
                {
                    int[] mv = movesAt(now, nl);
                    int mo = o + 8 + ((fl & 2) != 0 ? 2 : 0);
                    for (int j = 0; j < 4; j++) { int v = j < mv.Length ? mv[j] : 0; t[mo + 2 * j] = (byte)v; t[mo + 2 * j + 1] = (byte)(v >> 8); }
                }
            }

            // ---- extra Pokémon, held items, smarter movesets: the team as slots of 18 bytes (8 + item + 4 moves), written back with
            // the flags it needs now (items: [0] | 2, moves: [0] | 1) – a bigger team or entry makes the file bigger (see the end)
            int addN = boss ? addBoss : important ? addImp : addReg;
            bool dbl = doubleAll && d[2] == 0;                  // single battles become doubles: at least two Pokémon
            if (dbl && n + addN < 2) addN = 2 - n;
            bool heldOn = boss ? heldBoss : important ? heldImp : heldReg;
            int nfl = fl | (heldOn ? 2 : 0) | (better ? 1 : 0);
            List<byte[]> slots = new List<byte[]>();
            List<bool> fresh = new List<bool>();                // its moves are picked again (new species, an extra, or no own moves)
            Func<byte[], Mon> monOf = s => { Mon m; int sp = s[4] | s[5] << 8, fm = s[6] | s[7] << 8; if (!byKey.TryGetValue((long)sp << 16 | (uint)fm, out m)) byKey.TryGetValue((long)sp << 16, out m); return m; };
            for (int k = 0; k < n; k++)
            {
                byte[] s = new byte[18];
                Array.Copy(t, k * size, s, 0, 8);
                if ((fl & 2) != 0) { s[8] = t[k * size + 8]; s[9] = t[k * size + 9]; }
                if ((fl & 1) != 0) Array.Copy(t, k * size + 8 + ((fl & 2) != 0 ? 2 : 0), s, 10, 8);
                slots.Add(s);
                fresh.Add((fl & 1) == 0 || !t.Skip(k * size + 4).Take(4).SequenceEqual(before.Skip(k * size + 4).Take(4)));
            }
            int added = 0;
            if (addN > 0 && n < 6)
            {
                List<int> lvs = slots.Select(s => s[2] | s[3] << 8).OrderBy(x => x).ToList();
                int lvx = Math.Max(1, Math.Min(100, lvs[lvs.Count / 2]));
                for (int a = 0; a < addN && slots.Count < 6; a++)
                {
                    byte[] src = slots[rng.Next(Math.Min(n, slots.Count))];
                    Mon srcMon = monOf(src), now;
                    string pk = person + "|extra" + a;
                    if (!(important && personMap.TryGetValue(pk, out now) && !used.Any(y => y.Sp == now.Sp)))
                    {
                        now = pick(srcMon, lvx, type, used);
                        if (important) personMap[pk] = now;
                    }
                    if (fully && lvx >= fullLv) now = evolveTo(now, 9);
                    used.Add(now);
                    byte[] s = new byte[18];
                    Array.Copy(src, s, 8);
                    s[2] = (byte)lvx; s[3] = (byte)(lvx >> 8);
                    s[4] = (byte)now.Sp; s[5] = (byte)(now.Sp >> 8); s[6] = (byte)now.Form; s[7] = (byte)(now.Form >> 8);
                    int[] mv = movesAt(now, lvx);
                    for (int j = 0; j < 4; j++) { int v = j < mv.Length ? mv[j] : 0; s[10 + 2 * j] = (byte)v; s[11 + 2 * j] = (byte)(v >> 8); }
                    slots.Add(s); fresh.Add(true);
                    added++;
                }
            }
            Func<byte[], int[]> movesOf = s => Enumerable.Range(0, 4).Select(j => s[10 + 2 * j] | s[11 + 2 * j] << 8).Where(x => x > 0).ToArray();
            Func<byte[], bool> keepsStone = s =>
            {
                Mon m = monOf(s), sf; int it = s[8] | s[9] << 8;
                return m != null && it > 0 && stoneMega.TryGetValue(it, out sf) && sf.Sp == m.Sp;
            };
            // "only their strongest Pokémon": the highest level one that isn't holding its Mega Stone
            int topAt = -1;
            for (int k = 0; k < slots.Count; k++)
                if (!keepsStone(slots[k]) && (topAt < 0 || (slots[k][2] | slots[k][3] << 8) > (slots[topAt][2] | slots[topAt][3] << 8))) topAt = k;
            for (int k = 0; k < slots.Count; k++)
            {
                byte[] s = slots[k];
                Mon m = monOf(s);
                if (m == null) continue;
                int lvk = s[2] | s[3] << 8;
                if (better && fresh[k])
                {
                    int[] mv = bestMoves(m, lvk);
                    for (int j = 0; j < 4; j++) { int v = j < mv.Length ? mv[j] : 0; s[10 + 2 * j] = (byte)v; s[11 + 2 * j] = (byte)(v >> 8); }
                }
                if (!heldOn) continue;
                if (keepsStone(s)) continue;                                                                    // a Mega's stone stays
                int[] known = movesOf(s);
                int got = topOnly && k != topAt ? 0 : heldFor(m, known.Length > 0 ? known : movesAt(m, lvk));
                s[8] = (byte)got; s[9] = (byte)(got >> 8);
            }
            int esize = 8 + ((nfl & 2) != 0 ? 2 : 0) + ((nfl & 1) != 0 ? 8 : 0);
            byte[] t2 = new byte[esize * slots.Count];
            for (int k = 0; k < slots.Count; k++)
            {
                Array.Copy(slots[k], 0, t2, k * esize, 8);
                if ((nfl & 2) != 0) { t2[k * esize + 8] = slots[k][8]; t2[k * esize + 9] = slots[k][9]; }
                if ((nfl & 1) != 0) Array.Copy(slots[k], 10, t2, k * esize + 8 + ((nfl & 2) != 0 ? 2 : 0), 8);
            }
            byte[] orig = member(team, i);
            if (t2.SequenceEqual(orig.Take(t2.Length)) && t2.Length == orig.Length && nfl == fl && !dbl) continue;
            if (!t2.SequenceEqual(orig)) newTeams[i] = t2;
            if (nfl != fl || slots.Count != n || dbl)
            {
                byte[] d2 = (byte[])d.Clone(); d2[0] = (byte)nfl; d2[3] = (byte)slots.Count;
                if (dbl) { d2[2] = 1; d2[12] |= 0x80; }                   // double battle, with the AI for doubles
                heads[data[2 * i]] = d2;
            }
            changed++;
            foreach (byte[] s in slots)
            {
                Mon m = monOf(s);
                int lvk = s[2] | s[3] << 8, it = (nfl & 2) != 0 ? s[8] | s[9] << 8 : 0;
                shown.Add((m != null ? m.Name : "#" + (s[4] | s[5] << 8)) + " Lv" + lvk +
                          (it > 0 && it < items.Length && (heldOn || stoneMega.ContainsKey(it)) ? " @" + items[it] : ""));
            }
            log.Append("#").Append(i).Append(" ").Append(cls).Append(" ").Append(name).Append(type >= 0 && type < TypeNames.Length ? " (" + TypeNames[type] + ")" : "")
               .Append(added > 0 ? " [+" + added + "]" : "").Append(": ").Append(string.Join(", ", shown)).Append("\r\n");
        }

        // ---- write the teams: in place while every team keeps its size, else the whole file anew (a/0/9/2), moved if it no longer fits
        bool grown = newTeams.Any(x => x.Value.Length != team[2 * x.Key + 1] - team[2 * x.Key]);
        if (!grown) foreach (KeyValuePair<int, byte[]> x in newTeams) writes[team[2 * x.Key]] = x.Value;
        else
        {
            int fid = nds.FileId("a/0/9/2");
            byte[] narc = new byte[nds.FatEnd(fid) - nds.FatStart(fid)];
            Array.Copy(rom, nds.FatStart(fid), narc, 0, narc.Length);
            List<byte[]> all2 = new List<byte[]>();
            for (int j = 0; j < team.Length / 2; j++) all2.Add(newTeams.ContainsKey(j) ? newTeams[j] : member(team, j));
            Dictionary<int, byte[]> moved = ItemGift.Place(rom, fid, ItemGift.RebuildNarc(narc, all2));
            if (moved == null) return "trainers not changed (no room in the ROM for the bigger teams)";
            PutPlaced(rom, writes, moved);
        }
        string dblSaid = "";
        if (doubleAll)
        {
            HashSet<int> wereDoubles = new HashSet<int>(Enumerable.Range(1, count - 1).Where(j => rom[data[2 * j] + 2] == 1));
            string err = DoublePatches(rom, nds, wereDoubles, writes);
            if (err == null) dblSaid = ", every trainer battle a double";
            else
            {
                dblSaid = ", battles not made doubles (" + err + ")";
                foreach (KeyValuePair<int, byte[]> h in heads) { h.Value[2] = rom[h.Key + 2]; h.Value[12] = rom[h.Key + 12]; }
            }
        }
        foreach (KeyValuePair<int, byte[]> h in heads) writes[h.Key] = h.Value;
        return changed + " trainers changed" + (mode == "UNCHANGED" && lvMod != 0 ? " (levels)" : "") + dblSaid;
    }

    static readonly string[] TypeNames = { "Normal", "Fighting", "Flying", "Poison", "Ground", "Rock", "Bug", "Ghost", "Steel",
                                           "Fire", "Water", "Grass", "Electric", "Psychic", "Ice", "Dragon", "Dark", "Fairy" };

    // The caption under each ball ("The Grass-type Pokémon" + name) is fixed text: story text 169 of a/0/0/3, lines 37 / 36 / 35
    // for the left / middle / right ball. Rewritten in place, same length and the same per-character keys (a longer type drops "The ").
    static void StarterTypes(byte[] rom, Nds nds, int[] types, Dictionary<int, byte[]> writes)
    {
        int[] texts = nds.NarcMembers("a/0/0/3");
        if (texts.Length < 2 * 170) return;
        int f = texts[2 * 169], sec = f + BitConverter.ToInt32(rom, f + 12);
        string[] old = { "Grass", "Fire", "Water" };
        for (int slot = 0; slot < 3; slot++)
        {
            if (types[slot] < 0 || types[slot] >= TypeNames.Length) continue;
            int line = 37 - slot, at = sec + BitConverter.ToInt32(rom, sec + 4 + 8 * line), n = BitConverter.ToUInt16(rom, sec + 8 + 8 * line);
            int[] enc = new int[n], key = new int[n], dec = new int[n];
            for (int j = 0; j < n; j++) enc[j] = BitConverter.ToUInt16(rom, at + 2 * j);
            int k = enc[n - 1] ^ 0xFFFF;
            for (int j = n - 1; j >= 0; j--) { key[j] = k; dec[j] = enc[j] ^ k; k = ((k >> 3) | (k << 13)) & 0xFFFF; }
            string was = "The " + old[slot] + "-type Pokémon";
            if (n < 3 + was.Length || new string(dec.Skip(3).Take(was.Length).Select(c => (char)c).ToArray()) != was) continue;
            List<int> body = dec.Take(3).ToList();
            string now = "The " + TypeNames[types[slot]] + "-type Pokémon";
            if (now.Length > was.Length) now = now.Substring(4);
            body.AddRange(now.Select(c => (int)c));
            body.AddRange(dec.Skip(3 + was.Length));
            while (body.Count > n) body.RemoveAt(body.Count - 2);           // can't happen (the longest type fits without "The ")
            while (body.Count < n) body.Add(0xFFFF);
            byte[] w = new byte[2 * n];
            for (int j = 0; j < n; j++) { int e = body[j] ^ key[j]; w[2 * j] = (byte)e; w[2 * j + 1] = (byte)(e >> 8); }
            Put(rom, writes, at, w);
        }
    }

    static string StarterScreen(byte[] rom, Nds nds, int[] starters, int[] forms, Dictionary<int, byte[]> writes)
    {
        // forms' pictures: the game's own species . form . picture group table (DexReader.Bb2FormGroups)
        Dictionary<long, int> formGroup = new Dictionary<long, int>();
        foreach (string row in DexReader.Bb2FormGroups.Split('|'))
        {
            string[] x = row.Split('.');
            formGroup[long.Parse(x[0]) << 16 | long.Parse(x[1])] = int.Parse(x[2]);
        }
        int ovt = BitConverter.ToInt32(rom, 0x50), ovtSize = BitConverter.ToInt32(rom, 0x54), id = 316;
        if (ovtSize < (id + 1) * 32 || BitConverter.ToInt32(rom, ovt + id * 32) != id) return "Couldn't update the starter selection screen (no overlay 316).";
        int fid = BitConverter.ToInt32(rom, ovt + id * 32 + 0x18);
        uint flags = BitConverter.ToUInt32(rom, ovt + id * 32 + 0x1C);
        byte[] raw = new byte[nds.FatEnd(fid) - nds.FatStart(fid)];
        Array.Copy(rom, nds.FatStart(fid), raw, 0, raw.Length);
        byte[] code = (flags & 0x01000000) != 0 ? Blz.Decompress(raw) : raw;
        byte[] old = { 0xEF, 0x01, 0xF2, 0x01, 0xF5, 0x01 };
        int at = -1;
        for (int i = 0; i + 6 <= code.Length && at < 0; i++) if (code.Skip(i).Take(6).SequenceEqual(old)) at = i;
        if (at < 0) return "Couldn't update the starter selection screen (table not found).";
        if (code.Length != BitConverter.ToInt32(rom, ovt + id * 32 + 8)) return "Couldn't update the starter selection screen (size).";
        byte[] code2 = (byte[])code.Clone();
        for (int i = 0; i < 3; i++) { code2[at + 2 * i] = (byte)(starters[i] & 0xFF); code2[at + 2 * i + 1] = (byte)(starters[i] >> 8); }
        // species | form << 16 for the pictures
        int[] withForm = Enumerable.Range(0, 3).Select(i => starters[i] | (forms[i] & 0x7FFF) << 16).ToArray();
        Dictionary<int, byte[]> gfx = Patcher.StarterGraphics(rom, nds, withForm, key =>
        {
            int sp = key & 0xFFFF, form = key >> 16, g;
            if (form != 0 && formGroup.TryGetValue((long)sp << 16 | (uint)form, out g)) return g;
            // the game's own rule (arm9 0x0209ECA4): species 710-1085 have their pictures in groups of 20 from file 15065
            return sp >= 710 && sp <= 1085 ? 15065 + (sp - 710) * 20 : sp <= 649 ? sp * 20 : -1;
        });
        Dictionary<int, byte[]> moved = ItemGift.Place(rom, fid, code2);
        if (gfx == null || moved == null) return "Couldn't update the starter selection screen (" + (gfx == null ? "pictures" : "no room") + ").";
        foreach (KeyValuePair<int, byte[]> w in moved.Concat(gfx)) { writes[w.Key] = w.Value; if (w.Key + w.Value.Length <= rom.Length) Array.Copy(w.Value, 0, rom, w.Key, w.Value.Length); }
        // the overlay table: not compressed any more (flag bit 24 off, compressed size 0)
        writes[ovt + id * 32 + 0x1C] = BitConverter.GetBytes(flags & 0xFE000000);
        return "Starter screen shows the new starters (pictures and colours).";
    }
}
