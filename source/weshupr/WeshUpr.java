// Weshonator's own small front end for Universal Pokemon Randomizer ZX (GPLv3, separate jar).
//   java -cp WeshUpr.jar;PokeRandoZX.jar WeshUpr <rom> <outDir> <settings.properties> <seed> <log.txt> [update]
// Settings are key=value lines named after UPR's Settings fields; everything else stays at UPR's default.
// The game is written as a LayeredFS folder (only the changed files), which is much faster than a full .cxi.
import com.dabomstew.pkrandom.*;
import com.dabomstew.pkrandom.romhandlers.*;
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
        for (RomHandler.Factory f : fs) if (f.isLoadable(rom)) { h = f.create(RandomSource.instance()); break; }
        if (h == null) { System.out.println("ERROR unsupported rom"); System.exit(2); }
        if (!h.loadRom(rom)) { System.out.println("ERROR could not load rom"); System.exit(2); }
        if (a.length > 5 && !h.loadGameUpdate(a[5])) { System.out.println("ERROR could not load update"); System.exit(2); }
        System.out.println("loaded " + h.getROMName() + " in " + (System.currentTimeMillis() - t0) + " ms");
        s.setRomName(h.getROMName());
        s.tweakForRom(h);

        ResourceBundle bundle = ResourceBundle.getBundle("com/dabomstew/pkrandom/newgui/Bundle");
        boolean dir = h.generationOfPokemon() >= 6 && System.getenv("WESH_FULLROM") == null;    // 3DS: LayeredFS folder
        ByteArrayOutputStream log = new ByteArrayOutputStream();
        PrintStream ps = new PrintStream(log, false, "UTF-8");
        new Randomizer(s, h, bundle, dir).randomize(outDir, ps, seed);
        ps.close();
        try (FileOutputStream o = new FileOutputStream(logPath)) { o.write(log.toByteArray()); }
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
