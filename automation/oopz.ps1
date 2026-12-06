$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$context = ConvertFrom-Json $env:OOPZ_PROJECTION_CONTEXT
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
    Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class ProjectionDesktop {
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct Pt { public int X, Y; }
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr wnd, IntPtr hdc, uint flags);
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
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extra);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr wnd, int attr, out Rect r, int size);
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
    $client = Get-Process -Name oopz -ErrorAction SilentlyContinue | Where-Object MainWindowHandle -ne 0 | Select-Object -First 1
    if (-not $client) { throw '正在等待 Oopz 客户端窗口。' }
    $handle = $client.MainWindowHandle
    if ([ProjectionDesktop]::IsIconic($handle) -and -not $context.readOnly) {
        [void][ProjectionDesktop]::ShowWindow($handle, 4)
        Start-Sleep -Milliseconds 220
        if ([ProjectionDesktop]::IsIconic($handle)) { [void][ProjectionDesktop]::ShowWindow($handle, 9) }
    }
    if ([ProjectionDesktop]::IsIconic($handle)) { throw 'Oopz 已最小化，暂时无法识别频道。' }
    $bounds = [ProjectionDesktop+Rect]::new()
    if ([ProjectionDesktop]::DwmGetWindowAttribute($handle, 9, [ref]$bounds, 16) -ne 0) { throw '未读取到 Oopz 窗口位置。' }
    $width = $bounds.Right - $bounds.Left
    $height = $bounds.Bottom - $bounds.Top
    if ($width -lt 900 -or $height -lt 660) { throw 'Oopz 窗口太小，暂时无法识别频道。' }

    function Get-Frame {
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

    function Read-Frame([Drawing.Bitmap]$frame, [Drawing.Rectangle]$region) {
        $file = Join-Path ([IO.Path]::GetTempPath()) ('oopz-projection-' + [guid]::NewGuid().ToString('N') + '.png')
        $bitmap = $frame.Clone($region, $frame.PixelFormat)
        $scale = [Math]::Min(2.3, 2400.0 / [Math]::Max($region.Width, $region.Height))
        $full = [Drawing.Bitmap]::new($bitmap, [Drawing.Size]::new([int]($region.Width * $scale), [int]($region.Height * $scale)))
        try {
            $full.Save($file, [Drawing.Imaging.ImageFormat]::Png)
            $storage = Await-WinRt ([Windows.Storage.StorageFile]::GetFileFromPathAsync($file)) ([Windows.Storage.StorageFile])
            $stream = Await-WinRt ($storage.OpenReadAsync()) ([Windows.Storage.Streams.IRandomAccessStreamWithContentType])
            try {
                $decoder = Await-WinRt ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($stream)) ([Windows.Graphics.Imaging.BitmapDecoder])
                $software = Await-WinRt ($decoder.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
                try { $found = Await-WinRt ($engine.RecognizeAsync($software)) ([Windows.Media.Ocr.OcrResult]) } finally { $software.Dispose() }
            } finally { $stream.Dispose() }
            foreach ($line in $found.Lines) {
                $words = @($line.Words)
                if (-not $words.Count) { continue }
                $first = $words[0].BoundingRect
                $last = $words[-1].BoundingRect
                $segments = @($words | ForEach-Object {
                    $r = $_.BoundingRect
                    [pscustomobject]@{ key = Compact $_.Text; left = ($region.X + $r.X / $scale); right = ($region.X + ($r.X + $r.Width) / $scale); y = ($region.Y + ($r.Y + $r.Height/2) / $scale) }
                })
                [pscustomobject]@{ text = $line.Text; key = Compact $line.Text; words = $segments; left = [int]($region.X + $first.X / $scale); x = [int]($region.X + ($first.X + $last.X + $last.Width) / (2 * $scale)); y = [int]($region.Y + ($first.Y + $first.Height/2) / $scale) }
            }
        } finally { $full.Dispose(); $bitmap.Dispose(); if ([IO.File]::Exists($file)) { [IO.File]::Delete($file) } }
    }

    function Inspect([Drawing.Rectangle]$region) {
        $frame = Get-Frame
        try { @(Read-Frame $frame $region) } finally { $frame.Dispose() }
    }

    function Inspect-BlueLabel([Drawing.Rectangle]$region) {
        $frame = Get-Frame
        $crop = $frame.Clone($region, $frame.PixelFormat)
        try {
            # White text on Oopz's selected blue button is often omitted by Windows OCR.
            for ($x = 0; $x -lt $crop.Width; $x++) {
                for ($y = 0; $y -lt $crop.Height; $y++) {
                    $p = $crop.GetPixel($x, $y)
                    $ink = $p.R -gt 145 -and $p.G -gt 180 -and $p.B -gt 210
                    $crop.SetPixel($x, $y, $(if ($ink) {[Drawing.Color]::Black} else {[Drawing.Color]::White}))
                }
            }
            foreach ($line in @(Read-Frame $crop ([Drawing.Rectangle]::new(0,0,$crop.Width,$crop.Height)))) {
                $line.left += $region.X; $line.x += $region.X; $line.y += $region.Y
                foreach ($word in $line.words) {$word.left += $region.X; $word.right += $region.X; $word.y += $region.Y}
                $line
            }
        } finally {$crop.Dispose(); $frame.Dispose()}
    }

    function Find-Line($lines, [string]$needle, [bool]$exact = $false) {
        $key = Compact $needle
        if (-not $key) { return $null }
        $line = $lines | Where-Object { if ($exact) { $_.key -eq $key } else { $_.key.Contains($key) } } | Select-Object -First 1
        if (-not $line) { return $null }
        # OCR may merge adjacent buttons. Locate the matching words, not the entire line's centre.
        for ($start = 0; $start -lt $line.words.Count; $start++) {
            $joined = ''
            for ($end = $start; $end -lt $line.words.Count; $end++) {
                $joined += $line.words[$end].key
                if ($joined -eq $key) {
                    return [pscustomobject]@{ key = $key; text = $needle; left = [int]$line.words[$start].left; x = [int](($line.words[$start].left + $line.words[$end].right)/2); y = [int]$line.words[$start].y }
                }
                if ($joined.Length -ge $key.Length) { break }
            }
        }
        return $line
    }

    function Click($where, [int]$dx = 0, [int]$dy = 0, [switch]$Twice) {
        if (-not $where) { throw '没有找到要操作的 Oopz 控件。' }
        $point = [ProjectionDesktop+Pt]::new()
        $point.X = $bounds.Left + $where.x + $dx
        $point.Y = $bounds.Top + $where.y + $dy
        $raised = $false
        # DWM and OCR use physical pixels. PowerShell otherwise hit-tests in its virtualized desktop coordinates.
        $dpi = [ProjectionDesktop]::SetThreadDpiAwarenessContext([IntPtr](-4))
        try {
            if ([ProjectionDesktop]::GetAncestor([ProjectionDesktop]::WindowFromPhysicalPoint($point), 2) -ne $handle) {
                $raised = [ProjectionDesktop]::SetWindowPos($handle, [IntPtr](-1), 0, 0, 0, 0, 0x13)
                Start-Sleep -Milliseconds 175
            }
            if ([ProjectionDesktop]::GetAncestor([ProjectionDesktop]::WindowFromPhysicalPoint($point), 2) -ne $handle) { throw 'Oopz 控件被其他窗口遮挡。' }
            if (-not [ProjectionDesktop]::SetPhysicalCursorPos($point.X, $point.Y)) { throw 'Windows 没有接受 Oopz 控件位置。' }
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
                        return [pscustomobject]@{left=[int]$line.words[$start].left;x=[int](($line.words[$start].left+$line.words[$end].right)/2);y=[int]$line.words[$start].y}
                    }
                    if ($joined.Length -gt 10) {break}
                }
            }
            if (($line.key -replace '[·•.・]', '') -eq 'oopz放映员播放器') {return $line}
        }
        return $null
    }

    $identityVerified = $false
    if ($context.action -in @('identity','share')) {
        $stage = '核验放映账号'
        if ($context.action -eq 'share' -and -not $settings.BroadcastAccountId) {throw '请先在 Oopz 管理中识别并绑定客户端放映账号。'}
        $openDialog = @(Inspect ([Drawing.Rectangle]::new(300,260,[Math]::Min(1040,$width-300),[Math]::Min(720,$height-260))))
        if (Find-Line $openDialog '开始共享') {Click ([pscustomobject]@{x=[int](($width+1016)/2)-40;y=[int](($height-710)/2)+31})}
        $profileOpened = $false
        try {
            $profileHead = @(Inspect ([Drawing.Rectangle]::new(340,75,420,70)))
            if (-not (Find-Line $profileHead '账号设置')) {Click ([pscustomobject]@{x=347;y=38}); Start-Sleep -Milliseconds 250}
            $profileHead = @(Inspect ([Drawing.Rectangle]::new(340,75,420,70)))
            if (-not (Find-Line $profileHead '账号设置')) {throw '未打开客户端自己的账号设置，不能确认放映账号身份。'}
            $profileOpened = $true
            $profile = @(Inspect ([Drawing.Rectangle]::new(735,200,[Math]::Min(340,$width-735),215)))
            $copy = Find-Line $profile '复制ID'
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
        } finally {if ($profileOpened) {Click ([pscustomobject]@{x=126;y=101}); Start-Sleep -Milliseconds 250}}
        if ($context.action -eq 'identity') {
            @{ok=$true;message='已识别当前客户端放映账号';commands=@();accountId=$accountId} | ConvertTo-Json -Compress
            return
        }
    }

    $sideWidth = [Math]::Min(395, [int]($width * .33))
    $left = [Drawing.Rectangle]::new(65, 75, $sideWidth - 65, [Math]::Min(1100, $height - 75))
    $side = @(Inspect $left)
    $badge = [Drawing.Rectangle]::new(88, 122, [Math]::Min($sideWidth - 88, 300), 70)
    if ($context.action -eq 'discover') {
        $title = $side | Where-Object { $_.y -ge 89 -and $_.y -le 124 -and $_.left -ge 82 } | Sort-Object { $_.key.Length } -Descending | Select-Object -First 1
        $id = @($side) + @(Inspect $badge) | Where-Object { $_.y -lt 203 -and $_.key -match '(?:id[^0-9]*)?[0-9]{6,24}' } | Select-Object -First 1
        if (-not $id -or $id.key -notmatch '[0-9]{6,24}') { throw '没有识别到 Oopz 域。请在内置网页或桌面客户端的频道列表中打开要使用的域。' }
        $domainId = $Matches[0]
        $bodyLeft = [Drawing.Rectangle]::new($sideWidth, 67, [Math]::Min(445, $width - $sideWidth), [Math]::Min(460, $height - 67))
        $headings = @(Inspect $bodyLeft)
        $names = @(Inspect ([Drawing.Rectangle]::new(124, 205, [Math]::Min($sideWidth - 199, 187), [Math]::Min(880, $height - 205))))
        $counts = @($side | Where-Object { $_.y -gt 211 -and $_.key -match '[0-9]{1,3}/[0-9]{1,3}' })
        $voices = foreach ($counter in $counts) {
            $named = $names | Where-Object { [Math]::Abs($_.y - $counter.y) -le 10 -and $_.key -match '[\u3400-\u9fffA-Za-z]' } | Sort-Object { [Math]::Abs($_.y - $counter.y) } | Select-Object -First 1
            if ($named) { Clean-Label $named.text; continue }
            $combined = ($counter.text -replace '\s+[0-9]{1,3}\s*/\s*[0-9]{1,3}\s*$', '').Trim()
            if ($combined -match '[\u3400-\u9fffA-Za-z]') { Clean-Label $combined; continue }
            $sameRow = $side | Where-Object { [Math]::Abs($_.y - $counter.y) -lt 8 -and $_.left -lt $sideWidth - 93 -and $_.key -match '[\u3400-\u9fffA-Za-z]' } | Select-Object -First 1
            if ($sameRow) { Clean-Label $sameRow.text }
        }
        $textNames = foreach ($entry in $side | Where-Object { $_.y -gt 205 -and $_.left -lt ($sideWidth - 110) }) {
            if ($entry.key -eq '主页' -or (($entry.key -notin @($voices | ForEach-Object { Compact $_ })) -and (Find-Line $headings $entry.text -exact $true))) { Clean-Label $entry.text }
        }
        $name = if ($title) { Clean-Label $title.text } else { 'Oopz 域 ' + $domainId }
        Reply $true '已识别桌面客户端当前打开的域和频道。' @() @(@{id=$domainId;name=$name;textChannels=@($textNames | Sort-Object -Unique);voiceChannels=@($voices | Sort-Object -Unique)})
        return
    }
    if (-not ((Find-Line $side $settings.Domain) -or (Find-Line @(Inspect $badge) $settings.Domain))) {
        if ($context.locateDomain -and -not $context.readOnly) {
            $top = @(Inspect ([Drawing.Rectangle]::new(5, 6, [Math]::Min($width - 5, 1050), 59)))
            $search = Find-Line $top '搜索你感兴趣的域'
            if ($search) {
                Click $search
                if ([ProjectionDesktop]::GetAncestor([ProjectionDesktop]::GetForegroundWindow(), 2) -eq $handle) {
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
                    Start-Sleep -Milliseconds 1100
                    $lookup = @(Inspect ([Drawing.Rectangle]::new($sideWidth, 90, [Math]::Min(1250, $width - $sideWidth), [Math]::Min($height - 90,740))))
                    $hit = Find-Line $lookup $settings.Domain
                    if ($hit) {
                        $enter = $lookup | Where-Object { [Math]::Abs($_.y - $hit.y) -lt 63 -and $_.key -match '进入域|前往域' } | Select-Object -First 1
                        if ($enter) { Click $enter; throw '已打开保存的 Oopz 域，正在识别频道。' }
                    }
                }
            } else {
                $frame = Get-Frame
                try {
                    $back = 0
                    for ($x = 12; $x -le 23; $x++) { for ($y = 17; $y -le 31; $y++) {
                        if ($frame.GetPixel($x, $y).GetBrightness() -gt .29) { $back++ }
                    } }
                    $viewOnly = $back -ge 3 -and $back -le 35 -and $frame.GetPixel(70, 62).GetBrightness() -lt .10 -and $top.Count -gt 0
                } finally { $frame.Dispose() }
                if ($viewOnly) { Click ([pscustomobject]@{x=17;y=24}); throw '已返回 Oopz 频道视图，正在定位已保存的域。' }
            }
        }
        throw ('正在定位已保存的 Oopz 域 ' + $settings.Domain + '。')
    }
    # The wide OCR pass may include the channel icon as a leading character.
    $labelArea = [Drawing.Rectangle]::new(126, 170, ($sideWidth - 148), [Math]::Min(1020, $height - 170))
    $labels = @(Inspect $labelArea)
    $voice = Find-Line $labels $settings.VoiceChannel -exact $true
    if (-not $voice) { $voice = Find-Line $side $settings.VoiceChannel }
    $text = Find-Line $labels $settings.TextChannel -exact $true
    $body = [Drawing.Rectangle]::new($sideWidth, 62, [Math]::Min(2010, $width - $sideWidth), [Math]::Min(1480, $height - 62))
    function Voice-Heading($lines) {
        $room = Compact $settings.VoiceChannel
        $lines | Where-Object {
            $_.left -lt ($sideWidth + 230) -and ($_.key.StartsWith($room) -or (($_.key -replace '^[0o口回〇]', '').StartsWith($room)))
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

    if (-not $voice) { throw ('未找到语音频道 ' + $settings.VoiceChannel + '。') }
    $header = [Drawing.Rectangle]::new($sideWidth, 65, [Math]::Min(2000, $width - $sideWidth), 78)
    $dialog = [Drawing.Rectangle]::new([int](($width - 1016)/2), [int](($height - 710)/2), 1016, 710)
    function Read-ShareOptions {
        $frame = Get-Frame
        try {
            # Separate thumbnail captions from settings so OCR cannot merge columns.
            @(Read-Frame $frame ([Drawing.Rectangle]::new($dialog.X+20,$dialog.Y+140,616,500)))
            @(Read-Frame $frame ([Drawing.Rectangle]::new($dialog.X+650,$dialog.Y+140,345,555)))
        } finally {$frame.Dispose()}
    }
    if ($context.action -eq 'stop') {
        $preview = @(Inspect $body)
        if (-not ((Find-Line $preview '发起端') -or (Find-Line $preview '停止共享') -or (Find-Line $preview '结束共享'))) { throw '未能确认当前共享属于放映账号。' }
        $stop = Find-Line $preview '停止共享'
        if (-not $stop) { $stop = Find-Line $preview '结束共享' }
        if ($stop) { Click $stop; Reply $true '已结束共享'; return }
        if ($width -ne 1653) { throw '当前窗口布局下没有识别到结束共享控件。' }
        Click ([pscustomobject]@{x=291;y=38}); Start-Sleep -Milliseconds 550; Click $voice
        Reply $true '已结束共享并恢复房间'
        return
    }

    if ($context.action -ne 'share' -or -not [ProjectionDesktop]::IsWindow([IntPtr]$context.player)) { throw '独立播放器窗口尚未就绪。' }
    $stage = '进入语音频道'
    $head = @(Inspect $header)
    function In-VoiceRoom($lines, $sidebar, $ownControls = @()) {
        if (-not $identityVerified) { return $false }
        if (-not (Voice-Heading $lines)) { return $false }
        $account = Find-Line $sidebar $settings.BroadcastAccount -exact $true
        if ($account -and $account.y -gt $voice.y -and $account.left -gt ($voice.left + 9)) { return $true }
        # Oopz renders this speaking-mode control only on the current user's card.
        # Coloured display names can be unreadable to OCR even after a successful join.
        return [bool](Find-Line $ownControls '自由发言' -exact $true)
    }
    function Find-SelfShare($lines) {
        $own = Find-Line $lines '自由发言' -exact $true
        if (-not $own) { return $null }
        $near = @($lines | Where-Object { $_.y -lt $own.y -and $_.y -gt ($own.y - 140) -and [Math]::Abs($_.x - $own.x) -lt 210 })
        $entry = Find-Line $near '屏幕共享'
        if (-not $entry) { $entry = Find-Line $near '分享屏幕' }
        return $entry
    }
    $selfCard = [Drawing.Rectangle]::new($sideWidth, 300, [Math]::Min(430, $width - $sideWidth), [Math]::Min(190, $height - 300))
    $ownControls = @(Inspect $selfCard)
    if (-not (In-VoiceRoom $head $labels $ownControls)) {
        Click $voice -Twice
        Start-Sleep -Milliseconds 950
        $head = @(Inspect $header)
        $labels = @(Inspect $labelArea)
        $ownControls = @(Inspect $selfCard)
        if (-not (In-VoiceRoom $head $labels $ownControls)) {
            Click $voice -Twice
            Start-Sleep -Milliseconds 700
            $head = @(Inspect $header)
            $labels = @(Inspect $labelArea)
            $ownControls = @(Inspect $selfCard)
        }
    }
    if (-not (In-VoiceRoom $head $labels $ownControls)) { throw '没有在指定语音频道确认放映账号已入房。' }
    $stage = '打开屏幕共享'
    $share = Find-SelfShare $ownControls
    if (-not $share) { throw '本人头像卡片尚未显示屏幕共享入口。' }
    Click $share
    for ($attempt = 0; $attempt -lt 4; $attempt++) {
        Start-Sleep -Milliseconds 180
        $options = @(Read-ShareOptions)
        $source = Find-PlayerSource $options
        if ($source -and (Find-Line $options '开始共享') -and (Find-Line $options '共享该程序的声音')) {break}
    }
    if (-not $source) { throw '共享列表尚未识别到 Oopz放映员 · 播放器。' }
    if (-not (Find-Line $options '开始共享')) { throw '共享选择框尚未识别到开始共享按钮。' }
    if (-not (Find-Line $options '共享该程序的声音')) { throw '共享选择框尚未识别到程序声音设置。' }
    Click $source 0 -49
    $frame = Get-Frame
    try {
        $selected = $false
        for ($offset = -44; $offset -le -15 -and -not $selected; $offset++) {
            $blue = 0
            for ($dx = -92; $dx -le 92; $dx += 4) {
                $marker = $frame.GetPixel($source.x + $dx, $source.y + $offset)
                if ($marker.B -gt $marker.R + 65 -and $marker.G -gt $marker.R + 32) { $blue++ }
            }
            if ($blue -ge 30) { $selected = $true }
        }
        if (-not $selected) { throw '尚未确认放映员播放器的共享选框。' }
    } finally { $frame.Dispose() }
    $stage = '确认播放器与 1080p60'
    $options = @(Read-ShareOptions)
    $size = Find-Line $options '1080p'
    $fps = Find-Line $options '60帧'
    if (-not $fps -and $size) {
        $lowSize = Find-Line $options '720p'
        $lowFps = Find-Line $options '15帧'
        if ($lowSize -and $lowFps) {
            $step = $size.x - $lowSize.x
            if ($step -gt 80 -and $step -lt 130) {
                $candidate = [Drawing.Rectangle]::new([int]($lowFps.x + 2*$step - 35), [int]($lowFps.y - 17), 70, 34)
                $fps = Find-Line @(Inspect-BlueLabel $candidate) '60帧'
            }
        }
    }
    if (-not ($size -and $fps)) { throw '当前 Oopz 设置未显示 1080p60。' }
    Click $size; Click $fps
    $options = @(Read-ShareOptions)
    $sound = Find-Line $options '共享该程序的声音'
    $start = Find-Line $options '开始共享'
    if (-not ($sound -and $start)) { throw '未确认程序声音设置与开始按钮。' }
    function Is-Blue($frame, $marker, [int]$before, [int]$after) {
        $count = 0
        for ($dx = $before; $dx -le $after; $dx += 3) {
            for ($dy = -10; $dy -le 10; $dy += 3) {
                $p = $frame.GetPixel($marker.x + $dx, $marker.y + $dy)
                if ($p.B -gt $p.R + 50 -and $p.G -gt $p.R + 23) { $count++ }
            }
        }
        return $count -gt 8
    }
    $radio = [pscustomobject]@{x=($sound.left-18); y=$sound.y}
    $frame = Get-Frame
    try {
        if (-not ((Is-Blue $frame $size -34 34) -and (Is-Blue $frame $fps -30 30))) { throw 'Oopz 没有接受 1080p60，已暂停共享。' }
        $soundOn = Is-Blue $frame $radio -8 8
    } finally { $frame.Dispose() }
    if (-not $soundOn) {
        Click $radio
        $frame = Get-Frame
        try { if (-not (Is-Blue $frame $radio -8 8)) { throw '无法确认程序声音已勾选。' } } finally { $frame.Dispose() }
    }
    Click $start
    $stage = '确认共享已启动'
    Start-Sleep -Milliseconds 1200
    if (Find-Line @(Inspect $dialog) '开始共享') { throw 'Oopz 仍停留在共享选择界面。' }
    if (Find-Line @(Inspect $header) '屏幕共享') { throw 'Oopz 仍显示开播前的房间工具栏，未确认共享启动。' }
    Reply $true ('已进入 ' + $settings.VoiceChannel + '，开始共享播放器窗口和程序声音，已选 1080p60。')
} catch {
    $message = $_.Exception.Message
    if ($stage) { $message = $stage + ' · ' + $message }
    Reply $false $message
}
