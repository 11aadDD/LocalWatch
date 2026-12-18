[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Wix,
    [Parameter(Mandatory=$true)][string]$Msi,
    [Parameter(Mandatory=$true)][string]$Out,
    [string]$Bootstrapper='',
    [string]$Version='4.2.0.17',
    [string]$Name='LocalWatch-4.2.0-preview.17'
)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$Wix=(Resolve-Path -LiteralPath $Wix).Path
$Msi=(Resolve-Path -LiteralPath $Msi).Path
$Out=[IO.Path]::GetFullPath($Out)
[void][IO.Directory]::CreateDirectory($Out)
$tmp=Join-Path ([IO.Path]::GetTempPath()) ("LocalWatchBundle-"+[Guid]::NewGuid().ToString("N"))
[void][IO.Directory]::CreateDirectory($tmp)
try {
    if(-not $Bootstrapper){
        $Bootstrapper=Join-Path $tmp 'MicrosoftEdgeWebView2Setup.exe'
        # Official Evergreen bootstrapper link from https://developer.microsoft.com/microsoft-edge/webview2/
        Invoke-WebRequest -Uri 'https://go.microsoft.com/fwlink/p/?LinkId=2124703' -OutFile $Bootstrapper -UseBasicParsing
    }
    $Bootstrapper=(Resolve-Path -LiteralPath $Bootstrapper).Path
    if(-not (Test-Path (Join-Path $Wix 'WixBalExtension.dll'))){throw "WixBalExtension.dll not found under $Wix"}

    $logo=Join-Path $tmp 'logo.png'
    Add-Type -AssemblyName System.Drawing
    $ico=New-Object System.Drawing.Icon((Join-Path $root 'LocalWatch.ico'),64,64)
    $bmp=$ico.ToBitmap()
    $bmp.Save($logo,[System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose(); $ico.Dispose()

    $obj=Join-Path $tmp 'Bundle.wixobj'
    $exe=Join-Path $Out "$Name-Setup.exe"
    Push-Location -LiteralPath $root
    try {
        & (Join-Path $Wix 'candle.exe') -nologo -ext WixBalExtension -ext WixUtilExtension `
            "-dMsiPath=$Msi" "-dWebView2Bootstrapper=$Bootstrapper" "-dBundleVersion=$Version" "-dLogoFile=$logo" `
            -out $obj 'tools\Bundle.wxs'
        if($LASTEXITCODE -ne 0){throw 'candle failed'}
        & (Join-Path $Wix 'light.exe') -nologo -sval -ext WixBalExtension -ext WixUtilExtension -out $exe $obj
        if($LASTEXITCODE -ne 0){throw 'light failed'}
    } finally { Pop-Location }
    $hash=Get-FileHash -Algorithm SHA256 -LiteralPath $exe
    '{0}  {1}' -f $hash.Hash,(Split-Path -Leaf $exe)
} finally {
    Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
}
