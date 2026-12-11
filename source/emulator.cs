// Weshonator 3000 – built-in emulator: a small libretro frontend. Loads an emulator core (DS: melonDS DS), runs the
// game on its own thread and shows it in a window, with sound (waveOut), keyboard / XInput gamepad, the mouse as the
// touch screen, and the game's battery save next to the ROM ("<rom>.sav", where souldew keeps it too).
// Run as its own process ("Weshonator 3000.exe --play <rom>") so a core crash can't take the tray down.
// Built with app_launcher.cs (C# 5, .NET Framework 4).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

// ------------------------------------------------------------------------------------------------ 3DS pipeline list
// A souldew run's save folder is shared with souldew, and so is Azahar's Vulkan cache in it. Its pipeline list
// (shaders/vulkan/transferable/<title>_pl.vkch: which pipelines to build at start) only fits the Azahar version that
// wrote it, so souldew's emulator and ours throw each other's list away. Weshonator keeps its own list: put in place
// while our game runs, souldew's back when it ends. (The shaders and the driver's pipeline cache next to it are shared.)
static class PipelineList
{
    static string Shared(string saveDir) { return Path.Combine(saveDir, "Azahar", "shaders", "vulkan", "transferable"); }
    static string Ours(string saveDir)
    {
        string id = BitConverter.ToString(System.Security.Cryptography.SHA1.Create().ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath(saveDir).TrimEnd('\\').ToLowerInvariant()))).Replace("-", "").Substring(0, 12);
        return Path.Combine(Paths.Home, "3ds-pipelines", id);
    }
    // before the core starts: souldew's lists aside, ours in place
    public static void SwapIn(string saveDir)
    {
        try
        {
            string shared = Shared(saveDir), ours = Ours(saveDir), theirs = Path.Combine(ours, "souldew");
            Directory.CreateDirectory(shared);
            if (Directory.Exists(theirs))
            {   // the last game didn't end properly: the lists in place are ours
                foreach (string f in Directory.GetFiles(shared, "*_pl.vkch")) File.Copy(f, Path.Combine(ours, Path.GetFileName(f)), true);
            }
            else
            {
                Directory.CreateDirectory(theirs);
                foreach (string f in Directory.GetFiles(shared, "*_pl.vkch")) File.Copy(f, Path.Combine(theirs, Path.GetFileName(f)), true);
                File.WriteAllText(Path.Combine(theirs, "saved.txt"), DateTime.Now.ToString("s"));
                // the first time: start from what's there (if it's souldew's, our emulator just starts a new one)
                if (Directory.GetFiles(ours, "*_pl.vkch").Length == 0)
                    foreach (string f in Directory.GetFiles(shared, "*_pl.vkch")) File.Copy(f, Path.Combine(ours, Path.GetFileName(f)), true);
            }
            foreach (string f in Directory.GetFiles(shared, "*_pl.vkch")) File.Delete(f);
            foreach (string f in Directory.GetFiles(ours, "*_pl.vkch")) File.Copy(f, Path.Combine(shared, Path.GetFileName(f)), true);
        }
        catch (Exception e) { Log.Write("3DS pipeline list (start): " + e.Message); }
    }
    // after the core has closed: ours saved, souldew's back
    public static void SwapOut(string saveDir)
    {
        try
        {
            string shared = Shared(saveDir), ours = Ours(saveDir), theirs = Path.Combine(ours, "souldew");
            if (!Directory.Exists(theirs) || !File.Exists(Path.Combine(theirs, "saved.txt"))) return;
            foreach (string f in Directory.GetFiles(shared, "*_pl.vkch")) { File.Copy(f, Path.Combine(ours, Path.GetFileName(f)), true); File.Delete(f); }
            foreach (string f in Directory.GetFiles(theirs, "*_pl.vkch")) File.Copy(f, Path.Combine(shared, Path.GetFileName(f)), true);
            Directory.Delete(theirs, true);
        }
        catch (Exception e) { Log.Write("3DS pipeline list (end): " + e.Message); }
    }
}

// ------------------------------------------------------------------------------------------------ libretro core
class RetroCore : IDisposable
{
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr LoadLibrary(string path);
    [DllImport("kernel32", CharSet = CharSet.Ansi, ExactSpelling = true)] static extern IntPtr GetProcAddress(IntPtr h, string name);
    [DllImport("kernel32")] static extern bool FreeLibrary(IntPtr h);
    [DllImport("kernel32")] static extern bool SetDllDirectory(string path);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] public delegate bool EnvFn(uint cmd, IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void VideoFn(IntPtr data, uint w, uint h, UIntPtr pitch);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void AudioFn(short l, short r);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate UIntPtr AudioBatchFn(IntPtr data, UIntPtr frames);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void PollFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate short StateFn(uint port, uint device, uint index, uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void LogFn(int level, IntPtr fmt);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void VoidFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate uint UintFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void SetCbFn(IntPtr cb);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void InfoFn(IntPtr info);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] delegate bool LoadFn(IntPtr gameInfo);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr MemDataFn(uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate UIntPtr MemSizeFn(uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void PortFn(uint port, uint device);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate UIntPtr SerSizeFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] delegate bool SerFn(IntPtr data, UIntPtr size);

    [StructLayout(LayoutKind.Sequential)] public struct SystemInfo { public IntPtr Name, Version, Extensions; [MarshalAs(UnmanagedType.I1)] public bool NeedFullpath; [MarshalAs(UnmanagedType.I1)] public bool BlockExtract; }
    [StructLayout(LayoutKind.Sequential)] public struct Geometry { public uint BaseWidth, BaseHeight, MaxWidth, MaxHeight; public float Aspect; }
    [StructLayout(LayoutKind.Sequential)] public struct AvInfo { public Geometry Geometry; public double Fps, SampleRate; }
    [StructLayout(LayoutKind.Sequential)] struct GameInfo { public IntPtr Path, Data; public UIntPtr Size; public IntPtr Meta; }

    readonly IntPtr lib;
    readonly VoidFn init, deinit, run, reset, unload;
    readonly InfoFn sysInfo, avInfo;
    readonly LoadFn load;
    readonly MemDataFn memData;
    readonly MemSizeFn memSize;
    readonly PortFn setPort;
    readonly SerSizeFn serSize; readonly SerFn ser, unser;
    readonly List<object> keepAlive = new List<object>();        // delegates handed to native code must not be collected
    readonly List<IntPtr> allocs = new List<IntPtr>();
    public AvInfo Av;
    public string Name = "";
    public bool NeedFullpath;                                   // the core reads the game file itself (3DS: GBs)

    T Fn<T>(string name) where T : class
    {
        IntPtr p = GetProcAddress(lib, name);
        if (p == IntPtr.Zero) throw new InvalidDataException("the emulator core has no " + name);
        return Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
    }

    public RetroCore(string dll)
    {
        SetDllDirectory(Path.GetDirectoryName(dll));
        lib = LoadLibrary(dll);
        if (lib == IntPtr.Zero) throw new InvalidDataException("couldn't load the emulator core (" + Marshal.GetLastWin32Error() + ")");
        if (Fn<UintFn>("retro_api_version")() != 1) throw new InvalidDataException("unsupported libretro version");
        init = Fn<VoidFn>("retro_init"); deinit = Fn<VoidFn>("retro_deinit"); run = Fn<VoidFn>("retro_run");
        reset = Fn<VoidFn>("retro_reset"); unload = Fn<VoidFn>("retro_unload_game");
        sysInfo = Fn<InfoFn>("retro_get_system_info"); avInfo = Fn<InfoFn>("retro_get_system_av_info");
        load = Fn<LoadFn>("retro_load_game"); memData = Fn<MemDataFn>("retro_get_memory_data");
        memSize = Fn<MemSizeFn>("retro_get_memory_size"); setPort = Fn<PortFn>("retro_set_controller_port_device");
        serSize = Fn<SerSizeFn>("retro_serialize_size"); ser = Fn<SerFn>("retro_serialize"); unser = Fn<SerFn>("retro_unserialize");
        IntPtr si = Marshal.AllocHGlobal(64);
        try { sysInfo(si); SystemInfo s = (SystemInfo)Marshal.PtrToStructure(si, typeof(SystemInfo)); Name = Marshal.PtrToStringAnsi(s.Name) + " " + Marshal.PtrToStringAnsi(s.Version); NeedFullpath = s.NeedFullpath; }
        finally { Marshal.FreeHGlobal(si); }
    }

    public void SetCallbacks(EnvFn env, VideoFn video, AudioFn audio, AudioBatchFn batch, PollFn poll, StateFn state)
    {
        keepAlive.AddRange(new object[] { env, video, audio, batch, poll, state });
        Fn<SetCbFn>("retro_set_environment")(Marshal.GetFunctionPointerForDelegate(env));
        Fn<SetCbFn>("retro_set_video_refresh")(Marshal.GetFunctionPointerForDelegate(video));
        Fn<SetCbFn>("retro_set_audio_sample")(Marshal.GetFunctionPointerForDelegate(audio));
        Fn<SetCbFn>("retro_set_audio_sample_batch")(Marshal.GetFunctionPointerForDelegate(batch));
        Fn<SetCbFn>("retro_set_input_poll")(Marshal.GetFunctionPointerForDelegate(poll));
        Fn<SetCbFn>("retro_set_input_state")(Marshal.GetFunctionPointerForDelegate(state));
    }

    public void Keep(object o) { keepAlive.Add(o); }
    public IntPtr Utf8(string s)
    {
        byte[] b = Encoding.UTF8.GetBytes(s + "\0");
        IntPtr p = Marshal.AllocHGlobal(b.Length);
        Marshal.Copy(b, 0, p, b.Length);
        allocs.Add(p);
        return p;
    }

    public void Init() { init(); }

    public void LoadGame(string path)
    {
        GameInfo g = new GameInfo { Path = Utf8(path), Data = IntPtr.Zero, Size = UIntPtr.Zero, Meta = IntPtr.Zero };
        if (!NeedFullpath)
        {
            byte[] rom = File.ReadAllBytes(path);
            IntPtr data = Marshal.AllocHGlobal(rom.Length);
            Marshal.Copy(rom, 0, data, rom.Length);
            allocs.Add(data);
            g.Data = data; g.Size = (UIntPtr)rom.Length;
        }
        IntPtr gi = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(GameInfo)));
        allocs.Add(gi);
        Marshal.StructureToPtr(g, gi, false);
        if (!load(gi)) throw new InvalidDataException("the emulator core couldn't start this game");
        IntPtr av = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(AvInfo)));
        try { avInfo(av); Av = (AvInfo)Marshal.PtrToStructure(av, typeof(AvInfo)); }
        finally { Marshal.FreeHGlobal(av); }
        setPort(0, 1);                                            // RETRO_DEVICE_JOYPAD
    }

    public void Run() { run(); }
    // save states: the whole machine in a byte array (only between frames, on the emulator thread)
    public byte[] SaveState()
    {
        int n = (int)(ulong)serSize();
        if (n <= 0) throw new InvalidOperationException("this core can't make save states");
        IntPtr p = Marshal.AllocHGlobal(n);
        try { if (!ser(p, (UIntPtr)n)) throw new InvalidOperationException("save state failed"); byte[] b = new byte[n]; Marshal.Copy(p, b, 0, n); return b; }
        finally { Marshal.FreeHGlobal(p); }
    }
    public void LoadState(byte[] b)
    {
        IntPtr p = Marshal.AllocHGlobal(b.Length);
        try { Marshal.Copy(b, 0, p, b.Length); if (!unser(p, (UIntPtr)b.Length)) throw new InvalidOperationException("this save state doesn't fit the game"); }
        finally { Marshal.FreeHGlobal(p); }
    }
    public void Reset() { reset(); }

    // id: 0 = battery save (SRAM), 2 = system RAM
    public IntPtr MemData(uint id) { return memData(id); }
    public int MemSize(uint id) { return (int)(ulong)memSize(id); }

    bool disposed;
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { unload(); } catch { }
        try { deinit(); } catch { }
        try { FreeLibrary(lib); } catch { }
        foreach (IntPtr p in allocs) Marshal.FreeHGlobal(p);
    }
}

// ------------------------------------------------------------------------------------------------ sound (winmm waveOut)
class WaveOut : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] struct WaveFormat { public ushort Tag, Channels; public uint Rate, BytesPerSec; public ushort Align, Bits, Extra; }
    [StructLayout(LayoutKind.Sequential)] struct WaveHdr { public IntPtr Data; public uint Length, Recorded; public IntPtr User; public uint Flags, Loops; public IntPtr Next, Reserved; }
    [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr h, int dev, ref WaveFormat fmt, IntPtr cb, IntPtr inst, int flags);
    [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr h, IntPtr hdr, int size);
    [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr h, IntPtr hdr, int size);
    [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr h, IntPtr hdr, int size);
    [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr h);
    [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr h);

    // 12 small buffers (~16 ms each at 32 kHz); the game loop keeps about Target of them queued (~50 ms of sound; fast-forward a few more)
    const int Buffers = 12, Frames = 512, WHDR_DONE = 1;
    public const int Target = 3;
    public int Queued { get { if (!Ok) return 0; int q = 0; for (int i = 0; i < Buffers; i++) if (queued[i] && (Marshal.ReadInt32(hdrs[i], flagsAt) & WHDR_DONE) == 0) q++; return q; } }
    readonly IntPtr handle;
    readonly IntPtr[] hdrs = new IntPtr[Buffers], data = new IntPtr[Buffers];
    readonly bool[] queued = new bool[Buffers];
    readonly short[] pending = new short[Frames * 2];
    int fill, next;
    readonly int hdrSize = Marshal.SizeOf(typeof(WaveHdr)), flagsAt = (int)Marshal.OffsetOf(typeof(WaveHdr), "Flags");
    public readonly bool Ok;

    public WaveOut(int rate)
    {
        WaveFormat f = new WaveFormat { Tag = 1, Channels = 2, Rate = (uint)rate, Bits = 16, Align = 4, BytesPerSec = (uint)rate * 4 };
        Ok = waveOutOpen(out handle, -1, ref f, IntPtr.Zero, IntPtr.Zero, 0) == 0;
        if (!Ok) return;
        for (int i = 0; i < Buffers; i++)
        {
            data[i] = Marshal.AllocHGlobal(Frames * 4);
            hdrs[i] = Marshal.AllocHGlobal(hdrSize);
            Marshal.StructureToPtr(new WaveHdr { Data = data[i], Length = Frames * 4 }, hdrs[i], false);
            waveOutPrepareHeader(handle, hdrs[i], hdrSize);
        }
    }

    bool Done(int i) { return !queued[i] || (Marshal.ReadInt32(hdrs[i], flagsAt) & WHDR_DONE) != 0; }

    // queues samples; waits while every buffer is still playing (this keeps the game at real speed)
    public void Push(IntPtr src, int frames, bool wait, Func<bool> stop, int volume)
    {
        if (!Ok) return;
        short[] tmp = new short[frames * 2];
        Marshal.Copy(src, tmp, 0, frames * 2);
        Push(tmp, wait, stop, volume);
    }
    public void Push(short[] tmp, bool wait, Func<bool> stop, int volume)
    {
        if (!Ok) return;
        int frames = tmp.Length / 2;
        if (volume < 100)
        {   // volume curve: perceived loudness is roughly logarithmic, so square the slider
            double f = (volume / 100.0) * (volume / 100.0);
            for (int i = 0; i < tmp.Length; i++) tmp[i] = (short)(tmp[i] * f);
        }
        int at = 0;
        while (at < frames * 2)
        {
            int n = Math.Min(pending.Length - fill, frames * 2 - at);
            Array.Copy(tmp, at, pending, fill, n);
            fill += n; at += n;
            if (fill < pending.Length) break;
            while (!Done(next))
            {
                if (!wait || stop()) { fill = 0; return; }             // fast-forward: drop the sound instead of waiting
                Thread.Sleep(1);
            }
            Marshal.Copy(pending, 0, data[next], pending.Length);
            Marshal.WriteInt32(hdrs[next], flagsAt, Marshal.ReadInt32(hdrs[next], flagsAt) & ~WHDR_DONE);
            waveOutWrite(handle, hdrs[next], hdrSize);
            queued[next] = true;
            next = (next + 1) % Buffers;
            fill = 0;
        }
    }

    public void Dispose()
    {
        if (!Ok) return;
        waveOutReset(handle);
        for (int i = 0; i < Buffers; i++) { waveOutUnprepareHeader(handle, hdrs[i], hdrSize); Marshal.FreeHGlobal(hdrs[i]); Marshal.FreeHGlobal(data[i]); }
        waveOutClose(handle);
    }
}

// ------------------------------------------------------------------------------------------------ fast-forward sound
// Squeezes the sound of fast-forward into real time at the same pitch (WSOLA): overlapping smooth windows, each
// placed where it best lines up with the one before, so there are no clicks where pieces meet. Ratio = game seconds
// per real second (3 at 3x).
class TimeStretch
{
    readonly int N, H, K;                       // window, hop (half a window), how far a window may slide to line up
    readonly float[] win;
    float[] inL = new float[1 << 15], inR = new float[1 << 15];
    int len;                                    // samples in inL/inR
    double ipos;                                // where the next window should start (in inL/inR)
    int nat = -1;                               // where the last window would naturally have continued
    readonly float[] accL, accR;
    public double Ratio = 2;

    public TimeStretch(int rate)
    {
        N = Math.Max(256, (int)(rate * 0.04) & ~1); H = N / 2; K = Math.Max(32, rate / 200);
        win = new float[N];
        for (int i = 0; i < N; i++) win[i] = (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / N));   // halves add up to 1
        accL = new float[N]; accR = new float[N];
    }

    public void Reset() { len = 0; ipos = 0; nat = -1; Array.Clear(accL, 0, N); Array.Clear(accR, 0, N); }

    public short[] Feed(short[] src)
    {
        int frames = src.Length / 2;
        if (len + frames > inL.Length)
        {
            int keep = Math.Max(0, Math.Min((int)ipos - K, nat < 0 ? int.MaxValue : nat));   // what no window can use any more
            Array.Copy(inL, keep, inL, 0, len - keep); Array.Copy(inR, keep, inR, 0, len - keep);
            len -= keep; ipos -= keep; if (nat >= 0) nat -= keep;
            if (len + frames > inL.Length)
            {   // still too much (a burst): grow, but never past a few seconds
                if (len + frames > 1 << 18) { Reset(); }
                else { Array.Resize(ref inL, Math.Max(inL.Length * 2, len + frames)); Array.Resize(ref inR, inL.Length); }
            }
        }
        for (int i = 0; i < frames; i++) { inL[len + i] = src[2 * i]; inR[len + i] = src[2 * i + 1]; }
        len += frames;

        List<short> o = new List<short>();
        double r = Math.Max(1, Ratio);
        while (true)
        {
            int target = (int)ipos;
            if (target + K + N > len || (nat >= 0 && nat + H > len)) break;
            int s = target;
            if (nat >= 0)
            {   // slide the window (±K) to where it matches the natural continuation best
                double best = double.MinValue;
                int lo = Math.Max(0, target - K), hi = target + K;
                for (int c = lo; c <= hi; c += 2)
                {
                    double dot = 0, en = 1;
                    for (int j = 0; j < H; j += 2)
                    {
                        float a = inL[c + j] + inR[c + j];
                        dot += a * (inL[nat + j] + inR[nat + j]); en += a * a;
                    }
                    double score = dot / Math.Sqrt(en);
                    if (score > best) { best = score; s = c; }
                }
            }
            for (int j = 0; j < N; j++) { accL[j] += inL[s + j] * win[j]; accR[j] += inR[s + j] * win[j]; }
            for (int j = 0; j < H; j++)
            {
                o.Add((short)Math.Max(-32768, Math.Min(32767, accL[j])));
                o.Add((short)Math.Max(-32768, Math.Min(32767, accR[j])));
            }
            Array.Copy(accL, H, accL, 0, N - H); Array.Clear(accL, N - H, H);
            Array.Copy(accR, H, accR, 0, N - H); Array.Clear(accR, N - H, H);
            nat = s + H;
            ipos = Math.Max(ipos + r * H, nat - K);              // never so far back that the search reaches before the window
        }
        return o.ToArray();
    }
}

// ------------------------------------------------------------------------------------------------ the game surface
// A child window inside the app's own window (another process): the emulator draws each frame straight into it
// (OpenGL for GPU cores, GDI for the DS), and the mouse on it is the touch screen. The page says where it goes.
class GameSurface : NativeWindow
{
    [DllImport("user32")] static extern IntPtr SetCapture(IntPtr h);
    [DllImport("user32")] static extern bool ReleaseCapture();
    [DllImport("user32")] static extern IntPtr LoadCursor(IntPtr inst, IntPtr id);
    [DllImport("user32")] static extern IntPtr SetCursor(IntPtr c);
    [DllImport("user32")] static extern IntPtr BeginPaint(IntPtr h, byte[] ps);
    [DllImport("user32")] static extern bool EndPaint(IntPtr h, byte[] ps);
    public readonly IntPtr Host;
    public Action<int, int, bool> Mouse;                       // x, y (pixels in this window), button down
    public Action Repaint;
    bool held;

    public GameSurface(IntPtr host)
    {
        Host = host;
        CreateHandle(new CreateParams
        {
            Caption = "Weshonator game", Parent = host, X = 0, Y = 0, Width = 1, Height = 1,
            Style = 0x40000000 | 0x04000000 | 0x02000000,       // WS_CHILD | WS_CLIPSIBLINGS | WS_CLIPCHILDREN (hidden until placed)
            ExStyle = 0x00000004,                               // WS_EX_NOPARENTNOTIFY
            ClassStyle = 0x20                                   // CS_OWNDC (OpenGL)
        });
    }

    protected override void WndProc(ref Message m)
    {
        int x = (short)((long)m.LParam & 0xFFFF), y = (short)(((long)m.LParam >> 16) & 0xFFFF);
        switch (m.Msg)
        {
            case 0x14: m.Result = (IntPtr)1; return;                                   // WM_ERASEBKGND: the frame covers it
            case 0x0F: { byte[] ps = new byte[72]; BeginPaint(Handle, ps); EndPaint(Handle, ps); if (Repaint != null) Repaint(); return; }
            case 0x201: held = true; SetCapture(Handle); if (Mouse != null) Mouse(x, y, true); return;     // WM_LBUTTONDOWN
            case 0x203: held = true; SetCapture(Handle); if (Mouse != null) Mouse(x, y, true); return;     // WM_LBUTTONDBLCLK
            case 0x200: if (held && Mouse != null) Mouse(x, y, true); return;                              // WM_MOUSEMOVE
            case 0x202: if (held) { held = false; ReleaseCapture(); if (Mouse != null) Mouse(x, y, false); } return;   // WM_LBUTTONUP
            case 0x215: if (held) { held = false; if (Mouse != null) Mouse(x, y, false); } break;            // WM_CAPTURECHANGED
            case 0x20: SetCursor(LoadCursor(IntPtr.Zero, (IntPtr)32512)); m.Result = (IntPtr)1; return;     // WM_SETCURSOR: arrow
        }
        base.WndProc(ref m);
    }
}

// ------------------------------------------------------------------------------------------------ the game window
class EmuWindow : Form
{
    readonly string romPath, corePath;
    RetroCore core;
    WaveOut wave;
    Thread thread;
    volatile bool stopping, paused;
    volatile int keys;                                          // libretro joypad bits from the keyboard
    volatile int touchX, touchY, touchHold; volatile bool touching;          // libretro pointer coordinates
    readonly object frameLock = new object();
    Bitmap frame;                                               // last finished frame (XRGB8888)
    int pixelFormat = 0;                                        // 0 = 0RGB1555, 1 = XRGB8888, 2 = RGB565
    string renderAtStart;                                       // melonds_render_mode as the core got it at start
    int fwidth = 256, fheight = 384;
    Rectangle drawRect;
    string saveDir, systemDir;
    IntPtr saveDirP, systemDirP, userP;
    byte[] lastSram;
    long frames;
    readonly Stopwatch fpsWatch = Stopwatch.StartNew();
    long fpsFrames;
    readonly bool headless;
    public string Error;

    readonly EmuSettings settings = EmuSettings.Load();
    readonly HashSet<Keys> down = new HashSet<Keys>();          // keyboard keys held in this window
    int coreVersion = -1;                                       // settings.Version the core last read its options at
    readonly Dictionary<string, IntPtr> optStrings = new Dictionary<string, IntPtr>();
    volatile bool testKeys;                                     // headless test drives `keys` itself
    ContextMenuStrip menu;
    readonly RunPanel panel = new RunPanel { Dock = DockStyle.Right, Width = 300 };
    IGameReader live;
    RunTracker tracker;
    public List<MemRegion> memMap = new List<MemRegion>();     // 3DS: the core's RAM regions (SET_MEMORY_MAPS)
    // (panel.Visible reads false until the window is shown, so the setting decides)
    bool SidebarOn { get { return !headless && !embedded && settings.Sidebar; } }
    int GameWidth { get { return ClientSize.Width - (SidebarOn ? panel.Width : 0); } }
    // a press always lasts a few frames, even when it's released before the game looked (a quick tap)
    readonly Dictionary<Keys, int> tapped = new Dictionary<Keys, int>();
    HashSet<Keys> KeySnapshot()
    {
        lock (down)
        {
            HashSet<Keys> s = new HashSet<Keys>(down);
            foreach (Keys k in tapped.Keys.ToList()) { s.Add(k); if (--tapped[k] <= 0) tapped.Remove(k); }
            return s;
        }
    }

    // GPU cores (3DS): the core asks for OpenGL (SET_HW_RENDER); we make a context + framebuffer and read frames back
    GlContext gl;
    bool optBattleSet, optTextFast;                              // options the run wants in the game (kept set while playing)
    bool OwnDsRun { get { return !is3ds && romPath != null && Path.GetFullPath(romPath).StartsWith(Path.GetFullPath(Paths.OwnRuns), StringComparison.OrdinalIgnoreCase); } }
    bool lowExpActive;                                          // 3DS: battles give 1 EXP (as of this start)
    string saveDirGiven;                                        // 3DS: the run's save folder (souldew's for its runs)
    bool is3ds;
    HashSet<int> whenDone;
    CoopBattle coop;                                                                         // co-op story battle (research build: WESH_COOP)
    int coopKeys;                                                                   // testing: WESH_WHEN rules that fired
    bool hwWanted, hwBottomLeft, hwCore, hwDebug; int hwMajor, hwMinor;
    IntPtr hwReset, hwDestroy;
    // Vulkan (3DS): the core renders, we show its image (vk_context.cs). If it can't start, OpenGL takes over for good
    VkContext vk;
    bool testNative;
    class TestWindow : Form { protected override bool ShowWithoutActivation { get { return true; } } }
    bool hwVulkan; IntPtr vkNegotiation;
    static string VulkanOffFile { get { return Path.Combine(Paths.Home, "vulkan-off.txt"); } }
    static string VulkanTryFile { get { return Path.Combine(Paths.Home, "vulkan-starting.txt"); } }   // still there next time: Vulkan crashed us
    int vkFrames;
    static bool VulkanUsable
    {
        get
        {
            if (Environment.GetEnvironmentVariable("WESH_OPENGL") == "1" || File.Exists(VulkanOffFile)) return false;
            return File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "vulkan-1.dll"));
        }
    }
    bool forceOpenGl;
    bool WantVulkan { get { return !forceOpenGl && VulkanUsable; } }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate UIntPtr HwFbFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr HwProcFn(IntPtr name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void HwVoidFn();
    HwFbFn hwFb; HwProcFn hwProc;

    // embedded: no window of its own – frames go to the app page over a local WebSocket, keys and touches come back
    readonly bool embedded;
    WsServer ws;

    // native: inside the app's own window the game is drawn by us into a child window (no frames over the WebSocket)
    GameSurface surface;
    volatile IntPtr surfaceHwnd;
    volatile bool nativeFailed, frameReady, repaint, shownOnce;
    int glW, glH;                                               // the size of the last GPU frame
    Rectangle place; bool placeShow;                            // where the page wants the game (window pixels)
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hgt, uint flags);
    [DllImport("user32")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("user32")] static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("gdi32")] static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32")] static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr old);
    [DllImport("gdi32")] static extern bool PatBlt(IntPtr dc, int x, int y, int w, int h, uint rop);
    [DllImport("gdi32")] static extern int StretchDIBits(IntPtr dc, int dx, int dy, int dw, int dh, int sx, int sy, int sw, int sh, IntPtr bits, byte[] bmi, uint usage, uint rop);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    bool Native { get { return surfaceHwnd != IntPtr.Zero && !nativeFailed; } }

    // the page's window (its handle): make the surface in it, or move to a new one (the window was reopened)
    void AttachHost(IntPtr host)
    {
        if (surface != null && surface.Host == host && IsWindow(surface.Handle)) return;
        if (surface != null) { surfaceHwnd = IntPtr.Zero; try { surface.DestroyHandle(); } catch { } surface = null; }
        rgnSize = Size.Empty;
        if (host == IntPtr.Zero || !IsWindow(host)) { SendState(); return; }   // a plain browser page: frames go over the WebSocket
        shownOnce = false;
        surface = new GameSurface(host);
        surface.Mouse = SurfaceTouch;
        surface.Repaint = () => repaint = true;
        surfaceHwnd = surface.Handle;
        frameReady = lastRaw != null || glW > 0;
        Log.Write("drawing the game into the app window");
        SendState();
    }
    // x, y, w, h in the window's pixels; shown only once a frame is in it (until then the page says "Starting…")
    void PlaceSurface()
    {
        if (surface == null || !IsWindow(surface.Handle)) return;
        bool show = placeShow && shownOnce && !nativeFailed && place.Width > 0 && place.Height > 0;
        SetWindowPos(surface.Handle, IntPtr.Zero, place.X, place.Y, Math.Max(1, place.Width), Math.Max(1, place.Height),
                     0x0010 | 0x0200 | (show ? 0x0040u : 0x0080u));    // NOACTIVATE | NOOWNERZORDER | SHOW / HIDE
        if (show) repaint = true;
        RoundSurface();
    }
    // round the corners like the page's screens (.g-screen: 12 CSS px), scaled to the window's DPI
    [DllImport("user32")] static extern int SetWindowRgn(IntPtr h, IntPtr rgn, bool redraw);
    [DllImport("gdi32")] static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int w, int h);
    [DllImport("user32")] static extern uint GetDpiForWindow(IntPtr h);
    Size rgnSize; int rgnR;
    void RoundSurface()
    {
        int w = Math.Max(1, place.Width), h = Math.Max(1, place.Height), r;
        uint dpi = 96;
        try { dpi = GetDpiForWindow(surface.Handle); if (dpi == 0) dpi = 96; } catch { }   // older Windows: no per-window DPI
        r = (int)Math.Round(12 * dpi / 96.0);
        if (rgnSize.Width == w && rgnSize.Height == h && rgnR == r) return;
        rgnSize = new Size(w, h); rgnR = r;
        IntPtr rgn = CreateRoundRectRgn(0, 0, w + 1, h + 1, 2 * r, 2 * r);   // the window owns it from here
        if (rgn != IntPtr.Zero && SetWindowRgn(surface.Handle, rgn, true) == 0) DeleteObjectRgn(rgn);
    }
    [DllImport("gdi32", EntryPoint = "DeleteObject")] static extern bool DeleteObjectRgn(IntPtr o);
    // where the frame sits in the surface (the page sizes the surface to the frame, so normally all of it)
    Rectangle FitRect(int W, int H, int fw, int fh)
    {
        if (fw <= 0 || fh <= 0) return new Rectangle(0, 0, W, H);
        double s = Math.Min((double)W / fw, (double)H / fh);
        int dw = (int)Math.Round(fw * s), dh = (int)Math.Round(fh * s);
        return new Rectangle((W - dw) / 2, (H - dh) / 2, dw, dh);
    }
    void SurfaceTouch(int x, int y, bool down)
    {
        RECT r; IntPtr h = surfaceHwnd;
        if (h == IntPtr.Zero || !GetClientRect(h, out r)) return;
        Rectangle d = FitRect(r.Right, r.Bottom, fwidth, fheight);
        if (d.Width <= 0 || d.Height <= 0) return;
        double fx = Math.Max(0, Math.Min(1, (x - d.X) / (double)d.Width)), fy = Math.Max(0, Math.Min(1, (y - d.Y) / (double)d.Height));
        touchX = (int)Math.Round(fx * 0xFFFE - 0x7FFF); touchY = (int)Math.Round(fy * 0xFFFE - 0x7FFF);
        bool first = down && !touching;
        touching = down;
        if (down) touchHold = 4;
        active = true;
        if (first && ws != null) ws.SendText("{\"t\":\"gametap\"}");   // the page closes its pop-ups, like a click anywhere else
    }
    // on the emulator thread: the newest frame into the surface
    byte[] bmi;
    void Present()
    {
        IntPtr h = surfaceHwnd;
        if (h == IntPtr.Zero || nativeFailed) return;
        frameReady = false; repaint = false;
        bool drawn = false;
        try
        {
            if (gl != null) drawn = gl.Present(h, glW, glH, hwBottomLeft, settings.Smooth);
            else if (vk != null) drawn = vk.Present(h, glW, glH, settings.Smooth);
            else
            {
                byte[] raw = lastRaw;
                RECT r;
                if (raw == null || !IsWindow(h) || !GetClientRect(h, out r) || r.Right <= 0 || r.Bottom <= 0) return;
                int W = raw[0] | (raw[1] << 8), H = raw[2] | (raw[3] << 8);
                if (bmi == null) bmi = new byte[40];
                Array.Clear(bmi, 0, 40);
                BitConverter.GetBytes(40).CopyTo(bmi, 0); BitConverter.GetBytes(W).CopyTo(bmi, 4); BitConverter.GetBytes(-H).CopyTo(bmi, 8);
                bmi[12] = 1; bmi[14] = 32;                            // 1 plane, 32 bits, BI_RGB (top-down rows)
                IntPtr dc = GetDC(h);
                if (dc == IntPtr.Zero) return;
                try
                {
                    Rectangle d = FitRect(r.Right, r.Bottom, W, H);
                    const uint BLACKNESS = 0x42;
                    if (d.X > 0) { PatBlt(dc, 0, 0, d.X, r.Bottom, BLACKNESS); PatBlt(dc, d.Right, 0, r.Right - d.Right, r.Bottom, BLACKNESS); }
                    if (d.Y > 0) { PatBlt(dc, 0, 0, r.Right, d.Y, BLACKNESS); PatBlt(dc, 0, d.Bottom, r.Right, r.Bottom - d.Bottom, BLACKNESS); }
                    bool exact = d.Width % W == 0 && d.Height % H == 0;
                    SetStretchBltMode(dc, settings.Smooth && !exact ? 4 : 3);   // HALFTONE (smooth) / COLORONCOLOR (sharp pixels)
                    SetBrushOrgEx(dc, 0, 0, IntPtr.Zero);
                    GCHandle pin = GCHandle.Alloc(raw, GCHandleType.Pinned);
                    try { StretchDIBits(dc, d.X, d.Y, d.Width, d.Height, 0, 0, W, H, pin.AddrOfPinnedObject() + 4, bmi, 0, 0x00CC0020); }
                    finally { pin.Free(); }
                    drawn = true;
                }
                finally { ReleaseDC(h, dc); }
            }
        }
        catch (Exception e)
        {   // this machine can't draw into the window: back to sending frames to the page
            Log.Write("native drawing failed, sending frames to the page instead: " + e.Message);
            nativeFailed = true;
            BeginInvokeSafe(PlaceSurface);
            SendState();
            return;
        }
        if (drawn && !shownOnce) { shownOnce = true; BeginInvokeSafe(PlaceSurface); }
        // nothing shown for 2 s while the game runs: log it once and rebuild the window's picture
        if (drawn) { if (notDrawnSince != DateTime.MinValue) Log.Write("picture back after " + (int)(DateTime.UtcNow - notDrawnSince).TotalMilliseconds + " ms"); notDrawnSince = DateTime.MinValue; }
        else if (shownOnce && placeShow)
        {
            if (notDrawnSince == DateTime.MinValue) notDrawnSince = DateTime.UtcNow;
            else if ((DateTime.UtcNow - notDrawnSince).TotalSeconds > 2 && (DateTime.UtcNow - lastReset).TotalSeconds > 5)
            {
                lastReset = DateTime.UtcNow;
                Log.Write("no picture for 2 s (" + (vk != null ? "Vulkan" : gl != null ? "OpenGL" : "software") + ", image " + glW + "x" + glH + ") – rebuilding it");
                if (vk != null) vk.ResetSurface();
                BeginInvokeSafe(PlaceSurface);
            }
        }
    }
    DateTime notDrawnSince = DateTime.MinValue, lastReset = DateTime.MinValue;
    int sentW, sentH;
    void SendSize()
    {
        if (ws == null) return;
        sentW = fwidth; sentH = fheight;
        ws.SendText(Json.Serialize(new Dictionary<string, object> { { "t", "size" }, { "w", fwidth }, { "h", fheight } }));
    }

    public EmuWindow(string rom, string coreDll, bool headless, bool embedded = false)
    {
        romPath = rom; corePath = coreDll; this.headless = headless || embedded; this.embedded = embedded;
        Text = Path.GetFileNameWithoutExtension(rom) + " – Weshonator 3000";
        BackColor = Color.Black;
        DoubleBuffered = true;
        KeyPreview = true;
        ClientSize = new Size(512, 768);
        StartPosition = FormStartPosition.CenterScreen;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        if (!this.headless) { BuildMenu(); panel.Visible = settings.Sidebar; Controls.Add(panel); }
    }
    void ToggleSidebar()
    {
        int w = GameWidth;
        settings.Sidebar = !settings.Sidebar; settings.Changed();
        panel.Visible = settings.Sidebar;
        if (WindowState == FormWindowState.Normal) ClientSize = new Size(w + (settings.Sidebar ? panel.Width : 0), ClientSize.Height);
        Invalidate();
    }

    // ---- right-click menu ----
    void BuildMenu()
    {
        menu = new ContextMenuStrip { ShowImageMargin = false };
        Func<string, Action, ToolStripMenuItem> item = (text, act) => { ToolStripMenuItem i = new ToolStripMenuItem(text); i.Click += delegate { act(); }; return i; };
        ToolStripMenuItem pause = item("Pause  (P)", () => { paused = !paused; Invalidate(); });
        ToolStripMenuItem vol = new ToolStripMenuItem("Volume");
        foreach (int v in new[] { 0, 10, 25, 40, 60, 80, 100 })
        {
            int vv = v;
            vol.DropDownItems.Add(item(v == 0 ? "Mute" : v + "%", () => { settings.Volume = vv; settings.Changed(); }));
        }
        ToolStripMenuItem layout = new ToolStripMenuItem("Screens");
        foreach (string[] l in new[] { new[] { "top-bottom", "Top / bottom" }, new[] { "left-right", "Side by side" }, new[] { "hybrid-top", "Big top screen + small both" },
                                       new[] { "largescreen-top", "Big top + small bottom" }, new[] { "top", "Top screen only" }, new[] { "bottom", "Bottom screen only" } })
        {
            string key = l[0];
            layout.DropDownItems.Add(item(l[1], () => SetCore("melonds_screen_layout1", key)));
        }
        ToolStripMenuItem gap = new ToolStripMenuItem("Gap between screens");
        foreach (int g in new[] { 0, 8, 16, 32, 64 }) { int gg = g; gap.DropDownItems.Add(item(g == 0 ? "None" : g + " px", () => SetCore("melonds_screen_gap", gg.ToString()))); }
        layout.DropDownItems.Add(gap);
        ToolStripMenuItem cursor = new ToolStripMenuItem("Touch cursor");
        cursor.DropDownItems.Add(item("Hidden", () => SetCore("melonds_show_cursor", "disabled")));
        cursor.DropDownItems.Add(item("While touching", () => SetCore("melonds_show_cursor", "touching")));
        cursor.DropDownItems.Add(item("Always", () => SetCore("melonds_show_cursor", "always")));
        ToolStripMenuItem smooth = item("Smooth scaling", () => { settings.Smooth = !settings.Smooth; settings.Changed(); Invalidate(); });
        ToolStripMenuItem side = item("Run panel  (F2)", ToggleSidebar);
        menu.Opening += delegate { side.Checked = settings.Sidebar; };
        menu.Items.AddRange(new ToolStripItem[] { pause, item("Reset game  (Ctrl+R)", () => Job(ResetGame)), new ToolStripSeparator(),
            vol, layout, cursor, smooth, side, new ToolStripSeparator(), item("Controls…  (F1)", ShowControls), item("Full screen  (F11)", ToggleFullscreen) });
        menu.Opening += delegate
        {
            pause.Text = paused ? "Resume  (P)" : "Pause  (P)";
            smooth.Checked = settings.Smooth;
            foreach (ToolStripMenuItem i in vol.DropDownItems) i.Checked = i.Text == (settings.Volume == 0 ? "Mute" : settings.Volume + "%");
            string cur; settings.Core.TryGetValue("melonds_show_cursor", out cur);
            for (int i = 0; i < 3; i++) ((ToolStripMenuItem)cursor.DropDownItems[i]).Checked = new[] { "disabled", "touching", "always" }[i] == cur;
        };
        ContextMenuStrip = menu;
    }
    void SetCore(string key, string value) { lock (settings.Lock) settings.Core[key] = value; settings.Changed(); }
    void ShowControls()
    {
        bool was = paused; paused = true;
        using (ControlsDialog d = new ControlsDialog(settings, KeySnapshot)) { d.TopMost = embedded; if (embedded) d.StartPosition = FormStartPosition.CenterScreen; d.ShowDialog(this); }
        paused = was;
        lock (down) down.Clear();
    }

    // ---- start / stop ----
    // the core lives on one thread from start to end (an OpenGL context belongs to the thread that made it):
    // the emulator thread when playing, the caller's thread for headless tests
    public void Start()
    {
        if (headless && !embedded) { StartCoreOrOpenGl(); LogStart(); return; }
        Exception err = null;
        ManualResetEvent ready = new ManualResetEvent(false);
        thread = new Thread(() =>
        {
            try { StartCoreOrOpenGl(); }
            catch (Exception e) { err = e; ready.Set(); return; }
            ready.Set();
            Loop();
        }, 64 << 20) { IsBackground = true, Name = "emulator" };   // 64 MB stack: GPU drivers compile shaders on this thread
        thread.Start();
        ready.WaitOne();
        if (err != null) { thread = null; throw new InvalidOperationException(err.Message, err); }
        int scale = Math.Max(1, Math.Min(3, (Screen.PrimaryScreen.WorkingArea.Height - 80) / Math.Max(1, fheight)));
        ClientSize = new Size(fwidth * scale + (SidebarOn ? panel.Width : 0), fheight * scale);
        LogStart();
    }
    void LogStart()
    {
        Log.Write("play " + romPath + " with " + core.Name + " (" + fwidth + "x" + fheight + ", " + core.Av.Fps.ToString("0.00") + " fps, " +
                  core.Av.SampleRate.ToString("0") + " Hz, sound " + (wave != null && wave.Ok ? "on" : "off") + (gl != null ? ", OpenGL" : vk != null ? ", Vulkan" : "") + ")");
    }

    // Vulkan didn't start on this PC: remember that, and load the game again with OpenGL
    void StartCoreOrOpenGl()
    {
        if (Is3ds(romPath) && VulkanUsable)
        {
            if (File.Exists(VulkanTryFile))
            {
                Log.Write("the game closed while Vulkan was starting last time, using OpenGL from now on");
                try { File.WriteAllText(VulkanOffFile, DateTime.Now.ToString("s") + " the game closed while Vulkan was starting" + Environment.NewLine); File.Delete(VulkanTryFile); } catch { }
            }
            else try { File.WriteAllText(VulkanTryFile, DateTime.Now.ToString("s")); } catch { }
        }
        try { StartCore(); }
        catch (DsGlFailed e)
        {   // a DS game with the graphics card renderer: OpenGL didn't start, draw with the CPU instead
            Log.Write("OpenGL didn't start for the DS game (" + e.Message + "), drawing with the CPU");
            if (gl != null) { try { gl.Dispose(); } catch { } gl = null; }
            if (core != null) core.Dispose();
            core = null; optStrings.Clear();                    // those strings were the old core's memory
            hwWanted = false; hwReset = hwDestroy = IntPtr.Zero; renderAtStart = null;
            dsSoftware = true;
            StartCore();
        }
        catch (VulkanFailed e)
        {
            Log.Write("Vulkan didn't start (" + e.Message + "), using OpenGL from now on");
            try { File.WriteAllText(VulkanOffFile, DateTime.Now.ToString("s") + " " + e.Message + Environment.NewLine); } catch { }
            VkContext oldVk = vk;
            if (vk != null) { vk.Dispose(); vk = null; }
            if (core != null) core.Dispose();
            core = null; optStrings.Clear();
            GC.KeepAlive(oldVk);
            hwWanted = hwVulkan = false; hwReset = hwDestroy = vkNegotiation = IntPtr.Zero;
            forceOpenGl = true;
            StartCore();
        }
    }
    static void VulkanStarted() { try { File.Delete(VulkanTryFile); } catch { } }
    class VulkanFailed : Exception { public VulkanFailed(string m, Exception inner) : base(m, inner) { } }
    class DsGlFailed : Exception { public DsGlFailed(string m, Exception inner) : base(m, inner) { } }
    bool dsSoftware;                                            // OpenGL failed for this DS game: melonDS draws with the CPU

    void StartCore()
    {
        saveDir = string.IsNullOrEmpty(saveDirGiven) ? SaveDirFor(romPath) : saveDirGiven;
        Directory.CreateDirectory(saveDir);
        is3ds = Is3ds(romPath);
        if (is3ds && !string.IsNullOrEmpty(saveDirGiven)) PipelineList.SwapIn(saveDir);
        systemDir = Path.Combine(Paths.Home, "system");
        Directory.CreateDirectory(systemDir);
        core = new RetroCore(corePath);
        saveDirP = core.Utf8(saveDir); systemDirP = core.Utf8(systemDir); userP = core.Utf8("Player");
        core.SetCallbacks(Env, Video, AudioOne, AudioBatch, Poll, State);
        if (is3ds)
        {   // the run's "battles give 1 EXP" switch, into its LayeredFS folder before the game loads
            lowExpActive = RomPatcher.LowExpWanted(saveDir);
            optBattleSet = RomPatcher.RunSwitch(saveDir, "battleset"); optTextFast = RomPatcher.RunSwitch(saveDir, "textfast");
            string msg = RomPatcher.LowExp(romPath, saveDir, lowExpActive);
            if (msg != null) Log.Write(msg);
        }
        else if (romPath.EndsWith(".nds", StringComparison.OrdinalIgnoreCase))
        {   // Black / White / Black 2 / White 2: the same switch, written into the run's own ROM copy before it loads
            lowExpActive = RomPatcher.LowExpWanted(saveDir);
            optBattleSet = RomPatcher.RunSwitch(saveDir, "battleset"); optTextFast = RomPatcher.RunSwitch(saveDir, "textfast");
            string msg = RomPatcher.LowExpNds(romPath, lowExpActive);
            if (msg != null) Log.Write(msg);
        }
        core.Init();
        core.LoadGame(romPath);
        fwidth = (int)core.Av.Geometry.BaseWidth; fheight = (int)core.Av.Geometry.BaseHeight;
        if (hwWanted && hwVulkan)
        {   // the core makes its device with our instance, then sets up its renderer (and loads the game there)
            try
            {
                vk = new VkContext(vkNegotiation);
                Log.Write("Vulkan " + vk.Info);
            }
            catch (Exception e) { throw new VulkanFailed(e.Message, e); }
            if (hwReset != IntPtr.Zero) ((HwVoidFn)Marshal.GetDelegateForFunctionPointer(hwReset, typeof(HwVoidFn)))();
        }
        else if (hwWanted)
        {   // the framebuffer is as big as the core can ever draw; then the core sets up its renderer
            int mw = Math.Max(fwidth, Math.Min(fwidth * 4, (int)core.Av.Geometry.MaxWidth)), mh = Math.Max(fheight, Math.Min(fheight * 4, (int)core.Av.Geometry.MaxHeight));
            try
            {
                if (Environment.GetEnvironmentVariable("WESH_FAILGL") == "1" && !is3ds) throw new Exception("test: OpenGL off");
                gl = new GlContext(mw, mh, hwMajor, hwMinor, hwCore, hwDebug);
            }
            catch (Exception e) { if (is3ds) throw; throw new DsGlFailed(e.Message, e); }
            Log.Write("OpenGL " + gl.Info + ", framebuffer " + mw + "x" + mh);
            if (hwReset != IntPtr.Zero) ((HwVoidFn)Marshal.GetDelegateForFunctionPointer(hwReset, typeof(HwVoidFn)))();
        }
        LoadSram();
        if ((!headless || embedded) && romPath.EndsWith(".nds", StringComparison.OrdinalIgnoreCase))
        {   // live data + the run (Gen 5 Pokémon games); anything else just plays
            try
            {
                DexReader.Gen5Names names = DexReader.Gen5(romPath);
                if (names.Species.Length > 600 && core.MemSize(2) >= 0x400000)
                {
                    live = new LiveReader(core.MemData(2), core.MemSize(2), names.Code, names.ZoneTable);
                    dsRam = core.MemData(2);
                    dsReader = () => new LiveReader(core.MemData(2), core.MemSize(2), names.Code, names.ZoneTable);
                    string game = DexReader.Gen5Game(names);
                    tracker = new RunTracker(romPath, names, game);
                    panel.SetTracker(tracker);
                }
            }
            catch (Exception e) { Log.Write("live data off: " + e.Message); }
        }
        else if ((!headless || embedded) && is3ds) StartLive3ds();
        if (!headless || embedded) wave = new WaveOut((int)Math.Round(core.Av.SampleRate));
    }

    // X / Y, Omega Ruby / Alpha Sapphire, Sun / Moon, Ultra Sun / Ultra Moon: live data + the run, from the emulated FCRAM (found through the core's memory map)
    LiveReader7 StartLive3ds()
    {
        try
        {
            MemRegion stack = memMap.FirstOrDefault(m => m.Start == 0x0FFC0000) ?? memMap.FirstOrDefault();
            IntPtr fc; long fcSize;
            if (stack == null || !Fcram.Find(stack.Ptr, out fc, out fcSize)) { Log.Write("live data off: no 3DS RAM from the core"); return null; }
            fcPtr = fc; fcLen = fcSize;                                // fast-forward music finds the game's music here too
            // a randomized run's files (LayeredFS) win over the game's own, for names too
            string mods = null, modRoot = Path.Combine(saveDir, "Azahar", "load", "mods");
            if (Directory.Exists(modRoot)) mods = Directory.GetDirectories(modRoot).FirstOrDefault();
            DexReader.Gen5Names names = DexReader.Gen7(romPath, mods);
            Mem3ds mem = Mem3ds.For(names.Program);
            if (mem == null) { Log.Write("live data off: not X / Y, Omega Ruby / Alpha Sapphire, Sun / Moon or Ultra Sun / Ultra Moon (" + names.Code + ")"); return null; }
            gameVersion = (names.Program & 0xFFFFFF00) == 0x0011C500 ? "Alpha Sapphire" : (names.Program & 0xFFFFFF00) == 0x0011C400 ? "Omega Ruby" : "";
            LiveReader7 r = new LiveReader7(fc, fcSize, mem);
            Log.Write("live data: " + mem.Name + " (" + names.Code + ", " + names.RouteInfo + ")");
            if (!headless || embedded)
            {
                live = r;
                tracker = new RunTracker(romPath, names, mem.Name);
                panel.SetTracker(tracker);
            }
            return r;
        }
        catch (Exception e) { Log.Write("live data off: " + e.Message); return null; }
    }

    // testing: run N frames without a window, write the last frame as PNG
    // co-op story battles: the run's SoulLink pairs and the party, read when the choose screen opens (the window's tracker,
    // or one of its own when there is none – the headless test runner)
    // a room's co-op run (the app passes the run in WESH_RUN): the JIT stays off from the start
    static bool? coopRunJitOff;
    static bool CoopRunJitOff { get { if (coopRunJitOff == null) coopRunJitOff = CoopBattle.IsCoopRun(Environment.GetEnvironmentVariable("WESH_RUN")); return coopRunJitOff.Value; } }

    void CoopRun()
    {
        if (coop == null) return;
        try
        {
            DexReader.Gen5Names names = DexReader.Gen5(romPath);
            RunTracker t = tracker ?? new RunTracker(romPath, names, DexReader.Gen5Game(names));
            LiveReader lr = new LiveReader(core.MemData(2), core.MemSize(2), names.Code, names.ZoneTable);
            coop.SetRun(() => { LiveState s = lr.Read(); return s.Ok ? s.Party.Select(m => m.Egg || m.Hp == 0 ? -1L : (long)m.Pid).ToArray() : null; },   // fainted / eggs: -1, can't be picked
                        () => { t.ReadPartner(); return t.LinkedPairs(); },
                        (trainer, pids) => t.CoopLost(trainer, pids));
            coop.SetFightKey(t.CoopFightKey);
            var story = names.Trainers.Where(x => x.Story && CoopBattle.CoopFight(x.Id)).Select(x => x.Id).ToList();
            coop.SetStory(story);
            Log.Write("co-op: " + story.Count + " shared story fights in this run (" + string.Join(",", story.Take(12)) + (story.Count > 12 ? ",…" : "") + ")");
            var same = names.Trainers.Where(x => x.Story).GroupBy(x => t.CoopFightKey(x.Id)).Where(g => g.Count() > 1).ToList();
            Log.Write("co-op: " + same.Count + " story fights with several versions: " + string.Join("; ", same.Select(g => g.First().ClassName + " " + g.First().Name + " " + string.Join("/", g.Select(x => x.Id)))));
        }
        catch (Exception e) { Log.Write("co-op: no run data (" + e.Message + ")"); }
    }

    public void RunHeadless(int n, string png, bool live = false)
    {
        Start();
        if (live) n = Math.Max(n, 1);
        Form tf = null;
        double presentMs = 0, presentMax = 0; int presents = 0;
        if (Environment.GetEnvironmentVariable("WESH_VKWINDOW") == "1")
        {   // testing: draw into a small window in the screen corner (it doesn't take focus)
            tf = new TestWindow { StartPosition = FormStartPosition.Manual, FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, TopMost = true,
                                  Bounds = new Rectangle(Screen.PrimaryScreen.WorkingArea.Right - 420, Screen.PrimaryScreen.WorkingArea.Bottom - 500, 400, 480) };
            tf.Show();
            surfaceHwnd = tf.Handle; testNative = true;
        }
        DsMusicTest musicTest = live && !is3ds ? DsMusicTest.FromEnv(romPath, () => core.MemData(2), core.MemSize(2), core.Av.SampleRate, core.Av.Fps, png) : null;
        if (!is3ds) coop = CoopBattle.FromEnv(() => core.MemData(2), core.SaveState, LoadStateBytes, t => { if (t != "") Log.Write("co-op says: " + t); });
        if (!is3ds && coop == null && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WESH_RUN")))     // a room's co-op run, like the window does
            coop = CoopBattle.FromRun(Environment.GetEnvironmentVariable("WESH_RUN"), () => core.MemData(2), core.SaveState, LoadStateBytes, t => { if (t != "") Log.Write("co-op says: " + t); });
        CoopRun();
        int coopHolds = 0, coopHeld = 0, coopBack = 0, coopBackAfter = 60;                            // testing: WESH_COOP_BACK="n[:polls]" takes the n-th choice back
        string cb = Environment.GetEnvironmentVariable("WESH_COOP_BACK");
        if (!string.IsNullOrEmpty(cb)) { string[] cbp = cb.Split(':'); int.TryParse(cbp[0], out coopBack); if (cbp.Length > 1) int.TryParse(cbp[1], out coopBackAfter); }
        Stopwatch coopWait = new Stopwatch();
        var coopBackAts = new HashSet<int>((Environment.GetEnvironmentVariable("WESH_COOP_BACKAT") ?? "").Split(',').Select(x => { int v; return int.TryParse(x, out v) ? v : -1; }));   // testing: frames to press B at
        for (int i = 0; i < n; i++)
        {
            if (coop != null && coop.Holding)
            {   // waiting for the other player: no frames run, the touch schedule waits too
                if (!coopWait.IsRunning) { coopWait.Restart(); coopHolds++; coopHeld = 0; }
                coop.Pump();
                if (++coopHeld == coopBackAfter && coopHolds == coopBack) { Log.Write("test: taking choice " + coopHolds + " back"); coop.TakeBack(); }
                if (coopWait.Elapsed.TotalSeconds > 60) { Log.Write("test: co-op wait timed out"); break; }
                Thread.Sleep(5); i--; continue;
            }
            coopWait.Reset();
            if (coop != null && coopBackAts.Contains(i)) { Log.Write("test: pressing B for co-op"); coop.PressB(); }
            testKeys = true;
            if (Environment.GetEnvironmentVariable("WESH_NOKEYS") == null)
            {
                if (i % 60 == 30 && i > 600) keys = 1 << 3; else if (i % 60 == 31) keys = 0;   // press Start now and then
                if (i % 60 == 45 && i > 600) keys = 1 << 8; else if (i % 60 == 46) keys = 0;   // and A
            }
            string hold = Environment.GetEnvironmentVariable("WESH_HOLD");                     // testing: "bit:from:to" holds a button
            if (!string.IsNullOrEmpty(hold))
                foreach (string h in hold.Split(','))
                {
                    string[] p = h.Split(':');
                    if (i >= int.Parse(p[1]) && i < int.Parse(p[2])) keys |= 1 << int.Parse(p[0]); else if (i == int.Parse(p[2])) keys &= ~(1 << int.Parse(p[0]));
                }
            string touch = Environment.GetEnvironmentVariable("WESH_TOUCH");                   // testing: "x:y:from:to" touches a frame pixel
            if (!string.IsNullOrEmpty(touch))
                foreach (string h in touch.Split(','))
                {
                    string[] p = h.Split(':');
                    if (i >= int.Parse(p[2]) && i < int.Parse(p[3]))
                    {
                        touchX = (int)Math.Round(int.Parse(p[0]) / (double)Math.Max(1, fwidth) * 0xFFFE - 0x7FFF);
                        touchY = (int)Math.Round(int.Parse(p[1]) / (double)Math.Max(1, fheight) * 0xFFFE - 0x7FFF);
                        touching = true;
                    }
                    else if (i == int.Parse(p[3])) touching = false;
                }
            if (i < 5 && Environment.GetEnvironmentVariable("WESH_VKTRACE") == "1") Log.Write("run frame " + i);
            string st = Environment.GetEnvironmentVariable("WESH_STATE");                      // testing: "file|frame" loads a state
            if (!string.IsNullOrEmpty(st))
                foreach (string at in st.Split('|').Skip(1))                                       // "file|frame|frame…": loaded at each
                    if (i == int.Parse(at)) { LoadStateBytes(File.ReadAllBytes(st.Split('|')[0])); if (coop != null && i > 10) coop.StateLoaded("a save state", false); Log.Write("test: state loaded at frame " + i); }
            string wr = Environment.GetEnvironmentVariable("WESH_WRITE");                      // testing: "frame:address:u32;…" written into main RAM (DS)
            if (!string.IsNullOrEmpty(wr) && !is3ds)
                foreach (string w in wr.Split(';'))
                {
                    string[] pk = w.Split(':');
                    if (pk.Length == 3 && int.Parse(pk[0]) == i) { Marshal.WriteInt32(core.MemData(2), Convert.ToInt32(pk[1], 16) & 0x3FFFFF, Convert.ToInt32(pk[2], 16)); Log.Write("test: wrote " + pk[2] + " at " + pk[1]); }
                }
            Stopwatch fw = Stopwatch.StartNew();
            core.Run();
            if (coop != null) coop.AfterFrame();
            if (fw.ElapsedMilliseconds > 500) Log.Write("test: frame " + i + " took " + fw.ElapsedMilliseconds + " ms");
            string when = Environment.GetEnvironmentVariable("WESH_WHEN");                   // testing: "addr:mask:value:writeAddr:u32[:writeAddr:u32…];…" – once, at the end of the first frame where (u32 & mask) == value
            if (!string.IsNullOrEmpty(when) && !is3ds)
            {
                if (whenDone == null) whenDone = new HashSet<int>();
                string[] rules = when.Split(';');
                for (int r = 0; r < rules.Length; r++)
                {
                    string[] pk = rules[r].Split(':');
                    if (whenDone.Contains(r) || pk.Length < 5 || (r > 0 && !whenDone.Contains(r - 1))) continue;   // in order: each waits for the one before
                    IntPtr mem = core.MemData(2);
                    int v = Marshal.ReadInt32(mem, Convert.ToInt32(pk[0], 16) & 0x3FFFFF);
                    if ((v & Convert.ToInt32(pk[1], 16)) != Convert.ToInt32(pk[2], 16)) continue;
                    whenDone.Add(r);
                    for (int k = 3; k + 1 < pk.Length; k += 2) Marshal.WriteInt32(mem, Convert.ToInt32(pk[k], 16) & 0x3FFFFF, Convert.ToInt32(pk[k + 1], 16));
                    Log.Write("test: rule " + r + " fired at frame " + i);
                }
            }
            if (musicTest != null) musicTest.Frame(i);
            TestCandy(i);
            if (i % 120 == 0 && png != null) File.WriteAllText(png + ".progress", "frame " + i);
            int shotEvery; if (int.TryParse(Environment.GetEnvironmentVariable("WESH_SHOTS"), out shotEvery) && i % shotEvery == 0 && png != null)
                lock (frameLock) if (frame != null) frame.Save(png + "-" + i.ToString("D5") + ".png", ImageFormat.Png);
            frames++;
            if (tf != null)
            {
                Application.DoEvents();
                if (frameReady)
                {
                    Stopwatch sw = Stopwatch.StartNew();
                    Present();
                    double ms = sw.Elapsed.TotalMilliseconds; presentMs += ms; presents++; if (i > 60) presentMax = Math.Max(presentMax, ms);
                }
            }
        }
        if (tf != null)
        {
            Log.Write("test window: " + presents + " presents, " + (presentMs / Math.Max(1, presents)).ToString("0.00") + " ms each, worst " + presentMax.ToString("0.0") + " ms" + (nativeFailed ? ", FAILED" : ""));
            Point o = tf.PointToScreen(Point.Empty);
            using (Bitmap b = new Bitmap(tf.ClientSize.Width, tf.ClientSize.Height))
            {
                using (Graphics g = Graphics.FromImage(b)) g.CopyFromScreen(o, Point.Empty, b.Size);
                b.Save(png + "-window.png", ImageFormat.Png);
            }
            surfaceHwnd = IntPtr.Zero;
            if (vk != null) vk.Present(IntPtr.Zero, 1, 1, false);   // lets go of the window
            tf.Close();
        }
        lock (frameLock) if (frame != null) frame.Save(png, ImageFormat.Png);
        string saveAt = Environment.GetEnvironmentVariable("WESH_SAVEAT");                    // testing: keep a save state of the end
        if (!string.IsNullOrEmpty(saveAt)) File.WriteAllBytes(saveAt, core.SaveState());
        if (Environment.GetEnvironmentVariable("WESH_RAMBIN") == "1" && !is3ds) { byte[] ram = new byte[0x400000]; Marshal.Copy(core.MemData(2), ram, 0, ram.Length); File.WriteAllBytes(png + "-ram.bin", ram); }   // testing: main RAM at the end
        if (live && is3ds)
        {   // testing: write every RAM region next to the PNG for offline searching
            StringBuilder r = new StringBuilder();
            IntPtr fc; long fcSize;
            MemRegion stack = memMap.FirstOrDefault(m => m.Start == 0x0FFC0000) ?? memMap.FirstOrDefault();
            if (stack != null && Fcram.Find(stack.Ptr, out fc, out fcSize))
            {
                r.AppendLine("fcram " + fcSize.ToString("X") + " bytes, stack at +" + (stack.Ptr.ToInt64() - fc.ToInt64()).ToString("X"));
                if (Environment.GetEnvironmentVariable("WESH_DUMP") == "1")
                {
                    byte[] b = new byte[Math.Min(fcSize, 0x10000000)];
                    Marshal.Copy(fc, b, 0, b.Length);
                    File.WriteAllBytes(png + "-fcram.bin", b);
                }
            }
            else r.AppendLine("no fcram");
            foreach (MemRegion m in memMap)
            {
                r.AppendLine(m.Start.ToString("X8") + " " + m.Len.ToString("X"));
                if (Environment.GetEnvironmentVariable("WESH_DUMP") != "1") continue;
                byte[] b = new byte[m.Len];
                Marshal.Copy(m.Ptr, b, 0, b.Length);
                File.WriteAllBytes(png + "-" + m.Start.ToString("X8") + ".bin", b);
            }
            LiveReader7 lr = StartLive3ds();
            if (lr != null)
                try
                {
                    DexReader.Gen5Names names = DexReader.Gen7(romPath, null);
                    LiveState s = lr.Read();
                    for (int k = 0; k < 40 && !s.Ok; k++) { Thread.Sleep(250); s = lr.Read(); }            // a search is running
                    Func<int, string> place = i => i >= 0 && i < names.Places.Length ? names.Places[i] : "#" + i;
                    r.AppendLine("ok " + s.Ok + ", zone " + s.Zone + " = " + (s.Zone >= 0 && s.Zone < names.ZonePlace.Length ? place(names.ZonePlace[s.Zone]) : "?") + ", trainer " + (s.TrainerId & 0xFFFF));
                    r.AppendLine("  routes " + (names.Routes == null ? "none" : names.Routes.Length + ": " + string.Join(", ", names.Routes.Select(x => place(x)))) + Environment.NewLine + "  " + names.RouteInfo);
                    if (Environment.GetEnvironmentVariable("WESH_ZONES") == "1")
                        for (int z = 0; z < names.ZonePlace.Length; z++) r.AppendLine("  zone " + z + ": " + place(names.ZonePlace[z]));
                    foreach (LiveMon m in s.Party)
                        r.AppendLine("  party: " + (m.Species < names.Species.Length ? names.Species[m.Species] : "#" + m.Species) + " Lv" + m.Level + " HP " + m.Hp + "/" + m.MaxHp +
                                     " met " + place(m.Met) + " ot " + (m.OtId == s.TrainerId ? "me" : m.OtId.ToString("X8")));
                    r.AppendLine("  boxes: " + s.Boxes.Count + " " + string.Join(", ", s.Boxes.Take(10).Select(m => (m.Species < names.Species.Length ? names.Species[m.Species] : "#" + m.Species) + "@" + place(m.Met))));
                    RunTracker rt = new RunTracker(romPath, names, lr.M.Name);
                    r.AppendLine("  reader: " + lr.Where());
                    if (Environment.GetEnvironmentVariable("WESH_HEAPDUMP") == "1") File.WriteAllBytes(png + "-heap.bin", lr.Dump(0x08000000, 0xE00000));   // gen 6: the game heap
                    if (Environment.GetEnvironmentVariable("WESH_OPTS") == "1") r.AppendLine("  options: " + (lr.SetOptions(true, true) ?? "can't") + ", again: '" + lr.SetOptions(true, true) + "'; " + lr.Where());
                    r.AppendLine("  battle: trainer " + s.Trainer + ", foes " + string.Join(", ", s.Foes.Select(f => rt.SpeciesName(f[1]) + " Lv" + f[2] + " " + f[3] + "/" + f[4])));
                    r.AppendLine("  tracker " + rt.Key + ": changed " + rt.Update(s) + ", encounters " + rt.Data.Encounters.Count + ": " +
                                 string.Join(", ", rt.Data.Encounters.Take(12).Select(e => e.Name + "=" + rt.SpeciesName(e.Picks[0].Species))) + "; extras " + rt.Data.Extras.Count);
                    rt.WriteLive(s);
                    r.AppendLine("  wild: " + names.Wild.Count + " places; " + string.Join(" | ", names.Routes.Take(3).Select(x => place(x) + ": " +
                                 string.Join(",", (names.Wild.ContainsKey(x) ? names.Wild[x] : new HashSet<int>()).Select(rt.SpeciesName)))) + "; specials " + rt.Specials().Count +
                                 "; legend places: " + string.Join(", ", Enumerable.Range(0, names.Places.Length).Where(i => new[] { "Ruins of", "Ultra Space", "Poni Grove", "Ultra Deep", "Altar of", "Megalo", "Lake of the", "Aether Paradise" }.Any(t => names.Places[i].Contains(t))).Select(i => i + "=" + names.Places[i])));
                    string lf = Path.Combine(Paths.Home, "nuzlocke", rt.Key + ".live.json");
                    r.AppendLine("  live file: " + (File.Exists(lf) ? File.ReadAllText(lf).Substring(0, 160) : "none yet"));
                    r.AppendLine("  in battle " + s.InBattle + "; rare candies " + lr.ItemCount(50) + ", give 999: " + lr.GiveItem(50, 999) + " -> " + lr.ItemCount(50) +
                                 "; max repels " + lr.ItemCount(77) + ", give 99: " + lr.GiveItem(77, 99) + " -> " + lr.ItemCount(77));
                }
                catch (Exception e) { r.AppendLine("FAIL " + e); }
            if (Environment.GetEnvironmentVariable("WESH_MUSIC") == "1" && fcPtr != IntPtr.Zero)
                try
                {   // testing fast-forward music: find the game's music, then 10 seconds of it into <png>.music.wav
                    if (Environment.GetEnvironmentVariable("WESH_FCDUMP") == "1")
                        using (FileStream d = File.Create(png + ".fcram"))
                            for (long o = 0; o < fcLen; o += 1 << 24) { byte[] c = new byte[(int)Math.Min(1 << 24, fcLen - o)]; Marshal.Copy(new IntPtr(fcPtr.ToInt64() + o), c, 0, c.Length); d.Write(c, 0, c.Length); }
                    FastMusic fm = new FastMusic(romPath, fcPtr, fcLen, 48000);
                    for (int k = 0; k < 600 && !fm.Ready; k++) Thread.Sleep(50);
                    for (int k = 0; k < 400 && !fm.Found; k++) fm.Tick();
                    bool begun = fm.Begin();
                    short[] all = new short[48000 * 2 * 10], part = new short[4800 * 2];
                    for (int k = 0; k < 100; k++) { Thread.Sleep(20); fm.Pull(part, 4800); Array.Copy(part, 0, all, k * part.Length, part.Length); if (k == 50) fm.Check(); }
                    r.AppendLine("music: " + fm.Status + "; found " + fm.Found + ", begun " + begun + ", playing " + fm.NowPlaying);
                    using (BinaryWriter w = new BinaryWriter(File.Create(png + ".music.wav")))
                    {
                        w.Write(0x46464952); w.Write(36 + all.Length * 2); w.Write(0x45564157); w.Write(0x20746D66); w.Write(16); w.Write((short)1); w.Write((short)2);
                        w.Write(48000); w.Write(48000 * 4); w.Write((short)4); w.Write((short)16); w.Write(0x61746164); w.Write(all.Length * 2);
                        foreach (short x in all) w.Write(x);
                    }
                }
                catch (Exception e) { r.AppendLine("music FAIL " + e); }
            liveReport = r.ToString();
        }
        else if (live)
        {
            StringBuilder r = new StringBuilder();
            try
            {
                DexReader.Gen5Names names = DexReader.Gen5(romPath);
                r.AppendLine("code " + names.Code + ", ram " + core.MemSize(2) + " bytes, places " + names.Places.Length + ", zones " + names.ZonePlace.Length);
                LiveReader lr = new LiveReader(core.MemData(2), core.MemSize(2), names.Code, names.ZoneTable);
                LiveState s = lr.Read();
                Func<int, string> place = i => i >= 0 && i < names.Places.Length ? names.Places[i] : "#" + i;
                r.AppendLine("ok " + s.Ok + ", zone " + s.Zone + " = " + (s.Zone >= 0 && s.Zone < names.ZonePlace.Length ? place(names.ZonePlace[s.Zone]) : "?") +
                             ", in battle " + s.InBattle + ", trainer " + (s.TrainerId & 0xFFFF));
                foreach (LiveMon m in s.Party)
                    r.AppendLine("  party: " + (m.Species < names.Species.Length ? names.Species[m.Species] : "#" + m.Species) + " '" + m.Nick + "' Lv" + m.Level +
                                 " HP " + m.Hp + "/" + m.MaxHp + " met " + place(m.Met) + " pid " + m.Pid.ToString("X8"));
                uint ptr = ((uint)Marshal.ReadInt32(core.MemData(2), 0x24) & 0xFFFFFF) + (Gen5Code.Boundless(names.Code) ? 0x10800u : 0);
                int child = (ushort)Marshal.ReadInt16(core.MemData(2), (int)ptr + 0x41B5C), parent = (ushort)Marshal.ReadInt16(core.MemData(2), (int)ptr + 0x41B44);
                r.AppendLine("  child " + child + " parent " + parent + " -> " + place(names.ZonePlace[Math.Min(child, names.ZonePlace.Length - 1)]) + " / " + place(names.ZonePlace[Math.Min(parent, names.ZonePlace.Length - 1)]));
                r.AppendLine("  rare candies in the bag (RAM): " + lr.ItemCount(50) + "; give 999: " + lr.GiveItem(50, 999) + " -> " + lr.ItemCount(50) +
                             "; master balls before: " + lr.ItemCount(1));
                r.AppendLine("  boxes: " + s.Boxes.Count + " " + string.Join(", ", s.Boxes.Take(8).Select(m => (m.Species < names.Species.Length ? names.Species[m.Species] : "#" + m.Species) + "@" + place(m.Met))));
                // the names reader's wild areas and trainers, the run's specials, the battle as the run / battle helper sees it
                string game = DexReader.Gen5Game(names);
                RunTracker rt = new RunTracker(romPath, names, game);
                r.AppendLine("  " + names.RouteInfo + "; trainers " + names.Trainers.Count + " (story " + names.Trainers.Count(t => t.Story) + "); specials " + rt.Specials().Count);
                r.AppendLine("  routes: " + string.Join(", ", (names.Routes ?? new int[0]).Select(x => place(x))));
                r.AppendLine("  wild Route 1: " + string.Join(",", names.Wild.Where(w => place(w.Key) == "Route 1").SelectMany(w => w.Value).Select(rt.SpeciesName)));
                foreach (DexReader.Trainer7 t in names.Trainers.Where(t => t.Story).Take(6))
                    r.AppendLine("  story trainer " + t.Id + ": " + t.ClassName + " " + t.Name + " – " + string.Join(", ", t.Team.Select(x => rt.SpeciesName(x[0]) + " " + x[2])));
                for (int k = 0; k < 3; k++) { s = lr.Read(); Thread.Sleep(50); }
                if (Environment.GetEnvironmentVariable("WESH_OPTS") == "1") r.AppendLine("  options: " + (lr.SetOptions(true, true) ?? "can't") + ", again: '" + lr.SetOptions(true, true) + "'");
                if (Environment.GetEnvironmentVariable("WESH_DUMP") == "1") { byte[] ram = new byte[0x400000]; Marshal.Copy(core.MemData(2), ram, 0, ram.Length); File.WriteAllBytes(png + "-ram.bin", ram); }
                rt.Update(s);
                r.AppendLine("  battle: in " + s.InBattle + ", trainer " + s.Trainer + ", foes " + string.Join(", ", s.Foes.Select(f => rt.SpeciesName(f[1]) + " Lv" + f[2] + " " + f[3] + "/" + f[4])) +
                             "; fight " + (rt.Fight == null ? "none" : Json.Serialize(rt.Fight)) + "; " + lr.BattleInfo);
            }
            catch (Exception e) { r.AppendLine("FAIL " + e); }
            if (musicTest != null) r.Append(musicTest.Finish());       // testing fast-forward music (WESH_MUSIC, WESH_MUSICFF, WESH_SEQ)
            liveReport = r.ToString();
        }
        StopCore();
    }

    // speed: the page picks 1-4x; holding fast-forward or the speed toggle uses the fast speed from the settings
    volatile bool turbo;
    // normal speed, or the fast speed you picked (2/3/4/6/8x): toggled (Speed toggle), or while Fast-forward is held
    int Speed { get { return (keys & (1 << 16)) != 0 || turbo ? EmuSettings.Fast(settings.FastSpeed) : 1; } }
    void CycleFast()
    {
        // only the speeds ticked in the speed menu, in order
        List<int> c = settings.FastCycle.Count > 0 ? settings.FastCycle : new List<int>(EmuSettings.FastSpeeds);
        int cur = EmuSettings.Fast(settings.FastSpeed), nx = c.FirstOrDefault(x => x > cur);
        settings.FastSpeed = nx > 0 ? nx : c[0];
        settings.Changed(); SendState();
        Toast("Fast speed: " + (settings.FastSpeed == EmuSettings.Unlimited ? "unlimited" : settings.FastSpeed + "×") + (turbo ? "" : " (Speed toggle turns it on)"));
    }
    volatile int curSpeed = 1;
    // things that must happen between two frames (save states, cheats): queued here, run by the emulator thread
    readonly Queue<Action> jobs = new Queue<Action>();
    public void Job(Action a) { lock (jobs) jobs.Enqueue(a); }
    void RunJobs()
    {
        while (true)
        {
            Action a;
            lock (jobs) { if (jobs.Count == 0) return; a = jobs.Dequeue(); }
            try { a(); } catch (Exception e) { Log.Write("emulator job failed: " + e.Message); Toast("That didn't work: " + e.Message); }
        }
    }
    int lastKeys;
    int liveFails;                                               // live reads that failed in a row

    void Loop()
    {
        Stopwatch clock = Stopwatch.StartNew();
        double frameMs = 1000.0 / (core.Av.Fps > 1 ? core.Av.Fps : 60);
        double next = 0;                                            // when the next tick is due (ms on `clock`)
        Stopwatch played = Stopwatch.StartNew(), runTime = new Stopwatch();
        if (gl != null) gl.MakeCurrent();
        timeBeginPeriod(1);                                         // Sleep(1) really sleeps ~1 ms
        // testing: WESH_TURBO=<speed> starts fast-forwarded at that speed (0 = unlimited); WESH_FFPROF=1 logs where each
        // second's time went (game frames, live reads, save flushes, drawing, waiting)
        string tv = Environment.GetEnvironmentVariable("WESH_TURBO");
        int tvi; if (int.TryParse(tv, out tvi)) { settings.FastSpeed = tvi == 0 ? EmuSettings.Unlimited : EmuSettings.Fast(tvi); turbo = true; }
        bool prof = Environment.GetEnvironmentVariable("WESH_FFPROF") == "1";
        string pst = prof ? Environment.GetEnvironmentVariable("WESH_STATE") : null;          // with it: "file" loads that state first
        byte[] pstBytes = string.IsNullOrEmpty(pst) ? null : File.ReadAllBytes(pst.Split('|')[0]);
        if (pstBytes != null && Environment.GetEnvironmentVariable("WESH_NOFIRST") != "1") { LoadStateBytes(pstBytes); Log.Write("ffprof: state loaded"); }
        int reloadEvery; int.TryParse(Environment.GetEnvironmentVariable("WESH_RELOADEVERY"), out reloadEvery);   // testing: reload it every N frames
        if (!is3ds && coop == null) coop = CoopBattle.FromEnv(() => core.MemData(2), core.SaveState, LoadStateBytes, t => { if (t != "") Toast(t); });
        if (!is3ds && coop == null && tracker != null) coop = CoopBattle.FromRun(tracker.Key, () => core.MemData(2), core.SaveState, LoadStateBytes, t => { if (t != "") Toast(t); });   // a room's co-op run
        CoopRun();
        double pCore = 0, pLive = 0, pFlush = 0, pPresent = 0, pWait = 0, pTickMax = 0, pCoreMax = 0, pLast = 0; int pTicks = 0, pFrames = 0, pShown = 0;
        try
        {
            while (!stopping)
            {
                RunJobs();
                if (paused)
                {
                    if (!flushedPaused) { flushedPaused = true; FlushSram(false); }   // an in-game save just before pausing reaches the disk
                    if (repaint) Present(); Thread.Sleep(20); next = clock.Elapsed.TotalMilliseconds; continue;
                }
                flushedPaused = false;
                if (!testKeys)
                {   // keyboard (only while this window has focus) + every controller, through the bindings
                    InputState input = Controllers.Read(active ? KeySnapshot() : new HashSet<Keys>());
                    keys = input.Mask(settings);
                    turboTick++;
                    if ((keys & (1 << 25)) != 0 && (turboTick & 4) == 0) keys |= 1 << 8;              // Turbo A: A on / off every few ticks
                    if ((keys & (1 << 26)) != 0 && (turboTick & 4) == 0) keys |= 1 << 0;              // Turbo B
                    Stick(input);
                    int pressed = keys & ~lastKeys; lastKeys = keys;
                    if ((pressed & (1 << 17)) != 0) { turbo = !turbo; SendState(); }             // speed toggle: 1x <-> fast speed
                    if ((pressed & (1 << 20)) != 0) CycleFast();                                 // next fast speed
                    if ((pressed & (1 << 18)) != 0) SaveState("quick");                          // quick save
                    if ((pressed & (1 << 19)) != 0) LoadState("quick");                          // quick load
                    if ((pressed & (1 << 27)) != 0)                                              // mute on / off
                    {
                        if (settings.Volume > 0) { unmuteTo = settings.Volume; settings.Volume = 0; } else settings.Volume = unmuteTo > 0 ? unmuteTo : 60;
                        settings.Changed(); SendState(); Toast(settings.Volume == 0 ? "Muted" : "Sound on");
                    }
                }
                if (quickTest != null) QuickTest();
                if (coop != null && coop.Holding)
                {   // co-op battle: waiting for the other player – no frames; B takes the choice back
                    if (!flushedHold) { flushedHold = true; FlushSram(false); }
                    coop.BKey((keys & 1) != 0);
                    if ((keys & 1) != 0 && (coopKeys & 1) == 0) coop.TakeBack();
                    coopKeys = keys;
                    coop.Pump();
                    if (repaint) Present();
                    Thread.Sleep(5); next = clock.Elapsed.TotalMilliseconds; continue;
                }
                flushedHold = false;
                if (coop != null) coop.BKey((keys & 1) != 0);
                if (coop != null && (keys & 1) != 0 && (coopKeys & 1) == 0) coop.PressB();   // patch mode: B while waiting
                coopKeys = keys;
                int sp = curSpeed = Speed;
                bool unlimited = sp == EmuSettings.Unlimited;            // as many frames as fit in a 60th of a second, no waiting
                double tickStart = clock.Elapsed.TotalMilliseconds;
                lastTickMs = prevTickStart > 0 ? tickStart - prevTickStart : 0; prevTickStart = tickStart;
                FastSoundSwitch(sp, tickStart);
                if (sp > 1)
                {   // fast-forward sound: squeeze by how fast the game really runs (measured – a slow PC may not reach the
                    // speed you picked), plus a nudge when the sound queue runs full or low, so it never drops or runs dry
                    if (lastTickMs > 0 && lastTickFrames > 0)
                    {   // averaged over the last half second or so (frames and time apart, so uneven ticks don't skew it)
                        if (avgMs <= 0) { avgFrames = lastTickFrames; avgMs = lastTickMs; }
                        else { avgFrames = avgFrames * 0.9 + lastTickFrames * 0.1; avgMs = avgMs * 0.9 + lastTickMs * 0.1; }
                    }
                    realSpeed = avgMs > 0 ? avgFrames * frameMs / avgMs : (unlimited ? 8 : sp);
                    if (!unlimited) realSpeed = Math.Min(realSpeed, sp);
                    int q = wave != null && wave.Ok ? wave.Queued : FastQueue;
                    double ratio = realSpeed * (1 + Math.Max(-0.3, Math.Min(0.3, (q - FastQueue) * 0.1)));
                    stretchRatio = (float)Math.Max(1, Math.Min(64, ratio));
                }
                else avgMs = 0;
                int tickFrames = 0;
                // fast at a set speed (2-20x): `sp` frames owed per tick, but a tick never runs longer than 15 ms – so a picture
                // still comes every 60th of a second, like "unlimited". Before, all `sp` frames ran before one picture: when a PC
                // couldn't fit them in a 60th (10x ≈ 20-40 ms in BB2), pictures came 25-50 a second, unevenly – it stuttered.
                // Frames that don't fit are carried over (at most one tick's worth), so a hitch is made up, not raced after.
                bool paced = sp > 1 && !unlimited;
                ffCredit = paced ? Math.Min(ffCredit + sp, 2.0 * sp) : 0;
                for (int i = 0; (unlimited ? i == 0 || clock.Elapsed.TotalMilliseconds - tickStart < 15
                                 : paced ? ffCredit >= 1 && (i == 0 || clock.Elapsed.TotalMilliseconds - tickStart < 15)
                                 : i < sp) && !stopping; i++)
                {
                    if (paced) ffCredit--;
                    audioFrame = i; tickFrames++;
                    runTime.Restart();
                    core.Run();
                    if (coop != null && coop.AfterFrame()) { frames++; break; }   // co-op battle: this player's choice is in, hold
                    if (prof) { double cm = runTime.Elapsed.TotalMilliseconds; pCore += cm; if (cm > pCoreMax) pCoreMax = cm; pFrames++; }
                    if (prof && pstBytes != null && reloadEvery > 0 && frames > 0 && (reloadEvery < 1000 ? frames == reloadEvery : frames % reloadEvery == 0)) { LoadStateBytes(pstBytes); Log.Write("ffprof: state reloaded at frame " + frames); }
                    if (sp == 1 && frames > 300)
                    {   // frames that took longer than two frames' time (shader builds, disk): counted for the log
                        double ms = runTime.Elapsed.TotalMilliseconds;
                        if (ms > 2 * frameMs) { hitches++; if (ms > worstHitch) worstHitch = ms; }
                    }
                    if (touchHold > 0) touchHold--;
                    frames++; fpsFrames++;
                    if (frames % 300 == 0) { double f0 = clock.Elapsed.TotalMilliseconds; FlushSram(false); pFlush += clock.Elapsed.TotalMilliseconds - f0; }
                    if (live != null && frames % 30 == 0)
                    {
                        double l0 = clock.Elapsed.TotalMilliseconds;   // twice a second: what the game shows → the run (catches, deaths) and the sidebar
                        try
                        {
                            LiveState ls = live.Read();
                            if (ls.Ok) { tracker.Update(ls); tracker.WriteLive(ls); BeginInvokeSafe(panel.Invalidate); }
                            if (ls.Ok && (optBattleSet || optTextFast) && (live is LiveReader7 || live is LiveReader))
                            {
                                string m = live is LiveReader7 ? ((LiveReader7)live).SetOptions(optBattleSet, optTextFast) : ((LiveReader)live).SetOptions(optBattleSet, optTextFast);
                                if (!string.IsNullOrEmpty(m)) Log.Write("game options set: " + m);
                            }
                            if (frames % 120 == 0 && tracker.ReadPartner()) BeginInvokeSafe(panel.Invalidate);
                            if (embedded && ws != null) SendRun();
                            liveFails = 0;
                        }
                        catch (Exception e)
                        {   // a passing error (a file in use, a moment mid-change) is tried again next time; only an error that
                            // keeps coming for 10 s turns the live data off
                            if (++liveFails == 1) Log.Write("live read failed: " + e.Message);
                            if (liveFails >= 20) { Log.Write("live read failed 20 times in a row, live data off until the game restarts: " + e.Message); live = null; liveFails = 0; }
                        }
                        finally { pLive += clock.Elapsed.TotalMilliseconds - l0; }
                    }
                }
                lastTickFrames = tickFrames;
                FastSoundPump(sp, clock.Elapsed.TotalMilliseconds);
                if (frameReady || repaint)
                {
                    double d0 = clock.Elapsed.TotalMilliseconds;
                    Present();                                      // the last frame of this tick into the app window
                    pPresent += clock.Elapsed.TotalMilliseconds - d0; pShown++;
                    double t = clock.Elapsed.TotalMilliseconds;
                    if (sp == 1 && frames > 300 && lastShown > 0 && t - lastShown > 1.5 * frameMs) lateShown++;
                    lastShown = t; shown++;
                }
                // a steady clock at the game's frame rate (sp frames per tick when fast). At 1x the sound queue nudges it
                // by up to ±2%, so the sound neither runs dry nor piles up – frames come evenly, not in bursts
                double period = frameMs;
                if (sp == 1 && wave != null && wave.Ok)
                    period *= 1 + Math.Max(-0.02, Math.Min(0.02, (wave.Queued - WaveOut.Target) * 0.007));
                next += period;
                double now = clock.Elapsed.TotalMilliseconds;
                if (prof)
                {
                    pTicks++; if (now - tickStart > pTickMax) pTickMax = now - tickStart;
                    if (now - pLast >= 1000)
                    {
                        Log.Write("ffprof " + (sp == EmuSettings.Unlimited ? "unlimited" : sp + "x") + ": " + pFrames + " frames, " + pTicks + " ticks, " + pShown + " shown; game " + pCore.ToString("0") +
                                  " ms (max frame " + pCoreMax.ToString("0.0") + "), live " + pLive.ToString("0") + ", save " + pFlush.ToString("0") + ", draw " + pPresent.ToString("0") +
                                  ", wait " + pWait.ToString("0") + "; longest tick " + pTickMax.ToString("0") + " ms");
                        pCore = pLive = pFlush = pPresent = pWait = pTickMax = pCoreMax = 0; pTicks = pFrames = pShown = 0; pLast = now;
                    }
                }
                if (unlimited || now - next > 100) next = now;                   // fell far behind (loading, a hitch): don't race to catch up
                else
                {
                    if (next - now > 2) Thread.Sleep((int)(next - now - 1.5));
                    while (clock.Elapsed.TotalMilliseconds < next) Thread.SpinWait(40);   // the last bit exactly
                    if (prof) pWait += clock.Elapsed.TotalMilliseconds - now;
                }
            }
        }
        catch (Exception e)
        {
            Error = e.Message; Log.Write("emulator stopped: " + e);
            try { Toast("The game stopped because of an error – close it and start it again (your in-game save is kept)"); } catch { }
        }
        finally { timeEndPeriod(1); }
        if (played.Elapsed.TotalSeconds > 5)
            Log.Write("played " + frames + " frames in " + played.Elapsed.TotalSeconds.ToString("0") + " s (" + (frames / played.Elapsed.TotalSeconds).ToString("0.0") + " per second" +
                      (Native ? ", drawn into the app window" : "") + "); " + hitches + " slow frames at 1x" + (hitches > 0 ? ", worst " + worstHitch.ToString("0") + " ms" : "") +
                      "; " + lateShown + " of " + shown + " frames shown late");
        // quitting: the "when you quit" save state, made here (on the core's own thread, GPU cores need that)
        if (embedded && Error == null && frames > 120 && coop != null && coop.Busy) Log.Write("no \"when you quit\" save state: quit during a co-op fight or while waiting at a story trainer");
        else if (embedded && Error == null && frames > 120 && frames < 1800 && File.Exists(Path.Combine(StateDir, "auto.state")))
            Log.Write("no new \"when you quit\" save state: played under 30 s, the one from before stays");   // opened and closed at the title screen
        else if (embedded && Error == null && frames > 120)
        {
            quitSaving = true;
            try { SaveStateNow("auto"); } catch (Exception e) { Log.Write("auto save state failed: " + e.Message); }
            finally { quitSaving = false; }
        }
        if (gl != null) gl.Release();
    }
    volatile int audioFrame;
    double ffCredit;                                            // fast-forward frames owed (paced speeds)
    TimeStretch stretch; bool stretching; volatile float stretchRatio = 2;
    double lastTickMs, prevTickStart; int lastTickFrames;
    double realSpeed, avgFrames, avgMs; const int FastQueue = 5;                // fast-forward keeps a bit more sound queued (~80 ms): ticks are less even
    int hitches, lateShown, shown; double worstHitch, lastShown;
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);

    // 3DS Circle Pad: a controller's stick goes through as it is (any direction, any amount); without one, the direction keys
    volatile int stickX, stickY;                                // -32767..32767, right / down positive (libretro)
    int turboTick, unmuteTo;
    // the analog stick for the Circle Pad: the Xbox left stick / a pad's X-Y stick, when one is bound to the Circle Pad
    void Stick(InputState s)
    {
        int x = 0, y = 0;
        bool xbox, pad;
        lock (settings.Lock)
        {
            List<string> all = EmuSettings.CircleButtons.SelectMany(b => settings.Bind.ContainsKey(b) ? settings.Bind[b] : new List<string>()).ToList();
            xbox = all.Any(t => t.StartsWith("X:LS-")); pad = all.Any(t => t == "J:X-" || t == "J:X+" || t == "J:Y-" || t == "J:Y+");
        }
        if (s.XPresent && xbox) { x = s.LX; y = -s.LY; }
        int jx, jy;                                               // other pads: 0..65535 axes, centre 32767
        if (pad && s.Axes.TryGetValue('X', out jx) && s.Axes.TryGetValue('Y', out jy))
        {
            int ax = jx - 32767, ay = jy - 32767;
            if ((long)ax * ax + (long)ay * ay > (long)x * x + (long)y * y) { x = ax; y = ay; }
        }
        double mag = Math.Sqrt((double)x * x + (double)y * y);
        const double dead = 7000;                                 // radial dead zone, the rest stretched to the full range
        if (mag < dead) { stickX = stickY = 0; return; }
        double scale = Math.Min(32767, (mag - dead) / (32767 - dead) * 32767) / mag;
        stickX = (int)Math.Max(-32767, Math.Min(32767, x * scale));
        stickY = (int)Math.Max(-32767, Math.Min(32767, y * scale));
    }

    // ---- save states: <Weshonator>\states\<run>\<slot>.state (+ .png picture); "auto" is made when the game closes ----
    string StateDir
    {
        get
        {
            string key = tracker != null ? tracker.Key : BitConverter.ToString(System.Security.Cryptography.SHA1.Create().ComputeHash(
                Encoding.UTF8.GetBytes(Path.GetFullPath(romPath).ToLowerInvariant()))).Replace("-", "").Substring(0, 12);
            string d = Path.Combine(Paths.Home, "states", key);
            Directory.CreateDirectory(d);
            return d;
        }
    }
    // testing: WESH_QUICKTEST="save,first,every,count" – a quick save at frame `save`, then a quick load at `first` and
    // every `every` frames after (fast-forward on every other time), `count` loads; then the window closes
    static readonly string quickTest = Environment.GetEnvironmentVariable("WESH_QUICKTEST");
    protected override bool ShowWithoutActivation { get { return quickTest != null; } }
    int quickLoads; long quickNext = -1; bool quickSaved;
    void QuickTest()
    {
        int[] q = quickTest.Split(',').Select(int.Parse).ToArray();
        if (quickNext < 0) quickNext = q[1];
        if (!quickSaved && frames >= q[0]) { quickSaved = true; SaveState("quick"); }
        if (quickLoads < q[3] && frames >= quickNext)
        {
            quickLoads++; quickNext = frames + q[2]; turbo = quickLoads % 2 == 0;
            LoadState("quick"); Log.Write("quicktest: load " + quickLoads + " at frame " + frames + (turbo ? " (fast-forward)" : ""));
        }
        else if (quickLoads >= q[3] && frames >= quickNext) { quickNext = long.MaxValue; turbo = false; Log.Write("quicktest: done, " + frames + " frames, live data " + (live == null ? "off" : live.Read().Ok ? "ok" : "not ok")); BeginInvokeSafe(Close); }
    }
    void ResetGame()
    {
        if (core == null) return;
        core.Reset();
        if (coop != null) try { coop.StateLoaded("a reset", true); } catch (Exception e) { Log.Write("co-op: " + e.Message); }
    }
    void SaveState(string slot) { Job(() => { SaveStateNow(slot); Toast(slot == "quick" ? "Quick save done" : "Saved to slot " + slot); SendStates(); }); }
    void LoadState(string slot)
    {
        Job(() =>
        {
            string f = Path.Combine(StateDir, slot + ".state");
            if (!File.Exists(f)) { Toast("No save state there yet"); return; }
            LoadStateBytes(File.ReadAllBytes(f));
            if (coop != null) try { coop.StateLoaded("a save state", false); } catch (Exception e) { Log.Write("co-op: " + e.Message); }
            Log.Write("save state " + slot + " loaded (speed " + curSpeed + "×)");
            Toast(slot == "auto" ? "Back to where you quit" : slot == "quick" ? "Quick save loaded" : "Slot " + slot + " loaded");
        });
    }
    // Loading a state: on the 3DS Azahar builds its whole system anew, its RAM (FCRAM) too – a new block somewhere else,
    // the old one freed. Whatever still points into the old one (the live reader, fast-forward music) read freed memory
    // and the game crashed a few seconds after a quick load (black screen). So: the live reader's background search is
    // stopped first, and afterwards everything is pointed at the new FCRAM (or turned off if it can't be found).
    IntPtr dsRam; Func<IGameReader> dsReader;
    void LoadStateBytes(byte[] st)
    {
        LiveReader7 old7 = live as LiveReader7;
        if (old7 != null) old7.Stop();
        // a DS state carries the game's battery save as it was then: loaded as is, the older save went into the .sav a few
        // seconds later and the newer in-game save was gone. The save memory stays as it is now (like a real cartridge).
        byte[] sram = null; int size = is3ds ? 0 : core.MemSize(0); IntPtr sp = is3ds ? IntPtr.Zero : core.MemData(0);
        if (size > 0 && sp != IntPtr.Zero) { sram = new byte[size]; Marshal.Copy(sp, sram, 0, size); }
        try { core.LoadState(st); }
        finally
        {
            if (sram != null && core.MemSize(0) == sram.Length && core.MemData(0) != IntPtr.Zero) Marshal.Copy(sram, 0, core.MemData(0), sram.Length);
            AfterStateLoad(old7);
        }
    }
    void AfterStateLoad(LiveReader7 old7)
    {
        if (!is3ds)
        {   // melonDS keeps its RAM; should it ever move, the live reader follows
            if (live is LiveReader && dsReader != null && core.MemData(2) != dsRam)
            {
                Log.Write("save state: the DS RAM moved, live data follows");
                dsRam = core.MemData(2); live = core.MemSize(2) >= 0x400000 && dsRam != IntPtr.Zero ? dsReader() : null;
            }
            return;
        }
        if (fcPtr == IntPtr.Zero) return;
        MemRegion stack = memMap.FirstOrDefault(m => m.Start == 0x0FFC0000) ?? memMap.FirstOrDefault();
        IntPtr fc; long size; int found;
        Stopwatch sw = Stopwatch.StartNew();
        bool ok = Fcram.Relocate(fcPtr, fcLen, stack != null ? stack.Ptr : IntPtr.Zero, out fc, out size, out found);
        if (music != null) { music.End(); music = null; musicOn = false; }   // made anew with the new FCRAM (FastSoundSwitch)
        if (!ok)
        {
            Log.Write("save state: 3DS RAM not found again (" + found + " blocks like it) – live data and fast-forward music off until the game restarts");
            fcPtr = IntPtr.Zero; fcLen = 0;
            if (old7 != null) live = null;
            return;
        }
        long delta = fc.ToInt64() - fcPtr.ToInt64();
        foreach (MemRegion m in memMap)                                    // the regions that were in the old FCRAM
            if (m.Ptr.ToInt64() >= fcPtr.ToInt64() && m.Ptr.ToInt64() < fcPtr.ToInt64() + fcLen) m.Ptr = (IntPtr)(m.Ptr.ToInt64() + delta);
        if (delta != 0) Log.Write("save state: 3DS RAM moved by " + (delta >= 0 ? "+" : "-") + Math.Abs(delta).ToString("X") + " (found in " + sw.ElapsedMilliseconds + " ms), live data follows");
        fcPtr = fc; fcLen = size;
        if (old7 != null) live = new LiveReader7(fc, size, old7.M, old7);
    }
    void SaveStateNow(string slot)
    {
        byte[] st = core.SaveState();
        string f = Path.Combine(StateDir, slot + ".state");
        Paths.WriteSafe(f, st);
        byte[] raw = lastRaw;                                     // a small picture of the screen for the list
        if (raw == null && gl != null && glW > 0) raw = gl.Read(glW, glH, hwBottomLeft);   // drawn natively: copy this one back
        if (raw == null && vk != null && glW > 0) raw = vk.Read(glW, glH);
        if (raw == null) return;
        int W = raw[0] | (raw[1] << 8), H = raw[2] | (raw[3] << 8);
        using (Bitmap b = new Bitmap(W, H, PixelFormat.Format32bppRgb))
        {
            BitmapData bd = b.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            for (int y = 0; y < H; y++) Marshal.Copy(raw, 4 + y * W * 4, bd.Scan0 + y * bd.Stride, W * 4);
            b.UnlockBits(bd);
            using (Bitmap small = new Bitmap(W / 2, H / 2))
            {
                using (Graphics g = Graphics.FromImage(small)) { g.InterpolationMode = InterpolationMode.NearestNeighbor; g.DrawImage(b, 0, 0, W / 2, H / 2); }
                small.Save(Path.Combine(StateDir, slot + ".png"), ImageFormat.Png);
            }
        }
    }
    void SendStates()
    {
        if (ws == null) return;
        List<object> list = new List<object>();
        foreach (string slot in new[] { "auto", "quick", "1", "2", "3", "4", "5", "6" })
        {
            string f = Path.Combine(StateDir, slot + ".state"), img = Path.Combine(StateDir, slot + ".png");
            Dictionary<string, object> d = new Dictionary<string, object> { { "slot", slot }, { "used", File.Exists(f) } };
            if (File.Exists(f)) d["at"] = File.GetLastWriteTime(f).ToString("dd.MM. HH:mm");
            if (File.Exists(img)) d["img"] = "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(img));
            list.Add(d);
        }
        ws.SendText(Json.Serialize(new Dictionary<string, object> { { "t", "states" }, { "list", list } }));
    }
    // ---- cheats: straight into the game's memory (the bag the game uses right now), between two frames ----
    void Cheat(string what)
    {
        Job(() =>
        {
            if (live == null) { Toast("Cheats work in Pokémon Black / White / Black 2 / White 2, X / Y, Omega Ruby / Alpha Sapphire, Sun / Moon and Ultra Sun / Ultra Moon once the game is loaded"); return; }
            if (tracker != null && (what == "master" || what == "ultra")) tracker.CheatBall(what == "master" ? 1 : 2);   // these don't start the run
            switch (what)
            {
                case "candy": Toast(live.GiveItem(50, 999) ? "999 Rare Candies are in your bag" : "Couldn't find your bag – load your save first"); break;
                case "master": Toast(live.GiveItem(1, 99) ? "99 Master Balls are in your bag" : "Couldn't find your bag – load your save first"); break;
                case "ultra": Toast(live.GiveItem(2, 99) ? "99 Ultra Balls are in your bag" : "Couldn't find your bag – load your save first"); break;
                case "repel": Toast(live.GiveItem(77, 99) ? "99 Max Repels are in your bag" : "Couldn't find your bag – load your save first"); break;
                case "revive": Toast(live.GiveItem(29, 99) ? "99 Max Revives are in your bag" : "Couldn't find your bag – load your save first"); break;
                case "money": Toast(live.SetMoney(live is LiveReader7 ? 9999999u : 999999u) ? "Money set to ₽" + (live is LiveReader7 ? "9,999,999" : "999,999") : "Couldn't find your money – load your save first"); break;
            }
        });
    }

    // ---- several Rare Candies at once: the page works out the new level's EXP and stats and asks for it; the candies come out of
    // the bag (all but the last: the game's own level-up with it does the evolution and the last level's move). Then each move
    // learned on the way, one at a time ("learn"). Answers with {t: "candy", ok, text}.
    void EditMon(Dictionary<string, object> m)
    {
        string what = Convert.ToString(m["t"]);
        Job(() =>
        {
            Action<bool, string> answer = (ok, text) => { if (ws != null) ws.SendText(Json.Serialize(new Dictionary<string, object> { { "t", "candy" }, { "what", what }, { "ok", ok }, { "text", text } })); };
            try
            {
                if (live == null) { answer(false, "Load your save first"); return; }
                LiveState s = null;
                if (tracker != null) lock (tracker.Lock) s = tracker.Last;
                if (s == null) s = live.Read();
                if (s.InBattle) { answer(false, "Finish the battle first"); return; }
                uint pid = Convert.ToUInt32(Convert.ToString(m["pid"]), 16);
                string err;
                if (what == "learn")
                {
                    int slot = Convert.ToInt32(m["slot"]), move = Convert.ToInt32(m["move"]), pp = Convert.ToInt32(m["pp"]);
                    err = live.EditMon(pid, (o, l) => PkEdit.SetMove(o, l, slot, move, pp));
                    answer(err == null, err ?? "");
                    return;
                }
                int level = Convert.ToInt32(m["level"]), candies = Convert.ToInt32(m["candies"]);
                uint exp = Convert.ToUInt32(m["exp"]);
                int[] stats = ((System.Collections.IEnumerable)m["stats"]).Cast<object>().Select(x => Convert.ToInt32(x)).ToArray();
                int have = live.ItemCount(50);
                if (candies < 1) { answer(false, "Nothing to do"); return; }
                if (have < candies + 1) { answer(false, "That takes " + (candies + 1) + " Rare Candies – your bag has " + Math.Max(0, have)); return; }
                err = live.EditMon(pid, (o, l) => PkEdit.LevelUp(o, l, level, exp, stats));
                if (err == null && !live.TakeItem(50, candies)) Log.Write("rare candies: levelled up but couldn't take " + candies + " candies");
                if (err == null) Log.Write("rare candies: " + pid.ToString("x8") + " to level " + level + " (" + candies + " candies)");
                answer(err == null, err ?? "");
            }
            catch (Exception e) { Log.Write("rare candies failed: " + e); answer(false, "That didn't work: " + e.Message); }
        });
    }

    // ---- game clock: the DS clock the game sees, as an offset from the real time (time of day, and the season via
    // the month: Black/White seasons change every month). melonDS reads it when the game starts. ----
    int ClockValue(string key) { string v; lock (settings.Lock) if (settings.Core.TryGetValue(key, out v)) { int i; if (int.TryParse(v, out i)) return i; } return 0; }
    void Clock(int hours, int days)
    {
        lock (settings.Lock)
        {
            settings.Core["melonds_start_time_mode"] = hours == 0 && days == 0 ? "real" : "relative";
            settings.Core["melonds_start_time_relative_hour_offset"] = Math.Max(-23, Math.Min(23, hours)).ToString();
            settings.Core["melonds_start_time_relative_day_offset"] = days.ToString();
            settings.Core["melonds_start_time_relative_year_offset"] = "0";
            settings.Core["melonds_start_time_relative_minute_offset"] = "0";
        }
        settings.Changed();
        SendState();
        Toast("Game clock set – it applies the next time you start the game");
    }

    void Toast(string text) { if (ws != null) ws.SendText(Json.Serialize(new Dictionary<string, object> { { "t", "toast" }, { "text", text } })); }

    bool stopped, flushedPaused, flushedHold; volatile bool quitSaving;
    void StopCore()
    {
        if (stopped) return;
        stopped = true;
        stopping = true;
        if (thread != null) thread.Join(15000);
        if (thread != null && thread.IsAlive && quitSaving)
        {   // still writing the "when you quit" state (a 3DS state is big, a slow disk takes a while): give it time
            Log.Write("game: still saving the \"when you quit\" state, waiting up to a minute more");
            thread.Join(60000);
        }
        if (thread != null && thread.IsAlive)
        {   // the core hangs: keep the save, but don't unload the core under it (the process ends anyway)
            Log.Write("game: the emulation didn't stop within 15 s – closing without unloading the core");
            FlushSram(true);
            return;
        }
        FlushSram(true);
        if (wave != null) wave.Dispose();
        if (gl != null) gl.MakeCurrent();                       // the core frees its GPU things on unload
        VkContext keepVk = vk;                                    // its callbacks stay alive while the core unloads
        if (vk != null) { vk.Dispose(); vk = null; }            // ours first: the device is the core's
        VulkanStarted();
        if (core != null) core.Dispose();
        core = null; optStrings.Clear();
        GC.KeepAlive(keepVk);
        if (is3ds && !string.IsNullOrEmpty(saveDirGiven) && saveDir != null) PipelineList.SwapOut(saveDir);
        if (gl != null) { gl.Dispose(); gl = null; }
        try   // the DS core leaves an empty "melonDS DS" folder next to the save: tidy up
        {
            string junk = Path.Combine(saveDir ?? "", "melonDS DS");
            if (saveDir != null && Directory.Exists(junk) && Directory.GetFileSystemEntries(junk).Length == 0) Directory.Delete(junk);
        }
        catch { }
    }

    protected override void OnFormClosing(FormClosingEventArgs e) { StopCore(); base.OnFormClosing(e); }

    // ---- battery save: cores either keep it in memory (we load/store "<rom>.sav") or write it themselves ----
    string SavPath { get { return Path.ChangeExtension(romPath, ".sav"); } }
    void LoadSram()
    {
        int size = core.MemSize(0);
        if (size <= 0 || !File.Exists(SavPath)) return;
        byte[] b = File.ReadAllBytes(SavPath);
        Marshal.Copy(b, 0, core.MemData(0), Math.Min(size, b.Length));
        lastSram = b.Length == size ? b : null;
    }
    void FlushSram(bool force)
    {
        if (core == null) return;
        int size = core.MemSize(0);
        IntPtr p = core.MemData(0);
        if (size <= 0 || p == IntPtr.Zero) return;
        byte[] b = new byte[size];
        Marshal.Copy(p, b, 0, size);
        if (lastSram != null && Same(b, lastSram)) return;
        bool blank = true; foreach (byte x in b) if (x != 0xFF && x != 0) { blank = false; break; }
        if (blank && !File.Exists(SavPath)) return;
        if (blank && !BlankFile(SavPath))
        {   // an empty save never replaces a real one (the game can't erase its save by itself – something went wrong)
            if (!blankSaid) { blankSaid = true; Log.Write("the game's save memory is empty – not written over the save file"); }
            return;
        }
        // quitting: a few tries (a backup or the save reader may have the file open this moment)
        for (int i = 0; ; i++)
            try { Paths.WriteSafe(SavPath, b); lastSram = b; return; }
            catch (Exception e)
            {
                if (!force || i >= 5) { Log.Write("save write failed: " + e.Message); return; }
                Thread.Sleep(300);
            }
    }
    bool blankSaid;
    static bool BlankFile(string f) { try { foreach (byte x in File.ReadAllBytes(f)) if (x != 0xFF && x != 0) return false; return true; } catch { return false; } }
    static bool Same(byte[] a, byte[] b) { if (a.Length != b.Length) return false; for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false; return true; }

    // ---- libretro callbacks ----
    public static HashSet<string> seenEnv = new HashSet<string>();
    public static List<string> varDefs = new List<string>();
    bool Env(uint cmd, IntPtr data)
    {
        uint c = cmd & 0xFFFF;                                    // ignore the "experimental" flag
        seenEnv.Add(cmd.ToString("X"));
        if (c == 16 && data != IntPtr.Zero)                         // SET_VARIABLES: { key, "Description; a|b|c" } until a null key
            for (int i = 0; ; i++)
            {
                IntPtr k = Marshal.ReadIntPtr(data, i * 2 * IntPtr.Size), v = Marshal.ReadIntPtr(data, (i * 2 + 1) * IntPtr.Size);
                if (k == IntPtr.Zero) break;
                varDefs.Add(Marshal.PtrToStringAnsi(k) + " = " + Marshal.PtrToStringAnsi(v));
            }
        if (c == 36 && data != IntPtr.Zero)                         // SET_MEMORY_MAPS: the 3DS core's RAM by virtual address
            try
            {
                IntPtr d = Marshal.ReadIntPtr(data); int n = Marshal.ReadInt32(data, IntPtr.Size);
                List<MemRegion> list = new List<MemRegion>();
                for (int i = 0; i < n && i < 256; i++)
                {
                    IntPtr e = d + i * 8 * 8;                       // flags, ptr, offset, start, select, disconnect, len, addrspace
                    MemRegion r = new MemRegion { Ptr = Marshal.ReadIntPtr(e, 8) + (int)Marshal.ReadInt64(e, 16), Start = (uint)Marshal.ReadInt64(e, 24), Len = (uint)Marshal.ReadInt64(e, 48) };
                    if (r.Ptr != IntPtr.Zero && r.Len > 0) list.Add(r);
                }
                memMap = list;
                Log.Write("memory map: " + string.Join(", ", list.Select(r => r.Start.ToString("X8") + "+" + r.Len.ToString("X"))));
            }
            catch (Exception e) { Log.Write("memory map unreadable: " + e.Message); }
        switch (c)
        {
            case 3: Marshal.WriteByte(data, 1); return true;                       // GET_CAN_DUPE
            case 9: Marshal.WriteIntPtr(data, systemDirP); return true;             // GET_SYSTEM_DIRECTORY
            case 31: Marshal.WriteIntPtr(data, saveDirP); return true;              // GET_SAVE_DIRECTORY
            case 30: Marshal.WriteIntPtr(data, systemDirP); return true;            // GET_CORE_ASSETS_DIRECTORY
            case 10:                                                                // SET_PIXEL_FORMAT
            {
                int f = Marshal.ReadInt32(data);
                if (f != 1 && f != 2 && f != 0) return false;
                pixelFormat = f; return true;
            }
            case 15:                                                                // GET_VARIABLE: our settings, else the core's default
            {
                string key = Marshal.PtrToStringAnsi(Marshal.ReadIntPtr(data)), val;
                // co-op battles patch the battle code in memory: without the JIT the CPU always runs what's in memory now
                if (key == "melonds_jit_enable" && (Environment.GetEnvironmentVariable("WESH_COOP") != null || CoopRunJitOff)) val = "disabled";
                else lock (settings.Lock) if (key == null || !settings.Core.TryGetValue(key, out val)) return false;
                if (key == "citra_graphics_api" && val != "Software") val = WantVulkan ? "Vulkan" : "OpenGL";
                if (key == "melonds_render_mode" && dsSoftware) val = "software";
                if (key == "melonds_render_mode") { if (renderAtStart == null) renderAtStart = val; else val = renderAtStart; }   // the renderer is picked at start: a switch waits for the next start
                IntPtr p;
                if (!optStrings.TryGetValue(val, out p)) { p = core.Utf8(val); optStrings[val] = p; }
                Marshal.WriteIntPtr(data, IntPtr.Size, p);
                coreVersion = settings.Version;
                return true;
            }
            case 17: Marshal.WriteByte(data, (byte)(settings.Version != coreVersion ? 1 : 0)); return true;   // GET_VARIABLE_UPDATE
            case 52: Marshal.WriteInt32(data, 0); return true;                      // GET_CORE_OPTIONS_VERSION: legacy
            case 16: case 53: case 54: case 55: case 67: case 68: case 69: return true;   // option lists: accept, use defaults
            case 38: Marshal.WriteIntPtr(data, userP); return true;                 // GET_USERNAME
            case 39: Marshal.WriteInt32(data, 0); return true;                      // GET_LANGUAGE: English (RETRO_LANGUAGE_ENGLISH = 0)
            case 47: Marshal.WriteInt32(data, 3); return true;                      // GET_AUDIO_VIDEO_ENABLE (melonDS draws every frame anyway: "video off" saved nothing, measured)
            case 51: return true;                                                   // GET_INPUT_BITMASKS
            case 32:                                                                // SET_SYSTEM_AV_INFO
                core.Av = (RetroCore.AvInfo)Marshal.PtrToStructure(data, typeof(RetroCore.AvInfo));
                fwidth = (int)core.Av.Geometry.BaseWidth; fheight = (int)core.Av.Geometry.BaseHeight; return true;
            case 37:                                                                // SET_GEOMETRY
            {
                RetroCore.Geometry g = (RetroCore.Geometry)Marshal.PtrToStructure(data, typeof(RetroCore.Geometry));
                fwidth = (int)g.BaseWidth; fheight = (int)g.BaseHeight; return true;
            }
            case 27:                                                                // GET_LOG_INTERFACE
            {
                RetroCore.LogFn fn = CoreLog; core.Keep(fn);
                Marshal.WriteIntPtr(data, Marshal.GetFunctionPointerForDelegate(fn)); return true;
            }
            case 1: case 6: case 8: case 11: case 35: case 36: case 42: case 44: case 59: case 60: case 64: case 65: return true;
            case 7: BeginInvokeSafe(Close); return true;                            // SHUTDOWN
            case 56: Marshal.WriteInt32(data, WantVulkan ? 6 : 3); return true;     // GET_PREFERRED_HW_RENDER: Vulkan, else OpenGL core
            case 43: vkNegotiation = data; return true;                             // SET_HW_RENDER_CONTEXT_NEGOTIATION_INTERFACE (Vulkan)
            case 41:                                                                // GET_HW_RENDER_INTERFACE
                if (vk == null) return false;
                Marshal.WriteIntPtr(data, vk.Interface); return true;
            case 14:                                                                // SET_HW_RENDER: OpenGL or Vulkan
            {
                int type = Marshal.ReadInt32(data, 0);
                Log.Write("core wants hardware rendering: type " + type + ", version " + Marshal.ReadInt32(data, 36) + "." + Marshal.ReadInt32(data, 40));
                if (type == 6 && WantVulkan)
                {
                    hwWanted = hwVulkan = true;
                    hwReset = Marshal.ReadIntPtr(data, 8); hwDestroy = Marshal.ReadIntPtr(data, 48);
                    return true;
                }
                if (type != 1 && type != 3) return false;
                hwWanted = true; hwCore = type == 3;
                hwReset = Marshal.ReadIntPtr(data, 8);
                hwBottomLeft = Marshal.ReadByte(data, 34) != 0;
                hwMajor = Marshal.ReadInt32(data, 36); hwMinor = Marshal.ReadInt32(data, 40);
                hwDestroy = Marshal.ReadIntPtr(data, 48);
                hwDebug = Marshal.ReadByte(data, 56) != 0;
                hwFb = () => (UIntPtr)(gl != null ? gl.Fbo : 0u);
                hwProc = (name) => gl != null ? gl.ProcAddress(Marshal.PtrToStringAnsi(name)) : IntPtr.Zero;
                core.Keep(hwFb); core.Keep(hwProc);
                Marshal.WriteIntPtr(data, 16, Marshal.GetFunctionPointerForDelegate(hwFb));
                Marshal.WriteIntPtr(data, 24, Marshal.GetFunctionPointerForDelegate(hwProc));
                return true;
            }
            default: return false;
        }
    }

    readonly Dictionary<string, int> coreSeen = new Dictionary<string, int>();
    void CoreLog(int level, IntPtr fmt)
    {
        string s0 = Marshal.PtrToStringAnsi(fmt) ?? "";
        if (level < 2 && s0.IndexOf("RTC") < 0 && Environment.GetEnvironmentVariable("WESH_CORELOG") != "1") return;          // warnings and errors (and the clock it starts)
        if (s0.Contains("FetchVariable") || s0.Contains("(STUBBED)")) return;   // 3DS: options we leave at their default, unemulated services
        string key = System.Text.RegularExpressions.Regex.Replace(s0, @"^\s*\[[^\]]*\]\s*", "");
        key = key.Length > 120 ? key.Substring(0, 120) : key;
        int n; lock (coreSeen) { coreSeen.TryGetValue(key, out n); coreSeen[key] = ++n; }
        if (n > 5) { if (n == 6 || n % 1000 == 0) Log.Write("core: (repeats, shown " + n + "×) " + key); return; }       // e.g. the wireless service, many times a second
        try { Log.Write("core: " + s0.Trim()); } catch { }
    }

    // screen sharing (SoulLink): the page sends this game's frames to the partner. Native drawing keeps the picture
    // on the GPU, so the frame is copied back – Vulkan without waiting (it arrives one frame later), OpenGL at ~30 a second.
    // By the clock, not per frame: fast-forward makes many more frames, and copying them all (8× = hundreds a second)
    // slowed the game itself down while the partner's stream got more frames than it needs
    volatile bool sharing; bool vkShareStarted; double lastShare = -100;
    readonly Stopwatch shareClock = Stopwatch.StartNew();
    void ShareFrame(int W, int H)
    {
        try
        {
            double t = shareClock.Elapsed.TotalMilliseconds;
            if (vk != null)
            {
                if (vkShareStarted)
                {
                    byte[] r = vk.ReadTake(3000000);             // the copy started one frame ago: normally done; waits 3 ms at most
                    if (r != null) ws.SendFrame(r);
                    vkShareStarted = false;
                }
                if (t - lastShare >= 15) { vk.ReadStart(W, H); vkShareStarted = true; lastShare = t; }   // up to ~60 a second
            }
            else if (gl != null && t - lastShare >= 30)
            {
                lastShare = t;
                byte[] r = gl.Read(W, H, hwBottomLeft);
                if (r != null) ws.SendFrame(r);
            }
        }
        catch (Exception e) { sharing = false; Log.Write("screen share: " + e.Message); }
    }

    void Video(IntPtr data, uint w, uint h, UIntPtr pitchP)
    {
        if (data == IntPtr.Zero) return;                          // duplicate frame
        int pitch = (int)(ulong)pitchP, W = (int)w, H = (int)h;
        // one buffer: [u16 width][u16 height] + W*H pixels as B,G,R,X (what the page draws, and the window too)
        byte[] raw;
        if ((long)data == -1)
        {   // the GPU drew it into our framebuffer (OpenGL) or handed us its image (Vulkan)
            if (vk != null)
            {
                vk.FrameDone();
                if (++vkFrames == 300) VulkanStarted();
                if (!vk.HasImage) return;
            }
            else if (gl == null) return;
            glW = W; glH = H;
            if ((embedded || testNative) && Native)
            {   // drawn into the app window after this tick – nothing to copy back
                lastRaw = null; frameReady = true;
                fwidth = W; fheight = H;
                if (W != sentW || H != sentH) SendSize();
                if (sharing && ws != null) ShareFrame(W, H);
                return;
            }
            if (SkipCopy()) return;
            raw = vk != null ? vk.Read(W, H) : gl.Read(W, H, hwBottomLeft);
            if (raw == null) return;
            W = raw[0] | (raw[1] << 8); H = raw[2] | (raw[3] << 8);
        }
        else
        {
        if (SkipCopy()) return;
        raw = new byte[4 + W * H * 4];
        raw[0] = (byte)W; raw[1] = (byte)(W >> 8); raw[2] = (byte)H; raw[3] = (byte)(H >> 8);
        if (pixelFormat == 1)
            for (int y = 0; y < H; y++) Marshal.Copy(data + y * pitch, raw, 4 + y * W * 4, W * 4);
        else
        {
            byte[] src = new byte[W * 2];
            for (int y = 0; y < H; y++)
            {
                Marshal.Copy(data + y * pitch, src, 0, W * 2);
                for (int x = 0; x < W; x++)
                {
                    int v = src[2 * x] | (src[2 * x + 1] << 8), r, g, bl;
                    if (pixelFormat == 2) { r = (v >> 11) & 31; g = (v >> 5) & 63; bl = v & 31; r = (r << 3) | (r >> 2); g = (g << 2) | (g >> 4); bl = (bl << 3) | (bl >> 2); }
                    else { r = (v >> 10) & 31; g = (v >> 5) & 31; bl = v & 31; r = (r << 3) | (r >> 2); g = (g << 3) | (g >> 2); bl = (bl << 3) | (bl >> 2); }
                    int o = 4 + (y * W + x) * 4;
                    raw[o] = (byte)bl; raw[o + 1] = (byte)g; raw[o + 2] = (byte)r; raw[o + 3] = 255;
                }
            }
        }
        }
        fwidth = W; fheight = H;
        if (embedded)
        {
            lastRaw = raw;
            if (Native) { frameReady = true; if (W != sentW || H != sentH) SendSize(); if (sharing && ws != null) { double t = shareClock.Elapsed.TotalMilliseconds; if (t - lastShare >= 15) { lastShare = t; ws.SendFrame(raw); } } }
            else if (ws != null) ws.SendFrame(raw);
            return;
        }
        Bitmap b = new Bitmap(W, H, PixelFormat.Format32bppRgb);
        BitmapData bd = b.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        try { for (int y = 0; y < H; y++) Marshal.Copy(raw, 4 + y * W * 4, bd.Scan0 + y * bd.Stride, W * 4); }
        finally { b.UnlockBits(bd); }
        Bitmap old;
        lock (frameLock) { old = frame; frame = b; }
        if (old != null) old.Dispose();
        if (!headless) BeginInvokeSafe(Invalidate);
    }
    byte[] lastRaw;
    // fast-forward: copying every frame back from the GPU (or converting it) costs more than running it, and only
    // about one per screen refresh is ever shown – the rest are skipped
    readonly Stopwatch copyClock = Stopwatch.StartNew(); double lastCopy = -100;
    bool SkipCopy()
    {
        double t = copyClock.Elapsed.TotalMilliseconds;
        if (curSpeed > 1 && !headless && t - lastCopy < 14) return true;
        lastCopy = t; return false;
    }

    void AudioOne(short l, short r) { }
    UIntPtr AudioBatch(IntPtr data, UIntPtr frames)
    {
        int sp = curSpeed, n = (int)(ulong)frames;
        if (headless && audioOut != "")
        {   // testing: WESH_AUDIOOUT=file writes the game's raw sound (16-bit stereo)
            if (audioOut == null) audioOut = Environment.GetEnvironmentVariable("WESH_AUDIOOUT") ?? "";
            if (audioOut != "") { byte[] b = new byte[n * 4]; Marshal.Copy(data, b, 0, b.Length); using (FileStream fs = new FileStream(audioOut, FileMode.Append)) fs.Write(b, 0, b.Length); }
        }
        if (wave == null || !wave.Ok) return frames;
        // never waits: the game loop's clock keeps time (a full queue drops this bit of sound instead)
        if (sp == 1)
        {
            if (stretching) { stretch.Reset(); stretching = false; }
            if (fadeIn > 0)
            {   // just back from fast-forward: the game's sound comes back in over a few ms, without a click
                short[] b = new short[n * 2];
                Marshal.Copy(data, b, 0, b.Length);
                for (int i = 0; i < n && fadeIn > 0; i++, fadeIn--)
                {
                    float g = 1 - (float)fadeIn / FadeInLen;
                    b[2 * i] = (short)(b[2 * i] * g); b[2 * i + 1] = (short)(b[2 * i + 1] * g);
                }
                wave.Push(b, false, () => stopping || paused, settings.Volume);
            }
            else wave.Push(data, n, false, () => stopping || paused, settings.Volume);
            return frames;
        }
        string mode = settings.FastSound;
        if (mode == "stretch")
        {   // fast: all of the sound, squeezed into real time at the same pitch (no clicks between frames)
            if (stretch == null) stretch = new TimeStretch((int)Math.Round(core.Av.SampleRate));
            stretching = true;
            stretch.Ratio = stretchRatio;
            short[] buf = new short[n * 2];
            Marshal.Copy(data, buf, 0, buf.Length);
            short[] o = stretch.Feed(buf);
            if (o.Length > 0) wave.Push(o, false, () => stopping || paused, settings.Volume);
        }
        else if (lag != null && (mode == "chunks" || (mode == "music" && !musicOn))) lag.Append(data, n);
        // music (playing from the game's files) and mute: the game's own sound is left out
        return frames;
    }

    // ---- fast-forward sound at normal speed (chunks / music – fast_sound.cs); "stretch" is in AudioBatch
    string audioOut;
    LagPlayer lag; IFastMusic music; bool wasFast, musicOn; double lastPump, pumpFrac; int fadeIn, musicCheck;
    IntPtr fcPtr; long fcLen;
    bool? dsMusicOk;                            // a DS game whose music the "music" mode can play (its sound archive has music sequences)
    bool DsMusicOk { get { if (dsMusicOk == null) dsMusicOk = !is3ds && romPath.EndsWith(".nds", StringComparison.OrdinalIgnoreCase) && DsMusic.Has(romPath); return dsMusicOk.Value; } }
    int FadeInLen { get { return Math.Max(1, (int)(core.Av.SampleRate / 40)); } }

    // at the start of a tick: fast-forward starts or ends
    void FastSoundSwitch(int sp, double now)
    {
        if (wave == null || !wave.Ok) return;
        string mode = settings.FastSound;
        int rate = (int)Math.Round(core.Av.SampleRate);
        if (music == null && mode == "music" && is3ds && fcPtr != IntPtr.Zero) music = new FastMusic(romPath, fcPtr, fcLen, rate);
        else if (music == null && mode == "music" && DsMusicOk && core.MemSize(2) >= 0x400000) music = new DsMusic(romPath, () => core.MemData(2), core.MemSize(2), rate);   // DS: ds_music.cs
        if (music != null && mode == "music") music.Tick();                 // finds the game's music buffer (once, bit by bit)
        bool fast = sp > 1;
        if (fast && !wasFast)
        {
            if (lag == null) lag = new LagPlayer(rate);
            lag.Reset();
            musicOn = mode == "music" && music != null && music.Ready && music.Begin();
            lastPump = now; pumpFrac = 0; musicCheck = 0;
        }
        else if (!fast && wasFast)
        {
            if (music != null) music.End();
            musicOn = false;
            if (settings.FastSound != "stretch") fadeIn = FadeInLen;
        }
        wasFast = fast;
    }

    // at the end of a tick: as much sound as real time has passed (a little more or less to keep the queue steady)
    void FastSoundPump(int sp, double now)
    {
        if (sp <= 1 || wave == null || !wave.Ok || lag == null) return;
        string mode = settings.FastSound;
        if (mode == "stretch" || mode == "mute") { lastPump = now; return; }
        if (mode == "music" && music != null && music.Ready && ++musicCheck % 15 == 0)
        {   // four times a second: did the game's music change (or stop)?
            if (musicOn) music.Check(); else musicOn = music.Begin();
        }
        double need = Math.Max(0, Math.Min(0.25, (now - lastPump) / 1000)) * core.Av.SampleRate;
        lastPump = now;
        need *= 1 + Math.Max(-0.3, Math.Min(0.3, (FastQueue - wave.Queued) * 0.1));
        pumpFrac += need;
        int n = (int)pumpFrac; pumpFrac -= n;
        if (n <= 0) return;
        short[] buf = new short[n * 2];
        if (musicOn) music.Pull(buf, n); else if (mode == "chunks" || mode == "music") lag.Pull(buf, n);
        wave.Push(buf, false, () => stopping || paused, settings.Volume);
    }
    void Poll() { }
    public static HashSet<string> seenQueries = new HashSet<string>();
    short State(uint port, uint device, uint index, uint id)
    {
        if (headless && seenQueries.Count < 60) seenQueries.Add(port + "/" + device + "/" + index + "/" + id);
        if (port != 0) return 0;
        if (is3ds && device == 5 && index == 0 && id < 2)         // 3DS Circle Pad ← a stick bound to it (analog), else its keys
        {
            int sx = stickX, sy = stickY;
            if (sx != 0 || sy != 0) return (short)(id == 0 ? sx : sy);
            int k = keys;                                         // bits 21-24: Circle Pad up, down, left, right
            if (id == 0) return (short)(((k >> 24) & 1) * 0x7FFF - ((k >> 23) & 1) * 0x7FFF);
            return (short)(((k >> 22) & 1) * 0x7FFF - ((k >> 21) & 1) * 0x7FFF);
        }
        if (coop != null && coop.BlockInput)                      // co-op battle: the partner is choosing – only the engine's taps
        {
            if (device == 6 || device == 2)
            {
                if (id == 0) return (short)coop.TouchX;
                if (id == 1) return (short)coop.TouchY;
                if (id == 2 || (device == 6 && id == 3)) return (short)(coop.Touching ? 1 : 0);
            }
            return 0;
        }
        if (device == 1)                                          // joypad
        {
            int m = keys;
            if (!is3ds) m |= ((keys >> 21) & 0xF) << 4;           // a DS game: the Circle Pad bindings work as its D-pad
            if (id == 256) return (short)(m & 0xFFFF);
            return (short)((m >> (int)id) & 1);
        }
        if (device == 6 || device == 2)                           // pointer / mouse: the touch screen
        {
            if (id == 0) return (short)touchX;
            if (id == 1) return (short)touchY;
            if (id == 2) return (short)(touching || touchHold > 0 ? 1 : 0);
            if (device == 6 && id == 3) return (short)(touching || touchHold > 0 ? 1 : 0);
        }
        return 0;
    }

    void BeginInvokeSafe(Action a)
    {
        try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); } catch { }
    }

    // ---- window: drawing, keys, mouse ----
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Color.Black);
        lock (frameLock)
        {
            if (frame == null) return;
            float s = Math.Min((float)GameWidth / frame.Width, (float)ClientSize.Height / frame.Height);
            int w = (int)(frame.Width * s), h = (int)(frame.Height * s);
            drawRect = new Rectangle((GameWidth - w) / 2, (ClientSize.Height - h) / 2, w, h);
            e.Graphics.InterpolationMode = settings.Smooth ? InterpolationMode.HighQualityBilinear : InterpolationMode.NearestNeighbor;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
            e.Graphics.DrawImage(frame, drawRect);
        }
        if (fpsWatch.ElapsedMilliseconds > 1000)
        {
            Text = Path.GetFileNameWithoutExtension(romPath) + " – " + (fpsFrames * 1000 / fpsWatch.ElapsedMilliseconds) + " fps" +
                   ((keys & (1 << 16)) != 0 ? " ⏩" : "") + (paused ? " (paused)" : "") + " – Weshonator 3000";
            fpsWatch.Restart(); fpsFrames = 0;
        }
    }
    protected override void OnResize(EventArgs e) { base.OnResize(e); Invalidate(); }

    // every key goes into `down`; the bindings (EmuSettings) decide what it does. WM_KEYDOWN / WM_KEYUP are caught
    // before WinForms can use them for focus or menus.
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        const int WM_KEYDOWN = 0x100, WM_SYSKEYDOWN = 0x104;
        Keys k = keyData & Keys.KeyCode;
        if (msg.Msg == WM_KEYDOWN || msg.Msg == WM_SYSKEYDOWN)
        {
            if (k == Keys.F1) { ShowControls(); return true; }
            if (k == Keys.F2) { ToggleSidebar(); return true; }
            if (k == Keys.F11) { ToggleFullscreen(); return true; }
            if (k == Keys.P && !Bound(Keys.P)) { paused = !paused; Invalidate(); return true; }
            if (k == Keys.R && (keyData & Keys.Control) != 0) { Job(ResetGame); return true; }
            if (k == Keys.Escape && FormBorderStyle == FormBorderStyle.None) { ToggleFullscreen(); return true; }
            lock (down) down.Add(k);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }
    bool Bound(Keys k) { lock (settings.Lock) return settings.Bind.Values.Any(l => l.Contains("K:" + k)); }
    protected override void OnKeyUp(KeyEventArgs e) { lock (down) down.Remove(e.KeyCode); e.Handled = true; }
    protected override void WndProc(ref Message m)
    {
        const int WM_KEYUP = 0x101, WM_SYSKEYUP = 0x105;
        if (m.Msg == WM_KEYUP || m.Msg == WM_SYSKEYUP) { lock (down) down.Remove((Keys)(int)m.WParam & Keys.KeyCode); }
        base.WndProc(ref m);
    }
    volatile bool active;                                       // the keyboard only counts while this window (or the app page) is in front
    protected override void OnActivated(EventArgs e) { base.OnActivated(e); active = true; }
    protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); active = false; lock (down) down.Clear(); touching = false; }
    void ToggleFullscreen()
    {
        if (FormBorderStyle == FormBorderStyle.None) { FormBorderStyle = FormBorderStyle.Sizable; WindowState = FormWindowState.Normal; }
        else { FormBorderStyle = FormBorderStyle.None; WindowState = FormWindowState.Maximized; }
    }

    void Touch(MouseEventArgs e, bool down)
    {
        if (drawRect.Width <= 0 || drawRect.Height <= 0) return;
        double fx = (e.X - drawRect.X) / (double)drawRect.Width, fy = (e.Y - drawRect.Y) / (double)drawRect.Height;
        fx = Math.Max(0, Math.Min(1, fx)); fy = Math.Max(0, Math.Min(1, fy));
        touchX = (int)Math.Round(fx * 0xFFFE - 0x7FFF); touchY = (int)Math.Round(fy * 0xFFFE - 0x7FFF);
        touching = down;
    }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) Touch(e, true); }
    protected override void OnMouseMove(MouseEventArgs e) { Touch(e, e.Button == MouseButtons.Left); }
    protected override void OnMouseUp(MouseEventArgs e) { if (e.Button == MouseButtons.Left) Touch(e, false); }

    // ---- embedded: talk to the app page ----
    static readonly System.Web.Script.Serialization.JavaScriptSerializer Json = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = int.MaxValue };
    string lastRunJson; DateTime lastRunSent = DateTime.MinValue;
    string gameVersion = "";                                   // which of the pair (Alpha Sapphire: Kyogre instead of Groudon on the page)

    // the run as the page's Run tab shows it: place, battle, my team, encounters (mine + the partner's), partner status
    void SendRun()
    {
        if (tracker == null || ws == null) return;
        string json;
        lock (tracker.Lock)
        {
            LiveState s = tracker.Last;
            Dictionary<string, object> d = new Dictionary<string, object> { { "t", "run" } };
            d["place"] = s != null ? tracker.ZoneName(s.Zone) : "";
            d["placeId"] = s != null ? tracker.ZonePlace(s.Zone) : -1;
            d["inBattle"] = s != null && s.InBattle;
            d["gender"] = s != null ? s.PlayerGender : -1;
            d["version"] = gameVersion;
            d["team"] = s == null ? new List<object>() : s.Party.Select(m => (object)new Dictionary<string, object> {
                { "species", m.Egg ? 0 : m.Species }, { "name", m.Egg ? "Egg" : (m.Nick.Length > 0 ? m.Nick : tracker.SpeciesName(m.Species)) },
                { "level", m.Level }, { "hp", m.Hp }, { "maxHp", m.MaxHp }, { "form", m.Form }, { "moves", m.Moves } }).ToList();
            // every Pokémon of mine on the run: the routes' encounters, then the extras (dupes, gifts on a used route, by hand)
            Func<Pick, bool, Dictionary<string, object>> pick = (p, extra) => new Dictionary<string, object> {
                { "id", p.Pid }, { "place", p.Place }, { "name", p.Place >= 0 ? tracker.PlaceName(p.Place) : "" }, { "species", p.Species },
                { "nick", p.Nick.Length > 0 ? p.Nick : p.Species > 0 ? tracker.SpeciesName(p.Species) : "" }, { "level", p.Level }, { "dead", p.Dead },
                { "extra", extra }, { "fled", p.Fled }, { "manual", p.Manual } };
            List<object> mine = new List<object>();
            foreach (Encounter e in tracker.Data.Encounters)
                if (e.Picks.Count > 0 && e.Picks[0] != null) { Dictionary<string, object> x = pick(e.Picks[0], false); x["place"] = e.Place; x["name"] = e.Name; mine.Add(x); }
            foreach (Pick p in tracker.Data.Extras) mine.Add(pick(p, true));
            d["mine"] = mine;
            d["routes"] = tracker.Routes.Select(pl => (object)new Dictionary<string, object> { { "place", pl }, { "name", tracker.PlaceName(pl) } }).ToList();
            d["links"] = tracker.Data.Links.Select(l => (object)new Dictionary<string, object> { { "a", l.A }, { "b", l.B }, { "on", l.On }, { "at", l.At } }).ToList();
            d["specials"] = tracker.Specials().Select(x => (object)new Dictionary<string, object> { { "place", x.Id }, { "name", x.Name }, { "kind", x.Kind },
                { "where", x.Where ?? "" }, { "species", x.Species } }).ToList();
            d["beaten"] = tracker.Data.Beaten;
            if (tracker.Data.Game == RunTracker.ReduxGame) { d["challenge"] = tracker.Data.Challenge; d["trainerLevels"] = tracker.StoryLevels(); }
            d["started"] = tracker.Data.Started;
            if (tracker.Data.Lost != null) { d["lost"] = tracker.Data.Lost; d["lostTo"] = tracker.Data.LostTo ?? ""; }
            d["game"] = tracker.Data.Game;
            d["pending"] = tracker.Pending;
            d["foe"] = s != null && s.InBattle && !s.Trainer && s.FoeSpecies > 0
                ? new Dictionary<string, object> { { "species", s.FoeSpecies }, { "level", s.FoeLevel }, { "hp", s.FoeHp }, { "maxHp", s.FoeMaxHp } } : null;
            d["trainerBattle"] = s != null && s.InBattle && s.Trainer;
            d["fight"] = tracker.Fight;                                   // the battle helper: who, which kind, story fight, moves
            d["partner"] = tracker.Partner;
            json = Json.Serialize(d);
        }
        if (json != lastRunJson || (DateTime.UtcNow - lastRunSent).TotalSeconds >= 10)
        {
            lastRunJson = json; lastRunSent = DateTime.UtcNow;
            ws.SendText(json);
        }
        SendParty();
    }

    // team + PC for the Pokédex (team list, member pages, team builder) – the same shape souldew's live data has
    string lastPartyJson;
    void SendParty()
    {
        LiveState s;
        lock (tracker.Lock) s = tracker.Last;
        if (s == null || !s.Ok) return;
        Func<LiveMon, string, Dictionary<string, object>> mon = (m, key) => new Dictionary<string, object> {
            { "key", key }, { "species", m.Species }, { "form", m.Form }, { "nick", m.Nick }, { "level", m.Level }, { "hp", m.Hp }, { "maxHp", m.MaxHp },
            { "item", m.Item }, { "moves", m.Moves }, { "exp", m.Exp }, { "egg", m.Egg }, { "stats", m.Stats },
            { "summary", new Dictionary<string, object> { { "nature", m.Nature }, { "ability", m.Ability }, { "ivs", m.Ivs }, { "evs", m.Evs } } } };
        List<object> party = s.Party.Where(m => !m.Egg).Select(m => (object)mon(m, "live-" + m.Pid.ToString("x8"))).ToList();
        List<object> pc = s.Boxes.Where(m => !m.Egg).Select(m =>
        {
            Dictionary<string, object> d = mon(m, "pc-" + m.Pid.ToString("x8"));
            d["box"] = m.Box; d["slot"] = m.Slot;
            return (object)d;
        }).ToList();
        string json = Json.Serialize(new Dictionary<string, object> { { "t", "party" }, { "party", party }, { "pc", pc }, { "levelCap", s.LevelCap }, { "location", tracker.ZoneName(s.Zone) } });
        if (json == lastPartyJson) return;
        lastPartyJson = json;
        ws.SendText(json);
    }

    // keys / touches / commands from the page
    void OnPageMessage(string text)
    {
        Dictionary<string, object> m = Json.Deserialize<Dictionary<string, object>>(text);
        object o; m.TryGetValue("t", out o);
        switch (Convert.ToString(o))
        {
            case "key":
            {
                Keys k;
                if (!Enum.TryParse(Convert.ToString(m["key"]), out k)) return;
                bool isDown = Convert.ToBoolean(m["down"]);
                lock (down) { if (isDown) { down.Add(k); tapped[k] = 3; } else down.Remove(k); }
                return;
            }
            case "touch":
            {
                double x = Convert.ToDouble(m["x"]), y = Convert.ToDouble(m["y"]);
                touchX = (int)Math.Round(Math.Max(0, Math.Min(1, x)) * 0xFFFE - 0x7FFF);
                touchY = (int)Math.Round(Math.Max(0, Math.Min(1, y)) * 0xFFFE - 0x7FFF);
                touching = Convert.ToBoolean(m["down"]);
                if (touching) touchHold = 4;                           // a quick click still lasts a few frames
                return;
            }
            case "host": { IntPtr hw = (IntPtr)Convert.ToInt64(m["hwnd"] ?? 0); BeginInvokeSafe(() => AttachHost(hw)); return; }
            case "rect":
            {
                Rectangle r = new Rectangle(Convert.ToInt32(m["x"]), Convert.ToInt32(m["y"]), Convert.ToInt32(m["w"]), Convert.ToInt32(m["h"]));
                bool show = Convert.ToBoolean(m["show"]);
                if (show != placeShow) Log.Write("game picture " + (show ? "shown" : "hidden (page in the background / another tab)"));
                BeginInvokeSafe(() => { place = r; placeShow = show; PlaceSurface(); });
                return;
            }
            case "share": sharing = Convert.ToBoolean(m["on"]); return;
            case "runedit":                                            // the Links list changed the run
            {
                if (tracker == null) return;
                string err = tracker.Edit(m);
                if (err != null) Toast(err);
                lastRunJson = null;
                Job(SendRun);
                return;
            }
            case "focus": active = Convert.ToBoolean(m["on"]); if (!active) { lock (down) down.Clear(); touching = false; } return;
            case "pause": paused = Convert.ToBoolean(m["on"]); SendState(); return;
            case "reset": Job(ResetGame); return;
            case "volume": settings.Volume = Math.Max(0, Math.Min(100, Convert.ToInt32(m["v"]))); settings.Changed(); SendState(); return;
            case "core": SetCore(Convert.ToString(m["key"]), Convert.ToString(m["value"])); SendState(); return;
            case "controls": BeginInvokeSafe(() => { ShowControls(); }); return;
            case "turbo": turbo = Convert.ToBoolean(m["on"]); SendState(); return;
            case "fastsound": { string v = Convert.ToString(m["v"]); if (Array.IndexOf(EmuSettings.FastSounds, v) >= 0) { settings.FastSound = v; settings.Changed(); } SendState(); return; }
            case "fastspeed": settings.FastSpeed = EmuSettings.Fast(Convert.ToInt32(m["v"])); settings.Changed(); turbo = true; SendState(); return;
            case "lowexp":
            {
                bool on = Convert.ToBoolean(m["on"]);
                try { RomPatcher.SetLowExpWanted(saveDir, on); } catch (Exception e) { Toast("Couldn't save that: " + e.Message); return; }
                Toast(on == lowExpActive ? (on ? "Battles give 1 EXP" : "Normal EXP") : "Turn the game ⏻ Off and ▶ On for this to apply");
                SendState(); return;
            }
            case "fastcycle":
            {
                int v = EmuSettings.Fast(Convert.ToInt32(m["v"])); bool on = Convert.ToBoolean(m["on"]);
                List<int> c = new List<int>(settings.FastCycle);
                c.Remove(v); if (on) c.Add(v);
                if (c.Count == 0) { SendState(); return; }                   // at least one stays
                c.Sort(); settings.FastCycle = c; settings.Changed(); SendState(); return;
            }
            case "savestate": SaveState(Convert.ToString(m["slot"])); return;
            case "loadstate": LoadState(Convert.ToString(m["slot"])); return;
            case "states": SendStates(); return;
            case "cheat": Cheat(Convert.ToString(m["what"])); return;
            case "levelup": case "learn": EditMon(m); return;
            case "clock": Clock(Convert.ToInt32(m["hours"]), Convert.ToInt32(m["days"])); return;
            case "quit":
                BeginInvokeSafe(() =>
                {   // the picture goes first (saving the quit state and closing the core take a few seconds)
                    placeShow = false; PlaceSurface();
                    StopCore(); Application.ExitThread();
                });
                return;
        }
    }
    void SendState()
    {
        if (ws == null) return;
        string layout, cursor, render;
        lock (settings.Lock) { settings.Core.TryGetValue("melonds_screen_layout1", out layout); settings.Core.TryGetValue("melonds_show_cursor", out cursor); settings.Core.TryGetValue("melonds_render_mode", out render); }
        ws.SendText(Json.Serialize(new Dictionary<string, object> { { "t", "state" }, { "paused", paused }, { "volume", settings.Volume },
            { "layout", layout ?? "top-bottom" }, { "cursor", cursor ?? "disabled" }, { "render", render ?? "opengl" }, { "rom", Path.GetFileNameWithoutExtension(romPath) },
            { "turbo", turbo }, { "fastSpeed", EmuSettings.Fast(settings.FastSpeed) }, { "fastSound", settings.FastSound }, { "fastMusicOk", is3ds || DsMusicOk }, { "fastCycle", settings.FastCycle }, { "lowExp", saveDir != null && RomPatcher.LowExpWanted(saveDir) }, { "lowExpOk", is3ds || OwnDsRun }, { "lowExpActive", lowExpActive }, { "is3ds", is3ds }, { "clockHours", ClockValue("melonds_start_time_relative_hour_offset") },
            { "clockDays", ClockValue("melonds_start_time_relative_day_offset") }, { "native", Native } }));
        if (Native && frames > 0) SendSize();
    }

    // "Weshonator 3000.exe --embed <rom> <port> <token>": the game for the app page (no window of its own)
    static Mutex playMutex;
    public static int Embed(string rom, int port, string token, string saveDir = null)
    {
        string dll = CoreFor(rom);
        if (dll == null || !File.Exists(dll)) return 1;
        string id = BitConverter.ToString(System.Security.Cryptography.SHA1.Create().ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath(rom).ToLowerInvariant()))).Replace("-", "");
        bool first;
        Mutex mx = new Mutex(true, "Weshonator3000-play-" + id, out first);
        if (!first) return 1;
        playMutex = mx;                                            // held until the process ends (a local could be collected)
        EmuWindow w = new EmuWindow(rom, dll, false, true);
        w.saveDirGiven = saveDir;
        IntPtr h = w.Handle;                                       // a message loop for BeginInvoke and the controls dialog
        w.active = true;                                           // the page says when it loses focus
        w.ws = new WsServer(port, token);
        w.ws.OnText = w.OnPageMessage;
        w.ws.OnClient = () => { w.SendState(); w.SendStates(); w.lastRunJson = null; w.lastPartyJson = null; };
        try { w.Start(); }
        catch (Exception e) { Log.Write("embed failed: " + e); VulkanStarted(); return 1; }
        // when the page is gone for a while (app closed), save and quit
        System.Windows.Forms.Timer watch = new System.Windows.Forms.Timer { Interval = 2000 };
        int lonely = 0; bool seen = false;
        watch.Tick += delegate
        {
            if (w.ws.Count > 0) { seen = true; lonely = 0; return; }
            if (++lonely > (seen ? 5 : 15)) { watch.Stop(); w.StopCore(); Application.ExitThread(); }
        };
        watch.Start();
        Application.Run(new ApplicationContext());
        w.StopCore();
        if (w.surface != null) try { w.surface.DestroyHandle(); } catch { }
        w.ws.Stop();
        return 0;
    }

    // ---- entry point: "Weshonator 3000.exe --play <rom>" ----
    public static string CoreFor(string rom)
    {
        string ext = Path.GetExtension(rom).ToLowerInvariant();
        if (ext == ".nds") return Path.Combine(Paths.Home, "cores", "melondsds_libretro.dll");
        if (Is3ds(rom)) return Path.Combine(Paths.Home, "cores", "azahar_libretro.dll");
        return null;
    }
    public static bool Is3ds(string rom)
    {
        string ext = Path.GetExtension(rom).ToLowerInvariant();
        return ext == ".cxi" || ext == ".3ds" || ext == ".cci" || ext == ".app";
    }
    // 3DS saves live in the emulated SD card / NAND: one folder per game file, in Weshonator's folder
    public static string SaveDirFor(string rom)
    {
        if (!Is3ds(rom)) return Path.GetDirectoryName(Path.GetFullPath(rom));
        string test = Environment.GetEnvironmentVariable("WESH_SAVEDIR");   // testing: a copy of the save
        if (!string.IsNullOrEmpty(test)) return test;
        string dir = Path.GetDirectoryName(Path.GetFullPath(rom));
        string id = BitConverter.ToString(System.Security.Cryptography.SHA1.Create().ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath(rom).ToLowerInvariant()))).Replace("-", "").Substring(0, 12);
        string key = Path.GetFileName(dir) + "-" + id;
        string d = Path.Combine(Paths.Home, "3ds", key);
        Directory.CreateDirectory(d);
        return d;
    }

    public static int Play(string rom)
    {
        string dll = CoreFor(rom);
        if (dll == null) { MessageBox.Show("Only DS games (.nds) can be played in Weshonator for now.", Program.Name); return 1; }
        if (!File.Exists(dll)) { MessageBox.Show("The DS emulator core isn't installed yet.", Program.Name); return 1; }
        Application.EnableVisualStyles();
        // one window per game: a second one would fight over the same save file
        string id = BitConverter.ToString(System.Security.Cryptography.SHA1.Create().ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath(rom).ToLowerInvariant()))).Replace("-", "");
        bool first;
        Mutex m = new Mutex(true, "Weshonator3000-play-" + id, out first);
        if (!first) { MessageBox.Show("This game is already open in Weshonator.", Program.Name); return 1; }
        playMutex = m;
        EmuWindow w = new EmuWindow(rom, dll, false);
        try { w.Start(); }
        catch (Exception e) { Log.Write("play failed: " + e); MessageBox.Show("Couldn't start the game:\n\n" + e.Message, Program.Name); return 1; }
        Application.Run(w);
        return 0;
    }

    // testing: WESH_CANDY = "frame|party slot|level|exp|hp,atk,def,spa,spd,spe|candies[|move slot:move:pp]" levels a party
    // Pokémon up at that frame the way the Rare Candy panel does (the log says how it went); the run goes on after it
    IGameReader testReader;
    void TestCandy(int i)
    {
        string t = Environment.GetEnvironmentVariable("WESH_CANDY");
        if (string.IsNullOrEmpty(t)) return;
        string[] p = t.Split('|');
        string[] at = p[0].Split(',');                      // "frame,look,look…": the edit at the first, a look at the others
        bool edit = i == int.Parse(at[0]);
        if (!edit && !at.Skip(1).Any(x => int.Parse(x) == i)) return;
        try
        {
            if (testReader == null)
            {
                if (is3ds) { LiveReader7 r = StartLive3ds(); if (r != null && r.M.Gen == 6) r.Calibrate(); testReader = r; }
                else testReader = new LiveReader(core.MemData(2), core.MemSize(2), DexReader.Gen5(romPath).Code);
            }
            LiveState s = testReader.Read();
            for (int k = 0; k < 20 && !s.Ok; k++) { Thread.Sleep(250); s = testReader.Read(); }
            LiveMon m = s.Party[int.Parse(p[1])];
            string poke = Environment.GetEnvironmentVariable("WESH_POKE");          // "RAM offset:u16;…" written at the edit (DS)
            if (edit && !string.IsNullOrEmpty(poke) && !is3ds)
                foreach (string w in poke.Split(';'))
                {
                    string[] pk = w.Split(':');
                    Marshal.WriteInt16(core.MemData(2), Convert.ToInt32(pk[0], 16), (short)int.Parse(pk[1]));
                    Log.Write("test candy: wrote " + pk[1] + " at " + pk[0]);
                }
            string give = Environment.GetEnvironmentVariable("WESH_GIVE");          // "item:count" put in the bag at the edit
            if (edit && !string.IsNullOrEmpty(give))
            {
                string[] gv = give.Split(':');
                Log.Write("test candy: give " + give + " -> " + testReader.GiveItem(int.Parse(gv[0]), int.Parse(gv[1])));
            }
            if (testReader is LiveReader7) Log.Write("test candy @" + i + ": " + ((LiveReader7)testReader).Copies(m.Pid));
            if (!edit) { Log.Write("test candy @" + i + ": cap " + s.LevelCap + ", " + m.Species + " Lv" + m.Level + " exp " + m.Exp + " stats " + string.Join(",", m.Stats ?? new int[0]) + " moves " + string.Join(",", m.Moves) +
                "; party " + string.Join(" ", s.Party.Select(x => x.Species + "/" + x.Form + " Lv" + x.Level))); return; }
            int[] st = p[4].Split(',').Select(int.Parse).ToArray();
            int candies = int.Parse(p[5]);
            if (testReader.ItemCount(50) < candies + 1) testReader.GiveItem(50, candies + 1);
            Log.Write("test candy: ivs " + string.Join(",", m.Ivs) + " evs " + string.Join(",", m.Evs) + " nature " + m.Nature + " form " + m.Form);
            Log.Write("test candy: " + m.Species + " Lv" + m.Level + " exp " + m.Exp + " stats " + string.Join(",", m.Stats ?? new int[0]) + " HP " + m.Hp + "/" + m.MaxHp + " moves " + string.Join(",", m.Moves) + "; candies " + testReader.ItemCount(50));
            string err = p[2] == "0" ? null : testReader.EditMon(m.Pid, (o, l) => PkEdit.LevelUp(o, l, int.Parse(p[2]), uint.Parse(p[3]), st));
            bool took = err == null && p[2] != "0" && testReader.TakeItem(50, candies);
            if (err == null && p.Length > 6) { string[] mv = p[6].Split(':'); err = testReader.EditMon(m.Pid, (o, l) => PkEdit.SetMove(o, l, int.Parse(mv[0]), int.Parse(mv[1]), int.Parse(mv[2]))); }
            LiveMon a = testReader.Read().Party.FirstOrDefault(x => x.Pid == m.Pid);
            Log.Write("test candy: " + (err ?? "ok") + ", took " + took + " -> " + (a == null ? "gone" : a.Species + " Lv" + a.Level + " exp " + a.Exp + " HP " + a.Hp + "/" + a.MaxHp + " moves " + string.Join(",", a.Moves)) + "; candies " + testReader.ItemCount(50));
        }
        catch (Exception e) { Log.Write("test candy failed: " + e); }
    }

    // testing: run headless, then report what the live reader sees
    public static string LiveTest(string rom, int n, string png)
    {
        EmuWindow w = new EmuWindow(rom, CoreFor(rom), true);
        Thread t = new Thread(() => w.RunHeadless(n, png, true), 64 << 20);
        t.Start(); t.Join();
        return w.liveReport;
    }
    string liveReport = "";

    public static string Test(string rom, int n, string png)
    {
        EmuWindow w = new EmuWindow(rom, CoreFor(rom), true);
        Thread t = new Thread(() => w.RunHeadless(n, png), 64 << 20);   // GPU drivers compile shaders on this thread: a big stack
        t.Start(); t.Join();
        return "ok: " + w.frames + " frames, " + w.fwidth + "x" + w.fheight + "; input queries: " + string.Join(" ", seenQueries) +
               "; env: " + string.Join(" ", seenEnv) + "\nvars:\n" + string.Join("\n", varDefs);
    }
}
