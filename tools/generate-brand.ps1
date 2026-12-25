# Generates the Tether brand mark and every icon size that ships with it.
#
# The mark is one idea: two links of a chain, locked through each other, the
# left one cream and the right one in the brand rose. It is drawn here once,
# then written as the app icon, the window icon and the tablet launcher icons,
# so every surface carries the same geometry.
#
# Usage: powershell -ExecutionPolicy Bypass -File tools\generate-brand.ps1

param(
  [string]$RepoRoot = (Split-Path -Parent $PSScriptRoot)
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

$ink       = [System.Drawing.ColorTranslator]::FromHtml("#F4F0E9")
$rose      = [System.Drawing.ColorTranslator]::FromHtml("#D99AAF")
$roseDeep  = [System.Drawing.ColorTranslator]::FromHtml("#8F3855")
$tileColor = [System.Drawing.ColorTranslator]::FromHtml("#19191B")

function New-RoundedPath {
  param([single]$X, [single]$Y, [single]$W, [single]$H, [single]$R)
  $path = New-Object System.Drawing.Drawing2D.GraphicsPath
  $d = $R * 2
  $path.AddArc($X, $Y, $d, $d, 180, 90)
  $path.AddArc($X + $W - $d, $Y, $d, $d, 270, 90)
  $path.AddArc($X + $W - $d, $Y + $H - $d, $d, $d, 0, 90)
  $path.AddArc($X, $Y + $H - $d, $d, $d, 90, 90)
  $path.CloseFigure()
  return $path
}

function New-LinkPath {
  param([single]$CenterX, [single]$CenterY, [single]$Angle, [single]$Scale)
  # One link of the chain: a capsule standing upright, rotated around its
  # middle. The two links cross at the centre of the mark.
  $path = New-RoundedPath -X (-150) -Y (-330) -W 300 -H 660 -R 150
  $matrix = New-Object System.Drawing.Drawing2D.Matrix
  $matrix.Scale($Scale, $Scale, [System.Drawing.Drawing2D.MatrixOrder]::Append)
  $matrix.RotateAt($Angle, (New-Object System.Drawing.PointF(0, 0)), [System.Drawing.Drawing2D.MatrixOrder]::Append)
  $matrix.Translate($CenterX, $CenterY, [System.Drawing.Drawing2D.MatrixOrder]::Append)
  $path.Transform($matrix)
  $matrix.Dispose()
  return $path
}

function New-TetherMark {
  param([int]$Size, [switch]$WithTile)

  $bmp = New-Object System.Drawing.Bitmap($Size, $Size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
  $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
  $g.Clear([System.Drawing.Color]::Transparent)

  $s = $Size / 1024.0
  if ($WithTile) {
    $tilePath = New-RoundedPath (64 * $s) (64 * $s) (896 * $s) (896 * $s) (214 * $s)
    $tileBrush = New-Object System.Drawing.SolidBrush($tileColor)
    $g.FillPath($tileBrush, $tilePath)
    $tileBrush.Dispose()
    $tilePath.Dispose()
  }

  # The two links. The cream link passes over the rose one, so the crossing
  # reads as a real chain and not as two rings laid on top of each other.
  $left = New-LinkPath -CenterX (444 * $s) -CenterY (512 * $s) -Angle 45 -Scale $s
  $right = New-LinkPath -CenterX (580 * $s) -CenterY (512 * $s) -Angle -45 -Scale $s

  $underPen = New-Object System.Drawing.Pen($roseDeep, (76 * $s))
  $underPen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
  $g.DrawPath($underPen, $right)
  $underPen.Dispose()

  $topPen = New-Object System.Drawing.Pen($ink, (76 * $s))
  $topPen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
  $g.DrawPath($topPen, $left)
  $topPen.Dispose()

  $left.Dispose()
  $right.Dispose()
  $g.Dispose()
  return $bmp
}

function Write-Ico {
  param([string]$Path, [int[]]$Sizes)
  $images = New-Object System.Collections.ArrayList
  foreach ($size in $Sizes) {
    $bmp = New-TetherMark -Size $size -WithTile
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    [void]$images.Add(@{ Dim = $size; Bytes = $ms.ToArray() })
    $ms.Dispose()
    $bmp.Dispose()
  }

  $dir = Split-Path -Parent $Path
  if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
  $fs = [System.IO.File]::Create($Path)
  $bw = New-Object System.IO.BinaryWriter($fs)
  $bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$images.Count)
  $offset = 6 + 16 * $images.Count
  foreach ($image in $images) {
    $dim = $image.Dim
    if ($dim -ge 256) { $dim = 0 }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim)
    $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$image.Bytes.Length); $bw.Write([uint32]$offset)
    $offset += $image.Bytes.Length
  }
  foreach ($image in $images) { $bw.Write($image.Bytes) }
  $bw.Dispose(); $fs.Dispose()
  Write-Host "wrote $Path ($($Sizes.Count) entries)"
}

function Write-Png {
  param([string]$Path, [int]$Size, [switch]$WithTile)
  $dir = Split-Path -Parent $Path
  if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
  $bmp = New-TetherMark -Size $Size -WithTile:$WithTile
  $bmp.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
  $bmp.Dispose()
  Write-Host "wrote $Path ($Size x $Size)"
}

$assets = Join-Path $RepoRoot "assets"
$app = Join-Path $RepoRoot "src\Tether.App"
$tablet = Join-Path $RepoRoot "src\Tether.Tablet\res"

Write-Png (Join-Path $assets "tether-logo.png") 1024
Write-Png (Join-Path $app "Assets\tether-logo.png") 512 -WithTile
Write-Ico (Join-Path $app "AppIcon.ico") @(16, 20, 24, 32, 40, 48, 64, 96, 128, 256)
Write-Png (Join-Path $assets "tether-logo.ico.png") 256 -WithTile

$mipmaps = @{ "mdpi" = 48; "hdpi" = 72; "xhdpi" = 96; "xxhdpi" = 144; "xxxhdpi" = 192 }
foreach ($name in $mipmaps.Keys) {
  $size = $mipmaps[$name]
  Write-Png (Join-Path $tablet "mipmap-$name\ic_launcher.png") $size -WithTile
  Write-Png (Join-Path $tablet "mipmap-$name\ic_launcher_round.png") $size -WithTile
}
Write-Png (Join-Path $tablet "drawable-nodpi\logo.png") 256 -WithTile
