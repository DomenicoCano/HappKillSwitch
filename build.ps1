$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$SrcDir = Join-Path $Root "src"
$OutExe = Join-Path $Root "HappKillSwitch.exe"
$IconFile = Join-Path $Root "app.ico"
$Csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"

if (-not (Test-Path $Csc)) {
    throw "C# compiler not found at $Csc"
}

function New-ShieldIcon {
    param([string]$OutputPath)
    Add-Type -AssemblyName System.Drawing

    $sizes = @(16, 32, 48, 256)
    $pngBlobs = New-Object System.Collections.Generic.List[byte[]]

    foreach ($sz in $sizes) {
        $bmp = New-Object System.Drawing.Bitmap($sz, $sz, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        try {
            $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
            $g.Clear([System.Drawing.Color]::Transparent)

            $pad = [Math]::Max(1.0, $sz / 16.0)
            $w = [float]$sz
            $h = [float]$sz

            $outerPts = [System.Drawing.PointF[]]@(
                (New-Object System.Drawing.PointF(($w * 0.50), $pad)),
                (New-Object System.Drawing.PointF(($w - $pad), ($h * 0.22))),
                (New-Object System.Drawing.PointF(($w - $pad), ($h * 0.56))),
                (New-Object System.Drawing.PointF(($w * 0.50), ($h - $pad))),
                (New-Object System.Drawing.PointF($pad, ($h * 0.56))),
                (New-Object System.Drawing.PointF($pad, ($h * 0.22)))
            )
            $outerBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 28, 126, 214))
            $borderPen = New-Object System.Drawing.Pen([System.Drawing.Color]::White, [Math]::Max(1.0, $sz / 24.0))
            $g.FillPolygon($outerBrush, $outerPts)
            $g.DrawPolygon($borderPen, $outerPts)
            $outerBrush.Dispose()
            $borderPen.Dispose()

            $innerPts = [System.Drawing.PointF[]]@(
                (New-Object System.Drawing.PointF(($w * 0.50), ($pad + $sz * 0.09))),
                (New-Object System.Drawing.PointF(($w - $pad - $sz * 0.10), ($h * 0.26))),
                (New-Object System.Drawing.PointF(($w - $pad - $sz * 0.10), ($h * 0.54))),
                (New-Object System.Drawing.PointF(($w * 0.50), ($h - $pad - $sz * 0.10))),
                (New-Object System.Drawing.PointF(($pad + $sz * 0.10), ($h * 0.54))),
                (New-Object System.Drawing.PointF(($pad + $sz * 0.10), ($h * 0.26)))
            )
            $innerBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 21, 90, 158))
            $g.FillPolygon($innerBrush, $innerPts)
            $innerBrush.Dispose()

            $cx = [float]($w * 0.50)
            $cy = [float]($h * 0.49)
            $r = [float]($w * 0.19)
            $lw = [float][Math]::Max(1.5, $sz / 11.0)
            $pwrPen = New-Object System.Drawing.Pen([System.Drawing.Color]::White, $lw)
            $pwrPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
            $pwrPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
            $g.DrawArc($pwrPen, ($cx - $r), ($cy - $r), ($r * 2.0), ($r * 2.0), 305.0, 290.0)
            $g.DrawLine($pwrPen, $cx, [float]($cy - $r * 1.15), $cx, $cy)
            $pwrPen.Dispose()
        } finally {
            $g.Dispose()
        }

        $ms = New-Object System.IO.MemoryStream
        try {
            $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
            $pngBlobs.Add($ms.ToArray())
        } finally {
            $ms.Dispose()
            $bmp.Dispose()
        }
    }

    $fs = New-Object System.IO.FileStream($OutputPath, [System.IO.FileMode]::Create, [System.IO.FileAccess]::Write)
    $bw = New-Object System.IO.BinaryWriter($fs)
    try {
        $bw.Write([uint16]0)
        $bw.Write([uint16]1)
        $bw.Write([uint16]$sizes.Count)

        $offset = 6 + (16 * $sizes.Count)
        for ($i = 0; $i -lt $sizes.Count; $i++) {
            $s = $sizes[$i]
            $blob = $pngBlobs[$i]
            $dimByte = if ($s -ge 256) { [byte]0 } else { [byte]$s }
            $bw.Write($dimByte)
            $bw.Write($dimByte)
            $bw.Write([byte]0)
            $bw.Write([byte]0)
            $bw.Write([uint16]1)
            $bw.Write([uint16]32)
            $bw.Write([uint32]$blob.Length)
            $bw.Write([uint32]$offset)
            $offset += $blob.Length
        }
        foreach ($blob in $pngBlobs) {
            $bw.Write($blob)
        }
    } finally {
        $bw.Dispose()
        $fs.Dispose()
    }
}

Write-Host "[1/3] Generating app.ico..."
New-ShieldIcon -OutputPath $IconFile

Write-Host "[2/3] Compiling HappKillSwitch.exe..."
$CsFiles = Get-ChildItem -Path $SrcDir -Filter "*.cs" | ForEach-Object { $_.FullName }

$ArgsList = @(
    "/nologo",
    "/target:winexe",
    "/platform:x64",
    "/debug-",
    "/optimize+",
    "/utf8output",
    "/win32icon:$IconFile",
    "/out:$OutExe",
    "/r:System.dll",
    "/r:System.Core.dll",
    "/r:System.Drawing.dll",
    "/r:System.Windows.Forms.dll",
    "/r:System.Runtime.Serialization.dll",
    "/r:System.Xml.dll",
    "/r:Microsoft.CSharp.dll"
) + $CsFiles

& $Csc @ArgsList
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $OutExe)) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

$SizeKB = [Math]::Round((Get-Item $OutExe).Length / 1024, 1)
Write-Host "Built: $OutExe ($SizeKB KB)"

Write-Host "[3/3] Running automated self-test..."
$ReportPath = Join-Path $Root "selftest_report.txt"
if (Test-Path $ReportPath) { Remove-Item $ReportPath -Force }

$proc = Start-Process -FilePath $OutExe -ArgumentList @("--selftest", $ReportPath) -Wait -PassThru
if (Test-Path $ReportPath) {
    Get-Content $ReportPath -Encoding UTF8 | Write-Host
}
if ($proc.ExitCode -ne 0) {
    throw "Self-test failed with exit code $($proc.ExitCode)"
}
Write-Host "ALL CHECKS PASSED."
