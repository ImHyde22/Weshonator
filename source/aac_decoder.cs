// Weshonator 3000 – AAC (ADTS) to 16-bit PCM with Windows' own decoder (Media Foundation), for fast-forward music in
// Pokémon X / Y, whose music files are AAC (sound/*.aac). Built with app_launcher.cs (C# 5, .NET Framework 4).
using System;
using System.IO;
using System.Runtime.InteropServices;

static class AacDecoder
{
    // a whole ADTS file -> interleaved 16-bit samples; null when Windows can't decode it (an N edition without Media Foundation)
    public static short[] Decode(byte[] adts, out int rate, out int channels)
    {
        rate = 0; channels = 0;
        string tmp = Path.Combine(Path.GetTempPath(), "weshonator-music-" + Guid.NewGuid().ToString("N") + ".aac");
        File.WriteAllBytes(tmp, adts);                       // the ADTS reader is found by the file's extension
        IMFSourceReader r = null;
        try
        {
            Startup();
            Check(MFCreateSourceReaderFromURL(tmp, IntPtr.Zero, out r));
            r.SetStreamSelection(AllStreams, 0);
            r.SetStreamSelection(FirstAudio, 1);
            IMFMediaType want;
            Check(MFCreateMediaType(out want));
            want.SetGUID(MT_MAJOR_TYPE, MediaTypeAudio);
            want.SetGUID(MT_SUBTYPE, AudioFormatPcm);
            want.SetUINT32(MT_AUDIO_BITS_PER_SAMPLE, 16);
            r.SetCurrentMediaType(FirstAudio, IntPtr.Zero, want);
            Marshal.ReleaseComObject(want);
            IMFMediaType got;
            r.GetCurrentMediaType(FirstAudio, out got);
            got.GetUINT32(MT_AUDIO_NUM_CHANNELS, out channels);
            got.GetUINT32(MT_AUDIO_SAMPLES_PER_SECOND, out rate);
            Marshal.ReleaseComObject(got);
            if (channels < 1 || rate < 8000) return null;
            short[] pcm = new short[1 << 20]; int n = 0;
            while (true)
            {
                int idx, flags; long ts; IMFSample s;
                r.ReadSample(FirstAudio, 0, out idx, out flags, out ts, out s);
                if (s != null)
                {
                    IMFMediaBuffer b;
                    s.ConvertToContiguousBuffer(out b);
                    IntPtr p; int max, len;
                    b.Lock(out p, out max, out len);
                    int k = len / 2;
                    if (n + k > pcm.Length) Array.Resize(ref pcm, Math.Max(pcm.Length * 2, n + k));
                    Marshal.Copy(p, pcm, n, k); n += k;
                    b.Unlock();
                    Marshal.ReleaseComObject(b); Marshal.ReleaseComObject(s);
                }
                if ((flags & 2) != 0) break;                 // MF_SOURCE_READERF_ENDOFSTREAM
            }
            Array.Resize(ref pcm, n);
            return pcm;
        }
        catch (Exception e) { Log.Write("fast-forward music: AAC decoding failed (" + e.Message + ")"); return null; }
        finally
        {
            if (r != null) Marshal.ReleaseComObject(r);
            try { File.Delete(tmp); } catch { }
        }
    }

    static bool started;
    static readonly object startLock = new object();
    static void Startup() { lock (startLock) { if (!started) { Check(MFStartup(0x00020070, 1)); started = true; } } }   // MF_VERSION, MFSTARTUP_NOSOCKET
    static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }

    const int FirstAudio = unchecked((int)0xFFFFFFFD), AllStreams = unchecked((int)0xFFFFFFFE);
    static readonly Guid MT_MAJOR_TYPE = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), MT_SUBTYPE = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),
        MediaTypeAudio = new Guid("73647561-0000-0010-8000-00AA00389B71"), AudioFormatPcm = new Guid("00000001-0000-0010-8000-00AA00389B71"),
        MT_AUDIO_NUM_CHANNELS = new Guid("37e48bf5-645e-4c5b-89de-ada9e29b696a"), MT_AUDIO_SAMPLES_PER_SECOND = new Guid("5faeeae7-0290-4c31-9e8a-c534f68d9dba"),
        MT_AUDIO_BITS_PER_SAMPLE = new Guid("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");

    [DllImport("mfplat.dll")] static extern int MFStartup(int version, int flags);
    [DllImport("mfplat.dll")] static extern int MFCreateMediaType(out IMFMediaType t);
    [DllImport("mfreadwrite.dll")] static extern int MFCreateSourceReaderFromURL([MarshalAs(UnmanagedType.LPWStr)] string url, IntPtr attributes, out IMFSourceReader reader);

    // only the slots used are typed; the others keep the vtable in order
    [ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFMediaType
    {
        void A00(); void A01(); void A02(); void A03();
        void GetUINT32([MarshalAs(UnmanagedType.LPStruct)] Guid key, out int value);
        void A05(); void A06(); void A07(); void A08(); void A09(); void A10(); void A11(); void A12(); void A13(); void A14();
        void A15(); void A16(); void A17();
        void SetUINT32([MarshalAs(UnmanagedType.LPStruct)] Guid key, int value);
        void A19(); void A20();
        void SetGUID([MarshalAs(UnmanagedType.LPStruct)] Guid key, [MarshalAs(UnmanagedType.LPStruct)] Guid value);
    }
    [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFSample
    {
        void A00(); void A01(); void A02(); void A03(); void A04(); void A05(); void A06(); void A07(); void A08(); void A09();
        void A10(); void A11(); void A12(); void A13(); void A14(); void A15(); void A16(); void A17(); void A18(); void A19();
        void A20(); void A21(); void A22(); void A23(); void A24(); void A25(); void A26(); void A27(); void A28(); void A29();
        void S00(); void S01(); void S02(); void S03(); void S04(); void S05(); void S06(); void S07();
        void ConvertToContiguousBuffer(out IMFMediaBuffer buffer);
    }
    [ComImport, Guid("045fa593-8799-42b8-bc8d-8968c6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFMediaBuffer
    {
        void Lock(out IntPtr buffer, out int maxLength, out int currentLength);
        void Unlock();
    }
    [ComImport, Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFSourceReader
    {
        void GetStreamSelection(int stream, out int selected);
        void SetStreamSelection(int stream, int selected);
        void GetNativeMediaType(int stream, int index, out IMFMediaType type);
        void GetCurrentMediaType(int stream, out IMFMediaType type);
        void SetCurrentMediaType(int stream, IntPtr reserved, IMFMediaType type);
        void SetCurrentPosition([MarshalAs(UnmanagedType.LPStruct)] Guid format, IntPtr position);
        void ReadSample(int stream, int control, out int actualStream, out int flags, out long timestamp, out IMFSample sample);
    }
}
