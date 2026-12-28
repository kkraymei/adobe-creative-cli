#Requires -RunAsAdministrator
# Enables local unsigned UXP development plugins for the Adobe UXP runtime.
# Only sets requiredPermissions developer=true; existing unrelated settings are preserved.
$ErrorActionPreference = 'Stop'
$dir = Join-Path $env:CommonProgramFiles 'Adobe\UXP\developer'
$file = Join-Path $dir 'settings.json'
$backup = $null
if (Test-Path -LiteralPath $file) {
    $existing = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
    if ($existing.PSObject.Properties.Name -contains 'developer' -and $existing.developer -eq $true) {
        Write-Output 'already-enabled'
        exit 0
    }
    $backup = $file + '.adobecli-backup'
    if (-not (Test-Path -LiteralPath $backup)) { Copy-Item -LiteralPath $file -Destination $backup }
    $existing | Add-Member -NotePropertyName developer -NotePropertyValue $true -Force
    $json = $existing | ConvertTo-Json -Compress
} else {
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $json = '{"developer":true}'
}
$utf8 = New-Object System.Text.UTF8Encoding($false)
[IO.File]::WriteAllText($file, $json, $utf8)
Write-Output ('enabled ' + $file)
