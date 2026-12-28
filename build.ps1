# Builds adobe.exe (adobe on macOS), which also contains the Lightroom commands (adobe lr). The old program stays if compiling fails.
# A program that is still running keeps its old file (renamed); the next build clears it away.
$ErrorActionPreference='Stop'
. "$PSScriptRoot/compile.ps1"
$src=Get-Content "$PSScriptRoot/Photoshop.jsx" -Raw -Encoding UTF8
$start=$src.IndexOf('    function quote')
$body=$src.Substring($start,$src.IndexOf('    var f=File(output)')-$start)
$exe="$PSScriptRoot/$AdobeName"
try{
    Invoke-Compile -Out "$exe.new" -Optimize
    [IO.File]::WriteAllText("$PSScriptRoot/Premiere/ps.jsx","function ps(module,q){" + $body + "return msg;}",[Text.UTF8Encoding]::new($false))
    $old="$exe.$([guid]::NewGuid().ToString('N')).old"
    if(Test-Path -LiteralPath $exe){[IO.File]::Move($exe,$old)}
    try{[IO.File]::Move("$exe.new",$exe)}catch{if(Test-Path -LiteralPath $old){[IO.File]::Move($old,$exe)};throw}
}finally{
    Get-ChildItem "$exe.*" -File | Where-Object {$_.Name -match '^adobe(\.exe)?\.(new|[0-9a-f]{32}\.old)$'} | ForEach-Object {
        try{[IO.File]::Delete($_.FullName)}catch{"In use, kept until the next build: $($_.Exception.InnerException.Message)"}
    }
}
