using System.Runtime.InteropServices;
using NAudio.Wave;

namespace YeolmaeRecorder.Core;

/// <summary>
/// WASAPI 공유 모드 캡처. 가능하면 「Raw(처리 안 된) 모드」로 연다.
/// Raw 모드는 윈도우·드라이버의 소리 처리(이 노트북의 Elevoc 잡음 제거·자동 음량, Realtek 효과)를 모두 건너뛴다.
///
/// NAudio의 WasapiCapture는 Raw 모드를 켤 방법이 없고, NAudio의 IAudioClient2 선언은
/// 함수 순서가 틀려 SetClientProperties가 실패한다(0x88890001). 그래서 COM 선언을 직접 한다.
/// COM 객체는 모두 캡처 스레드(MTA) 안에서 만들고 쓰고 버린다.
/// </summary>
public sealed class RawWasapiCapture : IDisposable
{
    private readonly string _deviceId;
    private Thread? _thread;
    private volatile bool _stop;
    private readonly ManualResetEventSlim _ready = new(false);
    private Exception? _initError;

    /// <summary>마이크가 주는 형식(보통 48kHz float 2채널)</summary>
    public WaveFormat? WaveFormat { get; private set; }

    /// <summary>Raw 모드가 실제로 적용됐는가(SetClientProperties 성공)</summary>
    public bool RawApplied { get; private set; }

    /// <summary>Raw를 못 켰을 때의 이유(HRESULT 등)</summary>
    public string? RawError { get; private set; }

    /// <summary>소리 조각이 끊겨 빠진 횟수(드라이버가 알려 준 것)</summary>
    public int Discontinuities => _discontinuities;
    private int _discontinuities;

    /// <summary>캡처 스레드에서 부른다: (버퍼, 바이트 수)</summary>
    public event Action<byte[], int>? DataAvailable;

    /// <summary>캡처가 끝남. 오류로 끝났으면 예외가 온다(사용자가 멈춘 것이면 null).</summary>
    public event Action<Exception?>? Stopped;

    public RawWasapiCapture(string deviceId) => _deviceId = deviceId;

    /// <summary>캡처를 시작한다. 마이크를 열고 첫 준비가 끝날 때까지 기다린다(실패하면 예외).</summary>
    public void Start(bool tryRaw = true)
    {
        if (_thread != null) throw new InvalidOperationException("이미 시작했습니다.");
        _stop = false;
        _thread = new Thread(() => Run(tryRaw)) { IsBackground = true, Name = "wasapi-capture" };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
        if (!_ready.Wait(TimeSpan.FromSeconds(10)))
            throw new TimeoutException("마이크를 여는 데 10초가 넘게 걸립니다.");
        if (_initError != null) throw _initError;
    }

    public void Stop(TimeSpan wait)
    {
        _stop = true;
        if (_thread != null && !_thread.Join(wait))
            Log.Warn("녹음 장치가 제때 멈추지 않았습니다. 그대로 닫습니다.");
    }

    public void Dispose()
    {
        Stop(TimeSpan.FromSeconds(5));
        _ready.Dispose();
    }

    private void Run(bool tryRaw)
    {
        IMMDeviceEnumerator? en = null;
        IMMDevice? dev = null;
        IAudioClient2? client = null;
        IAudioCaptureClient? cap = null;
        using var evt = new AutoResetEvent(false);
        Exception? endError = null;
        bool started = false;
        try
        {
            en = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(MMDeviceEnumeratorClsid, throwOnError: true)!)!;
            Check(en.GetDevice(_deviceId, out dev), "마이크 찾기");
            var iid = typeof(IAudioClient2).GUID;
            Check(dev!.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out var obj), "마이크 열기");
            client = (IAudioClient2)obj;

            if (tryRaw)
            {
                var props = new AudioClientProperties
                {
                    cbSize = (uint)Marshal.SizeOf<AudioClientProperties>(),
                    bIsOffload = 0,
                    eCategory = 0,       // AudioCategory_Other
                    Options = 1,         // AUDCLNT_STREAMOPTIONS_RAW
                };
                int hr = client.SetClientProperties(ref props);
                RawApplied = hr == 0;
                if (hr != 0) RawError = $"0x{hr:X8}";
            }
            else RawError = "요청 안 함";

            Check(client.GetMixFormat(out var fmtPtr), "형식 읽기");
            try
            {
                WaveFormat = WaveFormat.MarshalFromPtr(fmtPtr);
                const int SharedMode = 0, EventCallback = 0x00040000;
                Check(client.Initialize(SharedMode, EventCallback, 1_000_000 /* 100ms */, 0, fmtPtr, IntPtr.Zero), "마이크 준비");
            }
            finally { Marshal.FreeCoTaskMem(fmtPtr); }

            Check(client.SetEventHandle(evt.SafeWaitHandle.DangerousGetHandle()), "이벤트 연결");
            var capIid = typeof(IAudioCaptureClient).GUID;
            Check(client.GetService(ref capIid, out var capObj), "캡처 연결");
            cap = (IAudioCaptureClient)capObj;
            Check(client.Start(), "녹음 시작");
            started = true;
        }
        catch (Exception ex)
        {
            _initError = ex;
        }
        _ready.Set();

        if (_initError == null)
        {
            int blockAlign = WaveFormat!.BlockAlign;
            var buf = new byte[blockAlign * WaveFormat.SampleRate]; // 1초 분량
            try
            {
                while (!_stop)
                {
                    evt.WaitOne(500);
                    Check(cap!.GetNextPacketSize(out uint packet), "다음 조각");
                    while (packet > 0 && !_stop)
                    {
                        Check(cap.GetBuffer(out IntPtr data, out uint frames, out uint flags, out _, out _), "조각 읽기");
                        int bytes = (int)frames * blockAlign;
                        if (buf.Length < bytes) buf = new byte[bytes];
                        if ((flags & 0x2) != 0) Array.Clear(buf, 0, bytes);   // AUDCLNT_BUFFERFLAGS_SILENT
                        else Marshal.Copy(data, buf, 0, bytes);
                        if ((flags & 0x1) != 0) Interlocked.Increment(ref _discontinuities); // DATA_DISCONTINUITY
                        Check(cap.ReleaseBuffer(frames), "조각 돌려주기");
                        DataAvailable?.Invoke(buf, bytes);
                        Check(cap.GetNextPacketSize(out packet), "다음 조각");
                    }
                }
            }
            catch (Exception ex)
            {
                endError = ex;
            }
        }

        try { if (started) client?.Stop(); } catch { }
        Release(cap);
        Release(client);
        Release(dev);
        Release(en);
        if (_initError == null) Stopped?.Invoke(_stop && endError == null ? null : endError);
    }

    private static void Release(object? o)
    {
        try { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); } catch { }
    }

    private static void Check(int hr, string what)
    {
        if (hr == 0 || hr == 1) return; // S_OK, S_FALSE
        string why = unchecked((uint)hr) switch
        {
            0x88890004 => "마이크가 빠졌거나 바뀌었습니다",
            0x8889000A => "다른 프로그램이 마이크를 독점하고 있습니다",
            0x80070005 => "마이크 사용 권한이 없습니다(윈도우 개인정보 설정 확인)",
            _ => $"오류 0x{hr:X8}",
        };
        throw new IOException($"{what} 실패: {why}");
    }

    // ---- COM 선언 ----
    private const int ClsCtxAll = 0x17;

    // NAudio가 같은 CLSID의 COM 클래스를 이미 선언해 두어서, 여기서는 CLSID로 직접 만든다.
    private static readonly Guid MMDeviceEnumeratorClsid = new("BCDE0395-E52F-467C-8E3D-C4579291692E");

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    /// <summary>IAudioClient 함수들을 순서대로 다시 적고 IAudioClient2 함수를 붙인다(COM 상속은 이렇게 해야 함).</summary>
    [ComImport, Guid("726778CD-F60A-4eda-82DE-E47610CD78AA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient2
    {
        [PreserveSig] int Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint padding);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        [PreserveSig] int IsOffloadCapable(int category, out int capable);
        [PreserveSig] int SetClientProperties(ref AudioClientProperties props);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioClientProperties
    {
        public uint cbSize;
        public int bIsOffload;
        public int eCategory;
        public int Options;
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }
}
