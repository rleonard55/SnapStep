#requires -Version 7.2
param([ValidateRange(1,100)][int]$Pairs = 10)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\SnapStep.Studio\SnapStep.Studio.csproj'
$dir = (New-Item -Path (Join-Path $root 'artifacts\Startup' ([guid]::NewGuid().ToString('N'))) -ItemType Directory).FullName
Write-Output $dir
dotnet restore $project --locked-mode -r win-x64 -p:SelfContained=true -p:PublishReadyToRun=true --configfile (Join-Path $root 'NuGet.Config')
if ($LASTEXITCODE) { throw 'Startup probe restore failed.' }
foreach ($mode in 'false','true') {
    dotnet publish $project --no-restore -c Release -r win-x64 --self-contained true -p:DebugType=None -p:StartupProbe=true `
        "-p:BaseOutputPath=$dir\bin/" "-p:PublishReadyToRun=$mode" -o (Join-Path $dir $mode)
    if ($LASTEXITCODE) { throw 'Startup probe publish failed.' }
}

function Measure-HomeScreen([string]$Folder) {
    $exe = Join-Path $Folder 'SnapStep.exe'
    if ((Get-Item -LiteralPath (Join-Path $Folder 'SnapStep.dll')).VersionInfo.FileDescription -ne 'SnapStep Startup Probe') {
        throw 'Refusing to start a regular build with a real profile.'
    }
    $process = [Diagnostics.Process]::new()
    $process.StartInfo = [Diagnostics.ProcessStartInfo]@{
        FileName = $exe
        WorkingDirectory = $Folder
        UseShellExecute = $false
        RedirectStandardOutput = $true
        CreateNoWindow = $true
    }
    $started = $false
    try {
        $timer = [Diagnostics.Stopwatch]::StartNew()
        $started = $process.Start()
        if (!$started) { throw 'Failed to start the startup probe.' }
        $line = $process.StandardOutput.ReadLineAsync()
        if (!$line.Wait(20000)) { throw 'Timed out waiting for the first home screen render.' }
        $timer.Stop()
        if ($line.GetAwaiter().GetResult() -ne 'rendered' -or !$process.WaitForExit(5000) -or $process.ExitCode -ne 0) {
            throw 'The startup probe did not report a successful render and close.'
        }
        return [math]::Round($timer.Elapsed.TotalMilliseconds, 1)
    }
    finally {
        if ($started -and !$process.HasExited) { $process.Kill() }
        $process.Dispose()
    }
}

# Warm both sets of files and initialize each private profile. Alternate launch order per pair.
$times = @{ false = @(); true = @() }
foreach ($round in 0..$Pairs) {
    $order = if ($round % 2) { 'true','false' } else { 'false','true' }
    foreach ($mode in $order) {
        $ms = Measure-HomeScreen (Join-Path $dir $mode)
        Write-Output "Pair $round  ReadyToRun=$mode  $ms ms"
        if ($round) { $times[$mode] += $ms }
    }
}
foreach ($mode in 'false','true') {
    $sorted = @($times[$mode] | Sort-Object)
    $median = ($sorted[[int][math]::Floor(($Pairs-1)/2)] + $sorted[[int][math]::Floor($Pairs/2)]) / 2
    $bytes = (Get-ChildItem -LiteralPath (Join-Path $dir $mode) -File -Recurse | Measure-Object Length -Sum).Sum
    Write-Output "ReadyToRun=$mode  Median $median ms  $bytes bytes including benchmark profile"
}

# Both publishes and their private profiles are disposable. Leave failed runs for diagnostics.
$work = Get-Item -LiteralPath $dir
if ($work.Parent.FullName -eq (Resolve-Path -LiteralPath (Join-Path $root 'artifacts\Startup')).Path -and
    $work.Name -match '^[0-9a-f]{32}$' -and !($work.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    Remove-Item -LiteralPath $work.FullName -Recurse -Force
}
