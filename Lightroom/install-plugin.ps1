# First-time install of the LRCCli plugin. It is generated from the Lightroom MCP plugin 0.30.0 (https://github.com/Automaat/lightroom-mcp),
# taken from the Lightroom modules folder, or from -Source (a LightroomMCP.lrplugin folder that need not be installed).
param([string]$Source)
$ErrorActionPreference='Stop'
. "$PSScriptRoot/../compile.ps1"
$modules=Join-Path $AppData 'Adobe/Lightroom/Modules'
$src=if($Source){(Resolve-Path -LiteralPath $Source).Path}else{Join-Path $modules 'LightroomMCP.lrplugin'}
if(!(Test-Path -LiteralPath (Join-Path $src 'PluginInfoProvider.lua'))){throw "Lightroom MCP plugin not found at $src. Download version 0.30.0 and pass its folder with -Source."}
$dest=Join-Path $modules 'LRCCli.lrplugin'
if(Test-Path -LiteralPath $dest){throw 'LRCCli already installed'}
$info = Get-Content -LiteralPath (Join-Path $src 'Info.lua') -Raw
if ($info -notmatch 'major\s*=\s*0\s*,\s*minor\s*=\s*30\s*,\s*revision\s*=\s*0\b') {
    Write-Warning 'Lightroom MCP version differs from 0.30.0. Check the installed version and its license before redistributing the generated plugin.'
}
$provider=Get-Content "$src/PluginInfoProvider.lua" -Raw
$dispatch=[regex]::Match($provider,'(?ms)^local DISPATCH = \{.*?^\}').Value
$imports=$provider.Substring(0,$provider.IndexOf('local DEFAULT_REQUEST_PORT'))
$dispatch=$dispatch -replace '(?m)^\s*set_selection = .+$',''
$tools=(Get-Content "$PSScriptRoot/reference/schema.jsonl" | ConvertFrom-Json)[1].result.tools
if($tools.Count -ne 81){throw 'Unexpected schema'}
foreach($t in $tools){if($dispatch -notmatch ("(?m)^\s*"+$t.name+"\s*=")){throw $t.name}}
New-Item -ItemType Directory -Force -Path $modules | Out-Null
New-Item -ItemType Directory -Path $dest | Out-Null
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../licenses/lightroom-mcp-MIT.txt') -Destination (Join-Path $dest 'LICENSE-lightroom-mcp.txt') -ErrorAction Stop
Get-ChildItem "$src/*.lua" | Where-Object BaseName -NotIn 'PluginInit','PluginShutdown','PluginInfoProvider','MenuShowStatus','Info','Log' | Copy-Item -Destination $dest
function Write-LuaFile($name,$content){[IO.File]::WriteAllText("$dest/$name.lua",$content,[Text.UTF8Encoding]::new($false))}
Write-LuaFile 'Log' ((Get-Content "$src/Log.lua" -Raw).Replace('LightroomMCP','LRCCli'))
Write-LuaFile 'Info' @'
return {
 LrSdkVersion=8.0,LrSdkMinimumVersion=8.0,LrToolkitIdentifier="local.lrccli.v2",
 LrPluginName="LRCCli 1.0.0", VERSION={major=1,minor=0,revision=0,build=0},
 LrInitPlugin="PluginInit.lua", LrShutdownApp="PluginShutdown.lua", LrForceInitPlugin=true,
 LrMetadataProvider="AiMetadataDefinition.lua",
 LrLibraryMenuItems={{title="LRCCli — Status",file="Status.lua"}}
}
'@
Write-LuaFile 'PluginInit' ($imports+$dispatch+"`n"+(Get-Content "$PSScriptRoot/Worker.lua" -Raw))
Write-LuaFile 'Status' 'local d=import "LrDialogs"; d.message("LRCCli",_G.lrcliSession and "Active" or "Inactive")'
Write-LuaFile 'PluginShutdown' '_G.lrcliSession=nil; return {LrShutdownFunction=function(done) if done then done() end end}'
"Installed $dest. Restart Lightroom Classic, or add the folder in Plug-in Manager."
