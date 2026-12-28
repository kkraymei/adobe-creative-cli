# Deploy the CEP host scripts to the installed extension, after backing up the deployed copies.
# Run in a normal user PowerShell outside any app sandbox, so %APPDATA% is the real profile folder.
# Copies Premiere\actions.jsx and Premiere\ps.jsx (run build.ps1 first so ps.jsx matches Photoshop.jsx).
# bus.js, the manifest and index.html are only compared; pass -IncludeBus to deploy bus.js too.
# -Install creates the extension folder on a computer that does not have it yet.
# macOS: the extension is not signed, and Adobe apps load it only while CEP's PlayerDebugMode is on. That setting lets them load
# any unsigned extension, so it is changed only when asked: -AllowUnsigned turns it on, -DisallowUnsigned removes it again.
param([switch]$IncludeBus, [switch]$Install, [switch]$AllowUnsigned, [switch]$DisallowUnsigned)
$ErrorActionPreference='Stop'
. "$PSScriptRoot/compile.ps1"
if($AllowUnsigned -or $DisallowUnsigned){
    if(!$OnMac){throw '-AllowUnsigned and -DisallowUnsigned are for macOS only.'}
    if($AllowUnsigned -and $DisallowUnsigned){throw 'Choose -AllowUnsigned or -DisallowUnsigned.'}
}
# The CEP versions of the hosts in CSXS/manifest.xml. Each keeps its own setting.
$cepVersions=11,12
function Get-Unsigned{
    if(!$OnMac){return $null}
    $on=@($cepVersions | Where-Object {(& defaults read "com.adobe.CSXS.$_" PlayerDebugMode 2>$null) -eq '1'})
    $global:LASTEXITCODE=0
    $on.Count -eq $cepVersions.Count
}
function Set-Unsigned{
    foreach($v in $cepVersions){
        if($AllowUnsigned){& defaults write "com.adobe.CSXS.$v" PlayerDebugMode 1; if($LASTEXITCODE){throw "Could not change com.adobe.CSXS.$v"}}
        elseif($DisallowUnsigned){& defaults delete "com.adobe.CSXS.$v" PlayerDebugMode 2>$null; $global:LASTEXITCODE=0}
    }
}
$source=Join-Path $PSScriptRoot 'Premiere'
$target=Join-Path $AppData 'Adobe/CEP/extensions/io.github.kkraymei.adobecli'
if($DisallowUnsigned -and !$Install){Set-Unsigned; [pscustomobject]@{target=$target;unsignedAllowed=(Get-Unsigned)} | ConvertTo-Json; return}
if(!$Install -and !(Test-Path -LiteralPath (Join-Path $target 'CSXS\manifest.xml'))){throw "CEP extension not found at $target. Install it first with: deploy-cep.ps1 -Install"}
$built=Get-Content (Join-Path $source 'ps.jsx') -Raw
$jsx=Get-Content (Join-Path $PSScriptRoot 'Photoshop.jsx') -Raw
$start=$jsx.IndexOf('    function quote'); $end=$jsx.IndexOf('    var f=File(output)')
if($built -ne ('function ps(module,q){'+$jsx.Substring($start,$end-$start)+'return msg;}')){throw 'Premiere/ps.jsx is stale; run build.ps1 first.'}
if ($Install) {
    if (Test-Path -LiteralPath $target) { throw "Already exists: $target" }
    $names = @('actions.jsx','ps.jsx','bus.js','index.html','CSXS\manifest.xml')
    foreach ($name in $names) {
        if (!(Test-Path -LiteralPath (Join-Path $source $name) -PathType Leaf)) { throw "Missing: $name" }
    }
    New-Item -ItemType Directory -Path (Join-Path $target 'CSXS') -Force | Out-Null
    foreach ($name in $names) {
        [IO.File]::Copy((Join-Path $source $name),(Join-Path $target $name),$false)
    }
    Set-Unsigned
    $row=[ordered]@{installed=$target; restartNeeded=$true}
    if($OnMac){$row.unsignedAllowed=Get-Unsigned; if(!$row.unsignedAllowed){$row.next='The extension is not signed. Run deploy-cep.ps1 -AllowUnsigned, or Adobe apps will not load it.'}}
    [pscustomobject]$row | ConvertTo-Json
    return
}
$files=@('actions.jsx','ps.jsx'); if($IncludeBus){$files+='bus.js'}
$stamp=Get-Date -Format 'yyyyMMdd-HHmmss'
$backup=Join-Path $PSScriptRoot "releases/cep-backup-$stamp"
$null=New-Item -ItemType Directory -Force -Path $backup
$rows=foreach($name in $files){
    $from=Join-Path $source $name; $to=Join-Path $target $name
    $old=if(Test-Path -LiteralPath $to){Copy-Item -LiteralPath $to -Destination $backup; (Get-FileHash -LiteralPath $to).Hash}else{$null}
    $new=(Get-FileHash -LiteralPath $from).Hash
    if($old -ne $new){Copy-Item -LiteralPath $from -Destination $to -Force}
    $now=(Get-FileHash -LiteralPath $to).Hash
    if($now -ne $new){throw "Copy verification failed for $name"}
    [pscustomobject]@{file=$name;changed=($old -ne $new);sha256=$now}
}
$compare=foreach($name in @('bus.js','index.html','CSXS\manifest.xml') | Where-Object {$_ -notin $files}){
    $a=Join-Path $source $name; $b=Join-Path $target $name
    [pscustomobject]@{file=$name;matches=((Test-Path -LiteralPath $b) -and (Get-FileHash -LiteralPath $a).Hash -eq (Get-FileHash -LiteralPath $b).Hash)}
}
$hosts=@{Photoshop='ps';'Adobe Premiere Pro'='pr';AfterFX='ae';'Adobe Media Encoder'='me';'Adobe Audition'='au';'Adobe Bridge'='br'}
if($OnMac){
    $macNames=@{ps='Adobe Photoshop*';pr='Adobe Premiere*';ae='*After Effects*';me='Adobe Media Encoder*';au='Adobe Audition*';br='Adobe Bridge*'}
    $running=@($macNames.Keys | Where-Object {Get-Process -Name $macNames[$_] -ErrorAction SilentlyContinue})
}else{$running=@(foreach($p in $hosts.Keys){if(Get-Process -Name $p -ErrorAction SilentlyContinue){$hosts[$p]}})}
Set-Unsigned
$result=[ordered]@{target=$target;backup=$backup;deployed=$rows;compared=$compare;restartNeeded=$running}
if($OnMac){$result.unsignedAllowed=Get-Unsigned}
[pscustomobject]$result | ConvertTo-Json -Depth 4
