using System.Media;
using System.Text;
using YeolmaeRecorder.Core;

namespace YeolmaeRecorder;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length >= 1 && args[0] == "--test-record")
        {
            int seconds = args.Length >= 2 && int.TryParse(args[1], out var s) ? s : 10;
            return TestRecord(seconds);
        }
        if (args.Length >= 1 && args[0] == "--self-test") return SelfTest();
        if (args.Length >= 1 && args[0] == "--test-upload")
        {
            int seconds = args.Length >= 2 && int.TryParse(args[1], out var s) ? s : 5;
            return TestUpload(seconds);
        }
        if (args.Length >= 1 && args[0] == "--mic-volume")
        {
            // 개발용: 녹음에 쓰는 마이크의 윈도우 입력 볼륨을 읽거나(값 없이) 바꾼다(0~100).
            using var dev = MicDevices.Resolve(null);
            var vol = dev.AudioEndpointVolume;
            var before = vol.MasterVolumeLevelScalar;
            if (args.Length >= 2 && int.TryParse(args[1], out var pct))
            {
                vol.MasterVolumeLevelScalar = Math.Clamp(pct, 0, 100) / 100f;
                vol.Mute = false;
            }
            var line = $"{dev.FriendlyName}: {before:P0} → {vol.MasterVolumeLevelScalar:P0}, 음소거={vol.Mute}";
            Log.Info("[마이크 볼륨] " + line);
            File.WriteAllText(Path.Combine(AppPaths.Root, "mic_volume.txt"), line, new UTF8Encoding(false));
            return 0;
        }

        return RunApp(args);
    }

    /// <summary>
    /// 보통 실행: 트레이 상주. 이미 떠 있으면 그 창만 앞으로 부르고 끝난다.
    ///   --startup          윈도우 자동 실행(창 없이 트레이로 시작)
    ///   --fake-class-in N  시험: N분 뒤 「시험기관」 가짜 수업을 넣고, 드라이브에 올리지 않음
    /// </summary>
    private static int RunApp(string[] args)
    {
        bool startup = args.Contains("--startup");
        int? fake = null;
        var fi = Array.IndexOf(args, "--fake-class-in");
        if (fi >= 0 && fi + 1 < args.Length && int.TryParse(args[fi + 1], out var fm)) fake = fm;

        // 시험 모드는 따로 잠가서, 보통 모드 앱이 켜져 있어도 나란히 시험할 수 있게 한다.
        string lockSuffix = fake != null ? ".Test" : "";
        using var mutex = new Mutex(true, @"Local\YeolmaeRecorder.Single" + lockSuffix, out bool first);
        if (!first)
        {
            try { EventWaitHandle.OpenExisting(@"Local\YeolmaeRecorder.Show" + lockSuffix).Set(); } catch { }
            return 0;
        }
        using var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\YeolmaeRecorder.Show" + lockSuffix);

        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Error("처리되지 않은 오류(UI)", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("처리되지 않은 오류", e.ExceptionObject as Exception);

        // --start-recording: 시험 모드에서만, 켜자마자 녹음 시작(강제 종료 시험용)
        var app = new App.TrayApp(startup, fake, startRecordingNow: args.Contains("--start-recording"));
        var listener = new Thread(() =>
        {
            while (true)
            {
                try { showSignal.WaitOne(); } catch { return; }
                if (app.Exiting) return;
                app.OnSecondInstance();
            }
        }) { IsBackground = true, Name = "show-signal" };
        listener.Start();

        Application.Run(app);
        return 0;
    }

    /// <summary>개발용: 드라이브 찾기, 수업표 읽기, 수업 맞추기, 이름 규칙을 확인한다(파일을 만들지 않음, 중복 시험용 임시 파일만 로컬에).</summary>
    private static int SelfTest()
    {
        var r = new StringBuilder();
        int fail = 0;
        void Check(string what, string expected, string actual)
        {
            bool ok = expected == actual;
            if (!ok) fail++;
            r.AppendLine($"{(ok ? "통과" : "실패")} | {what} | 기대 {expected} | 결과 {actual}");
        }

        var settings = Settings.Load();
        r.AppendLine("드라이브 후보: " + string.Join(" ; ", DriveLocator.Candidates()));
        var drive = DriveLocator.Find(settings);
        r.AppendLine("선택된 폴더: " + (drive ?? "(없음)"));

        var sched = Schedule.Load(drive);
        if (sched == null) { r.AppendLine("수업표를 읽지 못함"); fail++; }
        else
        {
            r.AppendLine($"수업표: {sched.LoadedFrom}, 생성 {sched.Generated:yyyy-MM-dd HH:mm}, 수업 {sched.Classes.Count}개, 오래됨={sched.IsStale(DateTimeOffset.Now)}");

        }

        // 이름 규칙은 실제 수업표 대신 지어낸 수업표로 확인한다.
        {
            var fake = Schedule.Parse("""
                { "version": 1, "generated": "2026-12-10T12:00:00+09:00", "classes": [
                  { "id": "a", "org": "가나다복지관", "start": "2026-12-10T17:00:00+09:00", "end": "2026-12-10T19:00:00+09:00" },
                  { "id": "b", "org": "라마바센터", "start": "2026-12-11T09:00:00+09:00", "end": "2026-12-11T11:00:00+09:00" },
                  { "id": "c", "org": "라마바센터", "start": "2026-12-11T11:00:00+09:00", "end": "2026-12-11T13:00:00+09:00" },
                  { "id": "d", "org": "라마바센터", "start": "2026-12-11T14:00:00+09:00", "end": "2026-12-11T16:00:00+09:00" } ] }
                """);

            string NameAt(string t)
            {
                var at = Schedule.ParseTime(t);
                var s = RecordingSession.New(at, "시험");
                var c = fake.Match(at);
                if (c != null) { s.Org = c.Org; s.ClassStart = c.Start; s.ClassEnd = c.End; s.ClassId = c.Id; }
                return FileNamer.BaseName(s);
            }

            Check("수업 30분 전(16:30)", "가나다복지관_20261210_1630", NameAt("2026-12-10T16:30+09:00"));
            Check("수업 31분 전(16:29)", "녹음_20261210_1629", NameAt("2026-12-10T16:29+09:00"));
            Check("수업 중(18:10)", "가나다복지관_20261210_1810", NameAt("2026-12-10T18:10+09:00"));
            Check("끝 시각(19:00)", "가나다복지관_20261210_1900", NameAt("2026-12-10T19:00+09:00"));
            Check("끝난 뒤(19:01)", "녹음_20261210_1901", NameAt("2026-12-10T19:01+09:00"));
            Check("연속 수업 사이(10:50)", "라마바센터_20261211_1050", NameAt("2026-12-11T10:50+09:00"));
            Check("연속 수업 첫 시간(09:05)", "라마바센터_20261211_0905", NameAt("2026-12-11T09:05+09:00"));
            Check("빈 시간(13:10)", "녹음_20261211_1310", NameAt("2026-12-11T13:10+09:00"));
            Check("한 칸 안 두 번째 수업(15:01:19)", "라마바센터_20261211_1501", NameAt("2026-12-11T15:01:19+09:00"));
            Check("다음 수업 30분 전(13:30)", "라마바센터_20261211_1330", NameAt("2026-12-11T13:30+09:00"));
        }

        // 잘림(포화) 세기: 2초 분량 사인파
        {
            long Clips(Func<int, double> f) { var cc = new ClipCounter(); for (int i = 0; i < 96000; i++) cc.Add(f(i)); return cc.Count; }
            double Sine(int i, double hz, double amp) => amp * Math.Sin(2 * Math.PI * hz * i / 48000);
            double Q24(double v) => Math.Round(v * 8388608) / 8388608; // 24비트 마이크처럼
            var clipped = Clips(i => Q24(Math.Clamp(Sine(i, 440, 2.0), -1, 1)));
            var clean = Clips(i => Q24(Sine(i, 440, 0.9)));
            var cleanLow = Clips(i => Q24(Sine(i, 100, 0.9)));
            var silent = Clips(_ => 0);
            Check("잘림: 2배 넘친 440Hz는 많이 셈", "많음", clipped > 10000 ? "많음" : $"{clipped}개");
            Check("잘림: 안 잘린 440Hz는 0", "0개", $"{clean}개");
            Check("잘림: 안 잘린 100Hz는 거의 0(10개 이하)", "통과", cleanLow <= 10 ? "통과" : $"{cleanLow}개");
            Check("잘림: 무음은 0", "0개", $"{silent}개");
        }

        // 구글 서버 도착 확인(드라이브 번호)
        {
            Check("번호 local-…: 올리는 중", "Uploading", DriveSync.FromId("local-171386").ToString());
            Check("번호 진짜: 올라감", "Done", DriveSync.FromId("1ZzTxkq6bmPeOQNdO\0").ToString());
            Check("번호 없음: 모름", "Unknown", DriveSync.FromId("").ToString());
            var f = Path.Combine(AppPaths.Root, "번호시험.bin");
            File.WriteAllText(f, "x");
            Check("번호를 못 읽는 파일: 모름", "Unknown", DriveSync.Check(f).ToString());
            File.WriteAllText(f + ":user.drive.id", "local-1");
            Check("파일에서 번호 읽기", "Uploading", DriveSync.Check(f).ToString());
            File.Delete(f);
            Check("받는 쪽이 옮겨 간 파일: 올라감", "Done", DriveSync.Check(f).ToString());
            Check("드라이브 폴더 없음: 나중에 다시", "NotReady", DriveSync.Check(Path.Combine(AppPaths.Root, "없는폴더", "a.m4a")).ToString());
        }

        // 같은 이름이 있을 때 _2, _3
        var dummy1 = Path.Combine(AppPaths.Archive, "이름시험_20261210_1700.m4a");
        var dummy2 = Path.Combine(AppPaths.Archive, "이름시험_20261210_1700_2.m4a");
        File.WriteAllText(dummy1, "x");
        Check("중복 1개", "이름시험_20261210_1700_2.m4a", FileNamer.UniqueFileName("이름시험_20261210_1700", drive));
        File.WriteAllText(dummy2, "x");
        Check("중복 2개", "이름시험_20261210_1700_3.m4a", FileNamer.UniqueFileName("이름시험_20261210_1700", drive));
        File.Delete(dummy1);
        File.Delete(dummy2);

        r.AppendLine(fail == 0 ? "모두 통과" : $"실패 {fail}개");
        File.WriteAllText(Path.Combine(AppPaths.Root, "test_result.txt"), r.ToString(), new UTF8Encoding(false));
        return fail == 0 ? 0 : 1;
    }

    /// <summary>개발용: N초 녹음 → 실제 마무리 흐름(이름·변환·드라이브 복사·크기 확인).</summary>
    private static int TestUpload(int seconds)
    {
        var r = new StringBuilder();
        try
        {
            var settings = Settings.Load();
            var drive = DriveLocator.Find(settings);
            var sched = Schedule.Load(drive);

            using var device = MicDevices.Resolve(settings.MicId);
            var session = RecordingSession.New(DateTimeOffset.Now, device.FriendlyName);
            var c = sched?.Match(session.StartedAt);
            if (c != null) { session.Org = c.Org; session.ClassStart = c.Start; session.ClassEnd = c.End; session.ClassId = c.Id; }
            session.Save();
            r.AppendLine($"맞춘 수업: {c?.Label ?? "(없음)"}");

            using (var rec = new AudioRecorder())
            {
                rec.Start(device, session.WavPath);
                Log.Info($"[{session.Id}] 시험 녹음 시작 ({seconds}초) / {rec.ProcessingInfo}");
                Thread.Sleep(seconds * 1000);
                rec.Stop();
                Log.Info($"[{session.Id}] 시험 녹음 정지 ({rec.Duration.TotalSeconds:F1}초)");
            }

            var result = Finalizer.FinalizeSession(session, settings);
            r.AppendLine($"결과: {(result.Ok ? "성공" : "실패")} - {result.Message}");
            if (result.Item != null)
            {
                r.AppendLine($"로컬: {result.Item.LocalPath} ({result.Item.Size:N0}바이트)");
                r.AppendLine($"드라이브: {result.Item.DrivePath}");
            }
            return result.Ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            r.AppendLine("실패: " + ex);
            return 1;
        }
        finally
        {
            File.WriteAllText(Path.Combine(AppPaths.Root, "test_result.txt"), r.ToString(), new UTF8Encoding(false));
        }
    }

    /// <summary>
    /// 개발용 시험: 기본(내장) 마이크로 N초 녹음 → m4a 변환 → 결과를 data\test_result.txt에 남긴다.
    /// 시작과 끝에 윈도우 알림음을 낸다.
    /// </summary>
    private static int TestRecord(int seconds)
    {
        var report = new StringBuilder();
        void Say(string line) { report.AppendLine(line); Log.Info("[시험] " + line); }

        try
        {
            using var device = MicDevices.Resolve(null);
            var session = RecordingSession.New(DateTimeOffset.Now, device.FriendlyName);
            session.Save();

            using var rec = new AudioRecorder();
            rec.UnexpectedStop += ex => Say($"예기치 않은 정지: {ex?.Message}");

            SystemSounds.Asterisk.Play();
            rec.Start(device, session.WavPath);
            Say($"녹음 시작: {device.FriendlyName} / 원본 형식 {rec.SourceFormat}");
            Say($"처리: {rec.ProcessingInfo}");

            float maxPeak = 0;
            int silentTicks = 0, ticks = 0;
            var end = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < end)
            {
                Thread.Sleep(200);
                var p = rec.ReadPeakAndReset();
                maxPeak = Math.Max(maxPeak, p);
                ticks++;
                if (p < 0.001f) silentTicks++;
            }
            rec.Stop();
            SystemSounds.Asterisk.Play();

            Say($"녹음 정지: WAV {rec.Duration.TotalSeconds:F1}초, {new FileInfo(session.WavPath).Length:N0}바이트");
            Say($"최대 입력 크기: {(maxPeak <= 0 ? "-inf" : (20 * Math.Log10(maxPeak)).ToString("0.0"))} dBFS (거의 무음인 0.2초 구간 {silentTicks}/{ticks})");
            Say($"이 PC AAC 모노 비트레이트(kbps): {AacEncoder.DescribeAvailable(rec.SampleRate)}");

            var m4a = Path.Combine(AppPaths.Archive, $"시험녹음_{session.Id}.m4a");
            session.AppVersion = AppInfo.Version;
            session.Mode = rec.RawApplied ? "raw" : "default";
            session.EndReason = "stop";
            session.ClipSamples = rec.ClipSamples;
            var len = AacEncoder.Encode(session.WavPath, m4a, comment: lv => Finalizer.DescribeForTag(session, lv));
            Say($"m4a 저장: {m4a} ({new FileInfo(m4a).Length:N0}바이트, {len.TotalSeconds:F1}초)");

            File.Delete(session.WavPath);
            File.Delete(session.JsonPath);
            Say("임시 WAV 정리 완료");
            return 0;
        }
        catch (Exception ex)
        {
            Say($"실패: {ex}");
            return 1;
        }
        finally
        {
            File.WriteAllText(Path.Combine(AppPaths.Root, "test_result.txt"), report.ToString(), new UTF8Encoding(false));
        }
    }
}
