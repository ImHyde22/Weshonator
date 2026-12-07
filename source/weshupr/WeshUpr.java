// Weshonator's own small front end for Universal Pokemon Randomizer ZX (GPLv3, separate jar).
//   java -cp WeshUpr.jar;PokeRandoZX.jar WeshUpr <rom> <outDir> <settings.properties> <seed> <log.txt> [update]
// Settings are key=value lines named after UPR's Settings fields; everything else stays at UPR's default.
// The game is written as a LayeredFS folder (only the changed files), which is much faster than a full .cxi.
import com.dabomstew.pkrandom.*;
import com.dabomstew.pkrandom.romhandlers.*;
import com.dabomstew.pkrandom.constants.Gen5Constants;
import com.dabomstew.pkrandom.pokemon.*;
import java.io.*;
import java.lang.reflect.*;
import java.util.*;

public class WeshUpr
{
    public static void main(String[] a) throws Exception
    {
        long t0 = System.currentTimeMillis();
        String rom = a[0], outDir = a[1], props = a[2], logPath = a[4];
        long seed = Long.parseLong(a[3]);
        Settings s = new Settings();
        Properties p = new Properties();
        try (InputStream in = new FileInputStream(props)) { p.load(in); }
        for (String k : p.stringPropertyNames())
        {
            String v = p.getProperty(k).trim();
            if (k.equals("@miscTweaks") || k.equals("miscTweaks")) s.setCurrentMiscTweaks(tweaks(v));
            else set(s, k, v);
        }
        // anything the settings file left out and UPR leaves empty: its GUI default (else UPR fails writing the settings string)
        for (Field f : Settings.class.getDeclaredFields())
        {
            if (Modifier.isStatic(f.getModifiers()) || !f.getType().isEnum()) continue;
            f.setAccessible(true);
            if (f.get(s) != null) continue;
            Object first = f.getType().getEnumConstants()[0];
            if (f.getName().equals("selectedEXPCurve")) for (Object c : f.getType().getEnumConstants()) if (((Enum<?>) c).name().equals("MEDIUM_FAST")) first = c;
            f.set(s, first);
        }
        try { s.setCustomNames(FileFunctions.getCustomNames()); } catch (Exception e) { }

        RomHandler.Factory[] fs = { new Gen7RomHandler.Factory(), new Gen6RomHandler.Factory(), new Gen5RomHandler.Factory(),
                                    new Gen4RomHandler.Factory(), new Gen3RomHandler.Factory(), new Gen2RomHandler.Factory(), new Gen1RomHandler.Factory() };
        RomHandler h = null;
        if (new Gen5RomHandler.Factory().isLoadable(rom)) { WeshGen5.enableFairy(); h = new WeshGen5(RandomSource.instance()); }   // DS: hack-safe
        else for (RomHandler.Factory f : fs) if (f.isLoadable(rom)) { h = EasyEvos.create(f, RandomSource.instance()); break; }
        if (h == null) { System.out.println("ERROR unsupported rom"); System.exit(2); }
        if (!h.loadRom(rom)) { System.out.println("ERROR could not load rom"); System.exit(2); }
        if (a.length > 5 && !h.loadGameUpdate(a[5])) { System.out.println("ERROR could not load update"); System.exit(2); }
        System.out.println("loaded " + h.getROMName() + " in " + (System.currentTimeMillis() - t0) + " ms");
        s.setRomName(h.getROMName());
        if (h instanceof WeshGen5) ((WeshGen5) h).probe(s);
        s.tweakForRom(h);

        ResourceBundle bundle = ResourceBundle.getBundle("com/dabomstew/pkrandom/newgui/Bundle");
        boolean dir = h.generationOfPokemon() >= 6 && System.getenv("WESH_FULLROM") == null;    // 3DS: LayeredFS folder
        ByteArrayOutputStream log = new ByteArrayOutputStream();
        PrintStream ps = new PrintStream(log, false, "UTF-8");
        new Randomizer(s, h, bundle, dir).randomize(outDir, ps, seed);
        ps.close();
        String text = new String(log.toByteArray(), "UTF-8");
        for (String[] ft : EasyEvos.done)                         // UPR's lines still say "at level 37" / "holding ..." / "with ... in the party"
            text = text.replaceAll("(?m)^(" + java.util.regex.Pattern.quote(ft[0]) + "\\s+-> " + java.util.regex.Pattern.quote(ft[1]) + ")\\s+(?:at level|by leveling|using).*$",
                "$1 on the next level-up (no trade needed)");
        try (FileOutputStream o = new FileOutputStream(logPath)) { o.write(text.getBytes("UTF-8")); }
        System.out.println("OK " + (System.currentTimeMillis() - t0) + " ms");
    }

    static int tweaks(String names) throws Exception
    {
        int v = 0;
        for (String n : names.split(","))
        {
            n = n.trim(); if (n.isEmpty()) continue;
            try { v |= ((MiscTweak) MiscTweak.class.getField(n).get(null)).getValue(); }
            catch (NoSuchFieldException e) { System.out.println("WARN unknown tweak " + n); }
        }
        return v;
    }

    static void set(Settings s, String key, String val) throws Exception
    {
        Field f;
        try { f = Settings.class.getDeclaredField(key); }
        catch (NoSuchFieldException e) { System.out.println("WARN unknown setting " + key); return; }
        f.setAccessible(true);
        Class<?> t = f.getType();
        if (t == boolean.class) f.setBoolean(s, Boolean.parseBoolean(val));
        else if (t == int.class) f.setInt(s, Integer.parseInt(val));
        else if (t == double.class) f.setDouble(s, Double.parseDouble(val));
        else if (t == String.class) f.set(s, val);
        else if (t.isEnum()) { for (Object c : t.getEnumConstants()) if (((Enum<?>) c).name().equals(val)) { f.set(s, c); return; } System.out.println("WARN bad value " + key + "=" + val); }
        else if (t == int[].class) { String[] parts = val.isEmpty() ? new String[0] : val.split(","); int[] v = new int[parts.length]; for (int i = 0; i < v.length; i++) v[i] = Integer.parseInt(parts[i].trim()); f.set(s, v); }
        else System.out.println("WARN unsupported type " + key + " (" + t.getSimpleName() + ")");
    }
}

// Black / White / Black 2 / White 2 and their ROM hacks (Volt White 2 Redux): UPR's Gen 5 handler, made safe for what a hack
// changes. Anything UPR would write to a place that doesn't hold what it expects is left as the hack has it (with a WARN line):
//   Fairy type      the hack's type byte 17 reads as Fairy, the Gen 6 type chart is used, and it's written back as 17
//   statics         UPR's script offsets for legendaries / gifts don't hold Pokemon any more (Redux: it crashed)
//   starters        the intro script's starter offsets don't all hold the same Pokemon
//   move tutors     B2/W2: the overlay's tutor table isn't where UPR writes it
//   shops           B/W: the shop overlay isn't the retail one
//   tweaks          "National Pokedex at the start" / "Fastest text" patch retail bytes: only on a retail game
class WeshGen5 extends Gen5RomHandler
{
    static final int FAIRY = 17;
    boolean fairy, staticsBroken, startersBroken, tutorsBroken, shopsBroken, retailArm9;

    WeshGen5(Random r) { super(r); }

    @Override public void removeImpossibleEvolutions(Settings s)
    {
        List<Evolution> t = EasyEvos.trades(this, s);
        super.removeImpossibleEvolutions(s);
        EasyEvos.instant(t);
    }

    static void enableFairy()
    {
        if (Gen5Constants.typeTable.length > FAIRY && Gen5Constants.typeTable[FAIRY] == null) Gen5Constants.typeTable[FAIRY] = com.dabomstew.pkrandom.pokemon.Type.FAIRY;
    }

    Object my(String name) throws Exception { Field f = Gen5RomHandler.class.getDeclaredField(name); f.setAccessible(true); return f.get(this); }
    static Object of(Object o, String name) throws Exception { Field f = o.getClass().getDeclaredField(name); f.setAccessible(true); return f.get(o); }

    void probe(Settings s) throws Exception
    {
        for (com.dabomstew.pkrandom.pokemon.Move m : getMoves()) if (m != null && m.type == com.dabomstew.pkrandom.pokemon.Type.FAIRY) fairy = true;
        for (com.dabomstew.pkrandom.pokemon.Pokemon p : getPokemonInclFormes())
            if (p != null && (p.primaryType == com.dabomstew.pkrandom.pokemon.Type.FAIRY || p.secondaryType == com.dabomstew.pkrandom.pokemon.Type.FAIRY)) fairy = true;
        if (fairy) System.out.println("WARN this game has the Fairy type: kept, with the Gen 6 type chart");
        try
        {
            for (com.dabomstew.pkrandom.pokemon.StaticEncounter e : super.getStaticPokemon()) if (e == null || e.pkmn == null) throw new IllegalStateException();
        }
        catch (RuntimeException e) { staticsBroken = true; }
        Object entry = my("romEntry");
        try { startersBroken = !startersOk(entry); } catch (Exception e) { startersBroken = true; }
        Map<?, ?> nums = (Map<?, ?>) of(entry, "numbers");
        try
        {
            retailArm9 = ((Long) my("actualArm9CRC32")).longValue() == ((Long) of(entry, "arm9ExpectedCRC32")).longValue();
            if (hasMoveTutors())
            {
                int ovl = (Integer) nums.get("MoveTutorOvlNumber");
                tutorsBroken = !retailOverlay(entry, ovl) && !tutorTable(readOverlay(ovl), (Integer) nums.get("MoveTutorDataOffset"));
            }
            if (((Integer) of(entry, "romType")).intValue() == Gen5Constants.Type_BW && nums.get("ShopItemOvlNumber") != null)
                shopsBroken = !retailOverlay(entry, (Integer) nums.get("ShopItemOvlNumber"));
        }
        catch (Exception e) { retailArm9 = isRomValid(); tutorsBroken = !isRomValid() && hasMoveTutors(); shopsBroken = !isRomValid(); }
        if (staticsBroken) System.out.println("WARN static Pokemon: the game's own scripts aren't where the randomizer expects them - only the Hidden Grottos are randomized here");
        if (startersBroken) { System.out.println("WARN starters: not where the randomizer expects them in this game - left as they are"); WeshUpr.set(s, "startersMod", "UNCHANGED"); }
        if (tutorsBroken) { System.out.println("WARN move tutors: not where the randomizer expects them in this game - left as they are"); WeshUpr.set(s, "moveTutorMovesMod", "UNCHANGED"); }
        if (shopsBroken) { System.out.println("WARN shops: not where the randomizer expects them in this game - left as they are"); WeshUpr.set(s, "shopItemsMod", "UNCHANGED"); }
    }

    boolean startersOk(Object entry) throws Exception
    {
        Map<?, ?> offs = (Map<?, ?>) of(entry, "offsetArrayEntries");
        com.dabomstew.pkrandom.newnds.NARCArchive scripts = (com.dabomstew.pkrandom.newnds.NARCArchive) my("scriptNarc");
        for (int i = 1; i <= 3; i++)
        {
            Object[] list = (Object[]) offs.get("StarterOffsets" + i);
            if (list == null) return true;
            int species = -1;
            for (Object o : list)
            {
                int e = ((Integer) of(o, "entry")).intValue(), off = ((Integer) of(o, "offset")).intValue();
                byte[] d = scripts.files.get(e);
                if (off < 0 || off + 2 > d.length) return false;
                int v = (d[off] & 0xFF) | ((d[off + 1] & 0xFF) << 8);
                if (v < 1 || v > Gen5Constants.pokemonCount || (species >= 0 && v != species)) return false;
                species = v;
            }
        }
        return true;
    }

    boolean retailOverlay(Object entry, int ovl) throws Exception
    {
        Long want = (Long) ((Map<?, ?>) of(entry, "overlayExpectedCRC32s")).get(ovl), have = (Long) ((Map<?, ?>) my("actualOverlayCRC32s")).get(ovl);
        return want != null && want.equals(have);
    }

    static boolean tutorTable(byte[] ovl, Integer at)
    {
        if (at == null || at < 0 || at + 60 * 12 > ovl.length) return false;
        for (int i = 0; i < 60; i++) { int m = (ovl[at + i * 12] & 0xFF) | ((ovl[at + i * 12 + 1] & 0xFF) << 8); if (m < 1 || m > Gen5Constants.moveCount) return false; }
        return true;
    }

    // statics the hack moved: only the Hidden Grottos (B2/W2: a NARC of 20 grottos, the game's half = 3 rarities x 4 Pokemon), which UPR
    // reads with the statics and so skipped with them. Same layout as UPR's: species u16 x4, max level x4 (+8), min level x4 (+12),
    // gender x4 (+16), form x4 (+20); the same Pokemon in one rarity stays one Pokemon.
    @Override public List<com.dabomstew.pkrandom.pokemon.StaticEncounter> getStaticPokemon()
    {
        if (!staticsBroken) return super.getStaticPokemon();
        List<com.dabomstew.pkrandom.pokemon.StaticEncounter> l = new ArrayList<com.dabomstew.pkrandom.pokemon.StaticEncounter>();
        try
        {
            com.dabomstew.pkrandom.newnds.NARCArchive g = grottos();
            if (g == null) return l;
            com.dabomstew.pkrandom.pokemon.Pokemon[] pokes = (com.dabomstew.pkrandom.pokemon.Pokemon[]) my("pokes");
            int v = grottoHalf();
            for (byte[] d : g.files)
                for (int r = 0; r < 3; r++)
                {
                    List<com.dabomstew.pkrandom.pokemon.StaticEncounter> rare = new ArrayList<com.dabomstew.pkrandom.pokemon.StaticEncounter>();
                    for (int k = 0; k < 4; k++)
                    {
                        int at = v * 78 + r * 26, sp = (d[at + 2 * k] & 0xFF) | ((d[at + 2 * k + 1] & 0xFF) << 8);
                        if (sp < 1 || sp > Gen5Constants.pokemonCount) continue;
                        com.dabomstew.pkrandom.pokemon.StaticEncounter e = new com.dabomstew.pkrandom.pokemon.StaticEncounter();
                        e.pkmn = getAltFormeOfPokemon(pokes[sp], d[at + 20 + k]);
                        e.level = d[at + 12 + k]; e.maxLevel = d[at + 8 + k];
                        boolean linked = false;
                        for (com.dabomstew.pkrandom.pokemon.StaticEncounter o : rare) if (o.pkmn.equals(e.pkmn)) { o.linkedEncounters.add(e); linked = true; break; }
                        if (!linked) { rare.add(e); l.add(e); }
                    }
                }
        }
        catch (Exception e) { System.out.println("WARN Hidden Grottos: " + e); return new ArrayList<com.dabomstew.pkrandom.pokemon.StaticEncounter>(); }
        return l;
    }
    @Override public boolean setStaticPokemon(List<com.dabomstew.pkrandom.pokemon.StaticEncounter> l)
    {
        if (!staticsBroken) return super.setStaticPokemon(l);
        try
        {
            com.dabomstew.pkrandom.newnds.NARCArchive g = grottos();
            if (g == null) return true;
            int v = grottoHalf(), i = 0;
            com.dabomstew.pkrandom.pokemon.Pokemon[] pokes = (com.dabomstew.pkrandom.pokemon.Pokemon[]) my("pokes");
            for (byte[] d : g.files)
                for (int r = 0; r < 3; r++)
                {
                    // the same grouping as reading: a slot holding a Pokemon seen earlier in this rarity is that encounter's linked one
                    int at = v * 78 + r * 26;
                    int[] key = new int[4], enc = new int[4], nth = new int[4];
                    for (int k = 0; k < 4; k++)
                    {
                        int sp = (d[at + 2 * k] & 0xFF) | ((d[at + 2 * k + 1] & 0xFF) << 8);
                        key[k] = sp < 1 || sp > Gen5Constants.pokemonCount ? -1 : getAltFormeOfPokemon(pokes[sp], d[at + 20 + k]).number;
                        enc[k] = -1;
                        if (key[k] < 0) continue;
                        for (int j = 0; j < k; j++) if (key[j] == key[k]) { if (enc[k] < 0) enc[k] = enc[j]; nth[k]++; }
                        if (enc[k] < 0) enc[k] = i++;
                    }
                    for (int k = 0; k < 4; k++)
                    {
                        if (enc[k] < 0) continue;
                        com.dabomstew.pkrandom.pokemon.StaticEncounter e = l.get(enc[k]), w = e;
                        if (nth[k] > 0 && e.linkedEncounters != null && e.linkedEncounters.size() >= nth[k]) w = e.linkedEncounters.get(nth[k] - 1);
                        if (w.pkmn == null) w = e;
                        int num = w.pkmn.baseForme != null ? w.pkmn.baseForme.number : w.pkmn.number;
                        d[at + 2 * k] = (byte) num; d[at + 2 * k + 1] = (byte) (num >> 8);
                        d[at + 20 + k] = (byte) w.pkmn.formeNumber;
                        d[at + 12 + k] = (byte) w.level; d[at + 8 + k] = (byte) Math.max(w.level, w.maxLevel);
                    }
                }
            writeNARC(grottoFile(), g);
            return true;
        }
        catch (Exception e) { System.out.println("WARN Hidden Grottos not changed: " + e); return true; }
    }
    String grottoFile() throws Exception
    {
        java.lang.reflect.Method m = my("romEntry").getClass().getDeclaredMethod("getFile", String.class);
        m.setAccessible(true);
        return (String) m.invoke(my("romEntry"), "HiddenHollows");
    }
    int grottoHalf() throws Exception { Object n = ((Map<?, ?>) of(my("romEntry"), "numbers")).get("HiddenHollowIndex"); return n == null ? 0 : ((Integer) n).intValue(); }
    com.dabomstew.pkrandom.newnds.NARCArchive grottos() throws Exception
    {
        if (((Integer) of(my("romEntry"), "romType")).intValue() != Gen5Constants.Type_BW2) return null;
        String f = grottoFile();
        if (f == null || f.isEmpty()) return null;
        com.dabomstew.pkrandom.newnds.NARCArchive g = readNARC(f);
        for (byte[] d : g.files) if (d.length < 156) return null;
        return g;
    }
    @Override public boolean setStarters(List<com.dabomstew.pkrandom.pokemon.Pokemon> l) { return startersBroken || super.setStarters(l); }
    @Override public void setMoveTutorMoves(List<Integer> l) { if (!tutorsBroken) super.setMoveTutorMoves(l); }
    @Override public void setShopItems(Map<Integer, com.dabomstew.pkrandom.pokemon.Shop> m) { if (!shopsBroken) super.setShopItems(m); }
    @Override public int miscTweaksAvailable()
    {
        int v = super.miscTweaksAvailable();
        if (!isRomValid()) v &= ~MiscTweak.NATIONAL_DEX_AT_START.getValue();
        if (!retailArm9) v &= ~MiscTweak.FASTEST_TEXT.getValue();
        return v;
    }
    @Override public void applyMiscTweak(MiscTweak t)
    {
        if (t == MiscTweak.NATIONAL_DEX_AT_START && !isRomValid()) { System.out.println("WARN National Pokedex at the start: only for the original game - skipped"); return; }
        if (t == MiscTweak.FASTEST_TEXT && !retailArm9) { System.out.println("WARN Fastest text: only for the original game - skipped"); return; }
        super.applyMiscTweak(t);
    }
    @Override public boolean isEffectivenessUpdated() { return fairy || super.isEffectivenessUpdated(); }
    @Override public boolean typeInGame(com.dabomstew.pkrandom.pokemon.Type t) { return t == com.dabomstew.pkrandom.pokemon.Type.FAIRY ? fairy : super.typeInGame(t); }
    @Override public List<Integer> getSensibleHeldItemsFor(com.dabomstew.pkrandom.pokemon.TrainerPokemon tp, boolean consumable, List<com.dabomstew.pkrandom.pokemon.Move> moves, int[] pokeMoves)
    {
        try { return super.getSensibleHeldItemsFor(tp, consumable, moves, pokeMoves); }
        catch (RuntimeException e) { return consumable ? getAllConsumableHeldItems() : getAllHeldItems(); }   // UPR's Gen 5 item tables have no Fairy
    }

    // UPR writes Fairy as 0 (Normal): put the hack's byte 17 back
    @Override public void writeNARC(String name, com.dabomstew.pkrandom.newnds.NARCArchive narc) throws IOException
    {
        if (fairy)
            try
            {
                if (narc == my("moveNarc"))
                {
                    com.dabomstew.pkrandom.pokemon.Move[] moves = (com.dabomstew.pkrandom.pokemon.Move[]) my("moves");
                    for (int i = 1; i < moves.length && i < narc.files.size(); i++)
                        if (moves[i] != null && moves[i].type == com.dabomstew.pkrandom.pokemon.Type.FAIRY) narc.files.get(i)[0] = (byte) FAIRY;
                }
                else if (narc == my("pokeNarc"))
                {
                    com.dabomstew.pkrandom.pokemon.Pokemon[] pokes = (com.dabomstew.pkrandom.pokemon.Pokemon[]) my("pokes");
                    int formes = Gen5Constants.getFormeOffset(((Integer) of(my("romEntry"), "romType")).intValue());
                    for (int i = 1; i < pokes.length; i++)
                    {
                        com.dabomstew.pkrandom.pokemon.Pokemon p = pokes[i];
                        int file = i <= Gen5Constants.pokemonCount ? i : i + formes;
                        if (p == null || file >= narc.files.size()) continue;
                        byte[] d = narc.files.get(file);
                        if (p.primaryType == com.dabomstew.pkrandom.pokemon.Type.FAIRY) d[6] = (byte) FAIRY;
                        if (p.secondaryType == com.dabomstew.pkrandom.pokemon.Type.FAIRY || (p.secondaryType == null && p.primaryType == com.dabomstew.pkrandom.pokemon.Type.FAIRY)) d[7] = (byte) FAIRY;
                    }
                }
            }
            catch (IOException e) { throw e; }
            catch (Exception e) { throw new IllegalStateException("couldn't keep the Fairy type: " + e); }
        super.writeNARC(name, narc);
    }
}

// "Easier evolutions" (makeEvolutionsEasier) in a SoulLink Nuzlocke: trade evolutions - plain, holding an item, and
// Karrablast / Shelmet - of Pokemon that have no other evolution evolve on the next level-up, no item and no partner Pokemon needed (UPR makes them Lv 37 /
// level up holding the item / level up with the other one in the party). The trade evolutions are noted before UPR's
// removeImpossibleEvolutions (it changes the same Evolution objects in place) and turned into "level 1" after it.
// UPR's own condenseLevelEvolutions(40, 30) still runs after this: fully evolved by Lv 40 (stones stay stones).
class EasyEvos
{
    static final List<String[]> done = new ArrayList<String[]>();   // from / to names, for the spoiler log

    static RomHandler create(RomHandler.Factory f, Random r)
    {
        if (f instanceof Gen7RomHandler.Factory) return new Gen7RomHandler(r) { @Override public void removeImpossibleEvolutions(Settings s) { List<Evolution> t = trades(this, s); super.removeImpossibleEvolutions(s); instant(t); } };
        if (f instanceof Gen6RomHandler.Factory) return new Gen6RomHandler(r) { @Override public void removeImpossibleEvolutions(Settings s) { List<Evolution> t = trades(this, s); super.removeImpossibleEvolutions(s); instant(t); } };
        if (f instanceof Gen4RomHandler.Factory) return new Gen4RomHandler(r) { @Override public void removeImpossibleEvolutions(Settings s) { List<Evolution> t = trades(this, s); super.removeImpossibleEvolutions(s); instant(t); } };
        if (f instanceof Gen3RomHandler.Factory) return new Gen3RomHandler(r) { @Override public void removeImpossibleEvolutions(Settings s) { List<Evolution> t = trades(this, s); super.removeImpossibleEvolutions(s); instant(t); } };
        if (f instanceof Gen2RomHandler.Factory) return new Gen2RomHandler(r) { @Override public void removeImpossibleEvolutions(Settings s) { List<Evolution> t = trades(this, s); super.removeImpossibleEvolutions(s); instant(t); } };
        if (f instanceof Gen1RomHandler.Factory) return new Gen1RomHandler(r) { @Override public void removeImpossibleEvolutions(Settings s) { List<Evolution> t = trades(this, s); super.removeImpossibleEvolutions(s); instant(t); } };
        return f.create(r);
    }

    static List<Evolution> trades(RomHandler h, Settings s)
    {
        List<Evolution> l = new ArrayList<Evolution>();
        if (!s.isMakeEvolutionsEasier()) return l;
        for (Pokemon p : h.getPokemonInclFormes())
            // only a Pokemon's one evolution: with another branch (Slowpoke, Poliwhirl, Clamperl) "next level-up" would always
            // pick this one, so those keep UPR's way (a stone / levelling up holding the item) and stay a choice
            if (p != null && p.evolutionsFrom.size() == 1) for (Evolution e : p.evolutionsFrom)
                if (e.type == EvolutionType.TRADE || e.type == EvolutionType.TRADE_ITEM || e.type == EvolutionType.TRADE_SPECIAL) l.add(e);
        return l;
    }

    static void instant(List<Evolution> l)
    {
        int n = 0;
        for (final Evolution e : l)
        {
            // an item trade became two entries (holding it by day / by night): keep one
            java.util.function.Predicate<Evolution> twin = x -> x != e && x.from == e.from && x.to == e.to
                && (x.type == EvolutionType.LEVEL_ITEM_DAY || x.type == EvolutionType.LEVEL_ITEM_NIGHT || x.type == EvolutionType.LEVEL_WITH_OTHER || x.type == EvolutionType.LEVEL);
            e.from.evolutionsFrom.removeIf(twin);
            e.to.evolutionsTo.removeIf(twin);
            e.type = EvolutionType.LEVEL; e.extraInfo = 1; e.level = 1;
            done.add(new String[] { e.from.fullName(), e.to.fullName() });
            n++;
        }
        if (n > 0) System.out.println("easy trade evolutions: " + n + " now evolve on the next level-up");
    }
}
