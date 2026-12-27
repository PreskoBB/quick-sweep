<#
 Builds Quick Sweep and publishes it to .\dist (framework-dependent, ReadyToRun; needs the .NET 10 Desktop Runtime).
 Optional parameters keep caches off the system drive and stamp a version:
   .\build.ps1 -NuGetCache D:\nuget\packages -Version 1.2.0
 Without -Module the result is the plain program. -Module <project folder>[,<another>] builds those modules too (extra pages, see
 "Modules" in the README) and puts the DLL of each into .\dist\modules, from where install.ps1 installs them with the program:
   .\build.ps1 -Module tests\SampleModule
#>
[CmdletBinding()]
param(
    [string]$NuGetCache = $env:NUGET_PACKAGES,
    [string]$Output = (Join-Path $PSScriptRoot 'dist'),
    [string]$Version,
    [string[]]$Module = @()
)
$ErrorActionPreference = 'Stop'
if ($NuGetCache) { $env:NUGET_PACKAGES = $NuGetCache }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:MSBUILDDISABLENODEREUSE = '1'

$proj = Join-Path $PSScriptRoot 'src\QuickSweep\QuickSweep.csproj'
if (Test-Path $Output) { Remove-Item $Output -Recurse -Force }
$extra = @()
if ($Version) { $extra += "-p:Version=$Version" }
dotnet publish $proj -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true @extra `
    --disable-build-servers -nodeReuse:false -o $Output
if ($LASTEXITCODE -ne 0) { throw 'publish failed' }
foreach ($m in $Module) {
    $tmp = $Output.TrimEnd('\', '/') + '-module'       # beside the output, so a build that fails leaves nothing in it
    if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
    dotnet publish $m -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true --disable-build-servers -nodeReuse:false -o $tmp
    if ($LASTEXITCODE -ne 0) { throw "publishing the module $m failed" }
    $dll = @(Get-ChildItem $tmp -Filter *.dll)
    if ($dll.Count -ne 1) { throw "A module is one DLL, but $m gave $($dll.Count): $($dll.Name -join ', ')" }
    New-Item -ItemType Directory -Force (Join-Path $Output 'modules') | Out-Null
    Move-Item $dll[0].FullName (Join-Path $Output 'modules')
    Remove-Item $tmp -Recurse -Force
    Write-Host "Module $($dll[0].Name)"
}
Write-Host "Published to $Output"
