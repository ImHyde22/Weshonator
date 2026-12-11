// Weshonator 3000 – Vulkan for libretro cores that draw with it (3DS: Azahar). We make the instance and pick the graphics
// card; the core makes its device (context negotiation), renders on its own and hands over one finished image per frame
// (set_image). That image is copied by the GPU into a swapchain on the game window, or read back for save-state pictures.
// Everything is called through Vulkan's own function pointers (vulkan-1.dll ships with the graphics driver).
// Built with app_launcher.cs (C# 5, .NET Framework 4).
using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Linq;

class VkContext : IDisposable
{
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibrary(string p);
    [DllImport("kernel32", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr h, string n);
    [DllImport("kernel32")] static extern IntPtr GetModuleHandle(IntPtr n);
    [DllImport("kernel32", EntryPoint = "RtlZeroMemory")] static extern void Zero(IntPtr p, UIntPtr n);
    [DllImport("user32")] static extern bool IsWindow(IntPtr h);
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32")] static extern bool GetClientRect(IntPtr h, out Rect r);

    const CallingConvention VK = CallingConvention.Winapi;
    [UnmanagedFunctionPointer(VK)] delegate IntPtr ProcFn(IntPtr obj, [MarshalAs(UnmanagedType.LPStr)] string name);
    [UnmanagedFunctionPointer(VK)] delegate IntPtr RawProcFn(IntPtr obj, IntPtr name);
    [UnmanagedFunctionPointer(VK)] delegate int CreateImageFn(IntPtr device, IntPtr info, IntPtr alloc, IntPtr image);
    [UnmanagedFunctionPointer(VK)] delegate int CreateDeviceVkFn(IntPtr gpu, IntPtr info, IntPtr alloc, IntPtr device);
    [UnmanagedFunctionPointer(VK)] delegate int EnumDevExtsFn(IntPtr gpu, IntPtr layer, ref uint count, IntPtr props);
    [UnmanagedFunctionPointer(VK)] delegate int CreateInstanceFn(IntPtr info, IntPtr alloc, out IntPtr instance);
    [UnmanagedFunctionPointer(VK)] delegate int EnumGpusFn(IntPtr instance, ref uint count, IntPtr[] gpus);
    [UnmanagedFunctionPointer(VK)] delegate void GpuInfoFn(IntPtr gpu, IntPtr info);
    [UnmanagedFunctionPointer(VK)] delegate int CreateSurfaceFn(IntPtr instance, IntPtr info, IntPtr alloc, out ulong surface);
    [UnmanagedFunctionPointer(VK)] delegate void DestroySurfaceFn(IntPtr instance, ulong surface, IntPtr alloc);
    [UnmanagedFunctionPointer(VK)] delegate int SurfaceSupportFn(IntPtr gpu, uint family, ulong surface, out uint ok);
    [UnmanagedFunctionPointer(VK)] delegate int SurfaceCapsFn(IntPtr gpu, ulong surface, IntPtr caps);
    [UnmanagedFunctionPointer(VK)] delegate int SurfaceListFn(IntPtr gpu, ulong surface, ref uint count, IntPtr list);
    [UnmanagedFunctionPointer(VK)] delegate int CreateFn(IntPtr device, IntPtr info, IntPtr alloc, out ulong handle);
    [UnmanagedFunctionPointer(VK)] delegate void DestroyFn(IntPtr device, ulong handle, IntPtr alloc);
    [UnmanagedFunctionPointer(VK)] delegate int SwapImagesFn(IntPtr device, ulong swapchain, ref uint count, ulong[] images);
    [UnmanagedFunctionPointer(VK)] delegate int AcquireFn(IntPtr device, ulong swapchain, ulong timeout, ulong semaphore, ulong fence, out uint index);
    [UnmanagedFunctionPointer(VK)] delegate int QueueInfoFn(IntPtr queue, IntPtr info);
    [UnmanagedFunctionPointer(VK)] delegate int AllocCmdFn(IntPtr device, IntPtr info, IntPtr[] cmds);
    [UnmanagedFunctionPointer(VK)] delegate int CmdInfoFn(IntPtr cmd, IntPtr info);
    [UnmanagedFunctionPointer(VK)] delegate int CmdFn(IntPtr cmd);
    [UnmanagedFunctionPointer(VK)] delegate int CmdResetFn(IntPtr cmd, uint flags);
    [UnmanagedFunctionPointer(VK)] delegate void BarrierFn(IntPtr cmd, uint srcStage, uint dstStage, uint dep, uint memCount, IntPtr mem, uint bufCount, IntPtr buf, uint imgCount, IntPtr img);
    [UnmanagedFunctionPointer(VK)] delegate void BlitFn(IntPtr cmd, ulong src, uint srcLayout, ulong dst, uint dstLayout, uint count, IntPtr regions, uint filter);
    [UnmanagedFunctionPointer(VK)] delegate void ClearFn(IntPtr cmd, ulong image, uint layout, IntPtr color, uint count, IntPtr ranges);
    [UnmanagedFunctionPointer(VK)] delegate void CopyFn(IntPtr cmd, ulong image, uint layout, ulong buffer, uint count, IntPtr regions);
    [UnmanagedFunctionPointer(VK)] delegate int SubmitFn(IntPtr queue, uint count, IntPtr submits, ulong fence);
    [UnmanagedFunctionPointer(VK)] delegate int WaitFencesFn(IntPtr device, uint count, ulong[] fences, uint all, ulong timeout);
    [UnmanagedFunctionPointer(VK)] delegate int ResetFencesFn(IntPtr device, uint count, ulong[] fences);
    [UnmanagedFunctionPointer(VK)] delegate int FenceStatusFn(IntPtr device, ulong fence);
    [UnmanagedFunctionPointer(VK)] delegate int IdleFn(IntPtr obj);
    [UnmanagedFunctionPointer(VK)] delegate void MemReqFn(IntPtr device, ulong buffer, IntPtr reqs);
    [UnmanagedFunctionPointer(VK)] delegate int BindFn(IntPtr device, ulong buffer, ulong memory, ulong offset);
    [UnmanagedFunctionPointer(VK)] delegate int MapFn(IntPtr device, ulong memory, ulong offset, ulong size, uint flags, out IntPtr data);

    // the core's side of the negotiation (libretro_vulkan.h)
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr AppInfoFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)]
    delegate bool CreateDeviceFn(IntPtr context, IntPtr instance, IntPtr gpu, ulong surface, IntPtr getInstanceProcAddr,
                                 IntPtr exts, uint numExts, IntPtr layers, uint numLayers, IntPtr features);
    // ours, handed to the core (retro_hw_render_interface_vulkan)
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void SetImageFn(IntPtr handle, IntPtr image, uint numSem, IntPtr sems, uint srcFamily);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate uint HandleUintFn(IntPtr handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void HandleFn(IntPtr handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void SetCmdsFn(IntPtr handle, uint n, IntPtr cmds);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void SetSemFn(IntPtr handle, ulong sem);

    const int SUCCESS = 0, SUBOPTIMAL = 1000001003, OUT_OF_DATE = -1000001004;
    const uint L_UNDEFINED = 0, L_SHADER_READ = 5, L_TRANSFER_SRC = 6, L_TRANSFER_DST = 7, L_PRESENT = 1000001002;
    const uint S_TRANSFER = 0x1000, S_ALL = 0x10000, S_BOTTOM = 0x2000;
    const uint A_TRANSFER_READ = 0x800, A_TRANSFER_WRITE = 0x1000, A_MEMORY_READ = 0x8000, A_MEMORY_WRITE = 0x10000;
    const uint FMT_BGRA8 = 44, FMT_RGBA8 = 37;

    IntPtr lib, gipaPtr, instance, gpu, device, queue;
    uint family;
    ProcFn gipa, gdpa;
    // the core sees Vulkan through these two (it loads every function with them), so we can fix one call:
    // the core fills in queue-family fields on exclusive images, and AMD's driver reads that list and crashes
    RawProcFn myGipa, myGdpa; CreateImageFn myCreateImage, realCreateImage;
    IntPtr myGipaPtr, myGdpaPtr, myCreateImagePtr;
    CreateDeviceVkFn myCreateDevice; IntPtr myCreateDevicePtr;
    public IntPtr Interface;                                    // retro_hw_render_interface_vulkan (136 bytes)
    public string Info = "";
    readonly object queueLock = new object();
    readonly object[] keep;                                     // delegates handed to the core

    // the core's image (set_image)
    ulong image; uint imageFormat = FMT_RGBA8; uint imageLayout = L_SHADER_READ;
    uint syncIndex;

    // device functions
    CreateFn createSwapchain, createPool, createFence, createSemaphore, createBuffer, allocMemory;
    DestroyFn destroySwapchain, destroyFence, destroySemaphore, destroyPool, destroyBuffer, freeMemory;
    SwapImagesFn swapImages; AcquireFn acquire; QueueInfoFn queuePresent;
    AllocCmdFn allocCmds; CmdInfoFn beginCmd; CmdFn endCmd; CmdResetFn resetCmd;
    BarrierFn barrier; BlitFn blit; ClearFn clear; CopyFn copy; SubmitFn submit;
    WaitFencesFn waitFences; ResetFencesFn resetFences; IdleFn deviceIdle; FenceStatusFn fenceStatus;
    MemReqFn memReq; BindFn bindMemory; MapFn mapMemory;
    // instance functions
    CreateSurfaceFn createSurface; DestroySurfaceFn destroySurface; SurfaceSupportFn surfaceSupport;
    SurfaceCapsFn surfaceCaps; SurfaceListFn surfaceFormats, presentModes; GpuInfoFn memProps;

    // presenting
    ulong pool; IntPtr[] cmds = new IntPtr[3];                  // 0, 1: presents (alternating), 2: read-back
    ulong[] fences = new ulong[3], acquireSem = new ulong[2];
    int pi;
    IntPtr hwnd; ulong surface, swapchain; uint swapW, swapH, swapFormat = FMT_BGRA8;
    ulong[] swapImgs = new ulong[0], renderSem = new ulong[0];
    // read-back
    ulong rbBuffer, rbMemory; IntPtr rbData; long rbSize;
    // scratch structs, reused every frame
    readonly IntPtr bar, region, sub, pres, begin, color, range, waitStage, semA, semB, cmdP, swapP, idxP;

    T Fn<T>(ProcFn f, IntPtr obj, string name) where T : class
    {
        IntPtr p = f(obj, name);
        if (p == IntPtr.Zero) throw new InvalidOperationException("Vulkan has no " + name);
        return Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
    }
    static readonly bool trace = Environment.GetEnvironmentVariable("WESH_VKTRACE") == "1";
    static int traced;
    static void T(string m) { if (trace && traced++ < 400) Log.Write("vk: " + m); }
    static IntPtr Alloc(int n) { IntPtr p = Marshal.AllocHGlobal(n); Zero(p, (UIntPtr)n); return p; }
    static IntPtr Ansi(string s) { return Marshal.StringToHGlobalAnsi(s); }

    // negotiation: the core's retro_hw_render_context_negotiation_interface_vulkan (or zero)
    public VkContext(IntPtr negotiation)
    {
        if (Environment.GetEnvironmentVariable("WESH_VKFAIL") == "1") throw new InvalidOperationException("test failure");
        lib = LoadLibrary("vulkan-1.dll");
        if (lib == IntPtr.Zero) throw new InvalidOperationException("no Vulkan driver (vulkan-1.dll)");
        gipaPtr = GetProcAddress(lib, "vkGetInstanceProcAddr");
        gipa = (ProcFn)Marshal.GetDelegateForFunctionPointer(gipaPtr, typeof(ProcFn));
        myGipa = (obj, name) => Hook(Marshal.PtrToStringAnsi(name)) ?? gipa(obj, Marshal.PtrToStringAnsi(name));
        myGdpa = (obj, name) => Hook(Marshal.PtrToStringAnsi(name)) ?? gdpa(obj, Marshal.PtrToStringAnsi(name));
        myCreateImage = CreateImage;
        myGipaPtr = Marshal.GetFunctionPointerForDelegate(myGipa); myGdpaPtr = Marshal.GetFunctionPointerForDelegate(myGdpa);
        myCreateImagePtr = Marshal.GetFunctionPointerForDelegate(myCreateImage);
        myCreateDevice = CreateDeviceFull; myCreateDevicePtr = Marshal.GetFunctionPointerForDelegate(myCreateDevice);
        if (negotiation == IntPtr.Zero) throw new InvalidOperationException("the core doesn't create its own Vulkan device");
        IntPtr createDevicePtr = Marshal.ReadIntPtr(negotiation, 16), appInfoPtr = Marshal.ReadIntPtr(negotiation, 8);
        if (createDevicePtr == IntPtr.Zero) throw new InvalidOperationException("the core has no create_device");

        // instance: the core's application info (it asks for Vulkan 1.1), with the window-surface extensions
        IntPtr app = appInfoPtr != IntPtr.Zero ? ((AppInfoFn)Marshal.GetDelegateForFunctionPointer(appInfoPtr, typeof(AppInfoFn)))() : IntPtr.Zero;
        if (app == IntPtr.Zero)
        {
            app = Alloc(48);
            Marshal.WriteIntPtr(app, 16, Ansi("Weshonator 3000")); Marshal.WriteInt32(app, 44, (1 << 22) | (1 << 12));   // apiVersion 1.1
        }
        IntPtr exts = Alloc(16);
        Marshal.WriteIntPtr(exts, 0, Ansi("VK_KHR_surface")); Marshal.WriteIntPtr(exts, 8, Ansi("VK_KHR_win32_surface"));
        IntPtr ici = Alloc(64);
        Marshal.WriteInt32(ici, 0, 1); Marshal.WriteIntPtr(ici, 24, app); Marshal.WriteInt32(ici, 48, 2); Marshal.WriteIntPtr(ici, 56, exts);
        int r = Fn<CreateInstanceFn>(gipa, IntPtr.Zero, "vkCreateInstance")(ici, IntPtr.Zero, out instance);
        if (r != SUCCESS) throw new InvalidOperationException("vkCreateInstance failed (" + r + ")");

        // the graphics card: a dedicated one first (the core's shader cache is per card)
        EnumGpusFn enumGpus = Fn<EnumGpusFn>(gipa, instance, "vkEnumeratePhysicalDevices");
        uint n = 0; enumGpus(instance, ref n, null);
        if (n == 0) throw new InvalidOperationException("Vulkan sees no graphics card");
        IntPtr[] gpus = new IntPtr[n]; enumGpus(instance, ref n, gpus);
        GpuInfoFn props = Fn<GpuInfoFn>(gipa, instance, "vkGetPhysicalDeviceProperties");
        IntPtr pr = Alloc(1024); int best = -1, bestScore = -1;
        for (int i = 0; i < n; i++)
        {
            props(gpus[i], pr);
            int type = Marshal.ReadInt32(pr, 16), score = type == 2 ? 3 : type == 1 ? 2 : 1;   // discrete > integrated > other
            if (score > bestScore) { bestScore = score; best = i; }
        }
        gpu = gpus[best]; props(gpu, pr);
        uint api = (uint)Marshal.ReadInt32(pr, 0);
        Info = Marshal.PtrToStringAnsi(pr + 20) + " · Vulkan " + (api >> 22) + "." + ((api >> 12) & 0x3FF) + " · " +
               ((uint)Marshal.ReadInt32(pr, 8)).ToString("X4") + ":" + ((uint)Marshal.ReadInt32(pr, 12)).ToString("X4");

        // the core makes the device (its extensions and features); we only ask for the swapchain
        IntPtr ctx = Alloc(48), dexts = Alloc(8);
        Marshal.WriteIntPtr(dexts, 0, Ansi("VK_KHR_swapchain"));
        CreateDeviceFn createDevice = (CreateDeviceFn)Marshal.GetDelegateForFunctionPointer(createDevicePtr, typeof(CreateDeviceFn));
        if (!createDevice(ctx, instance, gpu, 0, myGipaPtr, dexts, 1, IntPtr.Zero, 0, IntPtr.Zero))
            throw new InvalidOperationException("the core couldn't create its Vulkan device");
        gpu = Marshal.ReadIntPtr(ctx, 0); device = Marshal.ReadIntPtr(ctx, 8); queue = Marshal.ReadIntPtr(ctx, 16);
        family = (uint)Marshal.ReadInt32(ctx, 24);
        if (device == IntPtr.Zero || queue == IntPtr.Zero) throw new InvalidOperationException("no Vulkan device / queue from the core");

        IntPtr gdpaPtr = gipa(instance, "vkGetDeviceProcAddr");
        gdpa = (ProcFn)Marshal.GetDelegateForFunctionPointer(gdpaPtr, typeof(ProcFn));
        realCreateImage = Fn<CreateImageFn>(gdpa, device, "vkCreateImage");
        createSurface = Fn<CreateSurfaceFn>(gipa, instance, "vkCreateWin32SurfaceKHR");
        destroySurface = Fn<DestroySurfaceFn>(gipa, instance, "vkDestroySurfaceKHR");
        surfaceSupport = Fn<SurfaceSupportFn>(gipa, instance, "vkGetPhysicalDeviceSurfaceSupportKHR");
        surfaceCaps = Fn<SurfaceCapsFn>(gipa, instance, "vkGetPhysicalDeviceSurfaceCapabilitiesKHR");
        surfaceFormats = Fn<SurfaceListFn>(gipa, instance, "vkGetPhysicalDeviceSurfaceFormatsKHR");
        presentModes = Fn<SurfaceListFn>(gipa, instance, "vkGetPhysicalDeviceSurfacePresentModesKHR");
        memProps = Fn<GpuInfoFn>(gipa, instance, "vkGetPhysicalDeviceMemoryProperties");
        createSwapchain = Fn<CreateFn>(gdpa, device, "vkCreateSwapchainKHR"); destroySwapchain = Fn<DestroyFn>(gdpa, device, "vkDestroySwapchainKHR");
        swapImages = Fn<SwapImagesFn>(gdpa, device, "vkGetSwapchainImagesKHR"); acquire = Fn<AcquireFn>(gdpa, device, "vkAcquireNextImageKHR");
        queuePresent = Fn<QueueInfoFn>(gdpa, device, "vkQueuePresentKHR");
        createPool = Fn<CreateFn>(gdpa, device, "vkCreateCommandPool"); destroyPool = Fn<DestroyFn>(gdpa, device, "vkDestroyCommandPool");
        allocCmds = Fn<AllocCmdFn>(gdpa, device, "vkAllocateCommandBuffers");
        beginCmd = Fn<CmdInfoFn>(gdpa, device, "vkBeginCommandBuffer"); endCmd = Fn<CmdFn>(gdpa, device, "vkEndCommandBuffer");
        resetCmd = Fn<CmdResetFn>(gdpa, device, "vkResetCommandBuffer");
        barrier = Fn<BarrierFn>(gdpa, device, "vkCmdPipelineBarrier"); blit = Fn<BlitFn>(gdpa, device, "vkCmdBlitImage");
        clear = Fn<ClearFn>(gdpa, device, "vkCmdClearColorImage"); copy = Fn<CopyFn>(gdpa, device, "vkCmdCopyImageToBuffer");
        submit = Fn<SubmitFn>(gdpa, device, "vkQueueSubmit");
        createFence = Fn<CreateFn>(gdpa, device, "vkCreateFence"); destroyFence = Fn<DestroyFn>(gdpa, device, "vkDestroyFence");
        waitFences = Fn<WaitFencesFn>(gdpa, device, "vkWaitForFences"); resetFences = Fn<ResetFencesFn>(gdpa, device, "vkResetFences");
        fenceStatus = Fn<FenceStatusFn>(gdpa, device, "vkGetFenceStatus");
        createSemaphore = Fn<CreateFn>(gdpa, device, "vkCreateSemaphore"); destroySemaphore = Fn<DestroyFn>(gdpa, device, "vkDestroySemaphore");
        deviceIdle = Fn<IdleFn>(gdpa, device, "vkDeviceWaitIdle");
        createBuffer = Fn<CreateFn>(gdpa, device, "vkCreateBuffer"); destroyBuffer = Fn<DestroyFn>(gdpa, device, "vkDestroyBuffer");
        memReq = Fn<MemReqFn>(gdpa, device, "vkGetBufferMemoryRequirements"); allocMemory = Fn<CreateFn>(gdpa, device, "vkAllocateMemory");
        freeMemory = Fn<DestroyFn>(gdpa, device, "vkFreeMemory"); bindMemory = Fn<BindFn>(gdpa, device, "vkBindBufferMemory");
        mapMemory = Fn<MapFn>(gdpa, device, "vkMapMemory");

        // our command pool, buffers, fences (signalled: nothing to wait for yet), semaphores
        IntPtr pci = Alloc(24); Marshal.WriteInt32(pci, 0, 39); Marshal.WriteInt32(pci, 16, 2); Marshal.WriteInt32(pci, 20, (int)family);
        Check(createPool(device, pci, IntPtr.Zero, out pool), "vkCreateCommandPool");
        IntPtr cai = Alloc(32); Marshal.WriteInt32(cai, 0, 40); Marshal.WriteInt64(cai, 16, (long)pool); Marshal.WriteInt32(cai, 28, 3);
        Check(allocCmds(device, cai, cmds), "vkAllocateCommandBuffers");
        IntPtr fci = Alloc(24); Marshal.WriteInt32(fci, 0, 8); Marshal.WriteInt32(fci, 16, 1);
        for (int i = 0; i < 3; i++) Check(createFence(device, fci, IntPtr.Zero, out fences[i]), "vkCreateFence");
        for (int i = 0; i < 2; i++) acquireSem[i] = NewSemaphore();

        bar = Alloc(72 * 2); region = Alloc(80); sub = Alloc(72); pres = Alloc(64); begin = Alloc(32); color = Alloc(16); range = Alloc(20);
        waitStage = Alloc(4); semA = Alloc(8); semB = Alloc(8); cmdP = Alloc(8); swapP = Alloc(8); idxP = Alloc(4);
        Marshal.WriteInt32(begin, 0, 42); Marshal.WriteInt32(begin, 16, 1);                    // ONE_TIME_SUBMIT
        Marshal.WriteInt32(range, 0, 1); Marshal.WriteInt32(range, 8, 1); Marshal.WriteInt32(range, 16, 1);   // colour, 1 mip, 1 layer

        // the interface the core asks for (GET_HW_RENDER_INTERFACE)
        SetImageFn setImage = SetImage;
        HandleUintFn getSync = h => { T("get_sync_index " + syncIndex); return syncIndex; }, getMask = h => { T("get_sync_index_mask"); return 3u; };
        SetCmdsFn setCmds = (h, c, p) => T("set_command_buffers " + c);                    // Azahar submits its own work
        HandleFn waitSync = h => T("wait_sync_index"), lockQ = h => { T("lock"); Monitor.Enter(queueLock); }, unlockQ = h => { if (Monitor.IsEntered(queueLock)) Monitor.Exit(queueLock); T("unlock"); };
        SetSemFn setSem = (h, s) => T("set_signal_semaphore");
        keep = new object[] { setImage, getSync, getMask, setCmds, waitSync, lockQ, unlockQ, setSem, gipa, gdpa, myGipa, myGdpa, myCreateImage };
        Interface = Alloc(136);
        Marshal.WriteInt32(Interface, 0, 0); Marshal.WriteInt32(Interface, 4, 5);            // RETRO_HW_RENDER_INTERFACE_VULKAN, version 5
        Marshal.WriteIntPtr(Interface, 8, (IntPtr)1);                                       // handle (we don't need one)
        Marshal.WriteIntPtr(Interface, 16, instance); Marshal.WriteIntPtr(Interface, 24, gpu); Marshal.WriteIntPtr(Interface, 32, device);
        Marshal.WriteIntPtr(Interface, 40, myGdpaPtr); Marshal.WriteIntPtr(Interface, 48, myGipaPtr);
        Marshal.WriteIntPtr(Interface, 56, queue); Marshal.WriteInt32(Interface, 64, (int)family);
        IntPtr[] fns = { Marshal.GetFunctionPointerForDelegate(setImage), Marshal.GetFunctionPointerForDelegate(getSync),
                         Marshal.GetFunctionPointerForDelegate(getMask), Marshal.GetFunctionPointerForDelegate(setCmds),
                         Marshal.GetFunctionPointerForDelegate(waitSync), Marshal.GetFunctionPointerForDelegate(lockQ),
                         Marshal.GetFunctionPointerForDelegate(unlockQ), Marshal.GetFunctionPointerForDelegate(setSem) };
        for (int i = 0; i < fns.Length; i++) Marshal.WriteIntPtr(Interface, 72 + 8 * i, fns[i]);
    }

    IntPtr? Hook(string name)
    {
        if (name == "vkGetInstanceProcAddr") return myGipaPtr;
        if (name == "vkGetDeviceProcAddr") return myGdpaPtr;
        if (name == "vkCreateImage") return myCreateImagePtr;
        if (name == "vkCreateDevice" && Environment.GetEnvironmentVariable("WESH_VKCOMPAT") != "1") return myCreateDevicePtr;
        return null;
    }

    // The core checks which optional Vulkan extensions and features the graphics card has and then uses them – but the
    // libretro core's own device doesn't turn them all on. Using a feature the device doesn't have is undefined; on AMD
    // a battle could stutter and hang on a black screen. So the device gets what the standalone Azahar enables (like
    // souldew's default "vulkan" renderer): every base feature the card has (but robustBufferAccess) and these
    // extensions with their features. If the driver refuses that, the core's own request goes through unchanged.
    static readonly string[][] OptionalExts = {             // extension, its features struct's sType, number of VkBool32s
        new[] { "VK_EXT_extended_dynamic_state", "1000267000", "1" },
        new[] { "VK_EXT_index_type_uint8", "1000265000", "1" },
        new[] { "VK_EXT_fragment_shader_interlock", "1000251000", "3" },
        new[] { "VK_EXT_pipeline_creation_cache_control", "1000297000", "1" },
        new[] { "VK_KHR_fragment_shader_barycentric", "1000203000", "1" } };
    const int FEATURES2 = 1000059000, BASE_FEATURES = 55;

    int CreateDeviceFull(IntPtr gpuIn, IntPtr info, IntPtr alloc, IntPtr devOut)
    {
        CreateDeviceVkFn real = (CreateDeviceVkFn)Marshal.GetDelegateForFunctionPointer(gipa(instance, "vkCreateDevice"), typeof(CreateDeviceVkFn));
        System.Collections.Generic.List<IntPtr> mem = new System.Collections.Generic.List<IntPtr>();
        Func<int, IntPtr> alloc0 = n => { IntPtr q = Alloc(n); mem.Add(q); return q; };
        try
        {
            // what the card has
            EnumDevExtsFn enumExts = (EnumDevExtsFn)Marshal.GetDelegateForFunctionPointer(gipa(instance, "vkEnumerateDeviceExtensionProperties"), typeof(EnumDevExtsFn));
            uint n = 0; enumExts(gpuIn, IntPtr.Zero, ref n, IntPtr.Zero);
            IntPtr props = alloc0((int)n * 260 + 260); enumExts(gpuIn, IntPtr.Zero, ref n, props);
            System.Collections.Generic.HashSet<string> has = new System.Collections.Generic.HashSet<string>();
            for (int i = 0; i < n; i++) has.Add(Marshal.PtrToStringAnsi(props + 260 * i));
            IntPtr f2p = gipa(instance, "vkGetPhysicalDeviceFeatures2");
            if (f2p == IntPtr.Zero) f2p = gipa(instance, "vkGetPhysicalDeviceFeatures2KHR");
            if (f2p == IntPtr.Zero) return real(gpuIn, info, alloc, devOut);
            GpuInfoFn features2 = (GpuInfoFn)Marshal.GetDelegateForFunctionPointer(f2p, typeof(GpuInfoFn));

            // the core's request, copied: VkDeviceCreateInfo (72 bytes) – pNext @8, enabledExtensionCount @48,
            // ppEnabledExtensionNames @56, pEnabledFeatures @64
            IntPtr ci = alloc0(72);
            byte[] raw = new byte[72]; Marshal.Copy(info, raw, 0, 72); Marshal.Copy(raw, 0, ci, 72);
            int extCount = Marshal.ReadInt32(info, 48); IntPtr extNames = Marshal.ReadIntPtr(info, 56);
            System.Collections.Generic.List<string> exts = new System.Collections.Generic.List<string>();
            for (int i = 0; i < extCount; i++) exts.Add(Marshal.PtrToStringAnsi(Marshal.ReadIntPtr(extNames, 8 * i)));
            System.Collections.Generic.List<string> added = new System.Collections.Generic.List<string>();

            // the core's own pNext chain (structs found by sType)
            Func<int, IntPtr> inChain = st => { for (IntPtr q = Marshal.ReadIntPtr(info, 8); q != IntPtr.Zero; q = Marshal.ReadIntPtr(q, 8)) if (Marshal.ReadInt32(q) == st) return q; return IntPtr.Zero; };
            IntPtr head = Marshal.ReadIntPtr(info, 8);

            // base features: what the card has, but robustBufferAccess (slow, Azahar leaves it off)
            IntPtr q2 = alloc0(16 + 4 * BASE_FEATURES + 8);
            Marshal.WriteInt32(q2, FEATURES2); features2(gpuIn, q2);
            Marshal.WriteInt32(q2, 16, 0);
            IntPtr f2 = inChain(FEATURES2);
            {   // which base features the core leaves off (for the log)
                IntPtr cur = f2 != IntPtr.Zero ? f2 + 16 : Marshal.ReadIntPtr(info, 64);
                for (int k = 1; k < BASE_FEATURES; k++)
                    if (Marshal.ReadInt32(q2, 16 + 4 * k) != 0 && (cur == IntPtr.Zero || Marshal.ReadInt32(cur, 4 * k) == 0)) added.Add("feature " + k);
            }
            if (f2 != IntPtr.Zero) { for (int k = 0; k < BASE_FEATURES; k++) if (Marshal.ReadInt32(q2, 16 + 4 * k) != 0) Marshal.WriteInt32(f2, 16 + 4 * k, 1); }
            else
            {
                IntPtr bf = alloc0(4 * BASE_FEATURES);
                IntPtr old = Marshal.ReadIntPtr(info, 64);
                for (int k = 0; k < BASE_FEATURES; k++)
                    Marshal.WriteInt32(bf, 4 * k, Marshal.ReadInt32(q2, 16 + 4 * k) != 0 || (old != IntPtr.Zero && Marshal.ReadInt32(old, 4 * k) != 0) ? 1 : 0);
                Marshal.WriteIntPtr(ci, 64, bf);
            }

            // the optional extensions the card has, each with its features
            foreach (string[] e in OptionalExts)
            {
                if (!has.Contains(e[0])) continue;
                int st = int.Parse(e[1]), bools = int.Parse(e[2]), size = 16 + 4 * bools + 8;
                IntPtr want = alloc0(size), query = alloc0(16 + 4 * BASE_FEATURES + 8);
                Marshal.WriteInt32(want, st);
                Marshal.WriteInt32(query, FEATURES2); Marshal.WriteIntPtr(query, 8, want);
                features2(gpuIn, query);
                Marshal.WriteIntPtr(want, 8, IntPtr.Zero);
                IntPtr mine = inChain(st);
                if (mine != IntPtr.Zero) { for (int k = 0; k < bools; k++) if (Marshal.ReadInt32(want, 16 + 4 * k) != 0 && Marshal.ReadInt32(mine, 16 + 4 * k) == 0) { Marshal.WriteInt32(mine, 16 + 4 * k, 1); added.Add(e[0].Substring(3) + " feature " + k); } }
                else
                {   // the core didn't chain this one: ours goes in, with the features the card has turned on
                    if (Enumerable.Range(0, bools).Any(k => Marshal.ReadInt32(want, 16 + 4 * k) != 0)) added.Add(e[0].Substring(3) + " features");
                    Marshal.WriteIntPtr(want, 8, head); head = want;
                }
                if (!exts.Contains(e[0])) { exts.Add(e[0]); added.Add(e[0].Substring(3)); }
            }
            Marshal.WriteIntPtr(ci, 8, head);
            IntPtr names = alloc0(8 * exts.Count);
            for (int i = 0; i < exts.Count; i++) { IntPtr sname = Marshal.StringToHGlobalAnsi(exts[i]); mem.Add(sname); Marshal.WriteIntPtr(names, 8 * i, sname); }
            Marshal.WriteInt32(ci, 48, exts.Count); Marshal.WriteIntPtr(ci, 56, names);
            int r = real(gpuIn, ci, alloc, devOut);
            if (r == SUCCESS) { Log.Write("Vulkan: device with Azahar's optional features" + (added.Count > 0 ? ": " + string.Join(", ", added) : " (the core asked for them all)")); return r; }
            Log.Write("Vulkan: the device with Azahar's optional features failed (" + r + "), the core's own instead");
        }
        catch (Exception ex) { Log.Write("Vulkan: optional features skipped: " + ex.Message); }
        finally { foreach (IntPtr q in mem) Marshal.FreeHGlobal(q); }
        return real(gpuIn, info, alloc, devOut);
    }
    // VkImageCreateInfo (88 bytes): sharingMode @60, queueFamilyIndexCount @64, pQueueFamilyIndices @72
    int CreateImage(IntPtr dev, IntPtr info, IntPtr alloc, IntPtr img)
    {
        if (info == IntPtr.Zero || Marshal.ReadInt32(info, 60) != 0) return realCreateImage(dev, info, alloc, img);
        IntPtr copy = Marshal.AllocHGlobal(88);
        try
        {
            byte[] b = new byte[88]; Marshal.Copy(info, b, 0, 88); Marshal.Copy(b, 0, copy, 88);
            Marshal.WriteInt32(copy, 64, 0); Marshal.WriteIntPtr(copy, 72, IntPtr.Zero);   // exclusive: no queue family list
            return realCreateImage(dev, copy, alloc, img);
        }
        finally { Marshal.FreeHGlobal(copy); }
    }

    static void Check(int r, string what) { if (r != SUCCESS) throw new InvalidOperationException(what + " failed (" + r + ")"); }
    ulong NewSemaphore()
    {
        IntPtr sci = Alloc(24); Marshal.WriteInt32(sci, 0, 9);
        ulong s; Check(createSemaphore(device, sci, IntPtr.Zero, out s), "vkCreateSemaphore");
        Marshal.FreeHGlobal(sci);
        return s;
    }

    // retro_vulkan_image: image_view @0, layout @8, VkImageViewCreateInfo @16 (image @40, format @52)
    void SetImage(IntPtr handle, IntPtr img, uint numSem, IntPtr sems, uint srcFamily)
    {
        if (img == IntPtr.Zero) { T("set_image null"); return; }
        imageLayout = (uint)Marshal.ReadInt32(img, 8);
        image = (ulong)Marshal.ReadInt64(img, 40);
        imageFormat = (uint)Marshal.ReadInt32(img, 52);
        T("set_image " + image.ToString("X") + " layout " + imageLayout + " format " + imageFormat + " sems " + numSem + " family " + srcFamily);
    }
    // a finished frame came (video refresh): the core's frame slots move on
    public void FrameDone() { T("frame done"); syncIndex = (syncIndex + 1) & 1; }
    public bool HasImage { get { return image != 0; } }

    void Barrier(IntPtr at, ulong img, uint oldL, uint newL, uint srcA, uint dstA)
    {
        Zero(at, (UIntPtr)72);
        Marshal.WriteInt32(at, 0, 45); Marshal.WriteInt32(at, 16, (int)srcA); Marshal.WriteInt32(at, 20, (int)dstA);
        Marshal.WriteInt32(at, 24, (int)oldL); Marshal.WriteInt32(at, 28, (int)newL);
        Marshal.WriteInt32(at, 32, -1); Marshal.WriteInt32(at, 36, -1);                      // no queue family transfer
        Marshal.WriteInt64(at, 40, (long)img);
        Marshal.WriteInt32(at, 48, 1); Marshal.WriteInt32(at, 56, 1); Marshal.WriteInt32(at, 64, 1);
    }

    // ---- the game window: a swapchain on it, remade when the window or its size changes ----
    void DropSwapchain()
    {
        if (swapchain == 0) return;
        deviceIdle(device);
        foreach (ulong s in renderSem) destroySemaphore(device, s, IntPtr.Zero);
        renderSem = new ulong[0]; swapImgs = new ulong[0];
        destroySwapchain(device, swapchain, IntPtr.Zero);
        swapchain = 0;
    }
    int presentFails;
    void PresentFailed(string what, int r) { if (presentFails++ < 20) Log.Write("Vulkan: showing the picture failed (" + what + " " + r + "), making the window's picture anew"); }
    // the game window's picture from scratch (when nothing has shown for a while)
    public void ResetSurface() { lock (queueLock) DropSurface(); }
    void DropSurface()
    {
        DropSwapchain();
        if (surface != 0) destroySurface(instance, surface, IntPtr.Zero);
        surface = 0; hwnd = IntPtr.Zero;
    }
    bool MakeSwapchain(uint w, uint h)
    {
        IntPtr caps = Alloc(64);
        try
        {
            Check(surfaceCaps(gpu, surface, caps), "vkGetPhysicalDeviceSurfaceCapabilitiesKHR");
            uint minImages = (uint)Marshal.ReadInt32(caps, 0), maxImages = (uint)Marshal.ReadInt32(caps, 4);
            uint usage = (uint)Marshal.ReadInt32(caps, 48), transform = (uint)Marshal.ReadInt32(caps, 40), alpha = (uint)Marshal.ReadInt32(caps, 44);
            if ((usage & 2) == 0) throw new InvalidOperationException("the window's swapchain can't be copied into");
            uint cw = (uint)Marshal.ReadInt32(caps, 8), ch = (uint)Marshal.ReadInt32(caps, 12);
            if (cw != 0xFFFFFFFF) { w = cw; h = ch; }
            if (w == 0 || h == 0) return false;
            // B8G8R8A8 if the window takes it, else whatever it offers first
            uint n = 0; surfaceFormats(gpu, surface, ref n, IntPtr.Zero);
            IntPtr fl = Alloc((int)Math.Max(1, n) * 8); surfaceFormats(gpu, surface, ref n, fl);
            uint fmt = (uint)Marshal.ReadInt32(fl, 0), space = (uint)Marshal.ReadInt32(fl, 4);
            for (int i = 0; i < n; i++) if ((uint)Marshal.ReadInt32(fl, i * 8) == FMT_BGRA8) { fmt = FMT_BGRA8; space = (uint)Marshal.ReadInt32(fl, i * 8 + 4); }
            Marshal.FreeHGlobal(fl);
            // mailbox (newest frame, no waiting), else immediate, else FIFO
            n = 0; presentModes(gpu, surface, ref n, IntPtr.Zero);
            IntPtr ml = Alloc((int)Math.Max(1, n) * 4); presentModes(gpu, surface, ref n, ml);
            uint mode = 2;
            for (int i = 0; i < n; i++) { uint m = (uint)Marshal.ReadInt32(ml, i * 4); if (m == 1) mode = 1; else if (m == 0 && mode != 1) mode = 0; }
            Marshal.FreeHGlobal(ml);
            uint count = Math.Max(minImages, 3); if (maxImages != 0) count = Math.Min(count, maxImages);
            IntPtr sci = Alloc(104);
            Marshal.WriteInt32(sci, 0, 1000001000); Marshal.WriteInt64(sci, 24, (long)surface);
            Marshal.WriteInt32(sci, 32, (int)count); Marshal.WriteInt32(sci, 36, (int)fmt); Marshal.WriteInt32(sci, 40, (int)space);
            Marshal.WriteInt32(sci, 44, (int)w); Marshal.WriteInt32(sci, 48, (int)h); Marshal.WriteInt32(sci, 52, 1);
            Marshal.WriteInt32(sci, 56, 2 | 0x10);                                           // TRANSFER_DST | COLOR_ATTACHMENT
            Marshal.WriteInt32(sci, 80, (int)((transform & 1) != 0 ? 1u : transform));
            Marshal.WriteInt32(sci, 84, (int)((alpha & 1) != 0 ? 1u : alpha & (uint)-(int)alpha));   // opaque if possible
            Marshal.WriteInt32(sci, 88, (int)mode); Marshal.WriteInt32(sci, 92, 1);
            Marshal.WriteInt64(sci, 96, (long)swapchain);
            ulong sc; int r = createSwapchain(device, sci, IntPtr.Zero, out sc);
            Marshal.FreeHGlobal(sci);
            Check(r, "vkCreateSwapchainKHR");
            ulong old = swapchain;
            if (old != 0) { foreach (ulong s in renderSem) destroySemaphore(device, s, IntPtr.Zero); destroySwapchain(device, old, IntPtr.Zero); }
            swapchain = sc; swapW = w; swapH = h; swapFormat = fmt;
            uint ic = 0; swapImages(device, sc, ref ic, null);
            swapImgs = new ulong[ic]; swapImages(device, sc, ref ic, swapImgs);
            renderSem = new ulong[ic];
            for (int i = 0; i < ic; i++) renderSem[i] = NewSemaphore();
            return true;
        }
        finally { Marshal.FreeHGlobal(caps); }
    }

    // the core's last image into the window, scaled to fit. false: nothing shown (no window / zero size);
    // throws when this window can't take Vulkan at all
    public bool Present(IntPtr target, int srcW, int srcH, bool smooth)
    {
        if (image == 0 || srcW <= 0 || srcH <= 0) return false;
        lock (queueLock)
        {
            if (target != hwnd || (target != IntPtr.Zero && !IsWindow(target))) DropSurface();
            if (target == IntPtr.Zero || !IsWindow(target)) return false;
            if (surface == 0)
            {
                IntPtr wci = Alloc(40);
                Marshal.WriteInt32(wci, 0, 1000009000); Marshal.WriteIntPtr(wci, 24, GetModuleHandle(IntPtr.Zero)); Marshal.WriteIntPtr(wci, 32, target);
                int cr = createSurface(instance, wci, IntPtr.Zero, out surface);
                Marshal.FreeHGlobal(wci);
                Check(cr, "vkCreateWin32SurfaceKHR");
                hwnd = target;
                uint ok; surfaceSupport(gpu, family, surface, out ok);
                if (ok == 0) throw new InvalidOperationException("this graphics queue can't show pictures in a window");
            }
            Rect rc;
            if (!GetClientRect(target, out rc) || rc.Right <= 0 || rc.Bottom <= 0) return false;
            if (swapchain == 0 || swapW != (uint)rc.Right || swapH != (uint)rc.Bottom)
                if (!MakeSwapchain((uint)rc.Right, (uint)rc.Bottom)) return false;

            ulong[] f = { fences[pi] };
            waitFences(device, 1, f, 1, ulong.MaxValue);
            uint idx;
            int r = acquire(device, swapchain, 1000000000UL, acquireSem[pi], 0, out idx);
            if (r == OUT_OF_DATE) { DropSwapchain(); return false; }
            if (r != SUCCESS && r != SUBOPTIMAL)
            {   // the window's picture is broken (surface lost…): make it anew, or it stays black
                PresentFailed("acquire", r);
                if (r < 0) DropSurface();
                return false;
            }
            resetFences(device, 1, f);

            IntPtr cmd = cmds[pi];
            resetCmd(cmd, 0);
            beginCmd(cmd, begin);
            ulong dst = swapImgs[idx];
            Barrier(bar, image, imageLayout, L_TRANSFER_SRC, A_MEMORY_WRITE, A_TRANSFER_READ);
            Barrier(bar + 72, dst, L_UNDEFINED, L_TRANSFER_DST, 0, A_TRANSFER_WRITE);
            barrier(cmd, S_ALL, S_TRANSFER, 0, 0, IntPtr.Zero, 0, IntPtr.Zero, 2, bar);
            int W = (int)swapW, H = (int)swapH;
            double s = Math.Min((double)W / srcW, (double)H / srcH);
            int dw = (int)Math.Round(srcW * s), dh = (int)Math.Round(srcH * s), dx = (W - dw) / 2, dy = (H - dh) / 2;
            if (dw < W || dh < H) { Zero(color, (UIntPtr)16); Marshal.WriteInt32(color, 12, 0x3F800000); clear(cmd, dst, L_TRANSFER_DST, color, 1, range); }
            Zero(region, (UIntPtr)80);
            Marshal.WriteInt32(region, 0, 1); Marshal.WriteInt32(region, 12, 1);               // src: colour, mip 0, layer 0, 1 layer
            Marshal.WriteInt32(region, 28, srcW); Marshal.WriteInt32(region, 32, srcH); Marshal.WriteInt32(region, 36, 1);
            Marshal.WriteInt32(region, 40, 1); Marshal.WriteInt32(region, 52, 1);              // dst: colour, 1 layer
            Marshal.WriteInt32(region, 56, dx); Marshal.WriteInt32(region, 60, dy);
            Marshal.WriteInt32(region, 68, dx + dw); Marshal.WriteInt32(region, 72, dy + dh); Marshal.WriteInt32(region, 76, 1);
            blit(cmd, image, L_TRANSFER_SRC, dst, L_TRANSFER_DST, 1, region, smooth ? 1u : 0u);
            Barrier(bar, image, L_TRANSFER_SRC, imageLayout, 0, A_MEMORY_READ | A_MEMORY_WRITE);
            Barrier(bar + 72, dst, L_TRANSFER_DST, L_PRESENT, A_TRANSFER_WRITE, 0);
            barrier(cmd, S_TRANSFER, S_ALL, 0, 0, IntPtr.Zero, 0, IntPtr.Zero, 1, bar);
            barrier(cmd, S_TRANSFER, S_BOTTOM, 0, 0, IntPtr.Zero, 0, IntPtr.Zero, 1, bar + 72);
            endCmd(cmd);

            Marshal.WriteInt64(semA, 0, (long)acquireSem[pi]); Marshal.WriteInt64(semB, 0, (long)renderSem[idx]);
            Marshal.WriteInt32(waitStage, 0, (int)S_TRANSFER); Marshal.WriteIntPtr(cmdP, 0, cmd);
            Zero(sub, (UIntPtr)72);
            Marshal.WriteInt32(sub, 0, 4); Marshal.WriteInt32(sub, 16, 1); Marshal.WriteIntPtr(sub, 24, semA); Marshal.WriteIntPtr(sub, 32, waitStage);
            Marshal.WriteInt32(sub, 40, 1); Marshal.WriteIntPtr(sub, 48, cmdP); Marshal.WriteInt32(sub, 56, 1); Marshal.WriteIntPtr(sub, 64, semB);
            Check(submit(queue, 1, sub, fences[pi]), "vkQueueSubmit");
            Marshal.WriteInt64(swapP, 0, (long)swapchain); Marshal.WriteInt32(idxP, 0, (int)idx);
            Zero(pres, (UIntPtr)64);
            Marshal.WriteInt32(pres, 0, 1000001001); Marshal.WriteInt32(pres, 16, 1); Marshal.WriteIntPtr(pres, 24, semB);
            Marshal.WriteInt32(pres, 32, 1); Marshal.WriteIntPtr(pres, 40, swapP); Marshal.WriteIntPtr(pres, 48, idxP);
            r = queuePresent(queue, pres);
            pi ^= 1;
            if (r == OUT_OF_DATE || r == SUBOPTIMAL) DropSwapchain();
            else if (r < 0) { PresentFailed("present", r); DropSurface(); return false; }
            return true;
        }
    }

    // the core's last image as [u16 w][u16 h] + B,G,R,X rows (save-state pictures; the page when there's no window)
    public byte[] Read(int w, int h)
    {
        if (!ReadStart(w, h, true)) return null;
        lock (queueLock) waitFences(device, 1, new[] { fences[2] }, 1, ulong.MaxValue);
        return ReadTake();
    }

    // screen sharing: start copying this frame back without waiting (ReadTake picks it up next frame), so the game
    // never waits for the GPU. false = the previous copy isn't collected yet (or nothing to copy)
    int pendW, pendH; bool pending;
    public bool ReadStart(int w, int h, bool force = false)
    {
        if (image == 0 || w <= 0 || h <= 0) return false;
        if (pending && !force) return false;
        T("read " + w + "x" + h);
        lock (queueLock)
        {
            long size = (long)w * h * 4;
            if (size > rbSize)
            {
                if (rbBuffer != 0) { deviceIdle(device); destroyBuffer(device, rbBuffer, IntPtr.Zero); freeMemory(device, rbMemory, IntPtr.Zero); rbBuffer = rbMemory = 0; }
                IntPtr bci = Alloc(56); Marshal.WriteInt32(bci, 0, 12); Marshal.WriteInt64(bci, 24, size); Marshal.WriteInt32(bci, 32, 2);
                Check(createBuffer(device, bci, IntPtr.Zero, out rbBuffer), "vkCreateBuffer"); Marshal.FreeHGlobal(bci);
                IntPtr req = Alloc(24); memReq(device, rbBuffer, req);
                long need = Marshal.ReadInt64(req, 0); uint bits = (uint)Marshal.ReadInt32(req, 16); Marshal.FreeHGlobal(req);
                IntPtr mp = Alloc(520); memProps(gpu, mp);
                int typeCount = Marshal.ReadInt32(mp, 0), pick = -1;
                for (int i = 0; i < typeCount && pick < 0; i++)
                    if ((bits & (1u << i)) != 0 && (Marshal.ReadInt32(mp, 4 + i * 8) & 6) == 6) pick = i;   // HOST_VISIBLE | HOST_COHERENT
                Marshal.FreeHGlobal(mp);
                if (pick < 0) throw new InvalidOperationException("no readable GPU memory");
                IntPtr mai = Alloc(32); Marshal.WriteInt32(mai, 0, 5); Marshal.WriteInt64(mai, 16, need); Marshal.WriteInt32(mai, 24, pick);
                Check(allocMemory(device, mai, IntPtr.Zero, out rbMemory), "vkAllocateMemory"); Marshal.FreeHGlobal(mai);
                Check(bindMemory(device, rbBuffer, rbMemory, 0), "vkBindBufferMemory");
                Check(mapMemory(device, rbMemory, 0, ulong.MaxValue, 0, out rbData), "vkMapMemory");
                rbSize = size;
            }
            ulong[] f = { fences[2] };
            waitFences(device, 1, f, 1, ulong.MaxValue); resetFences(device, 1, f);
            IntPtr cmd = cmds[2];
            resetCmd(cmd, 0); beginCmd(cmd, begin);
            Barrier(bar, image, imageLayout, L_TRANSFER_SRC, A_MEMORY_WRITE, A_TRANSFER_READ);
            barrier(cmd, S_ALL, S_TRANSFER, 0, 0, IntPtr.Zero, 0, IntPtr.Zero, 1, bar);
            IntPtr bic = Alloc(56);
            Marshal.WriteInt32(bic, 16, 1); Marshal.WriteInt32(bic, 28, 1);                  // colour, layer count 1
            Marshal.WriteInt32(bic, 44, w); Marshal.WriteInt32(bic, 48, h); Marshal.WriteInt32(bic, 52, 1);
            copy(cmd, image, L_TRANSFER_SRC, rbBuffer, 1, bic);
            Marshal.FreeHGlobal(bic);
            Barrier(bar, image, L_TRANSFER_SRC, imageLayout, 0, A_MEMORY_READ | A_MEMORY_WRITE);
            barrier(cmd, S_TRANSFER, S_ALL, 0, 0, IntPtr.Zero, 0, IntPtr.Zero, 1, bar);
            endCmd(cmd);
            Zero(sub, (UIntPtr)72);
            Marshal.WriteIntPtr(cmdP, 0, cmd);
            Marshal.WriteInt32(sub, 0, 4); Marshal.WriteInt32(sub, 40, 1); Marshal.WriteIntPtr(sub, 48, cmdP);
            Check(submit(queue, 1, sub, fences[2]), "vkQueueSubmit");
            pendW = w; pendH = h; pending = true;
        }
        return true;
    }
    // the copy ReadStart began, once the GPU has finished it (null = not yet / none)
    public byte[] ReadTake(long waitNs = 0)
    {
        if (!pending) return null;
        lock (queueLock)
            if (fenceStatus(device, fences[2]) != 0 &&                                  // VK_SUCCESS = done
                (waitNs <= 0 || waitFences(device, 1, new[] { fences[2] }, 1, (ulong)waitNs) != 0)) return null;
        pending = false;
        int w = pendW, h = pendH;
        T("read done");
        byte[] raw = new byte[4 + w * h * 4];
        raw[0] = (byte)w; raw[1] = (byte)(w >> 8); raw[2] = (byte)h; raw[3] = (byte)(h >> 8);
        Marshal.Copy(rbData, raw, 4, w * h * 4);
        bool bgra = imageFormat == 44 || imageFormat == 50;
        for (int i = 4; i < raw.Length; i += 4)
        {
            if (!bgra) { byte t = raw[i]; raw[i] = raw[i + 2]; raw[i + 2] = t; }   // R,G,B,A → B,G,R,X
            raw[i + 3] = 255;
        }
        return raw;
    }

    // the core has unloaded (its GPU things are gone): ours go, the window lets go. The device and instance stay
    // until the process ends (the core made the device; tearing it down under a driver thread isn't worth the risk)
    public void Dispose()
    {
        try
        {
            lock (queueLock)
            {
                deviceIdle(device);
                DropSurface();
                for (int i = 0; i < 3; i++) if (fences[i] != 0) destroyFence(device, fences[i], IntPtr.Zero);
                for (int i = 0; i < 2; i++) if (acquireSem[i] != 0) destroySemaphore(device, acquireSem[i], IntPtr.Zero);
                if (pool != 0) destroyPool(device, pool, IntPtr.Zero);
                if (rbBuffer != 0) { destroyBuffer(device, rbBuffer, IntPtr.Zero); freeMemory(device, rbMemory, IntPtr.Zero); }
                fences = new ulong[3]; pool = rbBuffer = rbMemory = 0;
            }
        }
        catch { }
        GC.KeepAlive(keep);
    }
}
