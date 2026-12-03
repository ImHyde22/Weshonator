// Weshonator 3000 – OpenGL for libretro cores that draw with the GPU (3DS: Azahar). A hidden window with a WGL context
// of the version the core asks for, one framebuffer (colour + depth/stencil) the core renders into, and a read-back
// of each finished frame as B,G,R,X rows (the same pixels the software cores hand over).
// Built with app_launcher.cs (C# 5, .NET Framework 4).
using System;
using System.Runtime.InteropServices;

class GlContext : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct Pfd
    {
        public ushort nSize, nVersion; public uint dwFlags; public byte iPixelType, cColorBits, cRedBits, cRedShift, cGreenBits, cGreenShift,
        cBlueBits, cBlueShift, cAlphaBits, cAlphaShift, cAccumBits, cAccumRedBits, cAccumGreenBits, cAccumBlueBits, cAccumAlphaBits,
        cDepthBits, cStencilBits, cAuxBuffers, iLayerType, bReserved; public uint dwLayerMask, dwVisibleMask, dwDamageMask;
    }
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowEx(int ex, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32")] static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32")] static extern int ChoosePixelFormat(IntPtr dc, ref Pfd p);
    [DllImport("gdi32")] static extern bool SetPixelFormat(IntPtr dc, int f, ref Pfd p);
    [DllImport("opengl32")] static extern IntPtr wglCreateContext(IntPtr dc);
    [DllImport("opengl32")] static extern bool wglDeleteContext(IntPtr rc);
    [DllImport("opengl32")] static extern bool wglMakeCurrent(IntPtr dc, IntPtr rc);
    [DllImport("opengl32", CharSet = CharSet.Ansi)] static extern IntPtr wglGetProcAddress(string name);
    [DllImport("opengl32")] static extern void glReadPixels(int x, int y, int w, int h, uint format, uint type, IntPtr data);
    [DllImport("opengl32")] static extern void glPixelStorei(uint p, int v);
    [DllImport("opengl32")] static extern IntPtr glGetString(uint name);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern IntPtr LoadLibrary(string path);
    [DllImport("kernel32", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr h, string name);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate IntPtr CreateAttribsFn(IntPtr dc, IntPtr share, int[] attribs);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate void GenFn(int n, out uint id);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate void BindFn(uint target, uint id);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate void StorageFn(uint target, uint format, int w, int h);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate void AttachFn(uint target, uint attachment, uint rbTarget, uint rb);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate uint StatusFn(uint target);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate void DelFn(int n, ref uint id);

    const uint GL_FRAMEBUFFER = 0x8D40, GL_READ_FRAMEBUFFER = 0x8CA8, GL_RENDERBUFFER = 0x8D41, GL_COLOR_ATTACHMENT0 = 0x8CE0,
               GL_DEPTH_STENCIL_ATTACHMENT = 0x821A, GL_DEPTH24_STENCIL8 = 0x88F0, GL_RGBA8 = 0x8058, GL_BGRA = 0x80E1,
               GL_UNSIGNED_BYTE = 0x1401, GL_PACK_ALIGNMENT = 0x0D05, GL_FRAMEBUFFER_COMPLETE = 0x8CD5;

    IntPtr hwnd, dc, rc, gl32;
    public uint Fbo;
    uint colorRb, depthRb;
    public readonly int Width, Height;
    public string Info = "";
    BindFn bindFramebuffer;
    IntPtr pixels;

    // version: what the core asked for (0.0 = any); core: a core profile (else compatibility)
    public GlContext(int width, int height, int major, int minor, bool core, bool debug)
    {
        Width = width; Height = height;
        gl32 = LoadLibrary("opengl32.dll");
        hwnd = CreateWindowEx(0, "STATIC", "Weshonator GL", 0, 0, 0, 16, 16, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (hwnd == IntPtr.Zero) throw new InvalidOperationException("no window for OpenGL");
        dc = GetDC(hwnd);
        Pfd p = new Pfd { nSize = (ushort)Marshal.SizeOf(typeof(Pfd)), nVersion = 1, dwFlags = 4 | 0x20 | 1, cColorBits = 32, cDepthBits = 24, cStencilBits = 8 };
        int f = ChoosePixelFormat(dc, ref p);
        if (f == 0 || !SetPixelFormat(dc, f, ref p)) throw new InvalidOperationException("no OpenGL pixel format");
        IntPtr legacy = wglCreateContext(dc);
        if (legacy == IntPtr.Zero || !wglMakeCurrent(dc, legacy)) throw new InvalidOperationException("OpenGL isn't available");
        IntPtr ca = wglGetProcAddress("wglCreateContextAttribsARB");
        rc = legacy;
        if (ca != IntPtr.Zero)
        {   // the version the core wants; without one, the newest core profile we get (4.6 down to 3.3)
            CreateAttribsFn create = (CreateAttribsFn)Marshal.GetDelegateForFunctionPointer(ca, typeof(CreateAttribsFn));
            int[][] tries = major > 0 ? new[] { new[] { major, minor } } : new[] { new[] { 4, 6 }, new[] { 4, 3 }, new[] { 3, 3 } };
            foreach (int[] v in tries)
            {
                int[] attribs = { 0x2091, v[0], 0x2092, v[1], 0x9126, core ? 1 : 2, 0x2094, debug ? 1 : 0, 0 };
                IntPtr r = create(dc, IntPtr.Zero, attribs);
                if (r == IntPtr.Zero) continue;
                wglMakeCurrent(IntPtr.Zero, IntPtr.Zero);
                wglDeleteContext(legacy);
                rc = r;
                break;
            }
            if (rc == legacy && major >= 3) throw new InvalidOperationException("this graphics card has no OpenGL " + major + "." + minor);
        }
        if (!wglMakeCurrent(dc, rc)) throw new InvalidOperationException("OpenGL context failed");
        Info = Marshal.PtrToStringAnsi(glGetString(0x1F02)) + " · " + Marshal.PtrToStringAnsi(glGetString(0x1F01));   // version · renderer

        GenFn genFb = Fn<GenFn>("glGenFramebuffers"), genRb = Fn<GenFn>("glGenRenderbuffers");
        bindFramebuffer = Fn<BindFn>("glBindFramebuffer");
        BindFn bindRb = Fn<BindFn>("glBindRenderbuffer");
        StorageFn storage = Fn<StorageFn>("glRenderbufferStorage");
        AttachFn attach = Fn<AttachFn>("glFramebufferRenderbuffer");
        StatusFn status = Fn<StatusFn>("glCheckFramebufferStatus");
        genFb(1, out Fbo); genRb(1, out colorRb); genRb(1, out depthRb);
        bindRb(GL_RENDERBUFFER, colorRb); storage(GL_RENDERBUFFER, GL_RGBA8, width, height);
        bindRb(GL_RENDERBUFFER, depthRb); storage(GL_RENDERBUFFER, GL_DEPTH24_STENCIL8, width, height);
        bindFramebuffer(GL_FRAMEBUFFER, Fbo);
        attach(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_RENDERBUFFER, colorRb);
        attach(GL_FRAMEBUFFER, GL_DEPTH_STENCIL_ATTACHMENT, GL_RENDERBUFFER, depthRb);
        uint st = status(GL_FRAMEBUFFER);
        if (st != GL_FRAMEBUFFER_COMPLETE) throw new InvalidOperationException("OpenGL framebuffer incomplete (0x" + st.ToString("X") + ")");
        bindFramebuffer(GL_FRAMEBUFFER, 0);
        pixels = Marshal.AllocHGlobal(width * height * 4);
    }

    T Fn<T>(string name) where T : class
    {
        IntPtr p = ProcAddress(name);
        if (p == IntPtr.Zero) throw new InvalidOperationException("OpenGL has no " + name);
        return Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
    }

    // what the core's get_proc_address gets: extension / GL 1.2+ functions from WGL, the 1.1 ones from opengl32.dll
    public IntPtr ProcAddress(string name)
    {
        IntPtr p = wglGetProcAddress(name);
        long v = (long)p;
        if (v == 0 || v == 1 || v == 2 || v == 3 || v == -1) p = GetProcAddress(gl32, name);
        return p;
    }

    public void MakeCurrent() { wglMakeCurrent(dc, rc); }
    public void Release() { wglMakeCurrent(IntPtr.Zero, IntPtr.Zero); }

    // the frame the core just drew (w x h at the framebuffer's origin) → [u16 w][u16 h] + B,G,R,X rows, top row first
    public byte[] Read(int w, int h, bool bottomLeft)
    {
        w = Math.Min(w, Width); h = Math.Min(h, Height);
        bindFramebuffer(GL_READ_FRAMEBUFFER, Fbo);
        glPixelStorei(GL_PACK_ALIGNMENT, 4);
        glReadPixels(0, 0, w, h, GL_BGRA, GL_UNSIGNED_BYTE, pixels);
        bindFramebuffer(GL_READ_FRAMEBUFFER, 0);
        byte[] raw = new byte[4 + w * h * 4];
        raw[0] = (byte)w; raw[1] = (byte)(w >> 8); raw[2] = (byte)h; raw[3] = (byte)(h >> 8);
        for (int y = 0; y < h; y++)
            Marshal.Copy(pixels + (bottomLeft ? h - 1 - y : y) * w * 4, raw, 4 + y * w * 4, w * 4);
        for (int i = 7; i < raw.Length; i += 4) raw[i] = 255;
        return raw;
    }

    // ---- drawing straight into a window (the game surface): the finished frame is copied by the GPU, scaled to fit ----
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32")] static extern bool GetClientRect(IntPtr h, out Rect r);
    [DllImport("gdi32")] static extern int GetPixelFormat(IntPtr dc);
    [DllImport("gdi32")] static extern bool SwapBuffers(IntPtr dc);
    [DllImport("opengl32")] static extern void glGetIntegerv(uint p, int[] v);
    [DllImport("opengl32")] static extern void glGetBooleanv(uint p, byte[] v);
    [DllImport("opengl32")] static extern void glGetFloatv(uint p, float[] v);
    [DllImport("opengl32")] static extern byte glIsEnabled(uint cap);
    [DllImport("opengl32")] static extern void glEnable(uint cap);
    [DllImport("opengl32")] static extern void glDisable(uint cap);
    [DllImport("opengl32")] static extern void glColorMask(byte r, byte g, byte b, byte a);
    [DllImport("opengl32")] static extern void glClearColor(float r, float g, float b, float a);
    [DllImport("opengl32")] static extern void glClear(uint mask);
    [DllImport("opengl32")] static extern void glViewport(int x, int y, int w, int h);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate void BlitFn(int sx0, int sy0, int sx1, int sy1, int dx0, int dy0, int dx1, int dy1, uint mask, uint filter);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate bool SwapIntervalFn(int n);
    const uint GL_DRAW_FRAMEBUFFER = 0x8CA9, GL_DRAW_FB_BINDING = 0x8CA6, GL_READ_FB_BINDING = 0x8CAA, GL_SCISSOR_TEST = 0x0C11,
               GL_FRAMEBUFFER_SRGB = 0x8DB9, GL_COLOR_WRITEMASK = 0x0C23, GL_COLOR_CLEAR_VALUE = 0x0C22, GL_VIEWPORT = 0x0BA2,
               GL_COLOR_BUFFER_BIT = 0x4000, GL_NEAREST = 0x2600, GL_LINEAR = 0x2601;
    IntPtr tgtHwnd, tgtDc;
    bool tgtFresh;
    BlitFn blit;

    void DropTarget()
    {
        if (tgtDc != IntPtr.Zero) { wglMakeCurrent(dc, rc); if (IsWindow(tgtHwnd)) ReleaseDC(tgtHwnd, tgtDc); }
        tgtDc = tgtHwnd = IntPtr.Zero;
    }

    // false: nothing drawn (window gone or zero-sized); throws when this window can't take OpenGL at all
    public bool Present(IntPtr hwnd, int srcW, int srcH, bool bottomLeft, bool smooth)
    {
        if (hwnd != tgtHwnd) DropTarget();
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) { DropTarget(); return false; }
        if (tgtDc == IntPtr.Zero)
        {
            IntPtr d = GetDC(hwnd);
            if (GetPixelFormat(d) == 0)
            {
                Pfd p = new Pfd { nSize = (ushort)Marshal.SizeOf(typeof(Pfd)), nVersion = 1, dwFlags = 4 | 0x20 | 1, cColorBits = 32, cDepthBits = 24, cStencilBits = 8 };
                int f = ChoosePixelFormat(d, ref p);
                if (f == 0 || !SetPixelFormat(d, f, ref p)) { ReleaseDC(hwnd, d); throw new InvalidOperationException("the game window takes no OpenGL pixel format"); }
            }
            tgtHwnd = hwnd; tgtDc = d; tgtFresh = true;
        }
        Rect r;
        if (!GetClientRect(hwnd, out r) || r.Right <= 0 || r.Bottom <= 0 || srcW <= 0 || srcH <= 0) return false;
        if (!wglMakeCurrent(tgtDc, rc))
        {
            bool gone = !IsWindow(hwnd);
            DropTarget();
            if (gone) return false;
            throw new InvalidOperationException("OpenGL can't draw into the game window");
        }
        if (tgtFresh)
        {   // never wait for the screen's refresh here: the sound card keeps the game's time
            tgtFresh = false;
            IntPtr si = wglGetProcAddress("wglSwapIntervalEXT");
            if (si != IntPtr.Zero) ((SwapIntervalFn)Marshal.GetDelegateForFunctionPointer(si, typeof(SwapIntervalFn)))(0);
        }
        if (blit == null) blit = Fn<BlitFn>("glBlitFramebuffer");
        srcW = Math.Min(srcW, Width); srcH = Math.Min(srcH, Height);
        int W = r.Right, H = r.Bottom;
        double s = Math.Min((double)W / srcW, (double)H / srcH);
        int dw = (int)Math.Round(srcW * s), dh = (int)Math.Round(srcH * s), dx = (W - dw) / 2, dy = (H - dh) / 2;
        // the core's own GL state stays as it left it
        int[] drawFb = new int[1], readFb = new int[1], vp = new int[4];
        byte[] mask = new byte[4]; float[] clear = new float[4];
        glGetIntegerv(GL_DRAW_FB_BINDING, drawFb); glGetIntegerv(GL_READ_FB_BINDING, readFb); glGetIntegerv(GL_VIEWPORT, vp);
        glGetBooleanv(GL_COLOR_WRITEMASK, mask); glGetFloatv(GL_COLOR_CLEAR_VALUE, clear);
        bool scissor = glIsEnabled(GL_SCISSOR_TEST) != 0, srgb = glIsEnabled(GL_FRAMEBUFFER_SRGB) != 0;
        if (scissor) glDisable(GL_SCISSOR_TEST);
        if (srgb) glDisable(GL_FRAMEBUFFER_SRGB);
        glColorMask(1, 1, 1, 1);
        bindFramebuffer(GL_DRAW_FRAMEBUFFER, 0);
        if (dw < W || dh < H) { glViewport(0, 0, W, H); glClearColor(0, 0, 0, 1); glClear(GL_COLOR_BUFFER_BIT); }
        bindFramebuffer(GL_READ_FRAMEBUFFER, Fbo);
        // window y runs bottom-up; a top-left framebuffer is flipped by swapping the destination rows
        blit(0, 0, srcW, srcH, dx, bottomLeft ? dy : dy + dh, dx + dw, bottomLeft ? dy + dh : dy, GL_COLOR_BUFFER_BIT, smooth ? GL_LINEAR : GL_NEAREST);
        SwapBuffers(tgtDc);
        bindFramebuffer(GL_READ_FRAMEBUFFER, (uint)readFb[0]); bindFramebuffer(GL_DRAW_FRAMEBUFFER, (uint)drawFb[0]);
        glViewport(vp[0], vp[1], vp[2], vp[3]);
        glColorMask(mask[0], mask[1], mask[2], mask[3]); glClearColor(clear[0], clear[1], clear[2], clear[3]);
        if (scissor) glEnable(GL_SCISSOR_TEST);
        if (srgb) glEnable(GL_FRAMEBUFFER_SRGB);
        return true;
    }

    public void Dispose()
    {
        try { DropTarget(); } catch { }
        try
        {
            if (rc != IntPtr.Zero)
            {
                wglMakeCurrent(dc, rc);
                try { DelFn d = Fn<DelFn>("glDeleteFramebuffers"); d(1, ref Fbo); DelFn r = Fn<DelFn>("glDeleteRenderbuffers"); r(1, ref colorRb); r(1, ref depthRb); } catch { }
                wglMakeCurrent(IntPtr.Zero, IntPtr.Zero);
                wglDeleteContext(rc);
            }
        }
        catch { }
        rc = IntPtr.Zero;
        if (dc != IntPtr.Zero) ReleaseDC(hwnd, dc);
        if (hwnd != IntPtr.Zero) DestroyWindow(hwnd);
        dc = hwnd = IntPtr.Zero;
        if (pixels != IntPtr.Zero) Marshal.FreeHGlobal(pixels);
        pixels = IntPtr.Zero;
    }
}
