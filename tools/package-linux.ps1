<#
 Builds the Linux download, on Windows or on Linux (PowerShell and the .NET 10 SDK):

   release/QuickSweep-linux-x64-1.0.6.tar.gz  and  .sha256
     QuickSweep-linux-x64-1.0.6/
       install.sh  uninstall.sh
       README.txt  LICENSE  THIRD-PARTY-NOTICES.md  licenses/
       app/                the self-contained program (no .NET needed on the other side)

   ./tools/package-linux.ps1 -Version 1.0.6

 Without -Module and -Extra this is the plain public program. -Module <project folder>[,<another>] builds those modules too and puts
 the DLL of each into app/modules/. -Extra <folder>[,<another>] copies a prepared folder of a module's own files to
 app/modules/<its name>/, as it is; programs and scripts in it get mode 0755, and an uninstall.sh in it is run by uninstall.sh.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Version,
    [string[]]$Module = @(),
    [string[]]$Extra = @(),
    [string]$OutDir = (Join-Path $PSScriptRoot '../release'),
    [string]$NuGetCache = $env:NUGET_PACKAGES
)
$ErrorActionPreference = 'Stop'
if ($NuGetCache) { $env:NUGET_PACKAGES = $NuGetCache }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:MSBUILDDISABLENODEREUSE = '1'

$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$quiet = '--disable-build-servers', '-nodeReuse:false'
$name = "QuickSweep-linux-x64-$Version"
New-Item -ItemType Directory -Force $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path
$work = Join-Path $OutDir 'linux-stage'
$stage = Join-Path $work $name
$app = Join-Path $stage 'app'
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory -Force $app | Out-Null

dotnet publish (Join-Path $root 'src/QuickSweep.Linux/QuickSweep.Linux.csproj') -c Release -r linux-x64 --self-contained true "-p:Version=$Version" @quiet -o $app
if ($LASTEXITCODE -ne 0) { throw 'publish failed' }

$modules = @($Module | ForEach-Object { $_ -split ',' } | Where-Object { $_ })
$extras = @($Extra | ForEach-Object { $_ -split ',' } | Where-Object { $_ })
foreach ($m in $modules) {
    $tmp = Join-Path $work 'module'
    if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
    dotnet publish $m -c Release -r linux-x64 --self-contained false -p:PublishReadyToRun=true @quiet -o $tmp
    if ($LASTEXITCODE -ne 0) { throw "publishing the module $m failed" }
    # only the module's own DLL: publishing may drop files of the program there too, and those are in app/ already
    $dll = @(Get-ChildItem $tmp -Filter *.dll | Where-Object { -not (Test-Path (Join-Path $app $_.Name)) })
    if ($dll.Count -ne 1) { throw "A module is one DLL, but $m gave $($dll.Count): $($dll.Name -join ', ')" }
    New-Item -ItemType Directory -Force (Join-Path $app 'modules') | Out-Null
    Move-Item $dll[0].FullName (Join-Path $app 'modules')
    Remove-Item $tmp -Recurse -Force
    Write-Host "Module $($dll[0].Name)"
}
foreach ($folder in $extras) {
    if (-not (Test-Path $folder -PathType Container)) { throw "-Extra $folder is not a folder" }
    $into = Join-Path (Join-Path $app 'modules') (Get-Item $folder).Name
    if (Test-Path $into) { throw "Two -Extra folders are named $((Get-Item $folder).Name)" }
    New-Item -ItemType Directory -Force $into | Out-Null
    Get-ChildItem $folder -Force | Copy-Item -Destination $into -Recurse -Force
}
if (-not $modules -and -not $extras -and (Test-Path (Join-Path $app 'modules'))) {
    throw 'The build has a modules folder although no module was asked for: the release is the plain program.'
}

$parts = Join-Path $root 'packaging/linux'
Copy-Item (Join-Path $parts 'icons') (Join-Path $app 'icons') -Recurse
foreach ($f in 'install.sh', 'uninstall.sh') { Copy-Item (Join-Path $parts $f) $stage }
foreach ($f in 'LICENSE', 'THIRD-PARTY-NOTICES.md') { Copy-Item (Join-Path $root $f) $stage }
Copy-Item (Join-Path $root 'licenses') (Join-Path $stage 'licenses') -Recurse
(Get-Content (Join-Path $parts 'README.txt') -Raw).Replace('@VERSION@', $Version) | Set-Content (Join-Path $stage 'README.txt') -Encoding ascii

$pack = Join-Path $parts 'pack'
dotnet build $pack -c Release @quiet -v quiet
if ($LASTEXITCODE -ne 0) { throw 'building the packer failed' }
dotnet (Join-Path $pack 'bin/Release/net10.0/pack.dll') $stage (Join-Path $OutDir "$name.tar.gz")
if ($LASTEXITCODE -ne 0) { throw 'packing failed' }
Remove-Item $work -Recurse -Force
