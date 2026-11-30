using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Xml;

// 方法一原型：WASAPI 环回捕获 -> WASAPI 独占(或共享)重放
// 用途：把「默认设备正在播放的声音」（例如网易云）原样送到你选的 DAC/另一块声卡，
//       捕获之后不再二次重采样（采样率与捕获一致）。
// 用法：
//   LoopBack.exe list                列出所有回放设备及其混音格式
//   LoopBack.exe probe               探测默认设备的环回捕获格式
//   LoopBack.exe play <序号|名字片段> [秒]   捕获默认设备 -> 推送到指定设备（Ctrl+C 停止）

internal static class Native
{
    internal const int CLSCTX_ALL = 0x17;
    internal const int STGM_READ = 0;
    internal const int DEVICE_STATE_ACTIVE = 1;
    internal const int eRender = 0;
    internal const int eConsole = 0;

    internal const int AUDCLNT_SHAREMODE_SHARED = 0;
    internal const int AUDCLNT_SHAREMODE_EXCLUSIVE = 1;
    internal const int AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
    internal const int AUDCLNT_BUFFERFLAGS_SILENT = 0x2;

    internal static readonly Guid IID_IAudioClient = new Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    internal static readonly Guid IID_IAudioCaptureClient = new Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
    internal static readonly Guid IID_IAudioRenderClient = new Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2");
    internal static readonly Guid CLSID_MMDeviceEnumerator = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
    internal static readonly Guid KSDATAFORMAT_SUBTYPE_PCM = new Guid("00000001-0000-0010-8000-00AA00389B71");
    internal static readonly Guid KSDATAFORMAT_SUBTYPE_IEEE_FLOAT = new Guid("00000003-0000-0010-8000-00AA00389B71");
    internal static readonly Guid PKEY_Device_FriendlyName_fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0");

    internal const int S_OK = 0;
    internal const int S_FALSE = 1;
    internal const int AUDCLNT_E_UNSUPPORTED_FORMAT = unchecked((int)0x88890008);
    internal const int AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED = unchecked((int)0x8889000E);
    internal const int AUDCLNT_E_DEVICE_IN_USE = unchecked((int)0x8889000A);

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal struct WAVEFORMATEXTENSIBLE
    {
        public WAVEFORMATEX Format;
        public ushort wValidBitsPerSample;
        public uint dwChannelMask;
        public Guid SubFormat;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr pointerValue;
    }

    [DllImport("ole32.dll")]
    internal static extern void CoTaskMemFree(IntPtr pv);

    [DllImport("ole32.dll")]
    internal static extern int PropVariantClear(ref PROPVARIANT pv);

    [DllImport("kernel32.dll")]
    internal static extern IntPtr GetConsoleWindow();

    [DllImport("user32.dll")]
    internal static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
}

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    [PreserveSig] int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IMMDeviceCollection devices);
    [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
    [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
}

[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceCollection
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int Item(uint index, out IMMDevice device);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    [PreserveSig] int OpenPropertyStore(int stgmAccess, out IPropertyStore store);
    [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    [PreserveSig] int GetState(out uint state);
}

[ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStore
{
    [PreserveSig] int GetCount(out uint c);
    [PreserveSig] int GetAt(uint i, out Native.PROPERTYKEY key);
    [PreserveSig] int GetValue(ref Native.PROPERTYKEY key, out Native.PROPVARIANT value);
    [PreserveSig] int SetValue(ref Native.PROPERTYKEY key, ref Native.PROPVARIANT value);
    [PreserveSig] int Commit();
}

[ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioClient
{
    [PreserveSig] int Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, ref Native.WAVEFORMATEX format, ref Guid sessionGuid);
    [PreserveSig] int GetBufferSize(out uint numBufferFrames);
    [PreserveSig] int GetStreamLatency(out long latency);
    [PreserveSig] int GetCurrentPadding(out uint numPaddingFrames);
    [PreserveSig] int IsFormatSupported(int shareMode, ref Native.WAVEFORMATEX format, out IntPtr closestMatch);
    [PreserveSig] int GetMixFormat(out IntPtr deviceFormat);
    [PreserveSig] int GetDevicePeriod(out long defaultDevicePeriod, out long minimumDevicePeriod);
    [PreserveSig] int Start();
    [PreserveSig] int Stop();
    [PreserveSig] int Reset();
    [PreserveSig] int SetEventHandle(IntPtr eventHandle);
    [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
}

[ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioCaptureClient
{
    [PreserveSig] int GetBuffer(out IntPtr data, out uint numFramesToRead, out uint flags, out ulong devicePosition, out ulong qpcPosition);
    [PreserveSig] int ReleaseBuffer(uint numFramesRead);
    [PreserveSig] int GetNextPacketSize(out uint numFramesInNextPacket);
}

[ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioRenderClient
{
    [PreserveSig] int GetBuffer(uint numFramesRequested, out IntPtr data);
    [PreserveSig] int ReleaseBuffer(uint numFramesWritten, uint flags);
}

internal sealed class EndpointInfo
{
    public uint Index;
    public string Name;
    public string Id;
    public bool IsDefault;
    public int Rate;
    public ushort Channels;
    public ushort Bits;
    public bool IsFloat;
    public ushort ValidBits;
}

internal sealed class Program
{
    private static volatile bool s_stop = false;
    private static volatile bool s_dlnaStop = false;
    private static bool s_trayStreaming = false;
    private static Thread s_streamThread = null;
    private static NotifyIcon s_notifyIcon = null;

    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Console.CancelKeyPress += delegate { s_stop = true; };

        string cmd = args.Length > 0 ? args[0].ToLowerInvariant() : "help";
        try
        {
            switch (cmd)
            {
                case "list": return CmdList();
                case "probe": return CmdProbe();
                case "play": return CmdPlay(args);
                case "dlna": return CmdDlna(args);
                case "--tray": return CmdTray(args);
                case "checkcable": return CmdCheckCable();
                case "listrenderers": return CmdListRenderers();
                default:
                    PrintUsage();
                    return 2;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("错误: " + ex.GetType().Name + ": " + ex.Message);
            COMException ce = ex as COMException;
            if (ce != null) Console.WriteLine("  HRESULT: 0x" + ce.HResult.ToString("X8"));
            Console.WriteLine(ex.StackTrace);
            return 1;
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine("LoopBack.exe list");
        Console.WriteLine("LoopBack.exe probe");
        Console.WriteLine("LoopBack.exe play <序号|名字片段> [秒]");
        Console.WriteLine("LoopBack.exe dlna list");
        Console.WriteLine("LoopBack.exe dlna [<渲染器IP>] [秒]");
        Console.WriteLine("LoopBack.exe --tray [<渲染器>] [--cap 设备]");
    }

    private static void Check(int hr, string what)
    {
        if (hr != 0) throw new Exception(what + " 失败, HRESULT=0x" + hr.ToString("X8"));
    }

    private static IMMDeviceEnumerator GetEnumerator()
    {
        Type t = Type.GetTypeFromCLSID(Native.CLSID_MMDeviceEnumerator);
        return (IMMDeviceEnumerator)Activator.CreateInstance(t);
    }

    private static string GetFriendlyName(IMMDevice dev)
    {
        IPropertyStore store;
        if (dev.OpenPropertyStore(Native.STGM_READ, out store) != 0) return "(unknown)";
        Native.PROPERTYKEY key = new Native.PROPERTYKEY { fmtid = Native.PKEY_Device_FriendlyName_fmtid, pid = 14 };
        Native.PROPVARIANT val;
        if (store.GetValue(ref key, out val) != 0) return "(unknown)";
        string name = "(unknown)";
        if (val.vt == 31 && val.pointerValue != IntPtr.Zero) // VT_LPWSTR
            name = Marshal.PtrToStringUni(val.pointerValue);
        Native.PropVariantClear(ref val);
        return name;
    }

    private static IAudioClient ActivateClient(IMMDevice dev)
    {
        object obj;
        Guid iid = Native.IID_IAudioClient;
        Check(dev.Activate(ref iid, Native.CLSCTX_ALL, IntPtr.Zero, out obj), "激活 IAudioClient");
        return (IAudioClient)obj;
    }

    private static IAudioCaptureClient GetCaptureClient(IAudioClient client)
    {
        object svc;
        Guid iid = Native.IID_IAudioCaptureClient;
        Check(client.GetService(ref iid, out svc), "获取 IAudioCaptureClient");
        return (IAudioCaptureClient)svc;
    }

    private static IAudioRenderClient GetRenderClient(IAudioClient client)
    {
        object svc;
        Guid iid = Native.IID_IAudioRenderClient;
        Check(client.GetService(ref iid, out svc), "获取 IAudioRenderClient");
        return (IAudioRenderClient)svc;
    }

    private static EndpointInfo MakeInfo(IMMDevice dev, uint index, bool isDefault)
    {
        IAudioClient client = ActivateClient(dev);
        IntPtr ptr;
        Check(client.GetMixFormat(out ptr), "GetMixFormat");
        Native.WAVEFORMATEX fx = (Native.WAVEFORMATEX)Marshal.PtrToStructure(ptr, typeof(Native.WAVEFORMATEX));
        bool hasExt = fx.wFormatTag == 0xFFFE && fx.cbSize >= 22;
        Native.WAVEFORMATEXTENSIBLE ext = default(Native.WAVEFORMATEXTENSIBLE);
        if (hasExt)
            ext = (Native.WAVEFORMATEXTENSIBLE)Marshal.PtrToStructure(ptr, typeof(Native.WAVEFORMATEXTENSIBLE));
        Native.CoTaskMemFree(ptr);

        EndpointInfo info = new EndpointInfo();
        info.Index = index;
        info.Name = GetFriendlyName(dev);
        dev.GetId(out info.Id);
        info.IsDefault = isDefault;
        info.Rate = (int)fx.nSamplesPerSec;
        info.Channels = fx.nChannels;
        info.Bits = fx.wBitsPerSample;
        info.ValidBits = hasExt ? ext.wValidBitsPerSample : fx.wBitsPerSample;
        info.IsFloat = fx.wFormatTag == 3 ||
                       (hasExt && ext.SubFormat == Native.KSDATAFORMAT_SUBTYPE_IEEE_FLOAT);
        return info;
    }

    private static int CmdList()
    {
        IMMDeviceEnumerator en = GetEnumerator();
        IMMDevice def;
        string defId = null;
        if (en.GetDefaultAudioEndpoint(Native.eRender, Native.eConsole, out def) == 0)
        {
            def.GetId(out defId);
        }

        IMMDeviceCollection coll;
        Check(en.EnumAudioEndpoints(Native.eRender, Native.DEVICE_STATE_ACTIVE, out coll), "EnumAudioEndpoints");
        uint count;
        Check(coll.GetCount(out count), "GetCount");
        Console.WriteLine("回放设备（* = 系统默认）:");
        for (uint i = 0; i < count; i++)
        {
            IMMDevice dev;
            if (coll.Item(i, out dev) != 0) continue;
            string id;
            dev.GetId(out id);
            bool isDef = (id == defId);
            EndpointInfo info = MakeInfo(dev, i, isDef);
            Console.WriteLine("  {0}{1}. {2}", isDef ? "*" : " ", i, info.Name);
            Console.WriteLine("         混音格式: {0} Hz / {1} ch / {2} bit {3}",
                info.Rate, info.Channels, info.Bits, info.IsFloat ? "float" : "int");
        }
        return 0;
    }

    private static int CmdProbe()
    {
        IMMDeviceEnumerator en = GetEnumerator();
        IMMDevice dev;
        Check(en.GetDefaultAudioEndpoint(Native.eRender, Native.eConsole, out dev), "GetDefaultAudioEndpoint");
        IAudioClient client = ActivateClient(dev);
        IntPtr ptr;
        Check(client.GetMixFormat(out ptr), "GetMixFormat");
        Native.WAVEFORMATEX fx = (Native.WAVEFORMATEX)Marshal.PtrToStructure(ptr, typeof(Native.WAVEFORMATEX));
        Native.WAVEFORMATEXTENSIBLE ext = default(Native.WAVEFORMATEXTENSIBLE);
        bool hasExt = fx.wFormatTag == 0xFFFE && fx.cbSize >= 22;
        if (hasExt)
            ext = (Native.WAVEFORMATEXTENSIBLE)Marshal.PtrToStructure(ptr, typeof(Native.WAVEFORMATEXTENSIBLE));
        Native.CoTaskMemFree(ptr);
        Console.WriteLine("默认设备环回捕获格式:");
        Console.WriteLine("  采样率 : {0} Hz", fx.nSamplesPerSec);
        Console.WriteLine("  声道数 : {0}", fx.nChannels);
        Console.WriteLine("  位深   : {0} bit", fx.wBitsPerSample);
        Console.WriteLine("  格式   : {0}", DescribeTag(fx.wFormatTag));
        if (hasExt)
        {
            Console.WriteLine("  子格式 : {0}", ext.SubFormat == Native.KSDATAFORMAT_SUBTYPE_IEEE_FLOAT ? "IEEE Float" : "PCM");
            Console.WriteLine("  有效位 : {0}", ext.wValidBitsPerSample);
        }
        return 0;
    }

    private static int CmdCheckCable()
    {
        IMMDeviceEnumerator en = GetEnumerator();
        IMMDeviceCollection coll;
        Check(en.EnumAudioEndpoints(Native.eRender, Native.DEVICE_STATE_ACTIVE, out coll), "EnumAudioEndpoints");
        uint count;
        Check(coll.GetCount(out count), "GetCount");
        for (uint i = 0; i < count; i++)
        {
            IMMDevice dev;
            if (coll.Item(i, out dev) != 0) continue;
            string name = GetFriendlyName(dev);
            if (name.IndexOf("CABLE", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("VB-Audio", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                Console.WriteLine(name);
                return 0;
            }
        }
        return 1;
    }

    private static int CmdListRenderers()
    {
        var rs = DiscoverRenderers();
        foreach (var r in rs)
        {
            Console.WriteLine(r.Ip + "\t" + r.Name);
        }
        return 0;
    }

    private static string DescribeTag(ushort tag)
    {
        switch (tag)
        {
            case 1: return "PCM";
            case 3: return "IEEE Float";
            case 0xFFFE: return "Extensible";
            default: return "0x" + tag.ToString("X4");
        }
    }

    private static int CmdPlay(string[] args)
    {
        if (args.Length < 2)
        {
            Console.WriteLine("请指定目标设备：LoopBack.exe play <序号|名字片段> [秒]");
            Console.WriteLine("先用 LoopBack.exe list 查看设备列表。");
            return 2;
        }
        string sel = args[1];
        int maxSeconds = 0;
        if (args.Length >= 3) int.TryParse(args[2], out maxSeconds);
        long startTick = Environment.TickCount;

        IMMDeviceEnumerator en = GetEnumerator();

        IMMDevice captureDev;
        Check(en.GetDefaultAudioEndpoint(Native.eRender, Native.eConsole, out captureDev), "GetDefaultAudioEndpoint");

        // 1) 捕获客户端（默认设备环回）
        IAudioClient capClient = ActivateClient(captureDev);
        IntPtr mixPtr;
        Check(capClient.GetMixFormat(out mixPtr), "GetMixFormat");
        Native.WAVEFORMATEXTENSIBLE capFmt = (Native.WAVEFORMATEXTENSIBLE)Marshal.PtrToStructure(mixPtr, typeof(Native.WAVEFORMATEXTENSIBLE));
        Native.CoTaskMemFree(mixPtr);
        bool capFloat = capFmt.Format.wFormatTag == 3 ||
                        (capFmt.Format.wFormatTag == 0xFFFE && capFmt.SubFormat == Native.KSDATAFORMAT_SUBTYPE_IEEE_FLOAT);

        Guid session = Guid.Empty;
        Check(capClient.Initialize(Native.AUDCLNT_SHAREMODE_SHARED, Native.AUDCLNT_STREAMFLAGS_LOOPBACK,
            10000000L, 0, ref capFmt.Format, ref session), "捕获 Initialize");
        uint capBufFrames;
        Check(capClient.GetBufferSize(out capBufFrames), "捕获 GetBufferSize");
        IAudioCaptureClient capture = GetCaptureClient(capClient);

        Console.WriteLine("捕获(默认设备): {0} Hz / {1} ch / {2} bit {3}, 缓冲 {4} 帧",
            capFmt.Format.nSamplesPerSec, capFmt.Format.nChannels, capFmt.Format.wBitsPerSample,
            capFloat ? "float" : "int", capBufFrames);

        // 2) 目标设备
        IMMDevice targetDev = FindTarget(en, sel);
        string targetName = GetFriendlyName(targetDev);

        IAudioClient renClient = ActivateClient(targetDev);

        // 3) 尝试独占（采样率/声道与捕获一致，位深依次尝试 float32 -> int32 -> int24 -> int16）
        Native.WAVEFORMATEXTENSIBLE renFmt = new Native.WAVEFORMATEXTENSIBLE();
        int targetBits = 0;
        bool targetFloat = false;
        bool exclusive = false;

        foreach (int bits in capFloat ? new int[] { 32, 24, 16 } : new int[] { 24, 16, 32 })
        {
            bool isFloat = (bits == 32) && capFloat;
            Native.WAVEFORMATEXTENSIBLE tryFmt = MakeExtensible(capFmt.Format.nSamplesPerSec, (ushort)bits,
                capFmt.Format.nChannels, (ushort)bits, capFmt.dwChannelMask, isFloat);
            IntPtr closest;
            int r = renClient.IsFormatSupported(Native.AUDCLNT_SHAREMODE_EXCLUSIVE, ref tryFmt.Format, out closest);
            if (closest != IntPtr.Zero) Native.CoTaskMemFree(closest);
            if (r == Native.S_OK)
            {
                Guid s2 = Guid.Empty;
                int ir = renClient.Initialize(Native.AUDCLNT_SHAREMODE_EXCLUSIVE, 0, 0, 0, ref tryFmt.Format, ref s2);
                if (ir == 0)
                {
                    exclusive = true;
                    renFmt = tryFmt;
                    targetBits = bits;
                    targetFloat = isFloat;
                    break;
                }
            }
        }

        if (!exclusive)
        {
            Console.WriteLine("  独占模式不可用，退回共享模式（注意：共享会再经过一次系统混音）。");
            IntPtr mixPtr2;
            Check(renClient.GetMixFormat(out mixPtr2), "GetMixFormat");
            Native.WAVEFORMATEXTENSIBLE mix2 = (Native.WAVEFORMATEXTENSIBLE)Marshal.PtrToStructure(mixPtr2, typeof(Native.WAVEFORMATEXTENSIBLE));
            Native.CoTaskMemFree(mixPtr2);
            Guid s3 = Guid.Empty;
            Check(renClient.Initialize(Native.AUDCLNT_SHAREMODE_SHARED, 0, 10000000L, 0, ref mix2.Format, ref s3), "共享 Initialize");
            renFmt = mix2;
            targetBits = mix2.Format.wBitsPerSample;
            targetFloat = mix2.Format.wFormatTag == 3 ||
                          (mix2.Format.wFormatTag == 0xFFFE && mix2.SubFormat == Native.KSDATAFORMAT_SUBTYPE_IEEE_FLOAT);
        }

        uint renBufFrames;
        Check(renClient.GetBufferSize(out renBufFrames), "输出 GetBufferSize");
        IAudioRenderClient render = GetRenderClient(renClient);

        Console.WriteLine("输出(目标): {0}  ({1}模式, {2} Hz / {3} ch / {4} bit {5}, 缓冲 {6} 帧)",
            targetName,
            exclusive ? "独占" : "共享",
            renFmt.Format.nSamplesPerSec, renFmt.Format.nChannels, targetBits,
            targetFloat ? "float" : "int", renBufFrames);

        int bytesPerSample = targetBits / 8;
        int frameBytes = renFmt.Format.nChannels * bytesPerSample;

        // 4) 启动
        Check(capClient.Start(), "捕获 Start");
        Check(renClient.Start(), "输出 Start");
        Console.WriteLine("已开始。保持网易云播放，按 Ctrl+C 停止。");

        long capFrames = 0, renFrames = 0;
        long lastPrint = Environment.TickCount;
        float[] src = null;
        byte[] dst = null;

        while (!s_stop)
        {
            if (maxSeconds > 0 && Environment.TickCount - startTick >= maxSeconds * 1000L)
            {
                Console.WriteLine("已到设定时长，自动停止。");
                break;
            }
            uint pkt;
            if (capture.GetNextPacketSize(out pkt) != 0 || pkt == 0)
            {
                Thread.Sleep(1);
                if (Environment.TickCount - lastPrint > 2000)
                {
                    Console.WriteLine("  已捕获 {0} 帧 / 已输出 {1} 帧", capFrames, renFrames);
                    lastPrint = Environment.TickCount;
                }
                continue;
            }

            IntPtr data;
            uint frames, flags;
            ulong devPos, qpc;
            if (capture.GetBuffer(out data, out frames, out flags, out devPos, out qpc) != 0)
                continue;

            int sampleCount = (int)(frames * capFmt.Format.nChannels);
            if (src == null || src.Length < sampleCount) src = new float[sampleCount];
            int outBytes = (int)(frames * frameBytes);
            if (dst == null || dst.Length < outBytes) dst = new byte[outBytes];

            if ((flags & Native.AUDCLNT_BUFFERFLAGS_SILENT) != 0)
            {
                Array.Clear(src, 0, sampleCount);
            }
            else
            {
                if (capFloat)
                {
                    Marshal.Copy(data, src, 0, sampleCount);
                }
                else if (capFmt.Format.wBitsPerSample == 16)
                {
                    short[] tmp16 = new short[sampleCount];
                    Marshal.Copy(data, tmp16, 0, sampleCount);
                    for (int i = 0; i < sampleCount; i++) src[i] = tmp16[i] / 32768f;
                }
                else if (capFmt.Format.wBitsPerSample == 24)
                {
                    Convert24ToFloat(data, src, sampleCount);
                }
                else
                {
                    int[] tmp32 = new int[sampleCount];
                    Marshal.Copy(data, tmp32, 0, sampleCount);
                    for (int i = 0; i < sampleCount; i++) src[i] = tmp32[i] / 2147483648f;
                }
            }
            capture.ReleaseBuffer(frames);
            capFrames += frames;

            if (targetFloat) ConvertFloatToFloat(src, dst, sampleCount);
            else if (targetBits == 16) ConvertFloatTo16(src, dst, sampleCount);
            else if (targetBits == 24) ConvertFloatTo24(src, dst, sampleCount);
            else ConvertFloatTo32(src, dst, sampleCount);

            int written = 0;
            while (written < outBytes)
            {
                uint padding;
                renClient.GetCurrentPadding(out padding);
                uint avail = renBufFrames > padding ? renBufFrames - padding : 0;
                if (avail == 0)
                {
                    Thread.Sleep(1);
                    continue;
                }
                int bytesAvail = (int)(avail * frameBytes);
                int chunk = Math.Min(bytesAvail, outBytes - written);
                int chunkFrames = chunk / frameBytes;
                IntPtr rdata;
                render.GetBuffer((uint)chunkFrames, out rdata);
                Marshal.Copy(dst, written, rdata, chunk);
                render.ReleaseBuffer((uint)chunkFrames, 0);
                written += chunk;
                renFrames += chunkFrames;
            }

            if (Environment.TickCount - lastPrint > 2000)
            {
                Console.WriteLine("  已捕获 {0} 帧 / 已输出 {1} 帧", capFrames, renFrames);
                lastPrint = Environment.TickCount;
            }
        }

        Console.WriteLine("停止中...");
        capClient.Stop();
        renClient.Stop();
        return 0;
    }

    private static IMMDevice FindTarget(IMMDeviceEnumerator en, string sel)
    {
        IMMDeviceCollection coll;
        Check(en.EnumAudioEndpoints(Native.eRender, Native.DEVICE_STATE_ACTIVE, out coll), "EnumAudioEndpoints");
        uint count;
        Check(coll.GetCount(out count), "GetCount");
        uint idx;
        if (uint.TryParse(sel, out idx))
        {
            IMMDevice dev;
            if (coll.Item(idx, out dev) == 0) return dev;
            throw new Exception("序号 " + idx + " 不存在");
        }
        for (uint i = 0; i < count; i++)
        {
            IMMDevice dev;
            coll.Item(i, out dev);
            string name = GetFriendlyName(dev);
            if (name.IndexOf(sel, StringComparison.OrdinalIgnoreCase) >= 0) return dev;
        }
        throw new Exception("找不到名字包含 \"" + sel + "\" 的设备，先用 list 查看");
    }

    private static Native.WAVEFORMATEXTENSIBLE MakeExtensible(uint rate, ushort bits, ushort channels, ushort validBits, uint channelMask, bool isFloat)
    {
        Native.WAVEFORMATEXTENSIBLE ext = new Native.WAVEFORMATEXTENSIBLE();
        ext.Format = new Native.WAVEFORMATEX();
        ext.Format.wFormatTag = 0xFFFE;
        ext.Format.nChannels = channels;
        ext.Format.nSamplesPerSec = rate;
        ext.Format.wBitsPerSample = bits;
        ext.Format.nBlockAlign = (ushort)(channels * bits / 8);
        ext.Format.nAvgBytesPerSec = rate * ext.Format.nBlockAlign;
        ext.Format.cbSize = 22;
        ext.wValidBitsPerSample = validBits;
        ext.dwChannelMask = channelMask;
        ext.SubFormat = isFloat ? Native.KSDATAFORMAT_SUBTYPE_IEEE_FLOAT : Native.KSDATAFORMAT_SUBTYPE_PCM;
        return ext;
    }

    private static void ConvertFloatToFloat(float[] src, byte[] dst, int count)
    {
        Buffer.BlockCopy(src, 0, dst, 0, count * 4);
    }

    private static void ConvertFloatTo16(float[] src, byte[] dst, int count)
    {
        int o = 0;
        for (int i = 0; i < count; i++)
        {
            float v = src[i];
            if (v > 1f) v = 1f; else if (v < -1f) v = -1f;
            short s = (short)Math.Round(v * 32767f);
            dst[o++] = (byte)(s & 0xFF);
            dst[o++] = (byte)((s >> 8) & 0xFF);
        }
    }

    private static void ConvertFloatTo24(float[] src, byte[] dst, int count)
    {
        int o = 0;
        for (int i = 0; i < count; i++)
        {
            float v = src[i];
            if (v > 1f) v = 1f; else if (v < -1f) v = -1f;
            int s = (int)Math.Round(v * 8388607f);
            dst[o++] = (byte)(s & 0xFF);
            dst[o++] = (byte)((s >> 8) & 0xFF);
            dst[o++] = (byte)((s >> 16) & 0xFF);
        }
    }

    private static void ConvertFloatTo32(float[] src, byte[] dst, int count)
    {
        int o = 0;
        for (int i = 0; i < count; i++)
        {
            float v = src[i];
            if (v > 1f) v = 1f; else if (v < -1f) v = -1f;
            int s = (int)Math.Round(v * 2147483647f);
            dst[o++] = (byte)(s & 0xFF);
            dst[o++] = (byte)((s >> 8) & 0xFF);
            dst[o++] = (byte)((s >> 16) & 0xFF);
            dst[o++] = (byte)((s >> 24) & 0xFF);
        }
    }

    private static void Convert24ToFloat(IntPtr data, float[] dst, int count)
    {
        byte[] b = new byte[count * 3];
        Marshal.Copy(data, b, 0, b.Length);
        int o = 0;
        for (int i = 0; i < count; i++)
        {
            int s = b[o] | (b[o + 1] << 8) | (b[o + 2] << 16);
            if ((s & 0x800000) != 0) s |= unchecked((int)0xFF000000);
            dst[i] = s / 8388608f;
            o += 3;
        }
    }

    // ================= DLNA / UPnP 推流 =================

    private sealed class RendererInfo
    {
        public string Name;
        public string Ip;
        public string Location;
        public string ControlUrl;
        public string ServiceType;
    }

    private static string GetLocalIp()
    {
        foreach (System.Net.IPAddress a in Dns.GetHostAddresses(Dns.GetHostName()))
            if (a.AddressFamily == AddressFamily.InterNetwork) return a.ToString();
        return "127.0.0.1";
    }

    private static string GetLocalIpFor(string targetIp)
    {
        string[] ta = targetIp.Split('.');
        foreach (System.Net.IPAddress a in Dns.GetHostAddresses(Dns.GetHostName()))
        {
            if (a.AddressFamily != AddressFamily.InterNetwork) continue;
            string[] la = a.ToString().Split('.');
            if (ta.Length == 4 && la.Length == 4 &&
                ta[0] == la[0] && ta[1] == la[1] && ta[2] == la[2])
                return a.ToString();
        }
        return GetLocalIp();
    }

    private static string GetHeader(string http, string name)
    {
        foreach (string line in http.Split(new[] { "\r\n" }, StringSplitOptions.None))
        {
            int idx = line.IndexOf(':');
            if (idx <= 0) continue;
            if (line.Substring(0, idx).Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
                return line.Substring(idx + 1).Trim();
        }
        return null;
    }

    private static RendererInfo ParseDescription(string location)
    {
        try
        {
            string xml;
            using (var wc = new WebClient()) { wc.Proxy = null; xml = wc.DownloadString(location); }
            XmlDocument doc = new XmlDocument();
            doc.LoadXml(xml);
            XmlNamespaceManager ns = new XmlNamespaceManager(doc.NameTable);
            ns.AddNamespace("d", "urn:schemas-upnp-org:device-1-0");

            XmlNode fn = doc.SelectSingleNode("//d:friendlyName", ns);
            string friendly = fn != null ? fn.InnerText : "(unknown)";

            Uri baseUri = new Uri(location);
            string avControl = null, avType = null;
            XmlNodeList services = doc.SelectNodes("//d:service", ns);
            foreach (XmlNode svc in services)
            {
                XmlNode st = svc.SelectSingleNode("d:serviceType", ns);
                if (st == null) continue;
                if (st.InnerText.IndexOf("AVTransport", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    avType = st.InnerText.Trim();
                    XmlNode ctrl = svc.SelectSingleNode("d:controlURL", ns);
                    if (ctrl != null) avControl = new Uri(baseUri, ctrl.InnerText.Trim()).AbsoluteUri;
                    break;
                }
            }
            return new RendererInfo { Name = friendly, Ip = baseUri.Host, Location = location, ControlUrl = avControl, ServiceType = avType };
        }
        catch { return null; }
    }

    private static List<RendererInfo> DiscoverRenderers()
    {
        var list = new List<RendererInfo>();
        UdpClient udp = null;
        try
        {
            udp = new UdpClient();
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
            udp.JoinMulticastGroup(IPAddress.Parse("239.255.255.250"));
            string req =
                "M-SEARCH * HTTP/1.1\r\n" +
                "HOST: 239.255.255.250:1900\r\n" +
                "MAN: \"ssdp:discover\"\r\n" +
                "MX: 3\r\n" +
                "ST: urn:schemas-upnp-org:device:MediaRenderer:1\r\n\r\n";
            byte[] d = Encoding.ASCII.GetBytes(req);
            udp.Send(d, d.Length, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900));

            DateTime deadline = DateTime.UtcNow.AddSeconds(3);
            var seen = new HashSet<string>();
            while (DateTime.UtcNow < deadline)
            {
                if (udp.Client.Available > 0)
                {
                    IPEndPoint remote = null;
                    byte[] buf = udp.Receive(ref remote);
                    string resp = Encoding.ASCII.GetString(buf);
                    string loc = GetHeader(resp, "LOCATION");
                    if (!string.IsNullOrEmpty(loc) && !seen.Contains(loc))
                    {
                        seen.Add(loc);
                        RendererInfo r = ParseDescription(loc);
                        if (r != null) list.Add(r);
                    }
                }
                else Thread.Sleep(50);
            }
        }
        catch { }
        finally { if (udp != null) { try { udp.Close(); } catch { } } }
        return list;
    }

    private static int SoapCall(string controlUrl, string serviceType, string action, string bodyArgs)
    {
        string soap =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\">" +
            "<s:Body><u:" + action + " xmlns:u=\"" + serviceType + "\">" + bodyArgs + "</u:" + action + "></s:Body></s:Envelope>";
        byte[] body = Encoding.UTF8.GetBytes(soap);
        HttpWebRequest req = (HttpWebRequest)WebRequest.Create(controlUrl);
        req.Method = "POST";
        req.Proxy = null;
        req.ContentType = "text/xml; charset=\"utf-8\"";
        req.Headers["SOAPACTION"] = "\"" + serviceType + "#" + action + "\"";
        req.Timeout = 5000;
        req.ContentLength = body.Length;
        using (Stream s = req.GetRequestStream()) s.Write(body, 0, body.Length);
        using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse()) { return (int)resp.StatusCode; }
    }

    private static string SoapCallBody(string controlUrl, string serviceType, string action, string bodyArgs)
    {
        string soap =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\">" +
            "<s:Body><u:" + action + " xmlns:u=\"" + serviceType + "\">" + bodyArgs + "</u:" + action + "></s:Body></s:Envelope>";
        byte[] body = Encoding.UTF8.GetBytes(soap);
        HttpWebRequest req = (HttpWebRequest)WebRequest.Create(controlUrl);
        req.Method = "POST";
        req.Proxy = null;
        req.ContentType = "text/xml; charset=\"utf-8\"";
        req.Headers["SOAPACTION"] = "\"" + serviceType + "#" + action + "\"";
        req.Timeout = 5000;
        req.ContentLength = body.Length;
        using (Stream s = req.GetRequestStream()) s.Write(body, 0, body.Length);
        using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
        using (Stream rs = resp.GetResponseStream())
        using (var sr = new StreamReader(rs, Encoding.UTF8))
        {
            return sr.ReadToEnd();
        }
    }

    private static string ExtractTag(string xml, string tag)
    {
        if (string.IsNullOrEmpty(xml)) return "";
        var m = System.Text.RegularExpressions.Regex.Match(xml,
            "<(?:[A-Za-z0-9_]+:)?" + tag + "[^>]*>(.*?)</(?:[A-Za-z0-9_]+:)?" + tag + ">",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        return m.Success ? m.Groups[1].Value.Trim() : "";
    }

    private static string EscapeXml(string s)
    {
        if (s == null) return "";
        return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
    }

    private static string BuildDidl(string title, string url)
    {
        return "<DIDL-Lite xmlns=\"urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:upnp=\"urn:schemas-upnp-org:metadata-1-0/upnp/\">" +
            "<item id=\"0\" parentID=\"0\" restricted=\"1\"><dc:title>" + EscapeXml(title) + "</dc:title>" +
            "<upnp:class>object.item.audioItem</upnp:class>" +
            "<res protocolInfo=\"http-get:*:audio/wav:*\">" + EscapeXml(url) + "</res></item></DIDL-Lite>";
    }

    private static byte[] BuildWavHeader(int rate, ushort channels, int bits, long dataBytes)
    {
        uint dataSize = (uint)Math.Min(dataBytes, 0xFFFFFF00L);
        uint byteRate = (uint)(rate * channels * (bits / 8));
        ushort blockAlign = (ushort)(channels * (bits / 8));
        byte[] h = new byte[44];
        WriteAscii(h, 0, "RIFF");
        WriteUInt32(h, 4, 36u + dataSize);
        WriteAscii(h, 8, "WAVE");
        WriteAscii(h, 12, "fmt ");
        WriteUInt32(h, 16, 16u);
        WriteUInt16(h, 20, 1);
        WriteUInt16(h, 22, channels);
        WriteUInt32(h, 24, (uint)rate);
        WriteUInt32(h, 28, byteRate);
        WriteUInt16(h, 32, blockAlign);
        WriteUInt16(h, 34, (ushort)bits);
        WriteAscii(h, 36, "data");
        WriteUInt32(h, 40, dataSize);
        return h;
    }

    private static void WriteAscii(byte[] b, int off, string s)
    {
        for (int i = 0; i < s.Length; i++) b[off + i] = (byte)s[i];
    }

    private static void WriteUInt16(byte[] b, int off, ushort v)
    {
        b[off] = (byte)(v & 0xFF); b[off + 1] = (byte)((v >> 8) & 0xFF);
    }

    private static void WriteUInt32(byte[] b, int off, uint v)
    {
        b[off] = (byte)(v & 0xFF); b[off + 1] = (byte)((v >> 8) & 0xFF);
        b[off + 2] = (byte)((v >> 16) & 0xFF); b[off + 3] = (byte)((v >> 24) & 0xFF);
    }

    private static void ServeStream(TcpClient client, BlockingCollection<byte[]> queue, int rate, ushort channels, int bits, long declaredDataBytes)
    {
        try
        {
            using (client)
            using (NetworkStream ns = client.GetStream())
            {
                long contentLength = 44L + declaredDataBytes;
                string respHeader =
                    "HTTP/1.1 200 OK\r\nContent-Type: audio/wav\r\nContent-Length: " + contentLength +
                    "\r\nConnection: close\r\nServer: LoopBack/1.0\r\n\r\n";
                byte[] hb = Encoding.ASCII.GetBytes(respHeader);
                ns.Write(hb, 0, hb.Length);
                byte[] wav = BuildWavHeader(rate, channels, bits, declaredDataBytes);
                ns.Write(wav, 0, wav.Length);

                long sent = 0;
                Console.WriteLine("  [渲染器已连接] " + (client.Client.RemoteEndPoint ?? (object)"").ToString());
                using (var en = queue.GetConsumingEnumerable().GetEnumerator())
                {
                    while (en.MoveNext())
                    {
                        byte[] chunk = en.Current;
                        ns.Write(chunk, 0, chunk.Length);
                        ns.Flush();
                        sent += chunk.Length;
                        if (sent >= declaredDataBytes) break;
                        if (s_dlnaStop) break;
                    }
                }
                Console.WriteLine("  [推流结束] 已发送 " + sent + " 字节");
            }
        }
        catch { }
    }

    private static int CmdDlna(string[] args)
    {
        // dlna list
        if (args.Length >= 2 && args[1].ToLowerInvariant() == "list")
        {
            var rs = DiscoverRenderers();
            if (rs.Count == 0)
            {
                Console.WriteLine("未发现任何 DLNA/UPnP 渲染器。");
                Console.WriteLine("请确认 VeroX 的 UPnP/DLNA 服务已开启并绑定到 USB DAC。");
                return 1;
            }
            foreach (var r in rs)
                Console.WriteLine("  {0}   ip={1}   av={2}", r.Name, r.Ip, r.ControlUrl ?? "(无 AVTransport)");
            return 0;
        }

        string ip = null, capArg = null;
        int bits = 24;
        int maxSeconds = 0;
        for (int i = 1; i < args.Length; i++)
        {
            string a = args[i];
            if (a == "--cap" && i + 1 < args.Length) capArg = args[++i];
            else if (a == "--bits" && i + 1 < args.Length) int.TryParse(args[++i], out bits);
            else if (a == "--seconds" && i + 1 < args.Length) int.TryParse(args[++i], out maxSeconds);
            else if (!a.StartsWith("--") && ip == null) ip = a;
        }
        if (bits != 16 && bits != 24) bits = 24;

        RendererInfo renderer = null;
        var all = DiscoverRenderers();
        if (!string.IsNullOrEmpty(ip) && !ip.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var r in all)
            {
                if (r.Ip == ip || r.Name.IndexOf(ip, StringComparison.OrdinalIgnoreCase) >= 0)
                { renderer = r; break; }
            }
            if (renderer == null)
            {
                Console.WriteLine("未找到 IP 为 " + ip + " 的渲染器。可用列表:");
                foreach (var r in all) Console.WriteLine("  {0}  ip={1}", r.Name, r.Ip);
                return 1;
            }
        }
        else
        {
            if (all.Count == 0)
            {
                Console.WriteLine("未发现任何 DLNA/UPnP 渲染器。");
                Console.WriteLine("请确认 VeroX 的 UPnP/DLNA 服务已开启并绑定到 USB DAC。");
                return 1;
            }
            renderer = all[0];
        }

        Console.WriteLine("目标渲染器: {0} ({1})", renderer.Name, renderer.Ip);
        if (renderer.ControlUrl == null)
        {
            Console.WriteLine("该设备没有标准 AVTransport 服务（可能是纯 OpenHome 设备），当前版本暂不支持。");
            return 1;
        }

        // 捕获（默认设备环回；--cap 指定则捕获该设备）
        IMMDeviceEnumerator en = GetEnumerator();
        IMMDevice captureDev;
        if (!string.IsNullOrEmpty(capArg))
        {
            captureDev = FindTarget(en, capArg);
            Console.WriteLine("捕获设备: " + GetFriendlyName(captureDev));
        }
        else
        {
            Check(en.GetDefaultAudioEndpoint(Native.eRender, Native.eConsole, out captureDev), "GetDefaultAudioEndpoint");
        }
        IAudioClient capClient = ActivateClient(captureDev);
        IntPtr mixPtr;
        Check(capClient.GetMixFormat(out mixPtr), "GetMixFormat");
        Native.WAVEFORMATEXTENSIBLE capFmt = (Native.WAVEFORMATEXTENSIBLE)Marshal.PtrToStructure(mixPtr, typeof(Native.WAVEFORMATEXTENSIBLE));
        Native.CoTaskMemFree(mixPtr);
        bool capFloat = capFmt.Format.wFormatTag == 3 ||
                        (capFmt.Format.wFormatTag == 0xFFFE && capFmt.SubFormat == Native.KSDATAFORMAT_SUBTYPE_IEEE_FLOAT);
        Guid session = Guid.Empty;
        Check(capClient.Initialize(Native.AUDCLNT_SHAREMODE_SHARED, Native.AUDCLNT_STREAMFLAGS_LOOPBACK,
            10000000L, 0, ref capFmt.Format, ref session), "捕获 Initialize");
        IAudioCaptureClient capture = GetCaptureClient(capClient);

        int rate = (int)capFmt.Format.nSamplesPerSec;
        ushort channels = capFmt.Format.nChannels;
        int outBits = bits;                // 输出位深（默认 24）
        int bytesPerSample = outBits / 8;
        int frameBytes = channels * bytesPerSample;
        long declaredSeconds = 3600;       // WAV 声明时长（1 小时），够连续播
        long declaredDataBytes = (long)rate * frameBytes * declaredSeconds;

        int port = 8200;
        TcpListener listener = null;
        for (int p = 8200; p < 8210; p++)
        {
            try { listener = new TcpListener(IPAddress.Any, p); listener.Start(); port = p; break; }
            catch { }
        }
        if (listener == null) { Console.WriteLine("无法绑定本地端口。"); return 1; }

        var queue = new BlockingCollection<byte[]>(512);
        s_dlnaStop = false;
        s_stop = false;

        // 捕获线程
        Thread captureThread = new Thread(() =>
        {
            float[] src = null;
            while (!s_dlnaStop)
            {
                uint pkt;
                if (capture.GetNextPacketSize(out pkt) != 0 || pkt == 0) { Thread.Sleep(1); continue; }
                IntPtr data; uint frames, flags; ulong dp, qp;
                if (capture.GetBuffer(out data, out frames, out flags, out dp, out qp) != 0) continue;
                int sampleCount = (int)(frames * channels);
                if (src == null || src.Length < sampleCount) src = new float[sampleCount];
                if ((flags & Native.AUDCLNT_BUFFERFLAGS_SILENT) != 0) Array.Clear(src, 0, sampleCount);
                else if (capFloat) Marshal.Copy(data, src, 0, sampleCount);
                else if (capFmt.Format.wBitsPerSample == 16)
                {
                    short[] t = new short[sampleCount];
                    Marshal.Copy(data, t, 0, sampleCount);
                    for (int i = 0; i < sampleCount; i++) src[i] = t[i] / 32768f;
                }
                else if (capFmt.Format.wBitsPerSample == 24) Convert24ToFloat(data, src, sampleCount);
                else
                {
                    int[] t = new int[sampleCount];
                    Marshal.Copy(data, t, 0, sampleCount);
                    for (int i = 0; i < sampleCount; i++) src[i] = t[i] / 2147483648f;
                }
                capture.ReleaseBuffer(frames);

                byte[] chunk = new byte[sampleCount * bytesPerSample];
                if (outBits == 16) ConvertFloatTo16(src, chunk, sampleCount);
                else if (outBits == 24) ConvertFloatTo24(src, chunk, sampleCount);
                else ConvertFloatTo32(src, chunk, sampleCount);
                while (!s_dlnaStop && !queue.TryAdd(chunk, 1000)) { }
            }
            queue.CompleteAdding();
        });
        captureThread.IsBackground = true;

        // HTTP 推流服务线程
        Thread serverThread = new Thread(() =>
        {
            while (!s_dlnaStop)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); }
                catch { break; }
                ServeStream(client, queue, rate, channels, outBits, declaredDataBytes);
            }
        });
        serverThread.IsBackground = true;

        Check(capClient.Start(), "捕获 Start");
        captureThread.Start();
        serverThread.Start();

        string myIp = GetLocalIpFor(renderer.Ip);
        string streamUrl = "http://" + myIp + ":" + port + "/stream.wav";
        Console.WriteLine("推流地址: " + streamUrl);
        Console.WriteLine("格式: {0} Hz / {1} ch / {2} bit PCM WAV（声明时长 {3} 秒）", rate, channels, outBits, declaredSeconds);

        // 控制渲染器
        try
        {
            int rc = SoapCall(renderer.ControlUrl, renderer.ServiceType, "SetAVTransportURI",
                "<InstanceID>0</InstanceID><CurrentURI>" + EscapeXml(streamUrl) +
                "</CurrentURI><CurrentURIMetaData>" + EscapeXml(BuildDidl("网易云推流", streamUrl)) + "</CurrentURIMetaData>");
            Console.WriteLine("SetAVTransportURI -> HTTP " + rc);
            rc = SoapCall(renderer.ControlUrl, renderer.ServiceType, "Play",
                "<InstanceID>0</InstanceID><Speed>1</Speed>");
            Console.WriteLine("Play -> HTTP " + rc);
        }
        catch (Exception ex)
        {
            Console.WriteLine("控制渲染器失败: " + ex.Message);
            s_dlnaStop = true;
            return 1;
        }

        // 断线自动重连：每 10 秒检查渲染器状态，非播放则重新 Play；控制失败则重新发现
        string reconnectStreamUrl = streamUrl;
        string origName = renderer.Name;
        string origIp = renderer.Ip;
        Thread watchdog = new Thread(() =>
        {
            RendererInfo wr = renderer;
            while (!s_dlnaStop)
            {
                Thread.Sleep(10000);
                if (s_dlnaStop) break;
                try
                {
                    string body = SoapCallBody(wr.ControlUrl, wr.ServiceType, "GetTransportInfo", "<InstanceID>0</InstanceID>");
                    string state = ExtractTag(body, "CurrentTransportState");
                    if (state != "PLAYING" && state != "TRANSITIONING")
                    {
                        Console.WriteLine("  [重连] 渲染器状态=" + state + "，重新 SetAVTransportURI + Play");
                        SoapCall(wr.ControlUrl, wr.ServiceType, "SetAVTransportURI",
                            "<InstanceID>0</InstanceID><CurrentURI>" + EscapeXml(reconnectStreamUrl) +
                            "</CurrentURI><CurrentURIMetaData>" + EscapeXml(BuildDidl("网易云推流", reconnectStreamUrl)) + "</CurrentURIMetaData>");
                        SoapCall(wr.ControlUrl, wr.ServiceType, "Play", "<InstanceID>0</InstanceID><Speed>1</Speed>");
                    }
                }
                catch
                {
                    Console.WriteLine("  [重连] 渲染器不可达，重新发现...");
                    var rs = DiscoverRenderers();
                    RendererInfo nr = null;
                    foreach (var r in rs)
                        if (r.Name.IndexOf(origName, StringComparison.OrdinalIgnoreCase) >= 0 || r.Ip == origIp)
                        { nr = r; break; }
                    if (nr != null && nr.ControlUrl != null)
                    {
                        wr = nr;
                        Console.WriteLine("  [重连] 找到渲染器 " + nr.Name + " (" + nr.Ip + ")，重新连接");
                        try
                        {
                            SoapCall(wr.ControlUrl, wr.ServiceType, "SetAVTransportURI",
                                "<InstanceID>0</InstanceID><CurrentURI>" + EscapeXml(reconnectStreamUrl) +
                                "</CurrentURI><CurrentURIMetaData>" + EscapeXml(BuildDidl("网易云推流", reconnectStreamUrl)) + "</CurrentURIMetaData>");
                            SoapCall(wr.ControlUrl, wr.ServiceType, "Play", "<InstanceID>0</InstanceID><Speed>1</Speed>");
                        }
                        catch { }
                    }
                }
            }
        });
        watchdog.IsBackground = true;
        watchdog.Start();

        Console.WriteLine("推流中。保持网易云播放，Ctrl+C 停止。");
        long startTick = Environment.TickCount;
        while (!s_stop)
        {
            if (maxSeconds > 0 && Environment.TickCount - startTick >= maxSeconds * 1000L) break;
            Thread.Sleep(100);
        }

        Console.WriteLine("停止中...");
        s_dlnaStop = true;
        try { SoapCall(renderer.ControlUrl, renderer.ServiceType, "Stop", "<InstanceID>0</InstanceID>"); } catch { }
        capClient.Stop();
        try { listener.Stop(); } catch { }
        return 0;
    }

    // ================= 托盘模式 =================

    private static int CmdTray(string[] args)
    {
        IntPtr h = Native.GetConsoleWindow();
        if (h != IntPtr.Zero) Native.ShowWindow(h, 0);
        Thread t = new Thread(() => TrayMain(args));
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = false;
        t.Start();
        return 0;
    }

    private static void TrayMain(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        s_notifyIcon = new NotifyIcon();
        s_notifyIcon.Icon = SystemIcons.Application;
        s_notifyIcon.Text = "网易云推流到 VeroX";
        s_notifyIcon.Visible = true;

        var menu = new ContextMenuStrip();
        menu.Items.Add("开始推流", null, (s, e) => StartStreaming(args));
        menu.Items.Add("停止推流", null, (s, e) => StopStreaming());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, (s, e) =>
        {
            StopStreaming();
            if (s_notifyIcon != null) { s_notifyIcon.Visible = false; s_notifyIcon.Dispose(); s_notifyIcon = null; }
            Application.Exit();
        });
        s_notifyIcon.ContextMenuStrip = menu;

        StartStreaming(args);
        Application.Run();
    }

    private static void StartStreaming(string[] args)
    {
        if (s_trayStreaming) return;
        s_trayStreaming = true;
        s_streamThread = new Thread(() =>
        {
            try { CmdDlna(args); }
            catch (Exception ex)
            {
                if (s_notifyIcon != null) s_notifyIcon.ShowBalloonTip(4000, "网易云推流", "推流失败: " + ex.Message, ToolTipIcon.Error);
            }
            s_trayStreaming = false;
        });
        s_streamThread.IsBackground = true;
        s_streamThread.Start();
    }

    private static void StopStreaming()
    {
        s_stop = true;
        s_dlnaStop = true;
        if (s_streamThread != null) { try { s_streamThread.Join(5000); } catch { } }
        s_streamThread = null;
        s_trayStreaming = false;
    }
}
