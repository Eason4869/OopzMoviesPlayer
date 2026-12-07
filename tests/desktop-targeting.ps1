$ErrorActionPreference = 'Stop'
$source = Get-Content (Join-Path $PSScriptRoot '../automation/oopz.ps1') -Raw -Encoding utf8
$parseErrors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseInput($source, [ref]$null, [ref]$parseErrors)
if ($parseErrors.Count) { throw ($parseErrors | Out-String) }
$functions = @('Compact', 'Find-Line', 'Find-VoiceRow', 'Voice-Heading', 'In-VoiceRoom', 'Find-PlayerSource', 'Find-SelfShare', 'Find-DomainEntry',
    'Region', 'Center', 'Find-SidebarEdge', 'Find-Avatar', 'Find-PlayerPreview', 'Is-SelectedOption', 'Find-SoundCheckbox',
    'Find-ShareProgramGrid', 'Find-PlayerInGrid')
foreach ($name in $functions) {
    $function = $ast.Find({param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name}, $true)
    Invoke-Expression $function.Extent.Text
}
$line = [pscustomobject]@{
    key='屏幕共享播放伴奏'; text='屏幕共享 播放伴奏'; x=1515; y=105; left=1420
    words=@(
        [pscustomobject]@{key='屏幕';left=1420;right=1450;y=105},
        [pscustomobject]@{key='共享';left=1450;right=1480;y=105},
        [pscustomobject]@{key='播放伴奏';left=1540;right=1620;y=105}
    )
}
$hit = Find-Line @($line) '屏幕共享'
if($hit.x -ne 1450 -or $hit.left -ne 1420){throw 'Merged OCR line incorrectly targets adjacent button'}
if(Find-Line @($line) '不存在'){throw 'Unknown label matched'}
if(Find-Line @([pscustomobject]@{key='不给点击开始共享说明';x=436;y=300}) '开始共享'){throw 'A substring without a matching word box cannot supply a click location'}
'PASS merged OCR button targeting'
$settings = [pscustomobject]@{ VoiceChannel='放映厅'; BroadcastAccount='彧晟Eason' }
$sideWidth=390
$layoutScale=1.25
$voice=[pscustomobject]@{y=489;left=133}
$head=@([pscustomobject]@{key='0放映厅';left=410;x=462;y=106})
$controls=@([pscustomobject]@{key='自由发言';text='自由发言';left=460;x=502;y=403})
$identityVerified=$false
if (In-VoiceRoom $head @() $controls) { throw 'Own controls must not bypass B identity verification' }
$identityVerified=$true
if (-not (In-VoiceRoom $head @() $controls)) { throw 'Self voice controls must confirm membership when nickname OCR fails' }
if (In-VoiceRoom @() @() $controls) { throw 'Self controls cannot confirm a different voice room' }
if (In-VoiceRoom $head @() @()) { throw 'Room title alone cannot confirm membership' }
'PASS own voice controls with target room, wrong-room and unjoined rejection'
$caption=[pscustomobject]@{key='oopz放映员·播放器';text='Oopz放映员 · 播放器';left=600;x=710;y=861}
$dashboard=[pscustomobject]@{key='oopz放映员';text='Oopz放映员';left=300;x=350;y=861}
if ((Find-PlayerSource @($dashboard,$caption)).x -ne 710) {throw 'Player must be found by full title rather than tile position'}
if (Find-PlayerSource @($dashboard)) {throw 'Dashboard must never be selected as player'}
'PASS player source title, arbitrary position, dashboard exclusion'

$prefix = [pscustomobject]@{key='oopz放映员';left=1006;right=1170;x=1088;y=1199;height=27}
$suffix = [pscustomobject]@{key='播放器';left=1219;right=1305;x=1262;y=1195;height=26}
$split = Find-PlayerSource @($dashboard,$suffix,$prefix)
if (-not $split -or $split.left -ne $prefix.left -or $split.right -ne $suffix.right -or $split.x -lt 1150 -or $split.x -gt 1160) {
    throw 'OCR fragments from the same player caption must be joined using visible geometry'
}
$otherTile = [pscustomobject]@{key='播放器';left=1565;right=1650;x=1608;y=1199;height=27}
$otherRow = [pscustomobject]@{key='播放器';left=1219;right=1305;x=1262;y=1270;height=26}
if (Find-PlayerSource @($prefix,$otherTile,$otherRow)) {throw 'Never pair titles across separate cards or rows'}
'PASS split player title, adjacent-card rejection and cross-row rejection'

Add-Type -AssemblyName System.Drawing
$layoutScale = 2
$windowRegion = [Drawing.Rectangle]::new(0,0,2380,1440)
$program = [pscustomobject]@{key='程序';left=450;x=478;y=420}
$screen = [pscustomobject]@{key='屏幕';left=586;x=614;y=420}
$resolution = [pscustomobject]@{key='分辨率';left=1434;x=1470;y=424}
$start = [pscustomobject]@{key='开始共享';left=1635;x=1690;y=1210}
$view = Find-ShareProgramGrid @($program,$screen,$resolution,$start)
if (-not $view -or $view.Tab.x -ne $program.x -or -not $view.Area.Contains(650,1100) -or $view.Area.Contains($start.x,$start.y)) {
    throw 'Pointer and OCR must be scoped to the actual program grid'
}
if (Find-ShareProgramGrid @($program,$start)) {throw 'An unconfirmed program grid must not be scrolled'}
$dialog = [pscustomobject]@{key='屏幕共享';left=410;right=553;x=482;y=202}
$sound = [pscustomobject]@{key='共享该程序的声音';left=1470;right=1710;x=1590;y=886}
$brokenTab = [pscustomobject]@{key='序o屏幕';left=479;right=641;x=560;y=421}
$confirmedProgram = Find-ShareProgramGrid @($dialog,$brokenTab,$resolution,$sound,$start)
if (-not $confirmedProgram -or $confirmedProgram.Tab -or -not $confirmedProgram.Area.Contains(650,1100)) {
    throw 'A dropped 程 OCR character must not hide a dialog whose active program mode is confirmed by its audio setting'
}
if (Find-ShareProgramGrid @($dialog,$brokenTab,$resolution,$start)) {throw 'A broken tab label without program-mode evidence must not authorize scrolling'}

function Inspect($area) {
    if ($area -ne $view.Area) { throw 'Source OCR escaped the confirmed program grid' }
    $pages[$pageIndex]
}
function Click($point,[int]$WheelDelta) {
    if (-not $view.Area.Contains($point.x,$point.y) -or -not $WheelDelta) { throw 'Source search must scroll inside its list without clicking' }
    $script:wheelCount++
    $script:pageIndex = if ($WheelDelta -gt 0) { 0 } else { [Math]::Min($pages.Count-1,$pageIndex+1) }
}
$pages = @(@($dashboard), @([pscustomobject]@{key='decoy';left=500;x=650;y=873}), @($caption))
$pageIndex = 0
$wheelCount = 0
if ((Find-PlayerInGrid $view.Area).x -ne 710 -or $wheelCount -lt 2) {throw 'Find the exact player on a lower, previously unread page'}
$pages = @(@($dashboard), @([pscustomobject]@{key='decoy';left=500;x=650;y=873}))
$pageIndex = 0
$wheelCount = 0
if ((Find-PlayerInGrid $view.Area) -or $wheelCount -gt 5) {throw 'Stop after the list stops moving without guessing a source'}
'PASS scrollable program grid, off-screen exact player, and finite missing-source search'
$cardShare=[pscustomobject]@{key='屏幕共享';left=600;x=639;y=316}
if ((Find-SelfShare @($controls[0],$cardShare)).x -ne 639) {throw 'Share must use own card control'}
if (Find-SelfShare @($cardShare)) {throw 'Cannot click another card without own speaking control'}
'PASS own avatar card share control'

$sideWidth=626
$layoutScale=2
$scaledRoom=[pscustomobject]@{key='放映厅06/50';text='放映厅 06/50';left=225;x=408;y=796;words=@(
    [pscustomobject]@{key='放映厅';left=225;right=310;y=796},
    [pscustomobject]@{key='06/50';left=532;right=599;y=796}
)}
$similarRoom=[pscustomobject]@{key='放映厅备用';text='放映厅备用';left=225;x=320;y=701}
$matchedVoice = Find-VoiceRow @($similarRoom,$scaledRoom) '放映厅'
if ($matchedVoice.x -ne 268 -or $matchedVoice.y -ne 796) {throw 'Voice row must click its visible label, excluding the occupancy count and similar channel names'}
if (Find-VoiceRow @($similarRoom) '放映厅') {throw 'A different channel must not be selected by prefix'}
$shiftedOwn=[pscustomobject]@{key='自由发言';text='自由发言';left=1080;x=1136;y=880}
$shiftedShare=[pscustomobject]@{key='屏幕共享';text='屏幕共享';left=1110;x=1165;y=701}
if ((Find-SelfShare @($shiftedOwn,$shiftedShare)).x -ne 1165) {throw 'Share must follow its card when real layout distances grow'}
if (Voice-Heading @([pscustomobject]@{key='放映厅备用';left=700;x=770;y=171})) {throw 'A different room heading must not confirm membership'}
'PASS shifted 200% room, button and exact heading targeting'

$layoutScale = 2
$heading = [pscustomobject]@{key='搜索结果';text='搜索结果';left=570;x=620;y=384}
$card = [pscustomobject]@{key='示例域';text='示例域';left=736;x=850;y=511}
$background = [pscustomobject]@{key='示例域';text='示例域';left=170;x=346;y=170}
$badge = [pscustomobject]@{id='123456789';left=1640;y=510}
$backgroundBadge = [pscustomobject]@{id='123456789';left=243;y=236}
if ((Find-DomainEntry @($background,$heading,$card) @($backgroundBadge,$badge) '123456789' '示例域').x -ne 850) {
    throw 'The exact search result card must be clickable even when there is no enter button'
}
if (Find-DomainEntry @($background,$heading,$card) @($backgroundBadge,$badge) '123456788' '示例域') { throw 'A matching domain name cannot bypass an incorrect result ID' }
if (Find-DomainEntry @($background,$card) @($backgroundBadge,$badge) '123456789' '示例域') { throw 'Domain navigation requires a visible search result' }
$enter = [pscustomobject]@{key='前往域';text='前往域';left=1510;x=1550;y=538}
if ((Find-DomainEntry @($heading,$card,$enter) @($badge) '123456789' '示例域').x -ne 1550) { throw 'Use the explicit enter control when present on the matched card' }
'PASS domain search card, explicit entry and wrong-ID rejection'

$native = $ast.Find({param($node) $node -is [System.Management.Automation.Language.StringConstantExpressionAst] -and $node.Value.StartsWith('using System;')}, $true)
if ($PSVersionTable.PSEdition -eq 'Desktop') {
    Add-Type -AssemblyName System.Drawing
    Add-Type -TypeDefinition $native.Value -ReferencedAssemblies System.Drawing
} else {
    Add-Type -AssemblyName System.Drawing.Common
    Add-Type -TypeDefinition $native.Value -ReferencedAssemblies System.Drawing.Common,System.Drawing.Primitives,System.Collections,System.Runtime
}

foreach ($layout in @(
    @{scale=1.0; width=960; height=570; divider=286; avatar=252; toolbar=31; audio=491; row=400},
    @{scale=1.25; width=1365; height=768; divider=387; avatar=347; toolbar=38; audio=810; row=460},
    @{scale=2.0; width=3840; height=2160; divider=622; avatar=562; toolbar=62; audio=2072; row=1526}
)) {
    $layoutScale = $layout.scale
    $windowRegion = [Drawing.Rectangle]::new(0,0,$layout.width,$layout.height)
    $frame = [Drawing.Bitmap]::new($layout.width,$layout.height)
    $canvas = [Drawing.Graphics]::FromImage($frame)
    $blue = [Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(30, 132, 239))
    $divider = [Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(32, 32, 32))
    try {
        $canvas.Clear([Drawing.Color]::FromArgb(18,18,18))
        $canvas.FillRectangle($divider, $layout.divider, 0, [int]$layoutScale, $layout.height)
        $canvas.FillEllipse([Drawing.Brushes]::White, [int]($layout.avatar - 15*$layoutScale), [int]($layout.toolbar - 15*$layoutScale), [int](30*$layoutScale), [int](30*$layoutScale))
        $search = [pscustomobject]@{left=$layout.divider + 87*$layoutScale;y=$layout.toolbar}
        $avatar = Find-Avatar $frame $search
        if ([Math]::Abs($avatar.x - $layout.avatar) -gt 1 -or [Math]::Abs($avatar.y - $layout.toolbar) -gt 1) {throw 'Avatar must follow its painted position'}
        if ([ProjectionDesktop]::SidebarEdge($frame, 150, $search.left, 4, 80) -ne $layout.divider) {throw 'Actual channel divider was not detected'}
        $canvas.FillEllipse([Drawing.Brushes]::White, [int]($layout.divider + 22*$layoutScale), [int]($layout.toolbar - 15*$layoutScale), [int](30*$layoutScale), [int](30*$layoutScale))
        $inRoomSearch = [pscustomobject]@{left=$layout.divider + 125*$layoutScale;y=$layout.toolbar}
        if ([Math]::Abs((Find-Avatar $frame $inRoomSearch).x - $layout.avatar) -gt 1) {throw 'The voice panel toggle must not be mistaken for the profile avatar'}

        $size = [int](14*$layoutScale)
        $box = [Drawing.Rectangle]::new($layout.audio, [int]($layout.row - $size/2), $size, $size)
        $sound = [pscustomobject]@{left=$box.Right + 8*$layoutScale;y=$layout.row}
        $canvas.DrawRectangle([Drawing.Pens]::White, $box)
        $mark = Find-SoundCheckbox $frame $sound $false
        if (-not $mark -or [Math]::Abs($mark.x - ($box.Left + $box.Width/2)) -gt 1 -or (Find-SoundCheckbox $frame $sound $true)) {throw 'Unchecked control must be located visually and must not read as selected'}
        $canvas.FillRectangle($blue, $box)
        if (-not (Find-SoundCheckbox $frame $sound $true)) {throw 'The checkbox must be verified on its real painted bounds'}

        $quality = [pscustomobject]@{left=$sound.left + 80;right=$sound.left + 118;y=$sound.y - 60}
        if (Is-SelectedOption $frame $quality) {throw 'An unpainted option must not be selected'}
        $canvas.FillRectangle($blue, [Drawing.Rectangle]::FromLTRB($quality.left-5,$quality.y-8,$quality.right+5,$quality.y+8))
        if (-not (Is-SelectedOption $frame $quality)) {throw 'Quality selection must be read around the recognized label'}

        $caption = [pscustomobject]@{x=[int]($layout.width * .35);y=$layout.row;height=12*$layoutScale}
        $thumbnail = [Drawing.Rectangle]::new([int]($caption.x - 59*$layoutScale), [int]($caption.y - 94*$layoutScale), [int](114*$layoutScale), [int](78*$layoutScale))
        if (Find-PlayerPreview $frame $caption) {throw 'Missing thumbnail must not supply a guessed position'}
        $canvas.FillRectangle([Drawing.Brushes]::DarkOrange, $thumbnail)
        $preview = Find-PlayerPreview $frame $caption
        if (-not $preview -or -not $thumbnail.Contains($preview.x,$preview.y)) {throw 'Select the thumbnail under the live player caption'}
    } finally { $blue.Dispose(); $divider.Dispose(); $canvas.Dispose(); $frame.Dispose() }
}
'PASS painted avatar, sidebar, player preview, checkbox and quality control at 100%, 125% and 200%'
