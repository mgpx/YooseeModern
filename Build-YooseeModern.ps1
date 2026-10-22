param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',
    [string]$IoTVideoSdkRoot = ''
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($IoTVideoSdkRoot)) {
    $IoTVideoSdkRoot = Join-Path $PSScriptRoot 'vendor\IoTVideo-PC'
    if (-not (Test-Path -LiteralPath $IoTVideoSdkRoot)) {
        $IoTVideoSdkRoot = Join-Path $PSScriptRoot '..\vendor\IoTVideo-PC'
    }
}
if (-not (Test-Path -LiteralPath $IoTVideoSdkRoot)) {
    throw 'SDK IoTVideo PC não encontrado. Informe o caminho com -IoTVideoSdkRoot.'
}

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path -LiteralPath $vswhere)) {
    throw 'Não foi encontrado o vswhere do Visual Studio 2022.'
}

$vsPath = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if ([string]::IsNullOrWhiteSpace($vsPath)) {
    throw 'Instale as ferramentas C++ para desktop do Visual Studio 2022.'
}

$devCmd = Join-Path $vsPath 'Common7\Tools\VsDevCmd.bat'
$msbuild = Join-Path $vsPath 'MSBuild\Current\Bin\MSBuild.exe'
$bridgeProject = Join-Path $PSScriptRoot 'VideoBridge\VideoBridge.vcxproj'
$sdkRoot = (Resolve-Path -LiteralPath $IoTVideoSdkRoot).Path
$command = '"{0}" -arch=amd64 && "{1}" "{2}" /p:Configuration={3} /p:Platform=x64 /p:IoTVideoSdkRoot="{4}" /v:minimal' -f `
    $devCmd, $msbuild, $bridgeProject, $Configuration, $sdkRoot

& $env:ComSpec /d /s /c $command
if ($LASTEXITCODE -ne 0) {
    throw "A compilação da ponte C++/CLI falhou (código $LASTEXITCODE)."
}

& dotnet build (Join-Path $PSScriptRoot 'YooseeModern\YooseeModern.csproj') --configuration $Configuration "-p:IoTVideoSdkRoot=$sdkRoot"
if ($LASTEXITCODE -ne 0) {
    throw "A compilação do aplicativo WPF falhou (código $LASTEXITCODE)."
}
