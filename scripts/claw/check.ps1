# Checks an update before it is signed: that nothing changed which an update may not change, the translations, the tests
# and, unless -Quick, that everything builds. Stops at the first thing that fails. Run by .github/workflows/claw-update.yml.
#   -Before   the commit the update started from
#   -Quick    without the builds, for when scripts\package.ps1 builds everything right after
param([string]$Before, [string]$Repository = $env:GITHUB_REPOSITORY, [switch]$Quick)
$ErrorActionPreference = 'Stop'
Set-Location (Resolve-Path (Join-Path $PSScriptRoot '..\..'))

function Invoke-Step([string]$name, [scriptblock]$step) {
    Write-Host "==> $name"
    $global:LASTEXITCODE = 0
    & $step
    if ($LASTEXITCODE -ne 0) { throw "Failed: $name" }
}

$guard = @('scripts/claw/claw.py', 'guard', '--repository', $Repository)
if ($Before) { $guard += @('--before', $Before) }
Invoke-Step 'What an update may not change' { python @guard }
Invoke-Step 'Translations' { python scripts/check-translations.py }
Invoke-Step 'Unit tests' { dotnet test Scarlett.Tests/Scarlett.Tests.csproj --configuration Release -- RunConfiguration.TreatNoTestsAsError=true }
if ($Quick) { return }

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$msbuild = Join-Path (& $vswhere -latest -products * -requires Microsoft.Component.MSBuild -property installationPath) 'MSBuild\Current\Bin\MSBuild.exe'
$release = @('/m', '/v:minimal', '/nologo', '/p:Configuration=Release', '/p:Platform=x64')
Invoke-Step 'Frame limiter library' { & $msbuild ScarlettLimiter\ScarlettLimiter.vcxproj @release }
Invoke-Step 'App' { & $msbuild Scarlett\Scarlett.csproj /restore @release /p:RuntimeIdentifier=win-x64 }
Invoke-Step 'Command Center widget' { & $msbuild ScarlettWidget\ScarlettWidget.csproj /restore @release /p:AppxPackageSigningEnabled=false }
Write-Host 'Everything passed.'
