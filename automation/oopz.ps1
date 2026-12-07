$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$context = ConvertFrom-Json $env:OOPZ_PROJECTION_CONTEXT
if ($context.action -eq 'self-check') { $context | Add-Member -NotePropertyName readOnly -NotePropertyValue $true -Force }
$settings = $context.settings
$stage = ''

function Reply([bool]$ok, [string]$message, [string[]]$commands = @(), $domains = @()) {
    @{ok = $ok; message = $message; commands = @($commands); domains = @($domains)} | ConvertTo-Json -Depth 5 -Compress
}

try {
    Add-Type -AssemblyName System.Drawing,System.Runtime.WindowsRuntime
    $null = [Windows.Media.Ocr.OcrEngine,Windows.Foundation,ContentType=WindowsRuntime]
    $null = [Windows.Storage.StorageFile,Windows.Storage,ContentType=WindowsRuntime]
    $null = [Windows.Storage.Streams.IRandomAccessStreamWithContentType,Windows.Storage.Streams,ContentType=WindowsRuntime]
    $null = [Windows.Graphics.Imaging.BitmapDecoder,Windows.Graphics.Imaging,ContentType=WindowsRuntime]
    $null = [Windows.Graphics.Imaging.SoftwareBitmap,Windows.Graphics.Imaging,ContentType=WindowsRuntime]
    $null = [Windows.Media.Ocr.OcrResult,Windows.Foundation,ContentType=WindowsRuntime]
    $null = [Windows.Globalization.Language,Windows.Globalization,ContentType=WindowsRuntime]
    Add-Type -ReferencedAssemblies System.Drawing @'
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
public static class ProjectionDesktop {
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct Pt { public int X, Y; }
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr wnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr wnd, out Rect rect);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr wnd);
    [DllImport("user32.dll")] public static extern bool SetPhysicalCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPhysicalPoint(Pt point);
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int height, uint flags);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr wnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr wnd, int action);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr wnd);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr wnd);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint x, uint y, int data, UIntPtr extra);

    public static bool IsBlue(Color pixel) {
        return pixel.B > pixel.R + 50 && pixel.G > pixel.R + 23;
    }

    static int Difference(Color a, Color b) {
        return Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));
    }

    public static int SidebarEdge(Bitmap frame, int first, int last, int step, int top) {
        int best = 0, edge = 0;
        for (int x = Math.Max(first, step); x < Math.Min(last, frame.Width - step); x++) {
            int hits = 0;
            for (int i = 0; i < 24; i++) {
                int y = top + (frame.Height - top) * i / 25;
                Color center = frame.GetPixel(x, y);
                Color left = frame.GetPixel(x - step, y), right = frame.GetPixel(x + step, y);
                if (Difference(center, left) >= 5 && Difference(center, right) >= 5 && Difference(left, right) < 8) hits++;
            }
            if (hits > best) { best = hits; edge = x; }
        }
        return best >= 17 ? edge : 0;
    }

    public static Rectangle[] Marks(Bitmap frame, Rectangle area, bool blue) {
        var result = new List<Rectangle>();
        if (area.Width <= 0 || area.Height <= 0) return result.ToArray();
        var pending = new Queue<Point>();
        var marks = new bool[area.Width + 2, area.Height + 2];
        Color background = frame.GetPixel(area.Left, area.Top);
        for (int x = 1; x <= area.Width; x++) {
            for (int y = 1; y <= area.Height; y++) {
                Color pixel = frame.GetPixel(area.Left + x - 1, area.Top + y - 1);
                marks[x,y] = blue ? IsBlue(pixel) : Difference(pixel, background) >= 28;
            }
        }
        for (int x = 1; x <= area.Width; x++) {
            for (int y = 1; y <= area.Height; y++) {
                if (!marks[x,y]) continue;
                int left = x, right = x, top = y, bottom = y;
                marks[x,y] = false;
                pending.Enqueue(new Point(x,y));
                while (pending.Count > 0) {
                    Point p = pending.Dequeue();
                    left = Math.Min(left,p.X); right = Math.Max(right,p.X);
                    top = Math.Min(top,p.Y); bottom = Math.Max(bottom,p.Y);
                    for (int dx = -1; dx <= 1; dx++) {
                        for (int dy = -1; dy <= 1; dy++) {
                            int nx = p.X + dx, ny = p.Y + dy;
                            if (!marks[nx,ny]) continue;
                            marks[nx,ny] = false;
                            pending.Enqueue(new Point(nx,ny));
                        }
                    }
                }
                result.Add(new Rectangle(area.Left + left - 1, area.Top + top - 1, right - left + 1, bottom - top + 1));
            }
        }
        return result.ToArray();
    }
}
'@
    $asTask = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
        $_.Name -eq 'AsTask' -and $_.IsGenericMethodDefinition -and $_.GetGenericArguments().Count -eq 1 -and $_.GetParameters().Count -eq 1
    } | Select-Object -First 1
    function Await-WinRt($operation, [type]$type) {
        $task = $asTask.MakeGenericMethod($type).Invoke($null, @($operation))
        if (-not $task.Wait(5000)) { throw 'Windows 文字识别超时。' }
        $task.Result
    }
    $engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages()
    if (-not $engine) { throw 'Windows 未安装可用的文字识别语言。' }
    $numberEngine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage([Windows.Globalization.Language]::new('en-US'))
    $desktopSession = (Get-Process -Id $PID).SessionId
    $client = Get-Process -Name oopz -ErrorAction SilentlyContinue | Where-Object {
        $_.SessionId -eq $desktopSession -and $_.MainWindowHandle -ne 0
    } | Select-Object -First 1
    if (-not $client) { throw '正在等待 Oopz 客户端窗口。' }
    $handle = $client.MainWindowHandle
    if ([ProjectionDesktop]::IsIconic($handle) -and -not $context.readOnly) {
        [void][ProjectionDesktop]::ShowWindow($handle, 4)
        Start-Sleep -Milliseconds 220
        if ([ProjectionDesktop]::IsIconic($handle)) { [void][ProjectionDesktop]::ShowWindow($handle, 9) }
    }
    if ([ProjectionDesktop]::IsIconic($handle)) { throw 'Oopz 已最小化，暂时无法识别频道。' }
    function Window-Bounds {
        $rect = [ProjectionDesktop+Rect]::new()
        if (-not [ProjectionDesktop]::GetWindowRect($handle, [ref]$rect)) { throw '未读取到 Oopz 窗口位置。' }
        $rect
    }
    $dpiContext = [ProjectionDesktop]::SetThreadDpiAwarenessContext([IntPtr](-4))
    if ($dpiContext -eq [IntPtr]::Zero) { throw '无法读取 Oopz 窗口的物理像素位置。' }
    # PrintWindow renders the whole Win32 window, including any invisible resize border.
    $bounds = Window-Bounds
    $width = $bounds.Right - $bounds.Left
    $height = $bounds.Bottom - $bounds.Top
    if ($width -le 0 -or $height -le 0) { throw 'Oopz 窗口没有可识别的画面。' }
    $layoutScale = [Math]::Max(1, [ProjectionDesktop]::GetDpiForWindow($handle) / 96.0)
    $windowRegion = [Drawing.Rectangle]::new(0,0,$width,$height)

    function Confirm-WindowBounds {
        $current = Window-Bounds
        if (-not $current.Equals($bounds)) { throw 'Oopz 窗口位置或大小已改变，请重试。' }
    }

    function Get-Frame {
        Confirm-WindowBounds
        $bitmap = [Drawing.Bitmap]::new($width, $height)
        $surface = [Drawing.Graphics]::FromImage($bitmap)
        try {
            $dc = $surface.GetHdc()
            try { $ok = [ProjectionDesktop]::PrintWindow($handle, $dc, 2) } finally { $surface.ReleaseHdc($dc) }
            if (-not $ok) { $bitmap.Dispose(); throw '未抓取到 Oopz 窗口画面。' }
            return $bitmap
        } finally { $surface.Dispose() }
    }

    function Compact([string]$text) { ($text.Normalize([Text.NormalizationForm]::FormKC) -replace '\s', '').ToLowerInvariant() }
    function Clean-Label([string]$text) {
        (($text.Trim() -replace '(?<=[\u3400-\u9fff])\s+(?=[\u3400-\u9fff])', '') -replace '\s*([（）()])\s*', '$1')
    }

    function Read-Frame([Drawing.Bitmap]$frame, [Drawing.Rectangle]$region, $recognizer = $engine) {
        $region = [Drawing.Rectangle]::Intersect($windowRegion, $region)
        if ($region.Width -lt 2 -or $region.Height -lt 2) { return }
        $file = Join-Path ([IO.Path]::GetTempPath()) ('oopz-projection-' + [guid]::NewGuid().ToString('N') + '.png')
        $bitmap = $frame.Clone($region, $frame.PixelFormat)
        $limit = [Math]::Min(2400, [Windows.Media.Ocr.OcrEngine]::MaxImageDimension)
        $scale = [Math]::Min(2.3, $limit / [double][Math]::Max($region.Width, $region.Height))
        $full = [Drawing.Bitmap]::new($bitmap, [Drawing.Size]::new([Math]::Max(1,[int]($region.Width * $scale)), [Math]::Max(1,[int]($region.Height * $scale))))
        $scaleX = $full.Width / [double]$region.Width
        $scaleY = $full.Height / [double]$region.Height
        try {
            $full.Save($file, [Drawing.Imaging.ImageFormat]::Png)
            $storage = Await-WinRt ([Windows.Storage.StorageFile]::GetFileFromPathAsync($file)) ([Windows.Storage.StorageFile])
            $stream = Await-WinRt ($storage.OpenReadAsync()) ([Windows.Storage.Streams.IRandomAccessStreamWithContentType])
            try {
                $decoder = Await-WinRt ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($stream)) ([Windows.Graphics.Imaging.BitmapDecoder])
                $software = Await-WinRt ($decoder.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
                try { $found = Await-WinRt ($recognizer.RecognizeAsync($software)) ([Windows.Media.Ocr.OcrResult]) } finally { $software.Dispose() }
            } finally { $stream.Dispose() }
            foreach ($line in $found.Lines) {
                $words = @($line.Words)
                if (-not $words.Count) { continue }
                $first = $words[0].BoundingRect
                $last = $words[-1].BoundingRect
                $segments = @($words | ForEach-Object {
                    $r = $_.BoundingRect
                    [pscustomobject]@{ key = Compact $_.Text; left = ($region.X + $r.X / $scaleX); right = ($region.X + ($r.X + $r.Width) / $scaleX); y = ($region.Y + ($r.Y + $r.Height/2) / $scaleY); height = ($r.Height / $scaleY) }
                })
                $left = [int]($region.X + $first.X / $scaleX)
                $right = [int]($region.X + ($last.X + $last.Width) / $scaleX)
                [pscustomobject]@{ text = $line.Text; key = Compact $line.Text; words = $segments; left = $left; right = $right; x = [int](($left + $right) / 2); y = [int]$segments[0].y; height = $segments[0].height }
            }
        } finally { $full.Dispose(); $bitmap.Dispose(); if ([IO.File]::Exists($file)) { [IO.File]::Delete($file) } }
    }

    function Read-Text([Drawing.Bitmap]$frame, [Drawing.Rectangle]$region) {
        # A full-window downsample makes normal-sized text illegible on large, low-DPI monitors.
        $tileSize = [int][Math]::Min(2200*$layoutScale, 3000)
        if ([Math]::Max($region.Width, $region.Height) -le $tileSize) {
            Read-Frame $frame $region
            return
        }
        $overlap = [int](110*$layoutScale)
        for ($y = $region.Top; $y -lt $region.Bottom; $y += $tileSize) {
            for ($x = $region.Left; $x -lt $region.Right; $x += $tileSize) {
                $tile = [Drawing.Rectangle]::Intersect($region, [Drawing.Rectangle]::new($x - $overlap, $y - $overlap, $tileSize + 2*$overlap, $tileSize + 2*$overlap))
                Read-Frame $frame $tile | Where-Object {
                    $_.x -ge $x -and $_.x -lt $x + $tileSize -and $_.y -ge $y -and $_.y -lt $y + $tileSize
                }
            }
        }
    }

    function Inspect([Drawing.Rectangle]$region) {
        $frame = Get-Frame
        try { Read-Text $frame $region } finally { $frame.Dispose() }
    }

    function Find-Line($lines, [string]$needle, [bool]$exact = $false) {
        $key = Compact $needle
        if (-not $key) { return $null }
        foreach ($line in $lines) {
            if ($line.key -eq $key) { return $line }
            if ($exact -or -not $line.key.Contains($key)) { continue }
            # A merged line can contain several buttons. Only use the matching word boxes.
            for ($start = 0; $start -lt $line.words.Count; $start++) {
                $joined = ''
                for ($end = $start; $end -lt $line.words.Count; $end++) {
                    $joined += $line.words[$end].key
                    if ($joined -eq $key) {
                        return [pscustomobject]@{ key = $key; text = $needle; left = [int]$line.words[$start].left; right = [int]$line.words[$end].right; x = [int](($line.words[$start].left + $line.words[$end].right)/2); y = [int]$line.words[$start].y; height = $line.words[$start].height }
                    }
                    if ($joined.Length -ge $key.Length) { break }
                }
            }
        }
    }

    function Click($where, [switch]$Twice, [switch]$MoveOnly, [int]$WheelDelta = 0) {
        if (-not $where) { throw '没有找到要操作的 Oopz 控件。' }
        if (-not $windowRegion.Contains([int]$where.x,[int]$where.y)) { throw 'Oopz 控件不在窗口可视范围内。' }
        $point = [ProjectionDesktop+Pt]::new()
        $point.X = $bounds.Left + $where.x
        $point.Y = $bounds.Top + $where.y
        $raised = $false
        # DWM and OCR use physical pixels. PowerShell otherwise hit-tests in its virtualized desktop coordinates.
        $dpi = [ProjectionDesktop]::SetThreadDpiAwarenessContext([IntPtr](-4))
        try {
            if ([ProjectionDesktop]::GetAncestor([ProjectionDesktop]::WindowFromPhysicalPoint($point), 2) -ne $handle) {
                $raised = [ProjectionDesktop]::SetWindowPos($handle, [IntPtr](-1), 0, 0, 0, 0, 0x13)
                Start-Sleep -Milliseconds 175
            }
            Confirm-WindowBounds
            if ([ProjectionDesktop]::GetAncestor([ProjectionDesktop]::WindowFromPhysicalPoint($point), 2) -ne $handle) { throw 'Oopz 控件被其他窗口遮挡。' }
            if (-not [ProjectionDesktop]::SetPhysicalCursorPos($point.X, $point.Y)) { throw 'Windows 没有接受 Oopz 控件位置。' }
            if ($MoveOnly) { Start-Sleep -Milliseconds 850; return }
            if ($WheelDelta) {
                [ProjectionDesktop]::mouse_event(0x0800, 0, 0, $WheelDelta, [UIntPtr]::Zero)
                Start-Sleep -Milliseconds 410
                return
            }
            [ProjectionDesktop]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
            [ProjectionDesktop]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
            if ($Twice) {
                Start-Sleep -Milliseconds 70
                [ProjectionDesktop]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
                [ProjectionDesktop]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
            }
            Start-Sleep -Milliseconds 300
        } finally {
            if ($raised) { [void][ProjectionDesktop]::SetWindowPos($handle, [IntPtr](-2), 0, 0, 0, 0, 0x13) }
            if ($dpi -ne [IntPtr]::Zero) { [void][ProjectionDesktop]::SetThreadDpiAwarenessContext($dpi) }
        }
    }

    function Find-PlayerSource($lines) {
        foreach ($line in $lines) {
            for ($start = 0; $start -lt $line.words.Count; $start++) {
                $joined = ''
                for ($end = $start; $end -lt $line.words.Count; $end++) {
                    $joined += ($line.words[$end].key -replace '[·•.・]', '')
                    if ($joined -eq 'oopz放映员播放器') {
                        return [pscustomobject]@{left=[int]$line.words[$start].left;right=[int]$line.words[$end].right;x=[int](($line.words[$start].left+$line.words[$end].right)/2);y=[int]$line.words[$start].y;height=$line.words[$start].height}
                    }
                    if ($joined.Length -gt 10) {break}
                }
            }
            if (($line.key -replace '[·•.・]', '') -eq 'oopz放映员播放器') {return $line}
        }

        # The picker may return the two halves of one caption as separate OCR lines.
        $suffixes = @($lines | Where-Object { ($_.key -replace '[·•.・]', '') -eq '播放器' -and $_.height -gt 0 })
        $candidates = @(foreach ($prefix in $lines | Where-Object { ($_.key -replace '[·•.・]', '') -eq 'oopz放映员' -and $_.height -gt 0 }) {
            foreach ($suffix in $suffixes) {
                $height = [Math]::Max($prefix.height, $suffix.height)
                $gap = $suffix.left - $prefix.right
                if ($gap -ge 0 -and $gap -le 2*$height -and [Math]::Abs($prefix.y - $suffix.y) -le $height/2) {
                    [pscustomobject]@{left=$prefix.left;right=$suffix.right;x=[int](($prefix.left + $suffix.right)/2);y=[int](($prefix.y + $suffix.y)/2);height=$height}
                }
            }
        })
        if ($candidates.Count -eq 1) { return $candidates[0] }
        return $null
    }

    function Find-ShareProgramGrid($lines) {
        $resolution = Find-Line $lines '分辨率'
        $start = Find-Line $lines '开始共享'
        if (-not ($resolution -and $start) -or $start.y -le $resolution.y -or $start.x -lt $resolution.left) { return }
        $tabs = @($lines | Where-Object { $_.left -lt $resolution.left -and [Math]::Abs($_.y - $resolution.y) -le 22*$layoutScale })
        $program = Find-Line $tabs '程序'
        if ($program) {
            $left = $program.left - 18*$layoutScale
            $top = $program.y + 13*$layoutScale
        } else {
            # OCR can drop the first character of 程序. The program-audio setting confirms the active tab.
            $sound = Find-Line $lines '共享该程序的声音'
            $titles = @($lines | Where-Object { $_.right -lt $resolution.left -and $_.y -lt ($resolution.y - 30*$layoutScale) })
            $title = Find-Line @($titles | Sort-Object y -Descending) '屏幕共享' -exact $true
            if (-not ($sound -and $title) -or $sound.x -lt $resolution.left -or $sound.y -ge $start.y) { return }
            $left = $title.left
            $top = $resolution.y + 12*$layoutScale
        }
        $area = Region $left $top ($resolution.left - 12*$layoutScale) ($start.y + 28*$layoutScale)
        if ($area.Width -lt 90*$layoutScale -or $area.Height -lt 92*$layoutScale) { return }
        [pscustomobject]@{Tab=$program; Area=$area}
    }

    function Find-PlayerInGrid([Drawing.Rectangle]$area) {
        $source = Find-PlayerSource @(Inspect $area)
        if ($source) { return $source }

        # Scan from the top because Oopz can remember its previous scroll position.
        $pointer = Center $area
        Click $pointer -WheelDelta 7200
        $step = if ($area.Height -ge 280*$layoutScale) { -240 } else { -120 }
        $previous = $null
        $stationary = 0
        for ($page = 0; $page -lt 24; $page++) {
            $lines = @(Inspect $area)
            $source = Find-PlayerSource $lines
            if ($source) { return $source }
            $signature = ($lines | Sort-Object y,x | ForEach-Object { '{0}:{1}' -f [int]($_.y/5),$_.key }) -join '|'
            $stationary = if ($signature -eq $previous) { $stationary + 1 } else { 0 }
            if ($stationary -ge 2 -or $page -eq 23) { break }
            $previous = $signature
            Click $pointer -WheelDelta $step
        }
    }

    function Region([double]$left, [double]$top, [double]$right, [double]$bottom) {
        [Drawing.Rectangle]::Intersect($windowRegion, [Drawing.Rectangle]::FromLTRB(
            [int][Math]::Floor($left), [int][Math]::Floor($top), [int][Math]::Ceiling($right), [int][Math]::Ceiling($bottom)))
    }

    function Center($mark) {
        [pscustomobject]@{x=[int]($mark.X + $mark.Width / 2);y=[int]($mark.Y + $mark.Height / 2)}
    }

    function Find-PlayerPreview([Drawing.Bitmap]$frame, $caption) {
        $area = Region ($caption.x - 145*$layoutScale) ($caption.y - 145*$layoutScale) ($caption.x + 145*$layoutScale) ($caption.y - $caption.height/2)
        $preview = [ProjectionDesktop]::Marks($frame, $area, $false) | Where-Object {
            $_.Width -ge 85*$layoutScale -and $_.Height -ge 22*$layoutScale -and
            $_.Left -lt $caption.x -and $_.Right -gt $caption.x -and
            $_.Left -gt $area.Left -and $_.Right -lt $area.Right -and
            $_.Bottom -ge ($caption.y - 32*$layoutScale)
        } | Sort-Object { $_.Width * $_.Height } -Descending | Select-Object -First 1
        if ($preview) { Center $preview }
    }

    function Find-SidebarEdge([Drawing.Bitmap]$frame, $search) {
        $edgeLimit = if ($search) { $search.left } else { 540*$layoutScale }
        [ProjectionDesktop]::SidebarEdge($frame, [int](120*$layoutScale), [int]$edgeLimit,
            [int](3*$layoutScale), [int][Math]::Min($frame.Height*.25, 80*$layoutScale))
    }

    function Find-Avatar([Drawing.Bitmap]$frame, $search) {
        if (-not $search) { return }
        $edge = Find-SidebarEdge $frame $search
        $right = if ($edge) { $edge } else { $search.left - 72*$layoutScale }
        $left = $right - 88*$layoutScale
        $area = Region $left ($search.y - 23*$layoutScale) $right ($search.y + 23*$layoutScale)
        $avatar = [ProjectionDesktop]::Marks($frame, $area, $false) | Where-Object {
            $_.Width -ge 21*$layoutScale -and $_.Height -ge 21*$layoutScale -and
            $_.Width -le 39*$layoutScale -and $_.Height -le 39*$layoutScale -and
            [Math]::Abs($_.Width - $_.Height) -le 8*$layoutScale -and $_.Top -lt $search.y -and $_.Bottom -gt $search.y
        } | Sort-Object Right -Descending | Select-Object -First 1
        if ($avatar) { Center $avatar }
    }

    function Find-VoiceRow($lines, [string]$name) {
        $key = Compact $name
        if (-not $key) { return }
        foreach ($line in $lines) {
            if ($line.key -eq $key) { $line; continue }
            $label = $line.key -replace '[0-9]{1,3}/[0-9]{1,3}$', ''
            if ($label -eq $key -or ($label -replace '^[0o口回〇]', '') -eq $key) {
                $target = Find-Line @($line) $name
                # A merged occupancy count puts the line centre outside the button label.
                if ($target.key -eq $key) { $target }
            }
        }
    }

    function Read-DomainBadges([Drawing.Bitmap]$frame, $lines) {
        foreach ($line in $lines) {
            if ($line.key -notmatch '(?:id:?|d:)(?<id>[0-9]{6,24})$') { continue }
            $id = $Matches.id
            if ($numberEngine) {
                # Chinese OCR can read a bold 3 as 5. Verify the numeric badge with the English model.
                $number = $line.words | Where-Object { $_.key -match '[0-9]{6,24}' } | Select-Object -Last 1
                $left = if ($number) { $number.left } else { $line.left }
                $area = Region ($left - 4*$layoutScale) ($line.y - $line.height) ($line.right + 4*$layoutScale) ($line.y + $line.height)
                $reading = Read-Frame $frame $area $numberEngine | Where-Object { $_.key -match '(?:^|id:?)\d{6,24}$' } | Select-Object -First 1
                if ($reading -and $reading.key -match '(?:^|id:?)(?<id>[0-9]{6,24})$') { $id = $Matches.id }
            }
            [pscustomobject]@{id=$id; y=$line.y; left=$line.left}
        }
    }

    function Find-DomainEntry($lines, $badges, [string]$id, [string]$name) {
        $heading = Find-Line $lines '搜索结果'
        if (-not $heading) { return }
        $results = @($badges | Where-Object { $_.id -eq $id -and $_.y -gt $heading.y -and $_.left -gt $heading.left })
        if ($results.Count -ne 1) { return }
        $badge = $results[0]
        $row = @($lines | Where-Object { $_.y -gt $heading.y -and [Math]::Abs($_.y - $badge.y) -le 29*$layoutScale })
        $enter = Find-Line $row '进入域'
        if (-not $enter) { $enter = Find-Line $row '前往域' }
        if ($enter) { return $enter }
        $titles = @($row | Where-Object { $_.left -ge $heading.left -and $_.left -lt $badge.left -and [Math]::Abs($_.y - $badge.y) -le 11*$layoutScale })
        if ($name) { return Find-Line $titles $name }
        $titles = @($titles | Where-Object { $_.key -match '[\u3400-\u9fffA-Za-z]' })
        if ($titles.Count -eq 1) { $titles[0] }
    }

    function Find-VisibleDomainEntry {
        $frame = Get-Frame
        try {
            $lookup = @(Read-Text $frame $windowRegion)
            $badges = @(Read-DomainBadges $frame $lookup)
            Find-DomainEntry $lookup $badges $settings.Domain $settings.DomainLabel
        } finally { $frame.Dispose() }
    }

    $toolbar = Region 0 0 (950*$layoutScale) (61*$layoutScale)
    $searchLabel = '搜索你感兴趣的域'
    if ($context.action -eq 'self-check') {
        $frame = Get-Frame
        try {
            $top = @(Read-Frame $frame $toolbar)
            $search = Find-Line $top $searchLabel
            if (-not $search) { throw '未识别到 Oopz 主界面的域搜索框，请确认客户端已登录并显示主界面。' }
            if (-not (Find-Avatar $frame $search)) { throw '已识别域搜索框，请检查客户端顶部的本人头像是否可见。' }
        } finally { $frame.Dispose() }
        Reply $true '已识别 Oopz 主界面的域搜索框和本人头像。'
        return
    }
    $identityVerified = $false
    if ($context.action -in @('identity','share')) {
        $stage = '核验放映账号'
        if ($context.action -eq 'share' -and -not $settings.BroadcastAccountId) {throw '请先在 Oopz 管理中识别并绑定客户端放映账号。'}
        $page = @(Inspect $windowRegion)
        if ($context.locateDomain -and (Find-Line $page '搜索结果')) {
            $entry = Find-VisibleDomainEntry
            if ($entry) { Click $entry } else { Click (Find-Line @(Inspect $toolbar) $searchLabel) }
            $page = @(Inspect $windowRegion)
        }
        if ((Find-Line $page '开始共享') -and (Find-Line $page '共享该程序的声音')) {
            $cancel = Find-Line $page '取消' -exact $true
            if ($cancel) {
                Click $cancel
            } elseif ([ProjectionDesktop]::GetAncestor([ProjectionDesktop]::GetForegroundWindow(), 2) -eq $handle) {
                [ProjectionDesktop]::keybd_event(27, 0, 0, [UIntPtr]::Zero)
                [ProjectionDesktop]::keybd_event(27, 0, 2, [UIntPtr]::Zero)
                Start-Sleep -Milliseconds 300
            }
            $page = @(Inspect $windowRegion)
            if ((Find-Line $page '开始共享') -and (Find-Line $page '共享该程序的声音')) { throw '请关闭当前共享选择框后重试。' }
        }
        $profileOpened = $false
        try {
            if (-not ((Find-Line $page '账号设置' -exact $true) -and (Find-Line $page '个人ID' -exact $true))) {
                $frame = Get-Frame
                try {
                    $search = Find-Line @(Read-Frame $frame $toolbar) $searchLabel
                    $avatar = Find-Avatar $frame $search
                } finally { $frame.Dispose() }
                if (-not $avatar) { throw '未识别到客户端顶部的本人头像。' }
                Click $avatar
                $page = @(Inspect $windowRegion)
            }
            if (-not ((Find-Line $page '账号设置' -exact $true) -and (Find-Line $page '个人ID' -exact $true))) {throw '未打开客户端自己的账号设置，不能确认放映账号身份。'}
            $profileOpened = $true
            $copy = Find-Line $page '复制ID'
            if (-not $copy) {throw '未识别到客户端账号 ID 的复制按钮。'}
            Add-Type -AssemblyName System.Windows.Forms
            $prior = [Windows.Forms.Clipboard]::GetDataObject()
            try {
                [Windows.Forms.Clipboard]::Clear()
                Click $copy
                $accountId = [Windows.Forms.Clipboard]::GetText().Trim()
                if ($accountId -notmatch '^\d{4,20}$') {throw '未能读取客户端账号 ID。'}
            } finally {
                if ($prior) {[Windows.Forms.Clipboard]::SetDataObject($prior,$true)}else{[Windows.Forms.Clipboard]::Clear()}
            }
            if ($context.action -eq 'share' -and $accountId -ne $settings.BroadcastAccountId) {throw '当前客户端账号与绑定的放映账号不同，未进行共享。'}
            $identityVerified = $true
        } finally {
            if ($profileOpened) {
                # The settings menu renders a back arrow next to this label.
                $back = Find-Line @(Inspect (Region 0 $toolbar.Bottom (225*$layoutScale) ($toolbar.Bottom + 43*$layoutScale))) '返回'
                if (-not $back) { throw '未识别到账号设置的返回按钮。' }
                Click $back
            }
        }
        if ($context.action -eq 'identity') {
            @{ok=$true;message='已识别当前客户端放映账号';commands=@();accountId=$accountId} | ConvertTo-Json -Compress
            return
        }
    }

    function Read-DomainView {
        $frame = Get-Frame
        try {
            $top = @(Read-Frame $frame $toolbar)
            $search = Find-Line $top $searchLabel
            $edge = Find-SidebarEdge $frame $search
            $side = if ($edge) { @(Read-Frame $frame (Region 0 $toolbar.Bottom $edge $height)) }
            [pscustomobject]@{top=$top; search=$search; edge=$edge; side=$side; badges=@(Read-DomainBadges $frame $side)}
        } finally { $frame.Dispose() }
    }

    function Find-CurrentDomain($view) {
        $view.badges | Where-Object id -eq $settings.Domain | Select-Object -First 1
    }

    $view = Read-DomainView
    if ($context.action -eq 'discover') {
        $side = $view.side
        $sideWidth = $view.edge
        $id = $view.badges | Sort-Object y | Select-Object -First 1
        if (-not $id) { throw '没有识别到 Oopz 域。请在桌面客户端的频道列表中打开要使用的域。' }
        $domainId = $id.id
        $title = $side | Where-Object { $_.y -lt $id.y -and [Math]::Abs($_.left - $id.left) -lt 75*$layoutScale } | Sort-Object y -Descending | Select-Object -First 1
        $bodyLeft = Region $sideWidth $toolbar.Bottom $width ($toolbar.Bottom + 368*$layoutScale)
        $headings = @(Inspect $bodyLeft)
        $counts = @($side | Where-Object { $_.y -gt $id.y -and $_.key -match '[0-9]{1,3}/[0-9]{1,3}' })
        $voices = foreach ($counter in $counts) {
            $combined = ($counter.text -replace '\s+[0-9]{1,3}\s*/\s*[0-9]{1,3}\s*$', '').Trim()
            if ($combined -match '[\u3400-\u9fffA-Za-z]') { Clean-Label $combined; continue }
            $sameRow = $side | Where-Object { [Math]::Abs($_.y - $counter.y) -le $counter.height/2 -and $_.right -lt $counter.left -and $_.key -match '[\u3400-\u9fffA-Za-z]' } | Select-Object -First 1
            if ($sameRow) { Clean-Label $sameRow.text }
        }
        $textNames = foreach ($entry in $side | Where-Object { $_.y -gt $id.y }) {
            if ($entry.key -eq '主页' -or (($entry.key -notin @($voices | ForEach-Object { Compact $_ })) -and (Find-Line $headings $entry.text -exact $true))) { Clean-Label $entry.text }
        }
        $name = if ($title) { Clean-Label $title.text } else { 'Oopz 域 ' + $domainId }
        Reply $true '已识别桌面客户端当前打开的域和频道。' @() @(@{id=$domainId;name=$name;textChannels=@($textNames | Sort-Object -Unique);voiceChannels=@($voices | Sort-Object -Unique)})
        return
    }
    $domain = Find-CurrentDomain $view
    if (-not $domain) {
        if ($context.locateDomain -and -not $context.readOnly) {
            $stage = '进入指定域'
            $search = $view.search
            if (-not $search) {
                $back = Find-Line $view.top '返回' -exact $true
                if ($back) {
                    Click $back
                    $view = Read-DomainView
                    $domain = Find-CurrentDomain $view
                    $search = $view.search
                }
            }
            if (-not $domain -and -not $search) { throw '未识别到 Oopz 的域搜索入口。' }
            if (-not $domain) {
                Click $search
                if ([ProjectionDesktop]::GetAncestor([ProjectionDesktop]::GetForegroundWindow(), 2) -ne $handle) {
                    throw 'Oopz 尚未取得焦点，无法搜索指定域。'
                }
                [ProjectionDesktop]::keybd_event(17, 0, 0, [UIntPtr]::Zero)
                [ProjectionDesktop]::keybd_event(65, 0, 0, [UIntPtr]::Zero)
                [ProjectionDesktop]::keybd_event(65, 0, 2, [UIntPtr]::Zero)
                [ProjectionDesktop]::keybd_event(17, 0, 2, [UIntPtr]::Zero)
                foreach ($digit in $settings.Domain.ToCharArray()) {
                    [ProjectionDesktop]::keybd_event([byte]$digit, 0, 0, [UIntPtr]::Zero)
                    [ProjectionDesktop]::keybd_event([byte]$digit, 0, 2, [UIntPtr]::Zero)
                }
                [ProjectionDesktop]::keybd_event(13, 0, 0, [UIntPtr]::Zero)
                [ProjectionDesktop]::keybd_event(13, 0, 2, [UIntPtr]::Zero)
                for ($attempt = 0; $attempt -lt 6 -and -not $enter; $attempt++) {
                    Start-Sleep -Milliseconds 350
                    $enter = Find-VisibleDomainEntry
                }
                if (-not $enter) { throw '搜索结果中未找到与配置域 ID 一致的入口。' }
                Click $enter
                for ($attempt = 0; $attempt -lt 4 -and -not $domain; $attempt++) {
                    Start-Sleep -Milliseconds 280
                    $view = Read-DomainView
                    $domain = Find-CurrentDomain $view
                    if ($domain -and (Find-Line @(Inspect $windowRegion) '搜索结果' -exact $true)) { $domain = $null }
                }
                if (-not $domain) { throw '已点击搜索结果，但未确认目标域频道列表已打开。' }
            }
        }
        if (-not $domain) { throw '当前客户端未显示已配置的 Oopz 域。' }
    }
    $sideWidth = $view.edge
    $side = $view.side
    $labelArea = Region 0 $toolbar.Bottom $sideWidth $height
    $labels = $side
    $voice = @(Find-VoiceRow $labels $settings.VoiceChannel | Where-Object { $_.y -gt $domain.y })
    $voice = if ($voice.Count -eq 1) { $voice[0] }
    $text = Find-Line $labels $settings.TextChannel -exact $true
    $body = Region $sideWidth $toolbar.Bottom $width $height
    function Voice-Heading($lines) {
        $room = Compact $settings.VoiceChannel
        $lines | Where-Object {
            $_.left -lt ($sideWidth + 184*$layoutScale) -and ($_.key -eq $room -or ($_.key -replace '^[0o口回〇]', '') -eq $room)
        } | Select-Object -First 1
    }

    if ($context.action -eq 'scan') {
        if (-not $text) { throw '没有识别到配置的 Oopz 文字频道。' }
        $messages = @(Inspect $body)
        $heading = Find-Line $messages $settings.TextChannel -exact $true
        if (-not $heading) {
            if (-not $context.readOnly) { Click $text }
            throw ('尚未定位到文字频道 ' + $settings.TextChannel + ' 的消息区。')
        }
        $composer = $messages | Where-Object { $_.y -gt ($height * .72) -and $_.key -eq (Compact ('发送至频道 ' + $settings.TextChannel)) } | Select-Object -First 1
        $limit = if ($composer) { $composer.y - 16 } else { $height - 60 }
        $commands = foreach ($line in $messages | Where-Object { $_.y -gt $heading.y -and $_.y -lt $limit -and $_.x -lt ($width - 190) } | Sort-Object y) {
            $normalized = Clean-Label $line.text.Normalize([Text.NormalizationForm]::FormKC)
            if ($normalized.StartsWith('%') -and $normalized.Length -le 610) { $normalized }
        }
        Reply $true '正在监听文字频道' @($commands)
        return
    }

    $header = Region $sideWidth $toolbar.Bottom $width ($toolbar.Bottom + 72*$layoutScale)

    function Read-SelectedLabels([Drawing.Bitmap]$frame, [Drawing.Rectangle]$area) {
        $marks = [ProjectionDesktop]::Marks($frame, $area, $true) | Where-Object {
            $_.Width -ge 24*$layoutScale -and $_.Height -ge 13*$layoutScale -and
            $_.Width -le 310*$layoutScale -and $_.Height -le 58*$layoutScale
        }
        foreach ($mark in $marks) {
            $crop = $frame.Clone($mark, $frame.PixelFormat)
            try {
                for ($x = 0; $x -lt $crop.Width; $x++) {
                    for ($y = 0; $y -lt $crop.Height; $y++) {
                        $p = $crop.GetPixel($x, $y)
                        $ink = $p.R -gt 145 -and $p.G -gt 180 -and $p.B -gt 210
                        $crop.SetPixel($x, $y, $(if ($ink) {[Drawing.Color]::Black} else {[Drawing.Color]::White}))
                    }
                }
                foreach ($line in @(Read-Frame $crop ([Drawing.Rectangle]::new(0,0,$crop.Width,$crop.Height)))) {
                    $line.left += $mark.X; $line.right += $mark.X; $line.x += $mark.X; $line.y += $mark.Y
                    foreach ($word in $line.words) {$word.left += $mark.X; $word.right += $mark.X; $word.y += $mark.Y}
                    $line
                }
            } finally { $crop.Dispose() }
        }
    }

    function Read-ShareOptions {
        $frame = Get-Frame
        try {
            $options = @(Read-Text $frame $windowRegion)
            $options
            $sound = Find-Line $options '共享该程序的声音'
            if ($sound -and (-not ((Find-Line $options '1080p') -and (Find-Line $options '60帧') -and (Find-Line $options '开始共享')))) {
                # OCR can omit the white text inside blue selected buttons.
                $area = Region ($sound.left - 65*$layoutScale) ($sound.y - 310*$layoutScale) ($sound.right + 260*$layoutScale) ($sound.y + 130*$layoutScale)
                Read-SelectedLabels $frame $area
            }
        } finally { $frame.Dispose() }
    }

    function Find-StopIcon {
        $rail = Region $sideWidth $toolbar.Bottom ($sideWidth + 182*$layoutScale) $height
        $frame = Get-Frame
        try {
            $status = Read-Text $frame $rail | Where-Object { $_.key -match '1080p|60帧|发起端' } | Select-Object -First 1
            if (-not $status) { return }
            # OCR sometimes merges the monitor icon into the same line as the quality badges.
            $area = Region $sideWidth ($status.y - 12*$layoutScale) $status.right ($status.y + 12*$layoutScale)
            $icons = [ProjectionDesktop]::Marks($frame, $area, $false) | Where-Object {
                $_.Width -ge 10*$layoutScale -and $_.Width -le 24*$layoutScale -and
                $_.Height -ge 8*$layoutScale -and $_.Height -le 22*$layoutScale -and
                $_.Top -lt $status.y -and $_.Bottom -gt $status.y
            } | Sort-Object Left
        } finally { $frame.Dispose() }
        foreach ($icon in $icons) {
            $point = Center $icon
            Click $point -MoveOnly
            $tooltip = Region ($icon.Left - 47*$layoutScale) ($icon.Top - 48*$layoutScale) ($icon.Right + 47*$layoutScale) $icon.Top
            $hint = @(Inspect $tooltip)
            if ((Find-Line $hint '停止共享' -exact $true) -or (Find-Line $hint '结束共享' -exact $true)) { return $point }
        }
    }

    if ($context.action -eq 'stop') {
        $stop = Find-StopIcon
        if (-not $stop) {
            $preview = @(Inspect $windowRegion)
            $stop = Find-Line $preview '停止共享'
            if (-not $stop) { $stop = Find-Line $preview '结束共享' }
        }
        if (-not $stop) { throw '当前 Oopz 界面没有识别到停止共享按钮。' }
        Click $stop
        for ($attempt = 0; $attempt -lt 3 -and -not $ended; $attempt++) {
            Start-Sleep -Milliseconds 250
            $head = @(Inspect $header)
            $ended = (Voice-Heading $head) -and (Find-Line $head '屏幕共享')
        }
        if (-not $ended) { throw '已点击停止共享，但未确认 Oopz 回到语音频道。' }
        Reply $true '已结束共享'
        return
    }

    if (-not $voice) { throw ('未找到唯一可操作的语音频道 ' + $settings.VoiceChannel + '。') }
    $playerHandle = [IntPtr]$context.player
    if ($context.action -ne 'share' -or -not [ProjectionDesktop]::IsWindow($playerHandle)) { throw '独立播放器窗口尚未就绪。' }
    if ([ProjectionDesktop]::IsIconic($playerHandle) -or -not [ProjectionDesktop]::IsWindowVisible($playerHandle)) {
        throw '播放器窗口已隐藏或最小化，无法作为共享来源。'
    }
    $stage = '进入语音频道'
    $head = @(Inspect $header)
    function In-VoiceRoom($lines, $sidebar, $ownControls = @()) {
        if (-not $identityVerified) { return $false }
        if (-not (Voice-Heading $lines)) { return $false }
        $account = Find-Line $sidebar $settings.BroadcastAccount -exact $true
        if ($account -and $account.y -gt $voice.y -and $account.left -gt ($voice.left + 7*$layoutScale)) { return $true }
        # Oopz renders this speaking-mode control only on the current user's card.
        # Coloured display names can be unreadable to OCR even after a successful join.
        return [bool](Find-Line $ownControls '自由发言' -exact $true)
    }
    function Find-SelfShare($lines) {
        $own = Find-Line $lines '自由发言' -exact $true
        if (-not $own) { return $null }
        $near = @($lines | Where-Object { $_.y -lt $own.y -and $_.y -gt ($own.y - 115*$layoutScale) -and [Math]::Abs($_.x - $own.x) -lt 168*$layoutScale })
        $entry = Find-Line $near '屏幕共享'
        if (-not $entry) { $entry = Find-Line $near '分享屏幕' }
        return $entry
    }
    $ownControls = @(Inspect $body)
    for ($attempt = 0; $attempt -lt 2 -and -not (In-VoiceRoom $head $labels $ownControls); $attempt++) {
        Click $voice -Twice
        Start-Sleep -Milliseconds 950
        $head = @(Inspect $header)
        $labels = @(Inspect $labelArea)
        $ownControls = @(Inspect $body)
        if (-not (In-VoiceRoom $head $labels $ownControls)) {
            $visibleVoice = @(Find-VoiceRow $labels $settings.VoiceChannel | Where-Object { $_.y -gt $domain.y })
            if ($visibleVoice.Count -ne 1) { break }
            $voice = $visibleVoice[0]
        }
    }
    if (-not (In-VoiceRoom $head $labels $ownControls)) { throw '没有在指定语音频道确认放映账号已入房。' }
    $stage = '打开屏幕共享'
    $share = Find-SelfShare $ownControls
    if (-not $share) {
        $own = Find-Line $ownControls '自由发言' -exact $true
        if ($own) {
            # The overlay text on the avatar can disappear in a broad OCR pass.
            $card = Region ($own.left - 24*$layoutScale) ($own.y - 117*$layoutScale) ($own.x + 194*$layoutScale) ($own.y + 18*$layoutScale)
            $share = Find-SelfShare @(Inspect $card)
        }
    }
    if (-not $share) { throw '本人头像卡片尚未显示屏幕共享入口。' }
    Click $share
    for ($attempt = 0; $attempt -lt 4; $attempt++) {
        Start-Sleep -Milliseconds 180
        $options = @(Read-ShareOptions)
        $programGrid = Find-ShareProgramGrid $options
        if ($programGrid) { break }
    }
    if (-not $programGrid) { throw '未识别到共享选择框中的程序列表，请检查 Oopz 是否有提示弹窗。' }
    if ($programGrid.Tab) { Click $programGrid.Tab }
    $source = Find-PlayerInGrid $programGrid.Area
    if (-not $source) { throw '已查找共享程序列表，未找到 Oopz放映员 · 播放器。' }
    $options = @(Read-ShareOptions)
    if (-not (Find-Line $options '开始共享')) { throw '共享选择框尚未识别到开始共享按钮。' }
    if (-not (Find-Line $options '共享该程序的声音')) { throw '共享选择框尚未识别到程序声音设置。' }
    $frame = Get-Frame
    try { $preview = Find-PlayerPreview $frame $source } finally { $frame.Dispose() }
    Click $(if ($preview) { $preview } else { $source })
    $frame = Get-Frame
    try {
        $area = Region ($source.x - 100*$layoutScale) ($source.y - 55*$layoutScale) ($source.x + 100*$layoutScale) ($source.y + 15*$layoutScale)
        $selected = [ProjectionDesktop]::Marks($frame, $area, $true) | Where-Object {
            $_.Width -ge 90*$layoutScale -and $_.Left -lt $source.x -and $_.Right -gt $source.x
        } | Select-Object -First 1
        if (-not $selected) { throw '尚未确认放映员播放器的共享选框。' }
    } finally { $frame.Dispose() }
    $stage = '确认播放器与 1080p60'
    $options = @(Read-ShareOptions)
    $size = Find-Line $options '1080p'
    $fps = Find-Line $options '60帧'
    if (-not ($size -and $fps)) { throw '当前 Oopz 设置未显示 1080p60。' }
    Click $size
    $fps = Find-Line @(Read-ShareOptions) '60帧'
    Click $fps
    $options = @(Read-ShareOptions)
    $size = Find-Line $options '1080p'
    $fps = Find-Line $options '60帧'
    $sound = Find-Line $options '共享该程序的声音'
    $start = Find-Line $options '开始共享'
    if (-not ($sound -and $start)) { throw '未确认程序声音设置与开始按钮。' }
    function Is-SelectedOption($frame, $label) {
        if (-not $label) { return $false }
        $area = Region ($label.left - 18*$layoutScale) ($label.y - 19*$layoutScale) ($label.right + 18*$layoutScale) ($label.y + 19*$layoutScale)
        return [bool]([ProjectionDesktop]::Marks($frame, $area, $true) | Where-Object {
            $_.Left -le $label.left -and $_.Right -ge $label.right -and $_.Top -lt $label.y -and $_.Bottom -gt $label.y
        } | Select-Object -First 1)
    }
    function Find-SoundCheckbox($frame, $label, [bool]$selectedOnly) {
        $area = Region ($label.left - 52*$layoutScale) ($label.y - 14*$layoutScale) ($label.left - 2*$layoutScale) ($label.y + 14*$layoutScale)
        $mark = [ProjectionDesktop]::Marks($frame, $area, $selectedOnly) | Where-Object {
            $_.Width -ge 9*$layoutScale -and $_.Height -ge 9*$layoutScale -and $_.Height -le 23*$layoutScale -and
            $_.Width -le 35*$layoutScale -and $_.Top -lt $label.y -and $_.Bottom -gt $label.y
        } | Sort-Object Right -Descending | Select-Object -First 1
        if ($mark) { Center $mark }
    }
    $frame = Get-Frame
    try {
        if (-not ((Is-SelectedOption $frame $size) -and (Is-SelectedOption $frame $fps))) { throw 'Oopz 没有接受 1080p60，已暂停共享。' }
        $soundOn = Find-SoundCheckbox $frame $sound $true
        $radio = if (-not $soundOn) { Find-SoundCheckbox $frame $sound $false }
    } finally { $frame.Dispose() }
    if (-not $soundOn) {
        if (-not $radio) { throw '未识别到共享程序声音的勾选框。' }
        Click $radio
        $options = @(Read-ShareOptions)
        $sound = Find-Line $options '共享该程序的声音'
        $start = Find-Line $options '开始共享'
        $frame = Get-Frame
        try { if (-not $sound -or -not (Find-SoundCheckbox $frame $sound $true)) { throw '无法确认程序声音已勾选。' } } finally { $frame.Dispose() }
    }
    Click $start
    $stage = '确认共享已启动'
    Start-Sleep -Milliseconds 1200
    $after = @(Read-ShareOptions)
    if ((Find-Line $after '开始共享') -and (Find-Line $after '共享该程序的声音')) { throw 'Oopz 仍停留在共享选择界面。' }
    if (Find-Line @(Inspect $header) '屏幕共享') { throw 'Oopz 仍显示开播前的房间工具栏，未确认共享启动。' }
    Reply $true ('已进入 ' + $settings.VoiceChannel + '，开始共享播放器窗口和程序声音，已选 1080p60。')
} catch {
    $message = $_.Exception.Message
    if ($stage) { $message = $stage + ' · ' + $message }
    Reply $false $message
} finally {
    if ($dpiContext) { [void][ProjectionDesktop]::SetThreadDpiAwarenessContext($dpiContext) }
}
