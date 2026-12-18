$ErrorActionPreference = 'Stop'

$source = Join-Path $PSScriptRoot '..\src\SnapStep.Studio\EdgeSpeech'
$stage = New-Item -ItemType Directory -Force -Path (Join-Path $PSScriptRoot '..\artifacts\OnlineVoiceBuild')
$runtime = Join-Path $stage.FullName 'EdgeSpeech'
$archive = Join-Path $stage.FullName 'python-3.14.11-embed-amd64.zip'
$hash = '52b9775fe08eb7344068fb2ea161482cd78fdccbbe921603271cd60aaaec5964'
$priorCache = $env:UV_CACHE_DIR
$env:UV_CACHE_DIR = Join-Path $stage.FullName 'uv-cache'

try {
    if (!(Test-Path -LiteralPath $archive)) {
        Invoke-WebRequest -Uri 'https://www.python.org/ftp/python/3.14.11/python-3.14.11-embed-amd64.zip' -OutFile $archive
    }
    if ((Get-FileHash -LiteralPath $archive).Hash -ne $hash) {
        throw 'CPython archive hash mismatch. Replace the incomplete download and retry.'
    }

    Expand-Archive -LiteralPath $archive -DestinationPath $runtime -Force
    $python = Join-Path $runtime 'python.exe'
    $packages = Join-Path $runtime 'packages'
    $lock = Join-Path $source 'requirements.lock'
    uv pip install --target $packages --python $python --require-hashes --only-binary :all: --index-url https://pypi.org/simple -r $lock
    if ($LASTEXITCODE -ne 0) { throw 'Could not install the locked speech dependencies.' }
    Set-Content -LiteralPath (Join-Path $runtime 'python314._pth') -Encoding ascii -Value @('python314.zip', '.', 'packages')
    Copy-Item -LiteralPath (Join-Path $source 'speech.py') -Destination (Join-Path $runtime 'speech.py')
    & $python -B -c 'import edge_tts'
    if ($LASTEXITCODE -ne 0) { throw 'Could not load the speech companion.' }
    Write-Output "Staged speech companion at $runtime"
}
finally { $env:UV_CACHE_DIR = $priorCache }
