$ErrorActionPreference = 'Stop'
$source = Get-Content (Join-Path $PSScriptRoot '../automation/oopz.ps1') -Raw -Encoding utf8
$ast = [System.Management.Automation.Language.Parser]::ParseInput($source, [ref]$null, [ref]$null)
foreach ($name in @('Compact', 'Find-Line', 'Voice-Heading', 'In-VoiceRoom', 'Find-PlayerSource', 'Find-SelfShare')) {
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
'PASS merged OCR button targeting'
$settings = [pscustomobject]@{ VoiceChannel='放映厅'; BroadcastAccount='彧晟Eason' }
$sideWidth=390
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
$cardShare=[pscustomobject]@{key='屏幕共享';left=600;x=639;y=316}
if ((Find-SelfShare @($controls[0],$cardShare)).x -ne 639) {throw 'Share must use own card control'}
if (Find-SelfShare @($cardShare)) {throw 'Cannot click another card without own speaking control'}
'PASS own avatar card share control'
