#requires -Version 7.2
# Only synthetic editors under a new temporary directory receive a close request.
$ErrorActionPreference = 'Stop'
$root = (New-Item -ItemType Directory -Path (Join-Path $env:TEMP ('SnapStep-check-' + [guid]::NewGuid().ToString('N')))).FullName
$compiler = "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$source = Join-Path $root 'Fixture.cs'
@'
using System;
using System.Windows.Forms;
class Fixture {
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr handle, int command);
    [STAThread] static int Main(string[] args) {
        if (args.Length == 4 && args[0] == "shortcut") {
            CloseSnapStep.UpdateLegacyShortcut(args[1], args[2], new[] { args[3] });
            return 0;
        }
        if (args.Length == 2)
            return CloseSnapStep.TryClose(args[0], args[1] == "interactive", 1800) ? 0 : 1;
        var window = new Form { Text = args[0] == "legacy" ? "SnapSteps Studio" :
            args[0] == "recording" ? "SnapStep  \u2022  Recording controls" : "SnapStep",
            WindowState = FormWindowState.Minimized };
        bool done = false;
        window.FormClosing += (s, e) => {
            if (!done && args[0] == "decline") e.Cancel = true;
            if (!done && args[0] == "recording") Environment.ExitCode = 2;
        };
        var timer = new Timer { Interval = 15000 };
        window.Shown += (s,e) => ShowWindow(window.Handle, 7);
        timer.Tick += (s, e) => { done = true; window.Close(); };
        timer.Start();
        Application.Run(window);
        return Environment.ExitCode;
    }
}
'@ | Set-Content -LiteralPath $source -Encoding ascii
$editor = Join-Path $root 'SnapStep.exe'
$legacy = Join-Path $root 'SnapSteps.exe'
$probe = Join-Path $root 'Probe.exe'
$other = Join-Path (New-Item -ItemType Directory -Path (Join-Path $root 'other')).FullName 'SnapStep.exe'
$fixtures = @()
try {
    & $compiler /nologo /target:winexe /main:Fixture "/out:$probe" $source "$PSScriptRoot\..\scripts\CloseSnapStep.cs"
    if ($LASTEXITCODE) { throw 'Fixture compilation failed.' }
    Copy-Item -LiteralPath $probe -Destination $editor
    Copy-Item -LiteralPath $probe -Destination $legacy
    Copy-Item -LiteralPath $probe -Destination $other
    function Start-FixtureWindow($path,$mode) {
        $p = Start-Process -FilePath $path -ArgumentList $mode -WindowStyle Hidden -PassThru
        $launched.Add($p)
        if (!$p.WaitForInputIdle(5000)) { throw 'Fixture not ready.' }
        for ($attempt=0; !$p.MainWindowHandle.ToInt64() -and $attempt -lt 40; $attempt++) {
            Start-Sleep -Milliseconds 50
            $p.Refresh()
        }
        if (!$p.MainWindowHandle.ToInt64()) { throw 'No synthetic window handle.' }
        if ($p.Path -ne $path) { throw 'Fixture path mismatch.' }
        return $p
    }
    function Assert-UpgradeProbe($mode,$expected) {
        $check = Start-Process -FilePath $probe -ArgumentList ('"{0}" {1}' -f $editor,$mode) -WindowStyle Hidden -PassThru
        if (!$check.WaitForExit(5000) -or $check.ExitCode -ne $expected) { throw "Unexpected probe result for $mode, expected $expected." }
    }
    $launched = [Collections.Generic.List[Diagnostics.Process]]::new()
    $fixtures += Start-FixtureWindow $other normal
    $fixtures += Start-FixtureWindow $editor normal
    $fixtures += Start-FixtureWindow $editor normal
    Assert-UpgradeProbe quiet 1
    if ($fixtures.Where({$_.HasExited}).Count) { throw 'Quiet mode must avoid interacting with editors.' }
    Assert-UpgradeProbe interactive 0
    if ($fixtures[0].HasExited -or !$fixtures[1].HasExited -or !$fixtures[2].HasExited) { throw 'Close scope mismatch.' }
    $fixtures += Start-FixtureWindow $editor recording
    $fixtures += Start-FixtureWindow $editor decline
    Assert-UpgradeProbe interactive 1
    if ($fixtures[3].HasExited -or $fixtures[4].HasExited) { throw 'Recording or cancelled editor was closed.' }
    $legacyWindow = Start-FixtureWindow $legacy legacy
    $check = Start-Process -FilePath $probe -ArgumentList ('"{0}" interactive' -f $legacy) -WindowStyle Hidden -PassThru
    if (!$check.WaitForExit(5000) -or $check.ExitCode -ne 0 -or !$legacyWindow.HasExited) { throw 'Legacy Studio did not close normally.' }
    $shell = New-Object -ComObject WScript.Shell
    try {
        foreach ($fixture in @(@($legacy,'',$editor), @($legacy,'--profile',$legacy), @($other,'',$other))) {
            $shortcut = Join-Path $root 'SnapSteps.lnk'
            $link = $shell.CreateShortcut($shortcut)
            $link.TargetPath = $fixture[0]
            $link.Arguments = $fixture[1]
            $link.Save()
            $null = [Runtime.InteropServices.Marshal]::FinalReleaseComObject($link)
            $arguments = 'shortcut "{0}" "{1}" "{2}"' -f $shortcut,$editor,$legacy
            $check = Start-Process -FilePath $probe -ArgumentList $arguments -WindowStyle Hidden -PassThru
            if (!$check.WaitForExit(5000) -or $check.ExitCode -ne 0) { throw 'Legacy shortcut probe failed.' }
            $link = $shell.CreateShortcut($shortcut)
            try { if ($link.TargetPath -ne $fixture[2] -or $link.Arguments -ne $fixture[1]) { throw 'Unexpected shortcut migration.' } }
            finally { $null = [Runtime.InteropServices.Marshal]::FinalReleaseComObject($link) }
        }
    }
    finally { $null = [Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell) }
    Write-Output 'Passed multiple editors, path isolation, quiet mode, recording and declined close.'
    Write-Output 'Passed legacy Studio close and migration of only the standard legacy shortcut.'
}
finally {
    foreach ($p in $launched) { $null = $p.WaitForExit(17000) }
    $item = Get-Item -LiteralPath $root
    if ($item.Name -match '^SnapStep-check-[0-9a-f]{32}$' -and $item.Parent.FullName -eq (Resolve-Path $env:TEMP).Path.TrimEnd('\') -and !$item.LinkType) {
        Remove-Item -LiteralPath $item.FullName -Recurse -Force
    }
}
