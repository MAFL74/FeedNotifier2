[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Compiler
)

$ErrorActionPreference = 'Stop'
$compilerPath = (Resolve-Path -LiteralPath $Compiler).Path
$repoRoot = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repoRoot 'src/FeedNotifier2/FeedNotifier2.csproj'
$version = dotnet msbuild $project -nologo -getProperty:Version
if ($LASTEXITCODE -ne 0 -or $version -notmatch '^\d+\.\d+\.\d+$') {
    throw 'Could not determine the application version.'
}

$releaseDir = Join-Path $repoRoot "artifacts/v$version"
$publishDir = Join-Path $releaseDir 'win-x64'
dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o $publishDir
if ($LASTEXITCODE -ne 0) { throw 'Application publish failed.' }

# Ship the license and notices from the exact runtime packs used by this build.
$assets = Get-Content -LiteralPath (Join-Path (Split-Path -Parent $project) 'obj/project.assets.json') -Raw | ConvertFrom-Json
$runtimePacks = $assets.project.frameworks.PSObject.Properties.Value.downloadDependencies |
    Where-Object { $_.name -in 'Microsoft.NETCore.App.Runtime.win-x64', 'Microsoft.WindowsDesktop.App.Runtime.win-x64' }
foreach ($pack in $runtimePacks) {
    $packName = $pack.name.ToLowerInvariant()
    $packVersion = ($pack.version -split ',')[0].TrimStart('[')
    $packPath = $assets.packageFolders.PSObject.Properties.Name |
        ForEach-Object { Join-Path $_ "$packName/$packVersion" } |
        Where-Object { Test-Path -LiteralPath $_ } |
        Select-Object -First 1
    if (-not $packPath) { throw "Runtime pack $packName $packVersion was not found." }
    foreach ($document in Get-ChildItem -LiteralPath $packPath -File | Where-Object { $_.Name -in 'LICENSE', 'LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT' }) {
        $fileName = if ($document.Extension) { $document.Name } else { $document.Name + '.txt' }
        Copy-Item -LiteralPath $document.FullName -Destination (Join-Path $publishDir "$packName-$fileName")
    }
}

$scriptPath = Join-Path $PSScriptRoot 'FeedNotifier2.iss'
& $compilerPath "/DAppVersion=$version" "/DPublishDir=$publishDir" "/DReleaseDir=$releaseDir" $scriptPath
if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed.' }

$setup = Join-Path $releaseDir "FeedNotifier2-$version-win-x64-Setup.exe"
$hash = (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  $(Split-Path -Leaf $setup)" | Set-Content -LiteralPath "$setup.sha256" -Encoding ascii
Write-Output $setup
