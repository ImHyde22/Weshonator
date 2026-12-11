// Weshonator 3000 – emulator settings (emulator.ini) and input: keyboard, XInput (Xbox) and every other game
// controller Windows knows (PS4 / PS5 DualSense, Switch Pro, generic USB pads) through winmm's joystick API.
// Built with app_launcher.cs (C# 5, .NET Framework 4).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

class EmuSettings
{
    // DS buttons in the order the controls dialog shows them, with their libretro joypad bit (16 = our fast-forward)
    // (16+ are Weshonator's own: fast-forward while held, speed toggle, quick save, quick load – never sent to the game)
    // 3DS: the D-pad ("Up"…) and the Circle Pad are separate (a DS game takes the Circle Pad as its D-pad too); ZL / ZR
    // are libretro's L2 / R2. Turbo A / B fire the button over and over while held (text, menus)
    public static readonly string[] Buttons = { "A", "B", "X", "Y", "L", "R", "ZL", "ZR", "Start", "Select", "Up", "Down", "Left", "Right",
                                                "Circle Pad Up", "Circle Pad Down", "Circle Pad Left", "Circle Pad Right",
                                                "Fast-forward (hold)", "Speed toggle", "Change fast speed", "Turbo A (hold)", "Turbo B (hold)",
                                                "Mute (toggle)", "Quick save", "Quick load" };
    public static readonly int[] Bits = { 8, 0, 9, 1, 10, 11, 12, 13, 3, 2, 4, 5, 6, 7, 21, 22, 23, 24, 16, 17, 20, 25, 26, 27, 18, 19 };
    public static readonly string[] CircleButtons = { "Circle Pad Up", "Circle Pad Down", "Circle Pad Left", "Circle Pad Right" };
    public const int Unlimited = 99;                             // as fast as the PC can run it
    public static readonly int[] FastSpeeds = { 2, 3, 4, 6, 8, 10, 12, 16, 20, Unlimited };
    public static int Fast(int v) { foreach (int f in FastSpeeds) if (v <= f) return f; return Unlimited; }

    public int Volume = 60;                                     // 0..100
    public bool Smooth = false;                                 // smooth scaling instead of sharp pixels
    public bool Sidebar = true;                                 // the run panel next to the game
    public int FastSpeed = 3;                                   // fast-forward / speed toggle: 2-20x or 99 = unlimited
    // what fast-forward sounds like: stretch (all of it, squeezed – sped up), chunks (normal speed, skipping ahead to catch
    // up), music (the game's music at normal speed from its own files – 3DS; DS games: like chunks), mute
    public static readonly string[] FastSounds = { "stretch", "chunks", "music", "mute" };
    public string FastSound = "stretch";
    public List<int> FastCycle = new List<int>(FastSpeeds);     // the speeds "Change fast speed" goes through
    public Dictionary<string, string> Core = new Dictionary<string, string>();
    public Dictionary<string, List<string>> Bind = new Dictionary<string, List<string>>();
    public readonly object Lock = new object();
    public int Version;                                         // bumped on every change (the emulator re-reads core options)

    static string File_ { get { return Path.Combine(Paths.Home, "emulator.ini"); } }

    public void Defaults()
    {
        Core = new Dictionary<string, string> {
            { "melonds_show_cursor", "disabled" }, { "melonds_screen_layout1", "top-bottom" }, { "melonds_number_of_screen_layouts", "1" },
            { "melonds_screen_gap", "0" }, { "melonds_firmware_language", "en" }, { "melonds_show_current_layout", "disabled" },
            { "melonds_render_mode", "opengl" },                         // graphics card: ~40% faster fast-forward; CPU if OpenGL fails
            { "citra_graphics_api", "OpenGL" }, { "citra_resolution_factor", "1" },
            { "citra_is_new_3ds", "New 3DS" } };                            // like souldew (also the core's default)
        Bind = new Dictionary<string, List<string>>();
        Action<string, string> b = (btn, tokens) => Bind[btn] = tokens.Split(' ').ToList();
        // keyboard · Xbox (XInput, Nintendo layout: right button = A) · other pads (PlayStation layout: Circle = A, Cross = B)
        b("A", "K:X X:B J:B2"); b("B", "K:Z X:A J:B1"); b("X", "K:S X:Y J:B3"); b("Y", "K:A X:X J:B0");
        b("L", "K:Q X:LB J:B4"); b("R", "K:W X:RB J:B5"); b("Start", "K:Return X:Start J:B9"); b("Select", "K:Back K:ShiftKey X:Back J:B8");
        b("Up", "K:I X:Up J:POV-Up"); b("Down", "K:K X:Down J:POV-Down"); b("Left", "K:J X:Left J:POV-Left"); b("Right", "K:L X:Right J:POV-Right");
        b("Circle Pad Up", "K:Up X:LS-Up J:Y-"); b("Circle Pad Down", "K:Down X:LS-Down J:Y+");
        b("Circle Pad Left", "K:Left X:LS-Left J:X-"); b("Circle Pad Right", "K:Right X:LS-Right J:X+");
        b("ZL", ""); b("ZR", "");
        b("Fast-forward (hold)", "K:Tab X:RT J:B7"); b("Speed toggle", "K:Space X:LS J:B10"); b("Change fast speed", "K:E X:RS J:B11");
        b("Turbo A (hold)", "K:C X:LT J:B6"); b("Turbo B (hold)", "K:V"); b("Mute (toggle)", "K:M");
        b("Quick save", "K:F5"); b("Quick load", "K:F8");
        foreach (string k in Bind.Keys.ToList()) Bind[k] = Bind[k].Where(x => x.Length > 0).ToList();
    }

    // ready-made layouts: one side (keyboard or controller) at a time, the other side stays as it is
    public static readonly string[] KeyPresets = { "Arrows move · Z/X/A/S", "WASD move · J/K/U/I", "Arrows move · numpad-free laptop" };
    public static readonly string[] PadPresets = { "Xbox – Nintendo layout (right = A)", "Xbox – same spots (bottom = A)",
                                                   "PlayStation – Nintendo layout (Circle = A)", "PlayStation – same spots (Cross = A)" };
    public void KeyPreset(int i)
    {
        Dictionary<string, string> k;
        if (i == 1) k = new Dictionary<string, string> {
            { "A", "K" }, { "B", "J" }, { "X", "I" }, { "Y", "U" }, { "L", "Q" }, { "R", "E" }, { "ZL", "D1" }, { "ZR", "D3" }, { "Start", "Return" }, { "Select", "Back" },
            { "Up", "Up" }, { "Down", "Down" }, { "Left", "Left" }, { "Right", "Right" },
            { "Circle Pad Up", "W" }, { "Circle Pad Down", "S" }, { "Circle Pad Left", "A" }, { "Circle Pad Right", "D" },
            { "Fast-forward (hold)", "ShiftKey" }, { "Speed toggle", "Space" }, { "Change fast speed", "Tab" }, { "Turbo A (hold)", "L" }, { "Turbo B (hold)", "H" },
            { "Mute (toggle)", "M" }, { "Quick save", "F5" }, { "Quick load", "F8" } };
        else if (i == 2) k = new Dictionary<string, string> {
            { "A", "X" }, { "B", "Z" }, { "X", "S" }, { "Y", "A" }, { "L", "Q" }, { "R", "W" }, { "ZL", "D1" }, { "ZR", "D2" }, { "Start", "Return" }, { "Select", "Back" },
            { "Up", "T" }, { "Down", "G" }, { "Left", "F" }, { "Right", "H" },
            { "Circle Pad Up", "Up" }, { "Circle Pad Down", "Down" }, { "Circle Pad Left", "Left" }, { "Circle Pad Right", "Right" },
            { "Fast-forward (hold)", "Tab" }, { "Speed toggle", "Space" }, { "Change fast speed", "E" }, { "Turbo A (hold)", "C" }, { "Turbo B (hold)", "V" },
            { "Mute (toggle)", "M" }, { "Quick save", "F5" }, { "Quick load", "F8" } };
        else k = new Dictionary<string, string> {
            { "A", "X" }, { "B", "Z" }, { "X", "S" }, { "Y", "A" }, { "L", "Q" }, { "R", "W" }, { "ZL", "D1" }, { "ZR", "D2" }, { "Start", "Return" }, { "Select", "Back" },
            { "Up", "I" }, { "Down", "K" }, { "Left", "J" }, { "Right", "L" },
            { "Circle Pad Up", "Up" }, { "Circle Pad Down", "Down" }, { "Circle Pad Left", "Left" }, { "Circle Pad Right", "Right" },
            { "Fast-forward (hold)", "Tab" }, { "Speed toggle", "Space" }, { "Change fast speed", "E" }, { "Turbo A (hold)", "C" }, { "Turbo B (hold)", "V" },
            { "Mute (toggle)", "M" }, { "Quick save", "F5" }, { "Quick load", "F8" } };
        lock (Lock)
            foreach (string b in Buttons)
            {
                List<string> l = (Bind.ContainsKey(b) ? Bind[b] : new List<string>()).Where(x => !x.StartsWith("K:")).ToList();
                if (k.ContainsKey(b)) l.Insert(0, "K:" + k[b]);
                Bind[b] = l;
            }
    }
    public void PadPreset(int i)
    {
        bool ps = i >= 2, nin = i == 0 || i == 2;
        // Xbox: X:A bottom, X:B right, X:X left, X:Y top · PlayStation (winmm): B0 Square, B1 Cross, B2 Circle, B3 Triangle
        string bottom = ps ? "J:B1" : "X:A", right = ps ? "J:B2" : "X:B", left = ps ? "J:B0" : "X:X", top = ps ? "J:B3" : "X:Y";
        Dictionary<string, string> m = new Dictionary<string, string> {
            { "A", nin ? right : bottom }, { "B", nin ? bottom : right }, { "X", nin ? top : left }, { "Y", nin ? left : top },
            { "L", ps ? "J:B4" : "X:LB" }, { "R", ps ? "J:B5" : "X:RB" }, { "Start", ps ? "J:B9" : "X:Start" }, { "Select", ps ? "J:B8" : "X:Back" },
            { "Up", ps ? "J:POV-Up" : "X:Up" }, { "Down", ps ? "J:POV-Down" : "X:Down" }, { "Left", ps ? "J:POV-Left" : "X:Left" }, { "Right", ps ? "J:POV-Right" : "X:Right" },
            { "Circle Pad Up", ps ? "J:Y-" : "X:LS-Up" }, { "Circle Pad Down", ps ? "J:Y+" : "X:LS-Down" },
            { "Circle Pad Left", ps ? "J:X-" : "X:LS-Left" }, { "Circle Pad Right", ps ? "J:X+" : "X:LS-Right" },
            { "Fast-forward (hold)", ps ? "J:B7" : "X:RT" }, { "Turbo A (hold)", ps ? "J:B6" : "X:LT" },
            { "Speed toggle", ps ? "J:B10" : "X:LS" }, { "Change fast speed", ps ? "J:B11" : "X:RS" } };
        string side = ps ? "J:" : "X:";
        lock (Lock)
            foreach (string b in Buttons)
            {
                List<string> l = (Bind.ContainsKey(b) ? Bind[b] : new List<string>()).Where(x => !x.StartsWith(side)).ToList();
                if (m.ContainsKey(b)) l.Add(m[b]);
                Bind[b] = l;
            }
    }

    public static EmuSettings Load()
    {
        EmuSettings s = new EmuSettings();
        s.Defaults();
        try
        {
            if (!File.Exists(File_)) return s;
            Dictionary<string, List<string>> bind = new Dictionary<string, List<string>>();
            foreach (string line in File.ReadAllLines(File_))
            {
                int eq = line.IndexOf('=');
                if (eq < 0) continue;
                string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                int num; bool isNum = int.TryParse(v, out num);
                if (k == "volume") { if (isNum) s.Volume = Math.Max(0, Math.Min(100, num)); }
                else if (k == "smooth") s.Smooth = v == "1";
                else if (k == "fastsound") { if (Array.IndexOf(FastSounds, v) >= 0) s.FastSound = v; }
                else if (k == "sidebar") s.Sidebar = v == "1";
                else if (k == "fastspeed") { if (isNum) s.FastSpeed = Fast(num); }
                else if (k == "fastcycle") { List<int> c = v.Split(',').Select(x => { int n; return int.TryParse(x, out n) ? Fast(n) : 0; }).Where(n => n > 0).Distinct().OrderBy(n => n).ToList(); if (c.Count > 0) s.FastCycle = c; }
                else if (k.StartsWith("core.")) s.Core[k.Substring(5)] = v;
                else if (k.StartsWith("bind.")) bind[k.Substring(5)] = v.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            }
            if (bind.ContainsKey("Fast-forward") && !bind.ContainsKey("Fast-forward (hold)")) bind["Fast-forward (hold)"] = bind["Fast-forward"];
            if (bind.ContainsKey("Up") && !bind.ContainsKey("Circle Pad Up"))
            {   // from before the D-pad and the Circle Pad were separate: the directions moved the Circle Pad – keep that for the
                // keys and sticks, the controllers' D-pads stay on the D-pad
                string[] dirs = { "Up", "Down", "Left", "Right" };
                for (int d = 0; d < 4; d++)
                {
                    List<string> l = bind.ContainsKey(dirs[d]) ? bind[dirs[d]] : new List<string>();
                    bind[CircleButtons[d]] = l.Where(x => x.StartsWith("K:") || x.StartsWith("X:LS-") || (x.StartsWith("J:") && x.Length == 4)).ToList();
                    bind[dirs[d]] = l.Where(x => x == "X:" + dirs[d] || x.StartsWith("J:POV-")).ToList();
                }
            }
            foreach (KeyValuePair<string, List<string>> kv in bind) if (Buttons.Contains(kv.Key)) s.Bind[kv.Key] = kv.Value;
        }
        catch (Exception e) { Log.Write("emulator settings unreadable: " + e.Message); }
        return s;
    }

    static readonly object WriteLock = new object();
    public void Save()
    {
        try
        {
            List<string> l = new List<string> { "volume=" + Volume, "smooth=" + (Smooth ? 1 : 0), "sidebar=" + (Sidebar ? 1 : 0), "fastspeed=" + FastSpeed, "fastcycle=" + string.Join(",", FastCycle), "fastsound=" + FastSound };
            lock (Lock)
            {
                foreach (KeyValuePair<string, string> kv in Core) l.Add("core." + kv.Key + "=" + kv.Value);
                foreach (string b in Buttons) l.Add("bind." + b + "=" + string.Join(" ", Bind.ContainsKey(b) ? Bind[b] : new List<string>()));
            }
            // one writer at a time (the game, websocket and window threads all save), through a .tmp so a crash mid-write
            // never leaves a half file (which would bring back every default)
            lock (WriteLock) { Paths.WriteSafe(File_, string.Join(Environment.NewLine, l) + Environment.NewLine); }
        }
        catch (Exception e) { Log.Write("emulator settings not saved: " + e.Message); }
    }

    public void Changed() { Version++; Save(); }

    // a readable name for a binding token, for the controls dialog
    public static string Describe(string t)
    {
        if (t.StartsWith("K:")) { string k = t.Substring(2); return k == "Return" ? "Enter" : k == "Back" ? "Backspace" : k == "ShiftKey" ? "Shift" : k == "Next" ? "PgDn" : k; }
        Func<string, string> arrow = d => d == "Up" ? "↑" : d == "Down" ? "↓" : d == "Left" ? "←" : d == "Right" ? "→" : d;
        if (t.StartsWith("X:LS-")) return "Xbox stick " + arrow(t.Substring(5));
        if (t.StartsWith("X:")) { string x = t.Substring(2); return "Xbox " + (x == "Up" || x == "Down" || x == "Left" || x == "Right" ? arrow(x) : x); }
        if (t.StartsWith("J:B")) return "Pad " + (int.Parse(t.Substring(3)) + 1);
        if (t.StartsWith("J:POV-")) return "Pad " + arrow(t.Substring(6));
        if (t.StartsWith("J:")) return "Pad stick " + (t == "J:Y-" ? "↑" : t == "J:Y+" ? "↓" : t == "J:X-" ? "←" : t == "J:X+" ? "→" : t.Substring(2));
        return t;
    }
}

// one snapshot of every input device; evaluated against the bindings once per frame
class InputState
{
    public HashSet<Keys> Keys = new HashSet<Keys>();
    public ushort XButtons; public byte LT, RT; public short LX, LY; public bool XPresent;
    public uint JButtons; public List<int> Povs = new List<int>(); public Dictionary<char, int> Axes = new Dictionary<char, int>();

    public bool Pressed(string t)
    {
        if (t.StartsWith("K:")) { Keys k; return Enum.TryParse(t.Substring(2), out k) && Keys.Contains(k); }
        if (t.StartsWith("X:"))
        {
            switch (t.Substring(2))
            {
                case "A": return (XButtons & 0x1000) != 0; case "B": return (XButtons & 0x2000) != 0;
                case "X": return (XButtons & 0x4000) != 0; case "Y": return (XButtons & 0x8000) != 0;
                case "LB": return (XButtons & 0x0100) != 0; case "RB": return (XButtons & 0x0200) != 0;
                case "Start": return (XButtons & 0x0010) != 0; case "Back": return (XButtons & 0x0020) != 0;
                case "LS": return (XButtons & 0x0040) != 0; case "RS": return (XButtons & 0x0080) != 0;
                case "Up": return (XButtons & 0x0001) != 0; case "Down": return (XButtons & 0x0002) != 0;
                case "Left": return (XButtons & 0x0004) != 0; case "Right": return (XButtons & 0x0008) != 0;
                case "LT": return LT > 100; case "RT": return RT > 100;
                case "LS-Up": return LY > 16000; case "LS-Down": return LY < -16000;
                case "LS-Left": return LX < -16000; case "LS-Right": return LX > 16000;
            }
            return false;
        }
        if (t.StartsWith("J:B")) { int b; return int.TryParse(t.Substring(3), out b) && b < 32 && (JButtons & (1u << b)) != 0; }
        if (t.StartsWith("J:POV-"))
        {
            string d = t.Substring(6);
            foreach (int p in Povs)
            {
                if (p < 0) continue;                              // centred
                bool up = p >= 31500 || p <= 4500, right = p >= 4500 && p <= 13500, down = p >= 13500 && p <= 22500, left = p >= 22500 && p <= 31500;
                if ((d == "Up" && up) || (d == "Down" && down) || (d == "Left" && left) || (d == "Right" && right)) return true;
            }
            return false;
        }
        if (t.StartsWith("J:") && t.Length == 4)
        {
            int v; if (!Axes.TryGetValue(t[2], out v)) return false;
            return t[3] == '+' ? v > 52000 : v < 13500;           // 0..65535, centre 32767
        }
        return false;
    }

    // every token that is pressed right now (for "press a button" in the controls dialog)
    public List<string> AllPressed()
    {
        List<string> l = new List<string>();
        foreach (Keys k in Keys) l.Add("K:" + k);
        foreach (string x in new[] { "A", "B", "X", "Y", "LB", "RB", "Start", "Back", "LS", "RS", "Up", "Down", "Left", "Right", "LT", "RT" })
            if (Pressed("X:" + x)) l.Add("X:" + x);
        for (int b = 0; b < 32; b++) if ((JButtons & (1u << b)) != 0) l.Add("J:B" + b);
        foreach (string d in new[] { "Up", "Down", "Left", "Right" }) if (Pressed("J:POV-" + d)) l.Add("J:POV-" + d);
        foreach (KeyValuePair<char, int> a in Axes) { if (a.Value > 52000) l.Add("J:" + a.Key + "+"); if (a.Value < 13500) l.Add("J:" + a.Key + "-"); }
        return l;
    }

    public int Mask(EmuSettings s)
    {
        int m = 0;
        lock (s.Lock)
            for (int i = 0; i < EmuSettings.Buttons.Length; i++)
            {
                List<string> tokens;
                if (s.Bind.TryGetValue(EmuSettings.Buttons[i], out tokens) && tokens.Any(Pressed)) m |= 1 << EmuSettings.Bits[i];
            }
        return m;
    }
}

static class Controllers
{
    // ---- XInput (Xbox controllers) ----
    [StructLayout(LayoutKind.Sequential)] struct XState { public uint Packet; public ushort Buttons; public byte LT, RT; public short LX, LY, RX, RY; }
    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")] static extern int X14(int i, out XState s);
    [DllImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")] static extern int X910(int i, out XState s);
    static int xapi = 0;

    // ---- winmm joysticks (DirectInput devices: PlayStation, Switch Pro, generic pads) ----
    [StructLayout(LayoutKind.Sequential)]
    struct JoyInfoEx { public uint Size, Flags, X, Y, Z, R, U, V, Buttons, ButtonNumber, Pov, Reserved1, Reserved2; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct JoyCaps
    {
        public ushort Mid, Pid; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        public uint XMin, XMax, YMin, YMax, ZMin, ZMax, NumButtons, PeriodMin, PeriodMax, RMin, RMax, UMin, UMax, VMin, VMax, Caps, MaxAxes, NumAxes, MaxButtons;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string RegKey; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string OemVxd;
    }
    [DllImport("winmm.dll")] static extern int joyGetPosEx(uint id, ref JoyInfoEx info);
    [DllImport("winmm.dll")] static extern uint joyGetNumDevs();
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern int joyGetDevCaps(UIntPtr id, ref JoyCaps caps, uint size);

    static List<uint> joys = new List<uint>();
    static DateTime lastScan = DateTime.MinValue;
    public static List<string> Names = new List<string>();

    static void Scan()
    {
        lastScan = DateTime.UtcNow;
        List<uint> found = new List<uint>(); List<string> names = new List<string>();
        uint n = Math.Min(16, joyGetNumDevs());
        for (uint i = 0; i < n; i++)
        {
            JoyInfoEx j = new JoyInfoEx { Size = (uint)Marshal.SizeOf(typeof(JoyInfoEx)), Flags = 0xFF };
            if (joyGetPosEx(i, ref j) != 0) continue;
            JoyCaps c = new JoyCaps();
            string name = joyGetDevCaps((UIntPtr)i, ref c, (uint)Marshal.SizeOf(typeof(JoyCaps))) == 0 ? c.Name : "Controller";
            // Xbox pads show up here too: they're read through XInput instead, so skip them (else one press = two buttons)
            if (name != null && name.IndexOf("xbox", StringComparison.OrdinalIgnoreCase) >= 0) continue;
            found.Add(i); names.Add(name ?? "Controller");
        }
        joys = found; Names = names;
    }

    static readonly object readLock = new object();
    public static InputState Read(HashSet<Keys> keys)
    {
        lock (readLock) return ReadUnlocked(keys);
    }
    static InputState ReadUnlocked(HashSet<Keys> keys)
    {
        InputState s = new InputState();
        if (keys != null) s.Keys = keys;
        // XInput: first connected pad
        for (int pad = 0; pad < 4 && xapi < 2; pad++)
        {
            XState x; int r;
            try { r = xapi == 0 ? X14(pad, out x) : X910(pad, out x); }
            catch (Exception) { xapi++; pad--; continue; }
            if (r != 0) continue;
            s.XPresent = true; s.XButtons |= x.Buttons; s.LT = Math.Max(s.LT, x.LT); s.RT = Math.Max(s.RT, x.RT);
            if (Math.Abs((int)x.LX) > Math.Abs((int)s.LX)) s.LX = x.LX;
            if (Math.Abs((int)x.LY) > Math.Abs((int)s.LY)) s.LY = x.LY;
        }
        // winmm joysticks: re-scan every few seconds (plugging in a pad works while playing)
        if ((DateTime.UtcNow - lastScan).TotalSeconds > 3) Scan();
        foreach (uint id in joys)
        {
            JoyInfoEx j = new JoyInfoEx { Size = (uint)Marshal.SizeOf(typeof(JoyInfoEx)), Flags = 0xFF };
            if (joyGetPosEx(id, ref j) != 0) { lastScan = DateTime.MinValue; continue; }
            s.JButtons |= j.Buttons;
            s.Povs.Add(j.Pov == 0xFFFF ? -1 : (int)j.Pov);
            Action<char, uint> axis = (n, v) => { int old; if (!s.Axes.TryGetValue(n, out old) || Math.Abs((int)v - 32767) > Math.Abs(old - 32767)) s.Axes[n] = (int)v; };
            axis('X', j.X); axis('Y', j.Y);
        }
        return s;
    }
}

// ------------------------------------------------------------------------------------------------ controls dialog
class ControlsDialog : Form
{
    readonly EmuSettings settings;
    readonly Func<HashSet<Keys>> keySnapshot;
    readonly Timer timer = new Timer { Interval = 30 };
    readonly Label live = new Label { AutoSize = true, ForeColor = Color.FromArgb(120, 200, 140), Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) };
    readonly Label pads = new Label { AutoSize = true, ForeColor = Color.Silver };
    readonly Dictionary<string, Button> keyBtn = new Dictionary<string, Button>(), padBtn = new Dictionary<string, Button>();
    string waitFor; bool waitPad; HashSet<string> baseline;
    readonly HashSet<Keys> dialogKeys = new HashSet<Keys>();

    public ControlsDialog(EmuSettings s, Func<HashSet<Keys>> keys)
    {
        settings = s; keySnapshot = keys;
        Text = "Controls – Weshonator 3000";
        BackColor = Color.FromArgb(24, 26, 30); ForeColor = Color.Gainsboro; Font = new Font("Segoe UI", 9.5f);
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; StartPosition = FormStartPosition.CenterParent;
        KeyPreview = true; ShowInTaskbar = false;
        TableLayoutPanel t = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, Padding = new Padding(14), Location = new Point(0, 0) };
        float k = Program.DpiScale();
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130 * k)); t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190 * k)); t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230 * k));
        t.Controls.Add(Head("DS / 3DS button")); t.Controls.Add(Head("Keyboard")); t.Controls.Add(Head("Controller"));
        foreach (string b in EmuSettings.Buttons)
        {
            t.Controls.Add(new Label { Text = b, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 3, 3) });
            Button kb = Make(b, false), pb = Make(b, true);
            keyBtn[b] = kb; padBtn[b] = pb;
            t.Controls.Add(kb); t.Controls.Add(pb);
        }
        FlowLayoutPanel bottom = new FlowLayoutPanel { AutoSize = true, Padding = new Padding(14, 0, 14, 10), FlowDirection = FlowDirection.TopDown };
        bottom.Controls.Add(live); bottom.Controls.Add(pads);
        bottom.Controls.Add(new Label { AutoSize = true, ForeColor = Color.Gray, Text = "Click a box, then press the key or controller button. Esc cancels, Delete clears." });
        FlowLayoutPanel presets = new FlowLayoutPanel { AutoSize = true };
        ComboBox kp = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = (int)(250 * k), BackColor = Color.FromArgb(40, 44, 50), ForeColor = Color.Gainsboro, FlatStyle = FlatStyle.Flat };
        kp.Items.AddRange(EmuSettings.KeyPresets); kp.SelectedIndex = 0;
        Button kpb = Flat("Use for keyboard"); kpb.Click += delegate { settings.KeyPreset(kp.SelectedIndex); settings.Changed(); Refill(); };
        ComboBox pp = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = (int)(270 * k), BackColor = Color.FromArgb(40, 44, 50), ForeColor = Color.Gainsboro, FlatStyle = FlatStyle.Flat };
        pp.Items.AddRange(EmuSettings.PadPresets); pp.SelectedIndex = 0;
        Button ppb = Flat("Use for controller"); ppb.Click += delegate { settings.PadPreset(pp.SelectedIndex); settings.Changed(); Refill(); };
        kp.Margin = pp.Margin = new Padding(3, 10, 3, 3);
        presets.Controls.Add(new Label { Text = "Presets:", AutoSize = true, ForeColor = Color.Gray, Margin = new Padding(3, 13, 3, 3) });
        presets.Controls.Add(kp); presets.Controls.Add(kpb); presets.Controls.Add(pp); presets.Controls.Add(ppb);
        bottom.Controls.Add(presets);
        FlowLayoutPanel row = new FlowLayoutPanel { AutoSize = true };
        Button reset = Flat("Reset to defaults"); reset.Click += delegate { lock (settings.Lock) { Dictionary<string, string> core = settings.Core; int v = settings.Volume; settings.Defaults(); settings.Core = core; settings.Volume = v; } settings.Changed(); Refill(); };
        Button close = Flat("Done"); close.Click += delegate { Close(); };
        row.Controls.Add(reset); row.Controls.Add(close);
        bottom.Controls.Add(row);
        Panel scroll = new Panel { AutoScroll = true, Location = new Point(0, 0) };
        scroll.Controls.Add(t);
        Controls.Add(scroll); Controls.Add(bottom);
        Refill();
        // lay out by hand: the table on top (scrolls when the screen is too short), the rest below it, window just big enough
        Size ts = t.GetPreferredSize(Size.Empty);
        t.Size = ts;
        Size bs = bottom.GetPreferredSize(Size.Empty);
        int room = Screen.FromPoint(Cursor.Position).WorkingArea.Height - bs.Height - 90;
        int th = Math.Min(ts.Height, Math.Max(200, room));
        scroll.Size = new Size(ts.Width + (th < ts.Height ? SystemInformation.VerticalScrollBarWidth : 0), th);
        bottom.Location = new Point(0, th);
        bottom.Size = new Size(Math.Max(bs.Width, scroll.Width), bs.Height + 20);
        ClientSize = new Size(Math.Max(scroll.Width, bs.Width), th + bs.Height + 20);
        timer.Tick += delegate { Tick(); };
        timer.Start();
    }

    Label Head(string s) { return new Label { Text = s, AutoSize = true, ForeColor = Color.Gray, Margin = new Padding(3, 3, 3, 6) }; }
    Button Flat(string s)
    {
        Button b = new Button { Text = s, AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(40, 44, 50), ForeColor = Color.Gainsboro, Margin = new Padding(3, 8, 6, 3) };
        b.FlatAppearance.BorderColor = Color.FromArgb(70, 75, 85);
        return b;
    }
    Button Make(string btn, bool pad)
    {
        Button b = Flat("");
        b.AutoSize = false; b.Width = pad ? 222 : 182; b.Height = 28; b.Margin = new Padding(3, 2, 3, 2); b.TextAlign = ContentAlignment.MiddleLeft;
        b.Click += delegate { waitFor = btn; waitPad = pad; baseline = new HashSet<string>(Controllers.Read(null).AllPressed()); Refill(); };
        return b;
    }
    void Refill()
    {
        lock (settings.Lock)
            foreach (string b in EmuSettings.Buttons)
            {
                List<string> l = settings.Bind.ContainsKey(b) ? settings.Bind[b] : new List<string>();
                keyBtn[b].Text = waitFor == b && !waitPad ? "  press a key…" : "  " + string.Join(", ", l.Where(x => x.StartsWith("K:")).Select(EmuSettings.Describe));
                padBtn[b].Text = waitFor == b && waitPad ? "  press a controller button…" : "  " + string.Join(", ", l.Where(x => !x.StartsWith("K:")).Select(EmuSettings.Describe));
                keyBtn[b].BackColor = waitFor == b && !waitPad ? Color.FromArgb(60, 90, 140) : Color.FromArgb(40, 44, 50);
                padBtn[b].BackColor = waitFor == b && waitPad ? Color.FromArgb(60, 90, 140) : Color.FromArgb(40, 44, 50);
            }
    }

    void SetBinding(string btn, string token, bool pad)
    {
        lock (settings.Lock)
        {
            List<string> l = settings.Bind.ContainsKey(btn) ? settings.Bind[btn] : new List<string>();
            // one key per button on the keyboard side; on the controller side the new input replaces the pad (J:) or Xbox (X:) binding
            if (!pad) l = l.Where(x => !x.StartsWith("K:")).ToList();
            else l = l.Where(x => !x.StartsWith(token.Substring(0, 2))).ToList();
            if (token != null) l.Add(token);
            settings.Bind[btn] = l;
        }
        settings.Changed();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        Keys k = keyData & Keys.KeyCode;
        if (waitFor != null)
        {
            if (k == Keys.Escape) { waitFor = null; Refill(); return true; }
            if (k == Keys.Delete)
            {
                lock (settings.Lock)
                    if (settings.Bind.ContainsKey(waitFor))
                        settings.Bind[waitFor] = settings.Bind[waitFor].Where(x => waitPad ? x.StartsWith("K:") : !x.StartsWith("K:")).ToList();
                settings.Changed(); waitFor = null; Refill(); return true;
            }
            if (!waitPad) { SetBinding(waitFor, "K:" + k, false); waitFor = null; Refill(); return true; }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }
    protected override void OnKeyDown(KeyEventArgs e) { dialogKeys.Add(e.KeyCode); base.OnKeyDown(e); }
    protected override void OnKeyUp(KeyEventArgs e) { dialogKeys.Remove(e.KeyCode); base.OnKeyUp(e); }

    void Tick()
    {
        InputState s = Controllers.Read(new HashSet<Keys>(dialogKeys));
        if (waitFor != null && waitPad)
        {
            string hit = s.AllPressed().FirstOrDefault(x => !x.StartsWith("K:") && !baseline.Contains(x));
            if (hit != null) { SetBinding(waitFor, hit, true); waitFor = null; Refill(); }
            else baseline.IntersectWith(s.AllPressed());           // released inputs may count again
        }
        int m = s.Mask(settings);
        List<string> on = new List<string>();
        for (int i = 0; i < EmuSettings.Buttons.Length; i++) if ((m & (1 << EmuSettings.Bits[i])) != 0) on.Add(EmuSettings.Buttons[i]);
        live.Text = "Pressed now: " + (on.Count > 0 ? string.Join(", ", on) : "—");
        pads.Text = "Controllers: " + (s.XPresent ? "Xbox controller" : "") + (s.XPresent && Controllers.Names.Count > 0 ? ", " : "") +
                    string.Join(", ", Controllers.Names) + (!s.XPresent && Controllers.Names.Count == 0 ? "none found" : "");
    }

    protected override void OnFormClosed(FormClosedEventArgs e) { timer.Stop(); base.OnFormClosed(e); }
}
