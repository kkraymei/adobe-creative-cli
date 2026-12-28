# Replace the worker section of the installed PluginInit.lua with this folder's Worker.lua.
# The imports and DISPATCH table above it stay as install-plugin.ps1 generated them.
# Afterwards reload LRCCli 1.0.0 in Plug-in Manager (or restart Lightroom).
$ErrorActionPreference='Stop'
. "$PSScriptRoot/../compile.ps1"
$dest=Join-Path $AppData 'Adobe/Lightroom/Modules/LRCCli.lrplugin/PluginInit.lua'
$text=[IO.File]::ReadAllText($dest)
$at=$text.IndexOf('-- Private local mailbox.')
if($at -lt 0){throw 'Worker section not found in installed PluginInit.lua'}
$backups=Join-Path $PSScriptRoot 'releases/plugin-backups'
New-Item -ItemType Directory -Force $backups | Out-Null
Copy-Item -LiteralPath $dest (Join-Path $backups ("PluginInit-{0:yyyyMMdd-HHmmss}.lua" -f (Get-Date)))
$worker=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Worker.lua'))
[IO.File]::WriteAllText($dest,$text.Substring(0,$at)+$worker,[Text.UTF8Encoding]::new($false))
"Updated $dest. Reload LRCCli 1.0.0 in Lightroom."
