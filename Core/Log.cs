using System.Text;

namespace YeolmaeRecorder.Core;

/// <summary>녹음 시작·정지·저장·복사 결과를 월별 로그 파일에 남긴다.</summary>
public static class Log
{
    private static readonly object Gate = new();

    public static void Info(string message) => Write("정보", message);
    public static void Warn(string message) => Write("주의", message);
    public static void Error(string message, Exception? ex = null) =>
        Write("오류", ex == null ? message : $"{message} :: {ex.GetType().Name}: {ex.Message}");

    private static void Write(string level, string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}{Environment.NewLine}";
        try
        {
            lock (Gate)
            {
                var file = Path.Combine(AppPaths.Logs, $"{DateTime.Now:yyyy-MM}.log");
                File.AppendAllText(file, line, new UTF8Encoding(false));
            }
        }
        catch
        {
            // 로그 실패로 녹음이 멈추면 안 된다.
        }
    }
}
