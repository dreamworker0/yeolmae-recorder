# 앱 아이콘(App\app.ico)을 그려 만든다: 잎이 달린 산호빛 열매 + 흰 마이크.
# 크기별(16~256) PNG를 하나의 .ico에 담는다. 미리보기 PNG도 함께 남긴다.
# 예: .\make-icon.ps1            (App\app.ico, App\app-icon-preview.png 생성)
param([string]$OutDir = (Join-Path $PSScriptRoot '..\App'))
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

function New-IconBitmap([int]$S) {
    $bmp = New-Object System.Drawing.Bitmap $S, $S, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.InterpolationMode = 'HighQualityBicubic'
    $g.Clear([System.Drawing.Color]::Transparent)
    [single]$u = $S / 32.0   # 32칸 격자 기준 단위

    # 열매 몸통: 아래로 살짝 무거운 원, 위는 밝고 아래는 짙은 산호빛
    $body = [System.Drawing.RectangleF]::new([single](2.2*$u), [single](5.0*$u), [single](27.6*$u), [single](26.0*$u))
    $br = [System.Drawing.Drawing2D.LinearGradientBrush]::new($body, [System.Drawing.Color]::FromArgb(255,255,118,112), [System.Drawing.Color]::FromArgb(255,206,38,58), [single]90)
    $g.FillEllipse($br, $body)
    if ($S -ge 32) {
        # 윗부분 윤기
        $hl = [System.Drawing.RectangleF]::new([single](6.5*$u), [single](7.5*$u), [single](9.0*$u), [single](5.0*$u))
        $hb = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(70,255,255,255))
        $g.FillEllipse($hb, $hl)
    }

    # 꼭지와 잎
    $stem = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255,96,62,40)), ([Math]::Max(1.0, 1.6*$u))
    $stem.StartCap = 'Round'; $stem.EndCap = 'Round'
    $g.DrawLine($stem, (16*$u), (6.2*$u), (17.2*$u), (2.2*$u))
    $leaf = New-Object System.Drawing.Drawing2D.GraphicsPath
    $leaf.AddBezier((17.0*$u), (3.6*$u), (19.5*$u), (-0.6*$u), (26.5*$u), (0.2*$u), (28.0*$u), (2.4*$u))
    $leaf.AddBezier((28.0*$u), (2.4*$u), (25.0*$u), (6.4*$u), (19.5*$u), (6.6*$u), (17.0*$u), (3.6*$u))
    $lb = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255,76,175,80))
    $g.FillPath($lb, $leaf)

    # 흰 마이크(머리 + 받침 곡선 + 기둥 + 바닥)
    $white = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)
    $w = [Math]::Max(1.2, 2.0*$u)
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), $w
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    $head = New-Object System.Drawing.Drawing2D.GraphicsPath
    $hx = 12.6*$u; $hy = 9.6*$u; $hw = 6.8*$u; $hh = 12.4*$u
    $head.AddArc($hx, $hy, $hw, $hw, 180, 180)
    $head.AddArc($hx, ($hy + $hh - $hw), $hw, $hw, 0, 180)
    $head.CloseFigure()
    $g.FillPath($white, $head)
    $g.DrawArc($pen, (9.8*$u), (13.0*$u), (12.4*$u), (11.6*$u), 0, 180)
    $g.DrawLine($pen, (16*$u), (24.6*$u), (16*$u), (27.0*$u))
    if ($S -ge 24) { $g.DrawLine($pen, (12.6*$u), (27.4*$u), (19.4*$u), (27.4*$u)) }

    $g.Dispose()
    return $bmp
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
# 256은 PNG로, 그보다 작은 것은 32비트 비트맵(DIB)으로 넣는다.
# (작은 크기를 PNG로 넣으면 WinForms의 System.Drawing.Icon이 깨진 그림으로 읽는다)
function ConvertTo-Dib([System.Drawing.Bitmap]$b) {
    $S = $b.Width
    $rect = [System.Drawing.Rectangle]::new(0, 0, $S, $S)
    $bd = $b.LockBits($rect, 'ReadOnly', [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $px = New-Object byte[] ($S * $S * 4)
    [System.Runtime.InteropServices.Marshal]::Copy($bd.Scan0, $px, 0, $px.Length)  # 메모리 순서 BGRA, 위에서 아래
    $b.UnlockBits($bd)
    $maskRow = [int]([Math]::Ceiling($S / 32.0) * 4)
    $ms = New-Object System.IO.MemoryStream
    $w = New-Object System.IO.BinaryWriter $ms
    $w.Write([UInt32]40); $w.Write([Int32]$S); $w.Write([Int32]($S * 2))      # 높이는 색 + 마스크 두 장
    $w.Write([UInt16]1); $w.Write([UInt16]32); $w.Write([UInt32]0)
    $w.Write([UInt32]($S * $S * 4 + $maskRow * $S)); $w.Write([Int32]0); $w.Write([Int32]0); $w.Write([UInt32]0); $w.Write([UInt32]0)
    for ($y = $S - 1; $y -ge 0; $y--) { $w.Write($px, $y * $S * 4, $S * 4) }    # 비트맵은 아래에서 위로
    $w.Write((New-Object byte[] ($maskRow * $S)))                               # 투명도는 알파로 하므로 마스크는 0
    $w.Flush()
    return $ms.ToArray()
}

$pngs = foreach ($s in $sizes) {
    $b = New-IconBitmap $s
    if ($s -eq 256) {
        $ms = New-Object System.IO.MemoryStream
        $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $b.Save((Join-Path $OutDir 'app-icon-preview.png'), [System.Drawing.Imaging.ImageFormat]::Png)
        $data = $ms.ToArray()
    }
    else { $data = ConvertTo-Dib $b }
    $b.Dispose()
    ,@($s, $data)
}

# ICO 파일: 머리(6바이트) + 항목(16바이트씩) + 그림 데이터
$out = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter $out
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$pngs.Count)
$offset = 6 + 16 * $pngs.Count
foreach ($p in $pngs) {
    $s = $p[0]; $data = $p[1]
    $bw.Write([byte]($s % 256)); $bw.Write([byte]($s % 256)); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$data.Length); $bw.Write([UInt32]$offset)
    $offset += $data.Length
}
foreach ($p in $pngs) { $bw.Write([byte[]]$p[1]) }
$bw.Flush()
$ico = Join-Path $OutDir 'app.ico'
[System.IO.File]::WriteAllBytes($ico, $out.ToArray())
"만듦: $ico ($($out.Length) 바이트, 크기 $($sizes -join ','))"
