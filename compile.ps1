# The one source list for the program and every test build. Dot-source it, then call Invoke-Compile.
# -Swap replaces a source with a test version ('' leaves it out); -Add compiles extra files.
# Windows uses the compiler that ships with .NET Framework (C# 5). macOS needs the .NET SDK (brew install dotnet)
# and produces one self-contained file, so running it needs no .NET. The files under Mac\ replace their Windows namesakes there.
$OnMac=[bool](Get-Variable IsMacOS -ValueOnly -ErrorAction Ignore)
$ExeExt=if($OnMac){''}else{'.exe'}
$AdobeName="adobe$ExeExt"
# For Start-Process: keep a stand-in's window out of sight. macOS has no such option and shows none.
$HiddenWindow=if($OnMac){@{}}else{@{WindowStyle='Hidden'}}
# Where %APPDATA% data lives.
$AppData=if($OnMac){"$HOME/Library/Application Support"}else{$env:APPDATA}
function Get-SourceList {
    @('Platform.cs','Adobe.cs','Update.cs','Advanced.cs','Flow.cs','FlowReady.cs','UxpRecovery.cs','UxpLoader.cs','Design.cs','DesignHost.cs','Audio.cs','Raw.cs','PdfPlus.cs','PdfHost.cs',
        'IedtAdapter.cs','AffinityAdapter.cs','AeRender.cs','PrivateDesktop.cs','Jobs.cs','PrFfmpeg.cs','Uxp.cs','CcCatalog.cs','CreativeCloud.cs')
    'Cli.cs','Review.cs','Bridge.cs','HostDialog.cs','Direct.cs','Tools.cs','Photo.cs','Plan.cs','Import.cs','Approval.cs' | ForEach-Object {"Lightroom\$_"}
}
$MacSources=@{'Platform.cs'='Mac/Platform.cs';'PrivateDesktop.cs'='Mac/PrivateDesktop.cs';'DesignHost.cs'='Mac/DesignHost.cs';'PdfHost.cs'='Mac/PdfHost.cs';'CcCatalog.cs'='Mac/CcCatalog.cs';'Lightroom\HostDialog.cs'='Mac/HostDialog.cs'}
# Scripts write "$dir/file" for both systems. Use this where the exact text matters on Windows: comparing with a path the program reports,
# or a source for the .NET Framework compiler, which loses folders from a mixed path (C:\a\b/c.cs is looked up as C:\a\c.cs).
function ConvertTo-NativePath([string[]]$Path){if($OnMac){$Path}else{$Path | ForEach-Object {$_.Replace('/','\')}}}
function Invoke-Compile {
    param([Parameter(Mandatory)][string]$Out,[string]$Main='Adobe',[hashtable]$Swap=@{},[string[]]$Add=@(),[switch]$Optimize)
    $root=$PSScriptRoot
    $list=@(Get-SourceList)
    foreach($key in $Swap.Keys){if($list -notcontains $key){throw "Not a source: $key"}}
    $files=@(foreach($f in $list){
        if($Swap.ContainsKey($f)){if($Swap[$f]){$Swap[$f]}}
        elseif($OnMac){Join-Path $root $(if($MacSources.ContainsKey($f)){$MacSources[$f]}else{$f.Replace('\','/')})}
        else{Join-Path $root $f}
    })+@($Add | Where-Object {$_})
    $resources=[ordered]@{'schema.jsonl'="$root/Lightroom/reference/schema.jsonl";'Photoshop.jsx'="$root/Photoshop.jsx"}
    if($OnMac){Invoke-MacCompile -Out $Out -Main $Main -Files $files -Resources $resources;return}
    $flags=@('/nologo','/codepage:65001',"/main:$Main",'/r:System.Drawing.dll','/r:System.Web.Extensions.dll','/r:System.Xml.Linq.dll','/r:System.IO.Compression.dll',
        '/r:Microsoft.CSharp.dll')+@($resources.Keys | ForEach-Object {"/resource:$($resources[$_]),$_"})
    if($Optimize){$flags+='/optimize+'}
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" @flags "/out:$Out" @(ConvertTo-NativePath $files)
    if($LASTEXITCODE){throw 'Compilation failed'}
}
# Small programs that stand in for Adobe hosts in the tests. -Hidden: no console window on Windows.
function Invoke-StandIn {
    param([Parameter(Mandatory)][string]$Out,[Parameter(Mandatory)][string]$Source,[switch]$Hidden)
    if($OnMac){
        # The stand-ins use two .NET Framework classes that .NET no longer has; the shim provides the little they need.
        Invoke-MacCompile -Out $Out -Files @($Source,"$PSScriptRoot/Mac/TestShim.cs")
        return
    }
    $flags=@('/nologo','/codepage:65001','/r:System.Web.Extensions.dll','/r:System.Drawing.dll')
    if($Hidden){$flags+='/target:winexe'}
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" @flags "/out:$Out" (ConvertTo-NativePath $Source)
    if($LASTEXITCODE){throw "Stand-in did not compile: $Source"}
}
# macOS only: the program with a stand-in app catalog, in a new folder, so suites that need "installed" hosts run without Adobe software.
function New-MacTestProgram {
    param([Parameter(Mandatory)][string]$Dir,[hashtable]$Swap=@{})
    $null=New-Item -ItemType Directory -Force -Path "$Dir/apps/MacOS","$Dir/apps/MediaIO/systempresets"
    foreach($id in 'cc','ps','pr','ae','me','au','br','lr','ai','id','pdf'){[IO.File]::WriteAllText("$Dir/apps/MacOS/$id",'')}
    [IO.File]::WriteAllText("$Dir/apps/MediaIO/systempresets/Match Source - test.epr",'<preset/>')
    Invoke-Compile -Out "$Dir/adobe" -Swap ($Swap+@{'CcCatalog.cs'="$PSScriptRoot/Mac/TestCatalog.cs"})
    "$Dir/adobe"
}
# macOS only: the real app discovery, limited to ~/Applications, so a stand-in home folder decides what is "installed" even where
# real Adobe software is.
function New-HomeCatalog {
    param([Parameter(Mandatory)][string]$Path)
    $source=[IO.File]::ReadAllText("$PSScriptRoot/Mac/CcCatalog.cs"); $test=$source.Replace('"/Applications',"`"$([IO.Path]::GetDirectoryName($Path))/none")
    if($test -eq $source){throw 'The applications folder was not found in Mac/CcCatalog.cs'}
    [IO.File]::WriteAllText($Path,$test)
    $Path
}
function Invoke-MacCompile {
    param([string]$Out,[string]$Main,[string[]]$Files,$Resources=@{})
    if(!(Get-Command dotnet -ErrorAction Ignore)){throw 'The .NET SDK is missing. Install it with: brew install dotnet'}
    $dir=Join-Path ([IO.Path]::GetTempPath()) ('adobecli-compile-'+[guid]::NewGuid().ToString('N'))
    $null=New-Item -ItemType Directory -Path $dir
    try{
        $esc={param($s)[Security.SecurityElement]::Escape([string]$s)}
        $items=@($Files | ForEach-Object {"<Compile Include=`"$(& $esc ([IO.Path]::GetFullPath($_)))`"/>"})+
            @($Resources.Keys | ForEach-Object {"<EmbeddedResource Include=`"$(& $esc $Resources[$_])`" LogicalName=`"$_`"/>"})
        $arch=if([Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64'){'arm64'}else{'x64'}
        $framework='net'+((& dotnet --version) -replace '^(\d+)\..*','$1')+'.0'
        [IO.File]::WriteAllText("$dir/adobe.csproj",@"
<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>
<OutputType>Exe</OutputType><TargetFramework>$framework</TargetFramework><RuntimeIdentifier>osx-$arch</RuntimeIdentifier><AssemblyName>adobe</AssemblyName>
<SelfContained>true</SelfContained><PublishSingleFile>true</PublishSingleFile><EnableDefaultItems>false</EnableDefaultItems><GenerateAssemblyInfo>false</GenerateAssemblyInfo>
<StartupObject>$Main</StartupObject><DebugType>none</DebugType><SatelliteResourceLanguages>en</SatelliteResourceLanguages><NuGetAudit>false</NuGetAudit>
<NoWarn>CA1416;IL3000;SYSLIB0014;SYSLIB0006;CS0162</NoWarn><TieredPGO>false</TieredPGO>
</PropertyGroup><ItemGroup>$($items -join "`n")</ItemGroup></Project>
"@)
        $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'; $env:DOTNET_NOLOGO='1'
        $log=& dotnet publish "$dir/adobe.csproj" -c Release -v q -nodeReuse:false -o "$dir/out" 2>&1
        if($LASTEXITCODE){$log | Where-Object {$_ -match 'error'} | Select-Object -Unique | ForEach-Object {Write-Host $_};throw 'Compilation failed'}
        [IO.File]::Copy("$dir/out/adobe",$Out,$true)
    }finally{Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue}
}
