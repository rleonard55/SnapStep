#requires -Version 7.2
# Build from a fresh, self-contained publish. Never harvest an installed app or a user's profile.
param(
    [switch]$IncludeLocalAudio,
    [ValidatePattern('^[A-Fa-f0-9]{40}$')][string]$SigningThumbprint,
    [uri]$TimestampServer = 'https://timestamp.digicert.com'
)

$ErrorActionPreference = 'Stop'
$signTool = $null
$certificateStoreArgs = @()
if ($SigningThumbprint) {
    if (!$TimestampServer.IsAbsoluteUri -or $TimestampServer.Scheme -ne 'https') {
        throw 'Specify an HTTPS RFC 3161 timestamp server.'
    }
    $now = Get-Date
    $stores = foreach ($store in 'Cert:\CurrentUser\My', 'Cert:\LocalMachine\My') {
        $certificate = Get-ChildItem -LiteralPath $store -CodeSigningCert | Where-Object {
            $_.Thumbprint -eq $SigningThumbprint -and $_.HasPrivateKey -and $_.NotBefore -le $now -and $_.NotAfter -gt $now
        } | Select-Object -First 1
        if ($certificate) { $store }
    }
    $certificateStore = $stores | Select-Object -First 1
    if (!$certificateStore) { throw 'The selected Windows code-signing certificate is unavailable, expired, or missing its private key.' }
    if ($certificateStore -eq 'Cert:\LocalMachine\My') { $certificateStoreArgs += '/sm' }
    $signTool = (Get-Command signtool.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
    if (!$signTool) {
        $sdk = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
        $signTool = Get-ChildItem -LiteralPath $sdk -Directory -ErrorAction SilentlyContinue |
            Where-Object Name -match '^\d+\.\d+\.\d+\.\d+$' |
            Sort-Object { [version]$_.Name } -Descending | ForEach-Object { Join-Path $_.FullName 'x64\signtool.exe' } |
            Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    }
    if (!$signTool) { throw 'Install SignTool from the Windows SDK or place it on PATH.' }
}

function Sign-ReleaseFile([string]$path) {
    & $signTool sign /s My @certificateStoreArgs /sha1 $SigningThumbprint /fd SHA256 /tr $TimestampServer.AbsoluteUri /td SHA256 $path
    if ($LASTEXITCODE) { throw "Signing failed for $(Split-Path -Leaf $path)." }
    & $signTool verify /pa /tw $path
    if ($LASTEXITCODE) { throw "Signature or timestamp verification failed for $(Split-Path -Leaf $path)." }
}

$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\SnapStep.Studio\SnapStep.Studio.csproj'
$properties = ([xml](Get-Content -Raw -LiteralPath $project)).Project.PropertyGroup
$version = $properties.Version | Where-Object { $_ }
if ($version -notmatch '^(?<major>0|[1-9][0-9]{0,2})\.(?<minor>0|[1-9][0-9]{0,2})\.(?<patch>0|[1-9][0-9]{0,2})(?:-preview\.(?<preview>[1-9][0-9]{0,2}))?$') {
    throw 'Assign a valid release or preview version before packaging.'
}
# Preserve the earlier 2.0.0 preview numbers and leave each stable patch ahead of its previews.
$sequence = if ($Matches.preview) { [int]$Matches.preview } else { 999 }
$build = 1000 * [int]$Matches.patch + $sequence
if ([int]$Matches.major -gt 255 -or [int]$Matches.minor -gt 255 -or ($Matches.preview -and $sequence -gt 998) -or $build -gt 65535) {
    throw 'The release or preview number exceeds Windows Installer version limits.'
}
$msiVersion = "$($Matches.major).$($Matches.minor).$build"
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
if ($signTool) {
    foreach ($nameToSign in 'SnapStep.exe','SnapStep.dll','SnapStep.Core.dll') {
        Sign-ReleaseFile (Join-Path $app $nameToSign)
    }
}

# A new process releases all Windows Installer COM handles before the package is verified.
& (Join-Path $PSHOME 'pwsh.exe') -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'New-SnapStepMsi.ps1') -Stage $stage -PackageName $name -Version $msiVersion
if ($LASTEXITCODE) { throw 'MSI creation failed.' }
if ($signTool) { Sign-ReleaseFile $msi }
& (Join-Path $PSHOME 'pwsh.exe') -NoProfile -NonInteractive -File (Join-Path $root 'tests\Check-Installer.ps1') -Package $msi -Source $app
if ($LASTEXITCODE) { throw 'MSI verification failed.' }

$final = Join-Path $output $name
[string]$signatureStatus = if ($signTool) { 'Signed and timestamped' } else { 'Unsigned' }
[IO.File]::Move($msi, $final, $true)
Write-Output "$signatureStatus installer."
Get-FileHash -LiteralPath $final -Algorithm SHA256 | Format-List Path,Hash

# The validated MSI is self-contained. Only discard this run's private staging folder.
$work = Get-Item -LiteralPath $stage
if ($work.Parent.FullName -eq (Resolve-Path -LiteralPath $output).Path -and $work.Name -match '^[0-9a-f]{32}$' -and
    !($work.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    Remove-Item -LiteralPath $work.FullName -Recurse -Force
}
