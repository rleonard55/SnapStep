#requires -Version 7.2
# Validate a locally built SnapStep MSI. No InstallExecute, registration or app launch.
param(
    [Parameter(Mandatory)][string]$Package,
    [Parameter(Mandatory)][string]$Source
)
$ErrorActionPreference = 'Stop'
$Package = (Resolve-Path -LiteralPath $Package).Path
$Source = (Resolve-Path -LiteralPath $Source).Path
$installer = New-Object -ComObject WindowsInstaller.Installer
$installer.GetType().InvokeMember('UILevel','SetProperty',$null,$installer,@(2))
$db = $installer.OpenDatabase($Package,0)
function Assert-Installer([bool]$Valid, [string]$Message) {
    if (!$Valid) { throw $Message }
}
function Read-InstallerTable([string]$Table, [string[]]$Columns) {
    $view = $db.OpenView("SELECT * FROM $Table")
    $null = $view.Execute()
    try {
        while ($row = $view.Fetch()) {
            $values = @{}
            for ($k = 0; $k -lt $Columns.Count; $k++) { $values[$Columns[$k]] = $row.StringData($k+1) }
            [pscustomobject]$values
        }
    }
    finally { $null = $view.Close() }
}

$summary = $db.SummaryInformation(0)
Assert-Installer ($summary.Property(7) -eq 'x64;1033' -and $summary.Property(15) -eq 10) 'Unexpected platform or privilege settings.'
$registry = @{}
foreach ($row in (Read-InstallerTable Registry Id,Root,Key,Name,Value,Component)) {
    Assert-Installer ($row.Root -eq '1' -and $row.Key -notmatch 'UserChoice|AssistantPreview') "Unexpected registry scope at '$($row.Id)' root '$($row.Root)' key '$($row.Key)'."
    $registry[$row.Id] = $row
}
Assert-Installer ($registry.Extension.Key -eq 'Software\Classes\.snapstep' -and $registry.Extension.Value -eq 'SnapStep.Project' -and
    $registry.Extension.Component -eq 'ProjectDefault') 'Missing project default.'
Assert-Installer ($registry.OpenProject.Key -eq 'Software\Classes\SnapStep.Project\shell\open\command' -and
    $registry.OpenProject.Value -ceq '"[#SnapStepExe]" "%1"') 'Invalid shell open command.'
Assert-Installer ($registry.OpenWith.Key -eq 'Software\Classes\.snapstep\OpenWithProgids' -and
    $registry.OpenWith.Name -eq 'SnapStep.Project' -and $registry.FileAssociation.Name -eq '.snapstep' -and
    $registry.FileAssociation.Value -eq 'SnapStep.Project' -and $registry.Registered.Value -eq 'Software\SnapStep\Capabilities') 'Missing Open With registration.'
$shortcut = Read-InstallerTable Shortcut Id,Directory,Name,Component,Target
Assert-Installer ($shortcut.Directory -eq 'ProgramMenuFolder' -and $shortcut.Target -eq '[#SnapStepExe]') 'Invalid Start menu entry.'
$actions = (Read-InstallerTable InstallExecuteSequence Action).Action
foreach ($action in 'RemoveExistingProducts','RemoveFiles','RemoveShortcuts','RemoveRegistryValues','WriteRegistryValues','InstallFiles','InstallFinalize') {
    Assert-Installer ($action -in $actions) "Missing standard action $action."
}
$custom = @(Read-InstallerTable CustomAction Action,Type,Source,Target)
$close = $custom | Where-Object Action -eq CloseSnapStep
$launch = $custom | Where-Object Action -eq LaunchSnapStep
$migrate = $custom | Where-Object Action -eq MigrateLegacyShortcuts
Assert-Installer ($custom.Count -eq 3 -and $close.Type -eq '2' -and $close.Source -eq 'CloseEditor' -and
    $close.Target -ceq '[UILevel]' -and $launch.Type -eq '210' -and $launch.Source -eq 'SnapStepExe' -and
    !$launch.Target -and $migrate.Type -eq '66' -and $migrate.Source -eq 'CloseEditor' -and
    $migrate.Target -eq 'migrate-shortcuts') 'Unexpected installer code or launch target.'
$binary = @(Read-InstallerTable Binary Name)
Assert-Installer ($binary.Count -eq 1 -and $binary[0].Name -eq 'CloseEditor') 'Unexpected upgrade helper.'
$execute = @{}
foreach ($row in (Read-InstallerTable InstallExecuteSequence Action,Condition,Sequence)) { $execute[$row.Action] = $row }
Assert-Installer ([int]$execute.CloseSnapStep.Sequence -gt [int]$execute.CostFinalize.Sequence -and
    [int]$execute.CloseSnapStep.Sequence -lt [int]$execute.InstallValidate.Sequence -and
    [int]$execute.MigrateLegacyShortcuts.Sequence -gt [int]$execute.InstallFinalize.Sequence -and
    [int]$execute.LaunchSnapStep.Sequence -gt [int]$execute.MigrateLegacyShortcuts.Sequence) 'Unsafe upgrade ordering.'
foreach ($table in 'InstallUISequence','AdminExecuteSequence','AdminUISequence') {
    $names = (Read-InstallerTable $table Action).Action
    Assert-Installer ('CloseSnapStep' -notin $names -and 'MigrateLegacyShortcuts' -notin $names -and 'LaunchSnapStep' -notin $names) "Unexpected lifecycle action in $table."
}
$media = Read-InstallerTable Media Id,LastSequence,Prompt,Cabinet
Assert-Installer ($media.Cabinet -eq '#SnapStep.cab') 'Expected a single embedded cabinet.'

# The MSI engine calculates target paths and component selection in memory.
# Test vacant, self-owned and unrelated defaults without changing a registry value.
foreach ($handler in '','SnapStep.Project','Existing.Editor') {
    $session = $installer.OpenPackage($Package,1)
    Assert-Installer ($session.DoAction('FindRelatedProducts') -eq 1) 'Upgrade detection failed.'
    Assert-Installer ($session.DoAction('AppSearch') -eq 1 -and [int]$session.Property('WINDOWS_BUILD') -ge 19041) 'OS detection failed.'
    Assert-Installer ($session.DoAction('LaunchConditions') -eq 1) 'Launch conditions failed.'
    $session.Property('EXISTING_HANDLER') = $handler
    foreach ($action in 'CostInitialize','FileCost','CostFinalize') {
        Assert-Installer ($session.DoAction($action) -eq 1) "Failed installer action $action."
    }
    Assert-Installer (!$session.Property('ALLUSERS') -and $session.ComponentRequestState('Shell') -eq 3) 'Expected a per-user shell component.'
    Assert-Installer (($session.ComponentRequestState('ProjectDefault') -eq 3) -eq ($handler -ne 'Existing.Editor')) 'Default handler conflict.'
    $exe = Join-Path $session.Property('LocalAppDataFolder') 'Programs\SnapStep\SnapStep.exe'
    $command = $installer.CreateRecord(0)
    $command.StringData(0) = $registry.OpenProject.Value
    Assert-Installer ($session.FormatRecord($command) -eq ('"' + $exe + '" "%1"')) 'Open command did not resolve to the installed app.'
    # Exercise real MSI condition syntax without invoking either action or altering installed products.
    $session.Property('OLDER_SNAPSTEP') = ''
    $session.Property('LEGACY_SNAPSTEPS_VERSION') = ''
    $session.Property('LEGACY_SNAPSTEPS_PUBLISHER') = ''
    foreach ($action in 'CloseSnapStep','MigrateLegacyShortcuts','LaunchSnapStep') {
        Assert-Installer ($session.EvaluateCondition($execute[$action].Condition) -eq 0) 'First install must skip upgrade actions.'
    }
    $session.Property('OLDER_SNAPSTEP') = 'fixture'
    Assert-Installer ($session.EvaluateCondition($execute.CloseSnapStep.Condition) -eq 1) 'Missing upgrade close.'
    # OpenPackage can report basic UI even when automation itself suppresses dialogs.
    $ui = [int]$session.Property('UILevel')
    Assert-Installer ($session.EvaluateCondition($execute.LaunchSnapStep.Condition) -eq [int]($ui -ge 3)) 'Incorrect launch condition.'
    $interactive = $execute.LaunchSnapStep.Condition.Replace('UILevel', 'SimulatedUI')
    $session.Property('SimulatedUI') = '2'
    Assert-Installer ($session.EvaluateCondition($interactive) -eq 0) 'Quiet upgrade must not open a window.'
    $session.Property('SimulatedUI') = '3'
    Assert-Installer ($session.EvaluateCondition($interactive) -eq 1) 'Interactive upgrade must launch.'
    foreach ($flag in 'Installed','REMOVE','UPGRADINGPRODUCTCODE','ReplacedInUseFiles') {
        $session.Property($flag) = '1'
        Assert-Installer ($session.EvaluateCondition($interactive) -eq 0) "Unexpected launch for $flag."
        $session.Property($flag) = ''
    }
    $session.Property('OLDER_SNAPSTEP') = ''
    $session.Property('LEGACY_SNAPSTEPS_VERSION') = '1.0.0'
    $session.Property('LEGACY_SNAPSTEPS_PUBLISHER') = 'SnapSteps'
    Assert-Installer ($session.EvaluateCondition($execute.CloseSnapStep.Condition) -eq 1) 'SnapSteps 1.x must enter the upgrade route.'
    Assert-Installer ($session.EvaluateCondition($execute.MigrateLegacyShortcuts.Condition) -eq 1 -and
        $session.EvaluateCondition($interactive) -eq 1) 'Legacy upgrade must migrate shortcuts and launch after commit.'
    $session.Property('LEGACY_SNAPSTEPS_PUBLISHER') = 'Unrelated'
    Assert-Installer ($session.EvaluateCondition($execute.MigrateLegacyShortcuts.Condition) -eq 0) 'Unexpected publisher must skip migration.'
    # Windows Installer permits one open session per process.
    $null = [Runtime.InteropServices.Marshal]::FinalReleaseComObject($session)
}
Write-Output 'Verified Windows Installer file association, scope, command quoting, shortcut and component selection.'
Write-Output 'Verified scoped close and post-commit relaunch conditions without invoking the upgrade.'

# Windows Installer can reject deep extraction paths even when the source package is readable.
# /a extracts an administrative image without installing the app.
$work = [IO.Directory]::CreateTempSubdirectory('ss-msi-')
$target = Join-Path $work.FullName 'image'
$log = "$target.log"
$process = Start-Process -FilePath "$env:SystemRoot\System32\msiexec.exe" -WindowStyle Hidden -Wait -PassThru -ArgumentList (
    '/a "{0}" /qn /norestart TARGETDIR="{1}" /L*v "{2}"' -f $Package,$target,$log)
if ($process.ExitCode -ne 0) { throw "Administrative extraction failed ($($process.ExitCode)). See $log" }
$installed = Join-Path $target 'Programs\SnapStep'
foreach ($path in 'SnapStep.exe','SnapStep.dll','SnapStep.Core.dll','coreclr.dll','PresentationFramework.dll',
    'Assets\Guides\Getting started with SnapStep.snapstep',
    'System.Speech.dll','EdgeSpeech\python.exe',
    'EdgeSpeech\LICENSE.txt','EdgeSpeech\speech.py','EdgeSpeech\packages\edge_tts\__init__.py') {
    Assert-Installer ((Get-Item -LiteralPath (Join-Path $installed $path)).Length -gt 0) "Missing $path"
}
Assert-Installer ((Get-Item -LiteralPath (Join-Path $installed 'SnapStep.dll')).VersionInfo.FileDescription -ne 'SnapStep Startup Probe') 'Unexpected benchmark build.'
foreach ($name in 'SnapStep.dll','SnapStep.Core.dll') {
    $reader = [System.Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead((Join-Path $installed $name)))
    try {
        $header = $reader.PEHeaders.CorHeader.ManagedNativeHeaderDirectory
        Assert-Installer ($reader.PEHeaders.CoffHeader.Machine -eq 'Amd64' -and $header.Size -ge 4) "Missing x64 native header in $name."
        $signature = $reader.GetSectionData($header.RelativeVirtualAddress).GetReader().ReadUInt32()
        Assert-Installer ($signature -eq 0x00525452) "Missing ReadyToRun signature in $name."
    }
    finally { $reader.Dispose() }
}
Write-Output 'Verified x64 ReadyToRun images for Studio and Core.'
$expected = @(Get-ChildItem -LiteralPath $Source -File -Recurse -Force | Where-Object Name -ne '.lock')
$actual = @(Get-ChildItem -LiteralPath $installed -File -Recurse -Force)
Assert-Installer ($expected.Count -eq $actual.Count -and $actual.Count -eq $media.LastSequence) 'Payload file count mismatch.'
foreach ($file in $expected) {
    $relative = [IO.Path]::GetRelativePath($Source,$file.FullName)
    $copy = Join-Path $installed $relative
    Assert-Installer ((Get-FileHash -LiteralPath $file.FullName).Hash -eq (Get-FileHash -LiteralPath $copy).Hash) "Payload mismatch at $relative"
}
Write-Output "Verified all $($actual.Count) extracted files with SHA-256."

$verified = Get-Item -LiteralPath $work.FullName
$tempRoot = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath([IO.Path]::GetTempPath()))
if ($verified.FullName -eq $work.FullName -and $verified.Parent.FullName -eq $tempRoot -and
    !($verified.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    Remove-Item -LiteralPath $verified.FullName -Recurse -Force
}
