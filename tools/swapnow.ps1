# 녹음·저장 중이 아닐 때 실행 중인 앱을 새 버전(Stage 폴더의 exe)으로 바꿔 끼운다.
# 예: .\swapnow.ps1 -Stage D:\build\stage -App D:\apps\호야녹음\app
param(
    [Parameter(Mandatory = $true)][string]$Stage,
    [string]$App = 'D:\apps\호야녹음\app'
)
$app   = $App
$newExe = Join-Path $Stage 'YeolmaeRecorder.exe'  # PowerShell 변수는 대소문자를 가리지 않으므로 $Stage와 다른 이름
$done  = Join-Path $Stage 'swap_done.txt'
Remove-Item $done -ErrorAction SilentlyContinue

function Test-Busy {
    $wav = @(Get-ChildItem "$app\data\recording" -Filter *.wav -ErrorAction SilentlyContinue)
    $tmp = @(Get-ChildItem "$app\data\archive" -Filter *.tmp.mp4 -ErrorAction SilentlyContinue)
    return ($wav.Count -gt 0 -or $tmp.Count -gt 0)
}

"WAIT: 녹음·저장 중이 아닐 때 교체합니다 (Ctrl+C로 취소)"
$idle = 0
while ($true) {
    if (-not (Test-Busy)) { $idle++ } else { $idle = 0 }
    if ($idle -ge 1) { break }   # 30초 동안 계속 한가할 때
    Start-Sleep -Seconds 10
}

Get-Process YeolmaeRecorder -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$app\*" } | Stop-Process -Force
for ($i = 0; $i -lt 30; $i++) {
    Start-Sleep -Seconds 1
    try { Copy-Item $newExe "$app\YeolmaeRecorder.exe" -Force -ErrorAction Stop; "COPIED"; break } catch { }
}
Start-Process -FilePath "$app\YeolmaeRecorder.exe"
Start-Sleep -Seconds 6
$v = (Get-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name YeolmaeRecorder -ErrorAction SilentlyContinue).YeolmaeRecorder
$p = Get-Process YeolmaeRecorder -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$app\*" }
$msg = "SWAPPED $(Get-Date -Format 'HH:mm:ss') pid=$($p.Id) autostart=$v size=$((Get-Item "$app\YeolmaeRecorder.exe").Length)"
$msg
$msg | Out-File $done -Encoding utf8
