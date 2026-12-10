# 열매똑똑 녹음 (YeolmaeRecorder)

강의 녹음을 Google Drive 데스크톱 폴더에 넣어 주는 Windows 트레이 앱입니다.
집 PC에서 도는 받아쓰기 봇이 드라이브에 올라온 녹음을 가져가 처리하는 흐름에 맞춰 만들었습니다.

- 수업표(`schedule.json`)를 읽어 수업 1분 전에 알림 창을 띄웁니다. 녹음은 저절로 시작하지 않고 버튼을 눌러야 시작합니다.
- 녹음 중에는 경과 시간과 파형이 보이고, 일시 정지(쉬는 시간)와 마이크 고르기를 할 수 있습니다. 녹음하는 동안 PC가 절전에 들어가지 않습니다.
- 정지할 때 「드라이브에 올리기」와 「노트북에만 저장」 중 하나를 고릅니다. 저장 진행은 창 안의 막대로 보여 줍니다.
- m4a(AAC, 모노, 64kbps)로 바꾼 뒤 드라이브 폴더에 복사하고, 크기가 같은지 확인합니다. 같은 이름이 있으면 덮어쓰지 않고 `_2`, `_3`을 붙입니다.
- 녹음 중 앱이 꺼지거나 PC가 꺼져도 5초 단위로 저장해 두었다가, 다시 켜면 이어서 마무리합니다.
- 구글 계정 로그인이나 API를 쓰지 않습니다. 파일을 Drive 데스크톱이 보여 주는 폴더에 복사할 뿐이며, 드라이브의 다른 파일은 옮기거나 지우지 않습니다.

📖 **사용법**: [USAGE.md](USAGE.md) — 수업 때 순서, 트레이 아이콘, 문제가 생겼을 때, 파일 이름과 보관

## 파일 이름

| 경우 | 이름 |
| --- | --- |
| 수업 시작 30분 전부터 끝날 때까지 녹음을 시작함 | `<기관>_<YYYYMMDD>_<수업 시작 HHMM>.m4a` |
| 같은 수업을 한 번 더 녹음함 | `<기관>_<YYYYMMDD>_<HHMM>_2.m4a` |
| 맞는 수업이 없음 | `녹음_<YYYYMMDD>_<녹음 시작 HHMM>.m4a` |

## 수업표 형식

저장 폴더 안의 `호야녹음\schedule.json`을 읽기만 합니다.

```json
{
  "version": 1,
  "generated": "2026-12-10T12:00:00+09:00",
  "classes": [
    { "id": "a", "org": "가나다복지관", "start": "2026-12-10T17:00:00+09:00", "end": "2026-12-10T19:00:00+09:00" }
  ]
}
```

`generated`가 하루보다 오래되면 「수업표 오래됨」을 표시합니다.

## 빌드

.NET 8 SDK가 필요합니다.

```powershell
dotnet publish -c Release -o publish
```

`publish\YeolmaeRecorder.exe` 하나로 실행됩니다(자체 포함 단일 파일).

### 저장 폴더 이름 정하기

저장 폴더는 모든 드라이브의 `공유 드라이브`(또는 `Shared drives`) 아래에서 찾습니다. 그 아래 폴더 이름은 개인마다 달라서 저장소에는 기본값(`내_폴더\녹음작업`)만 들어 있습니다.
실제 이름을 쓰려면 `Core\DriveConfig.Private.cs`를 만듭니다. 이 파일은 git에 올라가지 않습니다.

```csharp
namespace YeolmaeRecorder.Core;

public static partial class DriveConfig
{
    static partial void Override(ref string[] tail) => tail = new[] { "상위폴더", "녹음폴더" };
}
```

폴더를 못 찾으면 앱 설정 탭의 「저장 폴더 고르기」로 직접 고를 수도 있습니다.

## 개발용 실행 옵션

| 옵션 | 하는 일 |
| --- | --- |
| `--self-test` | 드라이브 찾기, 수업표 읽기, 이름 규칙을 확인하고 `data\test_result.txt`에 남김 |
| `--fake-class-in N` | 시험 모드: N분 뒤 시작하는 가짜 수업을 넣고 드라이브에 올리지 않음 |
| `--fake-drive` | 시험 모드에서 `data\fake-drive`를 저장 폴더로 씀 |

`tools\swapnow.ps1 -Stage <새 exe가 있는 폴더>`는 녹음·저장 중이 아닐 때 실행 중인 앱을 새 버전으로 바꿔 끼웁니다.

## 사용한 것

- [NAudio](https://github.com/naudio/NAudio): 마이크 녹음, Media Foundation AAC 변환

## 라이선스

[MIT](LICENSE). NAudio는 자체 라이선스(MIT)를 따릅니다.
