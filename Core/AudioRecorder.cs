using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace YeolmaeRecorder.Core;

/// <summary>
/// 마이크를 Raw(처리 안 된) 모드로 받아 32비트 float 모노 WAV로 쓴다. 5초마다 디스크에 확정한다.
///
/// 들어온 소리에 하는 일은 아래 둘뿐이고, 모두 시간에 따라 바뀌지 않는 고정 처리다.
///   1) 채널 평균으로 모노 만들기
///   2) 80Hz 아래 자르기(2차 고역 통과). Raw 신호에는 직류·초저음 흔들림이 크게 들어 있을 때가 있어서 필요하다.
///      말소리 대역(100Hz 이상)은 건드리지 않는다.
/// 크기는 녹음 중에는 그대로 두고, m4a로 바꿀 때 파일 전체에 같은 배율을 곱해 맞춘다(AacEncoder).
/// Raw 신호의 크기는 노트북 상태에 따라 달라진다(재부팅 전후로 30dB 넘게 차이 난 적 있음). 그래서 녹음 중에 미리 정한 배율을 곱하지 않는다.
/// 잡음 제거·자동 음량 조절·무음 잘라내기는 하지 않는다. 녹음 길이 = 실제 경과 시간(일시 정지 제외).
/// float으로 저장하므로 녹음 중에는 소리가 찌그러지지(클리핑) 않는다.
///
/// 화면 막대(ReadPeakAndReset)는 말소리 대역(300Hz 이상)만 따로 재서 보여 준다.
/// Raw 신호의 바탕 소리는 80~250Hz 웅웅거림이 대부분이라, 그대로 보여 주면 작은 목소리가 막대에 안 보인다.
/// 이것은 화면 표시용 계산일 뿐 파일에는 영향이 없다.
/// </summary>
public sealed class AudioRecorder : IDisposable
{
    private static readonly Guid SubtypeFloat = new("00000003-0000-0010-8000-00aa00389b71");
    private static readonly TimeSpan CommitEvery = TimeSpan.FromSeconds(5);
    public const double HighPassHz = 80;

    private RawWasapiCapture? _capture;
    private volatile CrashSafeWavWriter? _wav;
    private readonly Stopwatch _sinceCommit = new();
    private volatile bool _stopRequested;
    private int _peak; // 말소리 대역 |값| × 100000, UI가 읽으면서 0으로 되돌린다
    private float[] _mono = Array.Empty<float>();

    private int _channels, _bytesPerSample;
    private bool _isFloat;
    private Biquad _hp;
    private Biquad _meterHp1, _meterHp2; // 화면 막대용 300Hz 고역 통과(4차)
    public const double MeterBandHz = 300;

    // ── 입력 크기 감시(0.3.4, 호야 요청). 파일에 쓰는 소리(80Hz 컷 뒤)를 1초마다 잰다. 일시 정지 중에는 세지 않는다.
    /// <summary>이 크기(1초 RMS, dBFS) 아래면 「소리가 거의 안 들어옴」</summary>
    public const double LowInputDb = -50;
    /// <summary>이만큼 이어지면 경고한다</summary>
    public static TimeSpan LowInputAfter { get; set; } = TimeSpan.FromMinutes(2); // 시험 모드에서만 바꾼다
    /// <summary>이만큼(초) 연속으로 기준을 넘으면 소리가 돌아온 것으로 본다(물건 부딪힘 한 번에 풀리지 않게)</summary>
    private const int RecoverSeconds = 3;
    /// <summary>시작 확인용으로 처음 몇 초의 평균 크기를 알린다</summary>
    public const int FirstLevelSeconds = 10;

    /// <summary>시험 모드 전용: 파일 위치(초) From~To 동안 들어온 소리를 0으로 만든다(마이크를 막은 것처럼).</summary>
    public static (double From, double To)? TestMuteWindow { get; set; }

    private long _framesWritten;
    private double _blkSumSq, _firstSumSq;
    private int _blkCount;
    private long _firstCount;
    private bool _firstReported, _lowWarned;
    private double? _lowStart;
    private int _okRun;
    private double _okRunStart;

    /// <summary>처음 10초 평균 크기(dBFS). 캡처 스레드에서 한 번 온다.</summary>
    public event Action<double>? FirstLevel;
    /// <summary>소리가 2분 넘게 거의 안 들어옴. 인자 = 그 구간이 시작된 파일 위치(초). 캡처 스레드에서 온다.</summary>
    public event Action<double>? LowInputStarted;
    /// <summary>경고했던 구간이 끝남(시작, 끝 파일 위치 초). 캡처 스레드에서 온다.</summary>
    public event Action<double, double>? LowInputEnded;

    // ── 잘림(포화) 세기: 마이크에서 온 값(80Hz 컷 전)이 그 채널의 최대치에서 똑같은 값으로 3번 넘게 이어지면 포화로 본다.
    private ClipCounter[] _clip = Array.Empty<ClipCounter>();

    /// <summary>파일에 들어간 소리 중 마이크 쪽에서 포화(잘림)된 것으로 보이는 표본 수(채널 중 가장 많은 값)</summary>
    public long ClipSamples => _clip.Length == 0 ? 0 : _clip.Max(c => c.Count);

    /// <summary>지금 파일 위치(초)</summary>
    private double FileSeconds => (double)Interlocked.Read(ref _framesWritten) / Math.Max(1, SampleRate);

    public int SampleRate { get; private set; }
    public string SourceFormat { get; private set; } = "";
    public TimeSpan Duration => _wav?.Duration ?? TimeSpan.Zero;
    public bool IsRecording { get; private set; }

    /// <summary>Raw 모드가 적용됐는가(false면 윈도우의 잡음 제거가 켜진 채로 녹음 중)</summary>
    public bool RawApplied { get; private set; }

    /// <summary>로그용 한 줄 설명: 처리 모드·저음 컷·입력 볼륨</summary>
    public string ProcessingInfo { get; private set; } = "";

    private volatile bool _paused;

    /// <summary>쉬는 시간: true면 소리를 버리고 파일에 쓰지 않는다. 같은 파일에 이어서 녹음된다.</summary>
    public bool Paused
    {
        get => _paused;
        set => _paused = value;
    }

    /// <summary>사용자가 누르지 않았는데 녹음이 멈췄을 때(마이크 뽑힘, 디스크 오류 등).</summary>
    public event Action<Exception?>? UnexpectedStop;

    public void Start(MMDevice device, string wavPath)
    {
        if (IsRecording) throw new InvalidOperationException("이미 녹음 중입니다.");

        _capture = new RawWasapiCapture(device.ID);
        _capture.DataAvailable += OnData;
        _capture.Stopped += OnStopped;
        _stopRequested = false;
        try
        {
            _capture.Start(tryRaw: true);
        }
        catch
        {
            _capture.Dispose();
            _capture = null;
            throw;
        }

        RawApplied = _capture.RawApplied; // 정지한 뒤에도 알 수 있게 남겨 둔다
        var wf = _capture.WaveFormat!;
        _channels = wf.Channels;
        _bytesPerSample = wf.BitsPerSample / 8;
        _isFloat = wf.Encoding == WaveFormatEncoding.IeeeFloat
                   || (wf is WaveFormatExtensible ext && ext.SubFormat == SubtypeFloat);
        SampleRate = wf.SampleRate;
        SourceFormat = $"{wf.SampleRate}Hz {wf.BitsPerSample}bit {(_isFloat ? "float" : "pcm")} {wf.Channels}ch";
        if (!_isFloat && _bytesPerSample is not (2 or 3 or 4))
        {
            Stop();
            throw new NotSupportedException($"지원하지 않는 마이크 형식: {SourceFormat}");
        }

        string vol = "";
        try { vol = $", 입력 볼륨 {device.AudioEndpointVolume.MasterVolumeLevelScalar:P0}({device.AudioEndpointVolume.MasterVolumeLevel:+0.0;-0.0}dB)"; }
        catch { /* 기록용이라 못 읽어도 그만 */ }
        _hp = Biquad.HighPass(SampleRate, HighPassHz);
        _meterHp1 = Biquad.HighPass(SampleRate, MeterBandHz);
        _meterHp2 = Biquad.HighPass(SampleRate, MeterBandHz);

        ProcessingInfo = _capture.RawApplied
            ? $"처리 모드 Raw(윈도우 잡음 제거·자동 음량 꺼짐) 적용됨, {HighPassHz:0}Hz 저음 컷{vol}"
            : $"⚠ Raw 모드 실패({_capture.RawError}) → 윈도우 기본 처리(잡음 제거 등)가 켜진 채 녹음, {HighPassHz:0}Hz 저음 컷{vol}";
        if (_capture.RawApplied) Log.Info(ProcessingInfo); else Log.Warn(ProcessingInfo);

        _clip = Enumerable.Range(0, _channels).Select(_ => new ClipCounter()).ToArray();

        _wav = new CrashSafeWavWriter(wavPath, SampleRate);
        _sinceCommit.Restart();
        IsRecording = true;
    }

    /// <summary>마지막으로 읽은 뒤 말소리 대역(300Hz 이상)의 가장 큰 크기(1 = 0dBFS, 넘을 수 있음). 화면 막대용.</summary>
    public float ReadPeakAndReset() => Interlocked.Exchange(ref _peak, 0) / 100000f;

    private void OnData(byte[] src, int bytesRecorded)
    {
        var wav = _wav;
        if (wav == null) return; // 시작 준비가 끝나기 전에 온 첫 조각
        try
        {
            int frameBytes = _channels * _bytesPerSample;
            int frames = bytesRecorded / frameBytes;
            if (frames == 0) return;
            if (_mono.Length < frames) _mono = new float[frames];

            bool paused = _paused;
            var mute = TestMuteWindow;
            bool muted = mute is { } mw && FileSeconds >= mw.From && FileSeconds < mw.To;
            float max = 0;
            for (int f = 0; f < frames; f++)
            {
                int baseIdx = f * frameBytes;
                double sum = 0;
                for (int c = 0; c < _channels; c++)
                {
                    double x = ReadSample(src, baseIdx + c * _bytesPerSample);
                    if (!paused) _clip[c].Add(x);
                    sum += x;
                }
                if (muted) sum = 0;
                float v = (float)_hp.Process(sum / _channels);
                _mono[f] = v;
                float a = (float)Math.Abs(_meterHp2.Process(_meterHp1.Process(v)));
                if (a > max) max = a;
            }

            // 일시 정지 중에는 마이크는 계속 열어 두고(다시 열다 실패할 위험 없음) 파일에만 쓰지 않는다.
            if (!paused)
            {
                wav.Write(_mono, frames);
                for (int f = 0; f < frames; f++)
                {
                    _blkSumSq += (double)_mono[f] * _mono[f];
                    if (++_blkCount >= SampleRate)
                    {
                        Interlocked.Add(ref _framesWritten, _blkCount);
                        EndSecond(_blkSumSq, _blkCount);
                        _blkSumSq = 0;
                        _blkCount = 0;
                    }
                }
            }

            int m = (int)Math.Min(int.MaxValue / 2, max * 100000f);
            int cur;
            do
            {
                cur = Volatile.Read(ref _peak);
                if (m <= cur) break;
            } while (Interlocked.CompareExchange(ref _peak, m, cur) != cur);

            if (_sinceCommit.Elapsed >= CommitEvery)
            {
                wav.Commit();
                _sinceCommit.Restart();
            }
        }
        catch (Exception ex)
        {
            Log.Error("녹음 데이터를 쓰는 중 오류", ex);
            _stopRequested = true; // 아래 OnStopped에서 두 번 알리지 않게
            ThreadPool.QueueUserWorkItem(_ => UnexpectedStop?.Invoke(ex));
            throw; // 캡처 스레드를 끝낸다
        }
    }

    /// <summary>파일에 쓴 1초 분량이 찼을 때(캡처 스레드)</summary>
    private void EndSecond(double sumSq, int count)
    {
        double db = 10 * Math.Log10(sumSq / count + 1e-20);
        double tEnd = FileSeconds, tStart = tEnd - (double)count / SampleRate;

        if (!_firstReported)
        {
            _firstSumSq += sumSq;
            _firstCount += count;
            if (_firstCount >= (long)FirstLevelSeconds * SampleRate)
            {
                _firstReported = true;
                FirstLevel?.Invoke(10 * Math.Log10(_firstSumSq / _firstCount + 1e-20));
            }
        }

        if (db < LowInputDb)
        {
            _okRun = 0;
            _lowStart ??= tStart;
            if (!_lowWarned && tEnd - _lowStart.Value >= LowInputAfter.TotalSeconds)
            {
                _lowWarned = true;
                Log.Warn($"입력 없음 경고: 파일 위치 {_lowStart.Value:0}초부터 {LowInputAfter.TotalSeconds:0}초 넘게 {LowInputDb:0}dBFS 아래(지금 {db:0.0}dBFS)");
                LowInputStarted?.Invoke(_lowStart.Value);
            }
        }
        else if (_lowStart != null)
        {
            if (_okRun == 0) _okRunStart = tStart;
            if (++_okRun >= RecoverSeconds)
            {
                if (_lowWarned)
                {
                    Log.Info($"입력 다시 들어옴: 파일 위치 {_lowStart.Value:0}~{_okRunStart:0}초가 입력 없음 구간");
                    LowInputEnded?.Invoke(_lowStart.Value, _okRunStart);
                }
                _lowStart = null;
                _lowWarned = false;
                _okRun = 0;
            }
        }
    }

    private double ReadSample(byte[] b, int i)
    {
        if (_isFloat)
            return _bytesPerSample == 4 ? BitConverter.ToSingle(b, i) : BitConverter.ToDouble(b, i);
        return _bytesPerSample switch
        {
            2 => BitConverter.ToInt16(b, i) / 32768.0,
            3 => ((b[i] << 8 | b[i + 1] << 16 | b[i + 2] << 24) >> 8) / 8388608.0,
            _ => BitConverter.ToInt32(b, i) / 2147483648.0,
        };
    }

    private void OnStopped(Exception? ex)
    {
        if (!_stopRequested)
        {
            Log.Warn($"녹음이 예기치 않게 멈췄습니다: {ex?.Message ?? "원인 모름"}");
            ThreadPool.QueueUserWorkItem(_ => UnexpectedStop?.Invoke(ex));
        }
    }

    /// <summary>녹음을 멈추고 WAV를 닫는다(마지막 확정 포함).</summary>
    public void Stop()
    {
        if (_capture == null) return;
        _stopRequested = true;
        _capture.Stop(TimeSpan.FromSeconds(5));
        if (_capture.Discontinuities > 0)
            Log.Warn($"녹음 중 소리 조각이 {_capture.Discontinuities}번 끊겼습니다(드라이버 보고).");
        _capture.DataAvailable -= OnData;
        _capture.Stopped -= OnStopped;
        _capture.Dispose();
        _capture = null;
        _wav?.Dispose();
        IsRecording = false;
    }

    public void Dispose()
    {
        Stop();
        _wav = null;
    }

    /// <summary>2차 버터워스 필터(고정 계수)</summary>
    private struct Biquad
    {
        private double _b0, _b1, _b2, _a1, _a2, _x1, _x2, _y1, _y2;

        public static Biquad HighPass(int rate, double fc)
        {
            double w0 = 2 * Math.PI * fc / rate, alpha = Math.Sin(w0) / (2 * Math.Sqrt(0.5)), cs = Math.Cos(w0);
            double a0 = 1 + alpha;
            return new Biquad
            {
                _b0 = (1 + cs) / 2 / a0,
                _b1 = -(1 + cs) / a0,
                _b2 = (1 + cs) / 2 / a0,
                _a1 = -2 * cs / a0,
                _a2 = (1 - alpha) / a0,
            };
        }

        public double Process(double x)
        {
            double y = _b0 * x + _b1 * _x1 + _b2 * _x2 - _a1 * _y1 - _a2 * _y2;
            _x2 = _x1; _x1 = x; _y2 = _y1; _y1 = y;
            return y;
        }
    }
}

/// <summary>
/// 한 채널의 포화(잘림) 표본 세기. 마이크·드라이버에서 잘린 소리는 그 채널이 낼 수 있는 최대치에서
/// 똑같은 값이 여러 번 이어진다(평평한 꼭대기). 그 채널의 지금까지 최대치(±0.1%)에서 같은 값이
/// 3번 이상 이어지면 그 표본들을 센다. 더 큰 값이 나오면 그때까지 센 것은 최대치가 아니었으므로 0부터 다시 센다.
/// </summary>
public sealed class ClipCounter
{
    private double _last, _max;
    private int _run;
    public long Count { get; private set; }

    public void Add(double x)
    {
        double a = Math.Abs(x);
        if (a > _max * 1.001)
        {
            _max = a;
            Count = 0;
            _run = 1;
        }
        else if (x == _last && a >= 0.05 && a >= _max * 0.999)
        {
            if (++_run == 3) Count += 3;
            else if (_run > 3) Count++;
        }
        else _run = 1;
        _last = x;
    }
}
