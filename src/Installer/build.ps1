param(
    [Parameter(Mandatory = $true)]
    [string]$OutputDir
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (Test-Path -LiteralPath $OutputDir -PathType Container) {
    if (Get-ChildItem -LiteralPath $OutputDir -Force | Select-Object -First 1) {
        throw "Output folder is not empty: $OutputDir"
    }
}
New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
$OutputDir = (Resolve-Path -LiteralPath $OutputDir).ProviderPath

$projectPath = Join-Path $PSScriptRoot '..\CaptionStudio.App\CaptionStudio.App.csproj'
$version = ([xml](Get-Content -Raw -LiteralPath $projectPath)).SelectSingleNode('//Version').InnerText.Trim()

$isccCandidates = @(
    if ($env:LOCALAPPDATA) { Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 7\ISCC.exe' }
    if ($env:ProgramFiles) { Join-Path $env:ProgramFiles 'Inno Setup 7\ISCC.exe' }
    if (${env:ProgramFiles(x86)}) { Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 7\ISCC.exe' }
)
$iscc = $isccCandidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 7 is not installed.' }

$appDir = Join-Path $OutputDir 'app'
& dotnet publish $projectPath -c Release -r win-x64 --self-contained true -o $appDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }

$dotnetDir = Split-Path -Parent (Get-Command dotnet).Source
$licensesDir = Join-Path $appDir 'licenses'
New-Item -ItemType Directory -Path $licensesDir -Force | Out-Null
foreach ($fileName in @('LICENSE.txt', 'ThirdPartyNotices.txt')) {
    $sourcePath = Join-Path $dotnetDir $fileName
    if (-not (Test-Path -LiteralPath $sourcePath -PathType Leaf)) {
        throw "Missing license file: $sourcePath"
    }
    Copy-Item -LiteralPath $sourcePath -Destination (Join-Path $licensesDir "dotnet-$fileName")
}

$setupDir = Join-Path $OutputDir 'setup'
New-Item -ItemType Directory -Path $setupDir -Force | Out-Null
$issPath = Join-Path $PSScriptRoot 'GreenCaptionStudio.iss'
& $iscc /Q "/DAppVersion=$version" "/DSourceDir=$appDir" "/O$setupDir" $issPath
if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE." }

$setupFile = Join-Path $setupDir "GreenCaptionStudio-Setup-$version.exe"
$setup = Get-Item -LiteralPath $setupFile
$hash = Get-FileHash -LiteralPath $setupFile -Algorithm SHA256
Write-Host "Setup: $($setup.FullName)"
Write-Host "Size: $([math]::Round($setup.Length / 1MB, 2)) MB"
Write-Host "SHA256: $($hash.Hash)"
