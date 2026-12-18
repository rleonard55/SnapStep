# Start a separate, attended build with redirected stdio. Never grant access in this smoke test.
$ErrorActionPreference = 'Stop'
$target = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\artifacts\SnapStep\SnapStep.exe')).Path
if (Get-Process -Name SnapStep -ErrorAction SilentlyContinue) {
    throw 'Close any open SnapStep preview before this smoke test.'
}

$info = New-Object System.Diagnostics.ProcessStartInfo
$info.FileName = $target
$info.WorkingDirectory = Split-Path -Parent $target
$info.Arguments = '--mcp'
$info.UseShellExecute = $false
$info.WindowStyle = [System.Diagnostics.ProcessWindowStyle]::Hidden
$info.RedirectStandardInput = $true
$info.RedirectStandardOutput = $true
$info.RedirectStandardError = $true
$process = [System.Diagnostics.Process]::Start($info)
function Invoke-SnapStepSmokeRequest([int] $Id, [string] $Method, [hashtable] $Parameters) {
    $payload = @{jsonrpc='2.0'; id=$Id; method=$Method; params=$Parameters}
    $process.StandardInput.WriteLine(($payload | ConvertTo-Json -Compress -Depth 8))
    for ($n = 0; $n -lt 6; $n++) {
        $next = $process.StandardOutput.ReadLineAsync()
        if (!$next.Wait(12000)) { throw "Timed out waiting for $Method" }
        if (!$next.Result) { throw "No MCP response to $Method" }
        $message = $next.Result | ConvertFrom-Json
        if ($message.id -eq $Id) {
            if ($message.error) { throw "MCP protocol error in $Method" }
            return $message.result
        }
    }
    throw "Response not received for $Method"
}
try {
    $server = Invoke-SnapStepSmokeRequest 1 'initialize' @{
        protocolVersion='2025-11-25'; capabilities=@{}; clientInfo=@{name='snapstep-smoke'; version='1.0'}
    }
    if ($server.serverInfo.name -ne 'SnapStep') { throw 'Unexpected server identity' }
    $process.StandardInput.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
    $list = Invoke-SnapStepSmokeRequest 2 'tools/list' @{}
    if ($list.tools.Count -ne 8) { throw 'Unexpected tool inventory' }
    $status = Invoke-SnapStepSmokeRequest 3 'tools/call' @{name='snapstep_system_status';arguments=@{}}
    if ($status.structuredContent.access -ne 'None') { throw 'Unexpected initial grant' }
    $read = Invoke-SnapStepSmokeRequest 4 'tools/call' @{name='snapstep_project_get';arguments=@{}}
    if (!$read.isError -or $read.structuredContent.code -ne 'access_denied') { throw 'Unexpected data access' }
    Write-Output 'MCP initialize, eight tool definitions, status and default access denial passed.'
}
finally {
    if (!$process.HasExited) {
        $process.StandardInput.Close()
        $process.Refresh()
        [void]$process.CloseMainWindow()
        if (!$process.WaitForExit(6000)) { Write-Warning 'The test editor is still open. Close only the smoke-test window.' }
    }
    $process.Dispose()
}
