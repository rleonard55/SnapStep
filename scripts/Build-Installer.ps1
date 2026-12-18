#requires -Version 7.2
# Build from a fresh, self-contained publish. Never harvest an installed app or a user's profile.
param([switch]$IncludeLocalAudio)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\SnapStep.Studio\SnapStep.Studio.csproj'
$properties = ([xml](Get-Content -Raw -LiteralPath $project)).Project.PropertyGroup
$version = $properties.Version | Where-Object { $_ }
$msiVersion = $properties.WindowsInstallerVersion | Where-Object { $_ }
if ($version -notmatch '^\d+\.\d+\.\d+(?:-preview\.\d+)?$') {
    throw 'Assign a valid release or preview version before packaging.'
}
if (!$msiVersion) {
    $msiVersion = if ($version -match '^(\d+)\.(\d+)\.0-preview\.(\d+)$') {
        "$($Matches[1]).$($Matches[2]).$($Matches[3])"
    } else { $version }
}
if ($msiVersion -notmatch '^(\d{1,3})\.(\d{1,3})\.(\d{1,5})$' -or
    [int]$Matches[1] -gt 255 -or [int]$Matches[2] -gt 255 -or [int]$Matches[3] -gt 65535) {
    throw 'Assign a valid three-part Windows Installer version.'
}
$output = Join-Path $root 'artifacts\Installer'
$stage = (New-Item -ItemType Directory -Path (Join-Path $output ([guid]::NewGuid().ToString('N')))).FullName
$name = "SnapStep-$version-x64.msi"
$app = Join-Path $stage 'app'
$msi = Join-Path $stage $name
if (!(Test-Path -LiteralPath (Join-Path $root 'artifacts\OnlineVoiceBuild\EdgeSpeech\python.exe'))) {
    throw 'Run scripts\Prepare-EdgeSpeech.ps1 before building the installer.'
}
$publishOptions = @('-r', 'win-x64', '-p:SelfContained=true', '-p:PublishReadyToRun=true')
if ($IncludeLocalAudio) { $publishOptions += '-p:IncludeLocalAudio=true' }
dotnet restore $project --locked-mode --configfile (Join-Path $root 'NuGet.Config') @publishOptions
if ($LASTEXITCODE) { throw 'Locked restore of the runtime and ReadyToRun compiler failed.' }
dotnet publish $project -c Release --no-restore @publishOptions -p:DebugType=None -o $app
if ($LASTEXITCODE) { throw 'Self-contained publish failed.' }
if (!$IncludeLocalAudio -and (Test-Path -LiteralPath (Join-Path $app 'Assets\Sounds'))) {
    throw 'Optional local audio is present in the standard publish.'
}
if (!(Test-Path -LiteralPath (Join-Path $app 'Assets\Guides\Getting started with SnapStep.snapstep') -PathType Leaf)) {
    throw 'The Getting started walkthrough is missing from the publish.'
}

# A new process releases all Windows Installer COM handles before the package is verified.
& (Join-Path $PSHOME 'pwsh.exe') -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'New-SnapStepMsi.ps1') -Stage $stage -PackageName $name -Version $msiVersion
if ($LASTEXITCODE) { throw 'MSI creation failed.' }
& (Join-Path $PSHOME 'pwsh.exe') -NoProfile -NonInteractive -File (Join-Path $root 'tests\Check-Installer.ps1') -Package $msi -Source $app
if ($LASTEXITCODE) { throw 'MSI verification failed.' }

$final = Join-Path $output $name
[IO.File]::Move($msi, $final, $true)
Get-FileHash -LiteralPath $final -Algorithm SHA256 | Format-List Path,Hash

# The validated MSI is self-contained. Only discard this run's private staging folder.
$work = Get-Item -LiteralPath $stage
if ($work.Parent.FullName -eq (Resolve-Path -LiteralPath $output).Path -and $work.Name -match '^[0-9a-f]{32}$' -and
    !($work.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    Remove-Item -LiteralPath $work.FullName -Recurse -Force
}
