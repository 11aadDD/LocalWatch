[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$Wix,[Parameter(Mandatory=$true)][string]$Out,[switch]$SkipBuild)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$Wix=(Resolve-Path -LiteralPath $Wix).Path
$Out=[IO.Path]::GetFullPath($Out)
[void][IO.Directory]::CreateDirectory($Out)
$base=Join-Path $Out 'LocalWatch-4.2.0-preview.17'
$tmp=Join-Path ([IO.Path]::GetTempPath()) ("LocalWatch-"+[Guid]::NewGuid().ToString("N"))
$bin=Join-Path $tmp 'LocalWatch'
$dirs=@(
    @('INSTALLDIR','','A3674438-B02E-4B1B-BA6B-E80098F98F47','LocalWatch.exe LocalWatch.ico QuickStart.html Author.html Microsoft.Web.WebView2.Core.dll Microsoft.Web.WebView2.WinForms.dll site.schema.json config.schema.json LICENSE.txt SITE.md README.md'),
    @('RuntimeDir','runtime','1E9A97D1-D695-4756-8CC8-C3BDC7D47C19','LICENSE.txt NOTICE.txt'),
    @('Loader32','runtime\x86','C0E2414E-418F-45E6-A6CD-E992CB71F7C3','WebView2Loader.dll'),
    @('Loader64','runtime\x64','986D5905-2A17-44AC-A4F8-0C7F3E459C21','WebView2Loader.dll')
)
function Copy-ReleaseFile([string]$name,[string]$destination) {
    $file=Join-Path $root $name
    $target=Join-Path $destination $name
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $target))
    if($file.EndsWith('.dll') -and (Get-AuthenticodeSignature -LiteralPath $file).Status -ne 'Valid'){throw "Invalid signature: $name"}
    Copy-Item -LiteralPath $file -Destination $target
}
Push-Location -LiteralPath $root
try {
    if(-not $SkipBuild){
        & .\build.cmd test
        if($LASTEXITCODE -ne 0){throw 'Tests failed'}
    }
    $xml='<Include xmlns="http://schemas.microsoft.com/wix/2006/wi"><ComponentGroup Id="Payload">'
    foreach($entry in $dirs){
        $dir,$rel,$guid,$list=$entry
        $xml+='<Component Id="C{0}" Directory="{0}" Guid="{1}">' -f $dir,$guid
        foreach($name in $list.Split(' ')){
            $path=if($rel){"$rel\$name"}else{$name}
            Copy-ReleaseFile $path $bin
            $xml+='<File Id="F{0}_{1}" Source="$(var.Source)\{2}"/>' -f $dir,($name -replace '[^A-Za-z0-9]','_'),$path
        }
        $xml+='<RemoveFolder Id="Remove{0}" On="uninstall"/><RegistryValue Root="HKCU" Key="Software\LocalWatch\Installer" Name="{0}" Type="integer" Value="1" KeyPath="yes"/></Component>' -f $dir
    }
    $xml+='</ComponentGroup></Include>'
    [IO.File]::WriteAllText((Join-Path $tmp 'Payload.wxi'),$xml)
    & "$Wix\candle.exe" -nologo "-dSource=$bin" "-I$tmp" -out "$tmp\Setup.wixobj" "tools\Installer.wxs"
    if($LASTEXITCODE -ne 0){throw 'candle failed'}
    & "$Wix\light.exe" -nologo -sval -spdb -out "$tmp\Setup.msi" "$tmp\Setup.wixobj"
    if($LASTEXITCODE -ne 0){throw 'light failed'}
    Compress-Archive -LiteralPath $bin -DestinationPath "$tmp\Portable.zip"
    foreach($name in 'Setup.msi','Portable.zip'){
        Copy-Item -LiteralPath "$tmp\$name" -Destination "$base-$name" -Force
    }
    Copy-Item -LiteralPath "$bin\QuickStart.html" -Destination "$base-QuickStart.html" -Force
    Copy-Item -LiteralPath "$bin\Author.html" -Destination "$base-Author.html" -Force
    $hashes=foreach($name in 'Setup.msi','Portable.zip','QuickStart.html','Author.html'){
        $hash=Get-FileHash -Algorithm SHA256 -LiteralPath "$base-$name"
        '{0}  {1}' -f $hash.Hash,(Split-Path -Leaf $hash.Path)
    }
    $hashes|Set-Content -Encoding ASCII -LiteralPath "$base-SHA256.txt"
    Write-Host "Staged at $tmp"
}finally{ Pop-Location }
