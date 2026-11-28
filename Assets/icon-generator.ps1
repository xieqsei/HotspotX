# ============================================================
# HotspotX 应用图标生成脚本（唯一绘制源）
# 用法：powershell -ExecutionPolicy Bypass -File Assets\icon-generator.ps1
# 注意：本文件须保持 UTF-8 with BOM 保存，否则 PowerShell 5.1 读取中文注释会乱码
#
# 输出：
#   Assets\app-icon.png     256px，关于页图标
#   Assets\app-icon-24.png  24px，标题栏左上角（22px 显示）
#   Assets\app.ico          16~256 多尺寸，exe / 任务栏 / 托盘 / 安装程序 / 卸载项
#
# 绘制规范（56x56 逻辑坐标，所有尺寸同一套样式）
#   画布    56 x 56，圆角半径 14
#   背景    线性渐变，左上→右下：#3A63A5 → #19335C
#   图案    左右各两条白色圆弧 + 中心圆点，90° 弧段（135°→225°），
#           圆头端点，线宽 2.8
#   间距    用一个 $gap 变量统一推导：
#             内弧半径 = 圆点半径 + 半线宽 + gap
#             外弧半径 = 内弧半径 + 线宽   + gap
#           → 圆点↔内弧、内弧↔外弧 的「可见间距」严格相等（当前 gap = 5.3）
#   中心点  直径 8 的白色圆点，居中
#
# 对称性保证（关键）：
#   先在 1024px 超采样画布上把白色图案画到独立蒙版（只画左半弧 + 中心圆点），
#   然后用像素级复制强制做两次镜像：
#     1) 水平镜像：右半 = 左半翻转
#     2) 垂直镜像：下半 = 上半翻转
#   这样无论 GDI+ 抗锯齿怎么取整，最终图案在上下/左右都严格对称、中心严格居中。
#   最后用高质量双三次把 1024 主图缩小到各目标尺寸，对称与居中在缩小后保持。
#
# 统一调用：exe 图标（csproj ApplicationIcon）、安装程序（SetupIconFile）、
#   卸载项（UninstallDisplayIcon）、托盘/通知（TrayIcon LoadImage）、
#   关于页与标题栏（XAML Image）都引用本脚本产物，不要在其他地方手绘图标。
#
# ------------------------------------------------------------
# 【更新图标注意事项】（改图标前必读，否则会出现“改了却不生效 / 两处图标不一致”）
# ------------------------------------------------------------
# 1. 改完几何参数（$gap / $lineW / $dotR / 渐变 / 圆角）后，必须依次执行：
#      (a) 运行本脚本重新生成 Assets\app.ico、app-icon.png、app-icon-24.png
#      (b) dotnet publish（或 build）重新编译 —— exe 内嵌图标是【编译时】
#          从 app.ico 嵌入的，只替换 Assets 文件不会更新 exe 里的图标
#      (c) 用 ISCC 重新打包安装程序
#    只做 (a) 不做 (b)：任务管理器分组图标（读 exe 内嵌）仍是旧的。
#
# 2. 任务管理器里有两个图标，必须保持一致：
#      - 分组「HotspotX」图标  ← exe 内嵌资源（编译时嵌入 app.ico）
#      - 子项「热点X」窗口图标 ← 运行时 AppWindow.SetIcon 加载 {app}\Assets\app.ico
#    两者必须来自同一次脚本产物。历史上不一致的根因就是 exe 内嵌版与部署目录
#    里的 app.ico 不是同一版。验证方法：分别用 ExtractIconEx 从 exe 提取、
#    和读取 Assets\app.ico 逐帧对比，必须完全相同。
#
# 3. 调间距/半径时要盯最小尺寸（16/20/24px）：
#      两道弧的「可见间隙」在 16px 下若 < ~1.5px，会糊成一道弧（看起来像
#      “每边只有一道弧线”）。改完务必生成各尺寸 contact sheet 放大检查，
#      确认 16px 起每边都是两道弧。当前 $gap=5.3 是能在 16px 下分清两道弧
#      、且外弧不被圆角裁切的取值。
#
# 4. 间距一致性：圆点↔内弧、内弧↔外弧 的可见间距必须相等（由 $gap 统一推导，
#    不要手写死 rInner/rOuter）。改完用渲染后的 256px 主图沿水平中线实测，
#    四处间距应相等（当前实测均为 25px）。
#
# 5. 每次生成后看脚本输出的自检行：
#      center=(511.500,511.500)  trueCenter=511.50  H_bad=0  V_bad=0
#    质心必须等于 trueCenter，H_bad/V_bad 必须为 0，否则对称/居中被破坏。
#
# 6. 本文件必须以 UTF-8 with BOM 保存（PowerShell 5.1 读取无 BOM 的中文注释
#    会乱码，甚至导致脚本解析失败）。
#
# 7. 重新部署后若资源管理器/任务栏仍显示旧图标，是 Windows 图标缓存未刷新：
#    停 explorer → 删 %LOCALAPPDATA%\Microsoft\Windows\Explorer 下
#    iconcache_*.db / thumbcache_*.db → ie4uinit -show → 重启 explorer。
#    任务管理器的进程图标是进程启动时抓一次缓存，需结束旧进程后重新启动。
# ============================================================
Add-Type -AssemblyName System.Drawing

$MASTER = 1024   # 超采样主尺寸（偶数，镜像轴落在像素之间）

function New-Background([int]$m) {
    $bmp = New-Object System.Drawing.Bitmap $m, $m, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)
    $k = $m / 56.0
    $r = 14.0 * $k
    $d = $r * 2
    $rect = New-Object System.Drawing.RectangleF 0, 0, $m, $m
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc(0, 0, $d, $d, 180, 90)
    $path.AddArc($m - $d, 0, $d, $d, 270, 90)
    $path.AddArc($m - $d, $m - $d, $d, $d, 0, 90)
    $path.AddArc(0, $m - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, `
        ([System.Drawing.Color]::FromArgb(255, 58, 99, 165)), `
        ([System.Drawing.Color]::FromArgb(255, 25, 51, 92)), `
        ([System.Drawing.Drawing2D.LinearGradientMode]::ForwardDiagonal)
    $g.FillPath($brush, $path)
    $g.Dispose(); $brush.Dispose(); $path.Dispose()
    return $bmp
}

function New-GlyphMask([int]$m) {
    $mask = New-Object System.Drawing.Bitmap $m, $m, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $mg = [System.Drawing.Graphics]::FromImage($mask)
    $mg.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $mg.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $mg.Clear([System.Drawing.Color]::Transparent)

    $k = $m / 56.0
    $cx = $m / 2            # 512（偶数尺寸，镜像轴在 511.5，即 cx 与 cx-1 之间）
    $white = [System.Drawing.Brushes]::White

    # 四条弧（左半）：半径由统一间距 $gap 推导，保证 圆点↔内弧 = 内弧↔外弧
    $lineW = 2.8
    $gap = 5.3                  # 可见间距（逻辑单位）：两处相等
    $dotR = 4.0                 # 圆点半径（直径 8）
    $half = $lineW / 2.0
    $rInner = $dotR + $half + $gap
    $rOuter = $rInner + $lineW + $gap
    Write-Host ("  radii: inner={0:N2}  outer={1:N2}  (gap={2})" -f $rInner, $rOuter, $gap)
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), ([float]($lineW * $k))
    $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    foreach ($rad in @($rInner, $rOuter)) {
        $rr = $rad * $k
        $mg.DrawArc($pen, $cx - $rr, $cx - $rr, 2 * $rr, 2 * $rr, 135, 90)
    }
    $pen.Dispose()

    # 中心圆点（直径 8，居中）—— 取偶数保证跨镜像轴左右各半对称
    $dot = [int][Math]::Round(8.0 * $k)
    if ($dot % 2 -ne 0) { $dot++ }
    $d0 = $cx - $dot / 2
    $mg.FillEllipse($white, $d0, $d0, $dot, $dot)
    $mg.Dispose()

    return $mask
}

# 对蒙版做像素级镜像：先水平、再垂直，强制严格对称
function Enforce-Symmetry($bmp) {
    $m = $bmp.Width
    $rect = New-Object System.Drawing.Rectangle 0, 0, $m, $m
    $data = $bmp.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadWrite, `
        [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $stride = $data.Stride
    $ptr = $data.Scan0
    $bytes = New-Object byte[] ($stride * $m)
    [System.Runtime.InteropServices.Marshal]::Copy($ptr, $bytes, 0, $bytes.Length)

    $half = [int]($m / 2)
    # 1) 水平：右半 = 左半镜像
    for ($y = 0; $y -lt $m; $y++) {
        $row = $y * $stride
        for ($x = $half; $x -lt $m; $x++) {
            $srcX = $m - 1 - $x
            $dst = $row + $x * 4
            $src = $row + $srcX * 4
            $bytes[$dst]     = $bytes[$src]
            $bytes[$dst + 1] = $bytes[$src + 1]
            $bytes[$dst + 2] = $bytes[$src + 2]
            $bytes[$dst + 3] = $bytes[$src + 3]
        }
    }
    # 2) 垂直：下半 = 上半镜像
    for ($y = $half; $y -lt $m; $y++) {
        $srcY = $m - 1 - $y
        [Buffer]::BlockCopy($bytes, $srcY * $stride, $bytes, $y * $stride, $stride)
    }

    [System.Runtime.InteropServices.Marshal]::Copy($bytes, 0, $ptr, $bytes.Length)
    $bmp.UnlockBits($data)
}

# 蒙版自检：返回白色（alpha>0）像素的质心与 H/V 不匹配数（真值，不受背景渐变干扰）
function Test-Mask($mask) {
    $m = $mask.Width
    $rect = New-Object System.Drawing.Rectangle 0, 0, $m, $m
    $data = $mask.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, `
        [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $stride = $data.Stride
    $bytes = New-Object byte[] ($stride * $m)
    [System.Runtime.InteropServices.Marshal]::Copy($data.Scan0, $bytes, 0, $bytes.Length)
    $mask.UnlockBits($data)
    $sumX = 0.0; $sumY = 0.0; $n = 0; $hBad = 0; $vBad = 0
    $half = [int]($m / 2)
    for ($y = 0; $y -lt $m; $y++) {
        for ($x = 0; $x -lt $m; $x++) {
            $a = $bytes[$y * $stride + $x * 4 + 3]
            if ($a -gt 0) { $sumX += $x; $sumY += $y; $n++ }
        }
    }
    for ($y = 0; $y -lt $m; $y++) {
        for ($x = 0; $x -lt $half; $x++) {
            $a = $bytes[$y * $stride + $x * 4 + 3]
            $b = $bytes[$y * $stride + ($m - 1 - $x) * 4 + 3]
            if (($a -gt 0) -ne ($b -gt 0)) { $hBad++ }
        }
    }
    for ($y = 0; $y -lt $half; $y++) {
        for ($x = 0; $x -lt $m; $x++) {
            $a = $bytes[$y * $stride + $x * 4 + 3]
            $b = $bytes[($m - 1 - $y) * $stride + $x * 4 + 3]
            if (($a -gt 0) -ne ($b -gt 0)) { $vBad++ }
        }
    }
    return [PSCustomObject]@{
        n = $n
        cx = if ($n) { $sumX / $n } else { 0 }
        cy = if ($n) { $sumY / $n } else { 0 }
        trueCenter = ($m - 1) / 2.0
        hBad = $hBad
        vBad = $vBad
    }
}

# 高质量缩小主图到目标尺寸
function Resize-Best($src, [int]$s) {
    $dst = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($dst)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $g.DrawImage($src, (New-Object System.Drawing.Rectangle 0, 0, $s, $s), `
        (New-Object System.Drawing.Rectangle 0, 0, $src.Width, $src.Height), [System.Drawing.GraphicsUnit]::Pixel)
    $g.Dispose()
    return $dst
}

# ---------- 主流程 ----------
$assets = $PSScriptRoot

$mask = New-GlyphMask $MASTER
Enforce-Symmetry $mask
$t = Test-Mask $mask
Write-Host ("[mask {0}x{0}] ink={1}  center=({2:F3},{3:F3})  trueCenter={4:F2}  H_bad={5}  V_bad={6}" `
    -f $MASTER, $t.n, $t.cx, $t.cy, $t.trueCenter, $t.hBad, $t.vBad)

$master = New-Background $MASTER
$g2 = [System.Drawing.Graphics]::FromImage($master)
$g2.DrawImage($mask, 0, 0)
$g2.Dispose()
$mask.Dispose()

# 关于页 256
$png = Resize-Best $master 256
$png.Save((Join-Path $assets 'app-icon.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$png.Dispose()

# 标题栏 24（同一套样式缩小）
$png24 = Resize-Best $master 24
$png24.Save((Join-Path $assets 'app-icon-24.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$png24.Dispose()

# 多尺寸 ICO（每帧为 PNG 数据，Vista 及以上支持）
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$frames = @()
foreach ($s in $sizes) {
    $b = Resize-Best $master $s
    $ms = New-Object System.IO.MemoryStream
    $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $frames += , @($s, $ms.ToArray())
    $ms.Dispose()
    $b.Dispose()
}
$master.Dispose()

$icoPath = Join-Path $assets 'app.ico'
$fs = [System.IO.File]::Create($icoPath)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([UInt16]0)
$bw.Write([UInt16]1)
$bw.Write([UInt16]$frames.Count)
$offset = 6 + 16 * $frames.Count
foreach ($f in $frames) {
    $s = $f[0]; $data = $f[1]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim)
    $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$data.Length); $bw.Write([UInt32]$offset)
    $offset += $data.Length
}
foreach ($f in $frames) { $bw.Write($f[1]) }
$bw.Flush(); $bw.Dispose()

Get-Item $icoPath, (Join-Path $assets 'app-icon.png'), (Join-Path $assets 'app-icon-24.png') | Select-Object Name, Length
'ICON DONE'
