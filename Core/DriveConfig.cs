namespace YeolmaeRecorder.Core;

/// <summary>
/// 공유 드라이브 안의 녹음 저장 폴더 이름(「공유 드라이브」 바로 아래부터).
/// 실제 폴더 이름은 개인정보라 저장소에 넣지 않고, 같은 폴더의 DriveConfig.Private.cs(git에 올리지 않음)에서 바꾼다.
/// 그 파일이 없으면 아래 기본값을 쓴다. 만드는 법은 README를 본다.
/// </summary>
public static partial class DriveConfig
{
    static partial void Override(ref string[] tail);

    public static string[] Tail
    {
        get
        {
            var tail = new[] { "내_폴더", "녹음작업" };
            Override(ref tail);
            return tail;
        }
    }
}
