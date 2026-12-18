#requires -Version 7.2
# Invoked by Build-Installer.ps1. Uses the Windows Installer automation API and MakeCab from Windows.
param(
    [Parameter(Mandatory)][string]$Stage,
    [Parameter(Mandatory)][string]$PackageName,
    [Parameter(Mandatory)][version]$Version
)
$ErrorActionPreference = 'Stop'
$Stage = (Resolve-Path -LiteralPath $Stage).Path
$app = Join-Path $Stage 'app'
$msi = Join-Path $Stage $PackageName
if (Test-Path -LiteralPath $msi) { throw 'Use a fresh package staging directory.' }
$upgrade = '{71E0346D-AB51-4862-AD59-1C78D50F92D6}'
$installer = New-Object -ComObject WindowsInstaller.Installer
$db = $installer.OpenDatabase($msi, 3)
$summary = $db.SummaryInformation(12)
$summary.Property(1) = 1252
$summary.Property(2) = 'Installation Database'
$summary.Property(3) = 'SnapStep'
$summary.Property(4) = 'SnapStep'
$summary.Property(7) = 'x64;1033'
$summary.Property(9) = [guid]::NewGuid().ToString('B').ToUpperInvariant()
$summary.Property(14) = 500
$summary.Property(15) = 10 # compressed media, no elevation required
$summary.Persist()

# Native IDT columns use lowercase for required values, uppercase for nullable values.
$tables = @{}
function New-InstallerTable($Name, $Columns, $Types, $Keys) {
    $rows = [Collections.Generic.List[string]]::new()
    $rows.Add($Columns.Replace(' ',[char]9))
    $rows.Add($Types.Replace(' ',[char]9))
    $rows.Add("$Name $Keys".Replace(' ',[char]9))
    $tables[$Name] = $rows
}
function Add-InstallerRow($Table, [object[]]$Values) {
    $line = $Values -join [char]9
    if ($line -match '[^\x09\x20-\x7e]' -or $Values.Count -ne $tables[$Table][0].Split([char]9).Count) {
        throw "Invalid $Table row."
    }
    $tables[$Table].Add($line)
}
function Get-ComponentCode([string]$Identity) {
    $hash = [Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes("$upgrade/$Identity"))
    return ([guid]::new([byte[]]$hash[0..15])).ToString('B').ToUpperInvariant()
}
function Add-InstallerComponent($Id, $Identity, $Directory, $Key, $Condition = '') {
    # 64-bit, HKCU registry key path. Files in each private runtime directory share one lifecycle.
    Add-InstallerRow Component @($Id,(Get-ComponentCode $Identity),$Directory,260,$Condition,$Key)
    Add-InstallerRow FeatureComponents @('Studio',$Id)
}

New-InstallerTable Property 'Property Value' 's72 l0' 'Property'
New-InstallerTable Directory 'Directory Directory_Parent DefaultDir' 's72 S72 l255' 'Directory'
New-InstallerTable Component 'Component ComponentId Directory_ Attributes Condition KeyPath' 's72 S38 s72 i2 S255 S72' 'Component'
New-InstallerTable Feature 'Feature Feature_Parent Title Description Display Level Directory_ Attributes' 's38 S38 L64 L255 I2 i2 S72 i2' 'Feature'
New-InstallerTable FeatureComponents 'Feature_ Component_' 's38 s72' 'Feature_ Component_'
New-InstallerTable File 'File Component_ FileName FileSize Version Language Attributes Sequence' 's72 s72 l255 i4 S72 S20 I2 i2' 'File'
New-InstallerTable Media 'DiskId LastSequence DiskPrompt Cabinet VolumeLabel Source' 'i2 i2 L64 S255 S32 S72' 'DiskId'
New-InstallerTable Registry 'Registry Root Key Name Value Component_' 's72 i2 l255 L255 L0 s72' 'Registry'
New-InstallerTable RemoveFile 'FileKey Component_ FileName DirProperty InstallMode' 's72 s72 L255 s72 i2' 'FileKey'
New-InstallerTable Shortcut 'Shortcut Directory_ Name Component_ Target Arguments Description Hotkey Icon_ IconIndex ShowCmd WkDir DisplayResourceDLL DisplayResourceId DescriptionResourceDLL DescriptionResourceId' 's72 s72 l128 s72 s72 S255 L255 I2 S72 I2 I2 S72 S255 I2 S255 I2' 'Shortcut'
New-InstallerTable LaunchCondition 'Condition Description' 's255 l255' 'Condition'
New-InstallerTable AppSearch 'Property Signature_' 's72 s72' 'Property Signature_'
# AppSearch joins Signature even when both searches return raw registry values.
New-InstallerTable Signature 'Signature FileName MinVersion MaxVersion MinSize MaxSize MinDate MaxDate Languages' 's72 s255 S20 S20 I4 I4 I4 I4 S255' 'Signature'
New-InstallerTable CompLocator 'Signature_ ComponentId Type' 's72 s38 I2' 'Signature_'
New-InstallerTable IniLocator 'Signature_ FileName Section Key Field Type' 's72 s255 s96 s128 I2 I2' 'Signature_'
New-InstallerTable DrLocator 'Signature_ Parent Path Depth' 's72 S72 L255 I2' 'Signature_ Parent Path'
New-InstallerTable RegLocator 'Signature_ Root Key Name Type' 's72 i2 s255 S255 I2' 'Signature_'
New-InstallerTable Upgrade 'UpgradeCode VersionMin VersionMax Language Attributes Remove ActionProperty' 's38 S20 S20 S255 i4 S255 s72' 'UpgradeCode VersionMin VersionMax Language Attributes'

$properties = @{
    ProductName = 'SnapStep'; Manufacturer = 'SnapStep'; ProductLanguage = 1033; ProductVersion = $Version
    ProductCode = [guid]::NewGuid().ToString('B').ToUpperInvariant(); UpgradeCode = $upgrade
    ARPPRODUCTICON = 'SnapStep.ico'; ARPNOMODIFY = 1; LIMITUI = 1
    SecureCustomProperties = 'OLDER_SNAPSTEP;NEWER_SNAPSTEP;EXISTING_HANDLER;LEGACY_SNAPSTEPS_VERSION;LEGACY_SNAPSTEPS_PUBLISHER'
}
foreach ($item in $properties.GetEnumerator()) { Add-InstallerRow Property @($item.Key,$item.Value) }
Add-InstallerRow LaunchCondition @('Installed OR (VersionNT64 AND WINDOWS_BUILD >= 19041 AND NOT ALLUSERS)','Install SnapStep for the current user on 64-bit Windows 10 build 19041 or later.')
Add-InstallerRow AppSearch @('WINDOWS_BUILD','OsBuild')
Add-InstallerRow RegLocator @('OsBuild',2,'SOFTWARE\Microsoft\Windows NT\CurrentVersion','CurrentBuildNumber',18)
$legacyKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\SnapSteps'
Add-InstallerRow AppSearch @('LEGACY_SNAPSTEPS_VERSION','LegacyVersion')
Add-InstallerRow RegLocator @('LegacyVersion',1,$legacyKey,'DisplayVersion',18)
Add-InstallerRow AppSearch @('LEGACY_SNAPSTEPS_PUBLISHER','LegacyPublisher')
Add-InstallerRow RegLocator @('LegacyPublisher',1,$legacyKey,'Publisher',18)
Add-InstallerRow LaunchCondition @('Installed OR NOT NEWER_SNAPSTEP','A newer version of SnapStep is already installed.')
Add-InstallerRow Upgrade @($upgrade,'',$Version,'',512,'','OLDER_SNAPSTEP')
Add-InstallerRow Upgrade @($upgrade,$Version,'','',2,'','NEWER_SNAPSTEP')
Add-InstallerRow Feature @('Studio','','SnapStep','SnapStep Studio',1,1,'INSTALLDIR',0)
Add-InstallerRow Directory @('TARGETDIR','','SourceDir')
Add-InstallerRow Directory @('LocalAppDataFolder','TARGETDIR','.')
Add-InstallerRow Directory @('Programs','LocalAppDataFolder','Programs')
Add-InstallerRow Directory @('INSTALLDIR','Programs','SnapStep')
Add-InstallerRow Directory @('ProgramMenuFolder','TARGETDIR','.')

# Avoid reading or changing Explorer's UserChoice. Supply a default only when the
# merged classes hive has none, or when upgrading our own registration.
Add-InstallerRow AppSearch @('EXISTING_HANDLER','ExistingHandler')
Add-InstallerRow RegLocator @('ExistingHandler',0,'.snapstep','',18)
Add-InstallerComponent 'ProjectDefault' 'default' 'INSTALLDIR' 'Extension' 'NOT EXISTING_HANDLER OR EXISTING_HANDLER ~= "SnapStep.Project"'
Add-InstallerRow Registry @('Extension',1,'Software\Classes\.snapstep','','SnapStep.Project','ProjectDefault')
Add-InstallerComponent 'Shell' 'shell' 'INSTALLDIR' 'ProjectName'
$openCommand = '"[#SnapStepExe]" "%1"'
$classes = 'Software\Classes'
$prog = "$classes\SnapStep.Project"
$capabilities = 'Software\SnapStep\Capabilities'
Add-InstallerRow Registry @('ProjectName',1,$prog,'','SnapStep Project','Shell')
Add-InstallerRow Registry @('ProjectIcon',1,"$prog\DefaultIcon",'','"[#SnapStepExe]",0','Shell')
Add-InstallerRow Registry @('OpenProject',1,"$prog\shell\open\command",'',$openCommand,'Shell')
Add-InstallerRow Registry @('OpenWith',1,"$classes\.snapstep\OpenWithProgids",'SnapStep.Project','','Shell')
Add-InstallerRow Registry @('AppCommand',1,"$classes\Applications\SnapStep.exe\shell\open\command",'',$openCommand,'Shell')
Add-InstallerRow Registry @('Supported',1,"$classes\Applications\SnapStep.exe\SupportedTypes",'.snapstep','','Shell')
Add-InstallerRow Registry @('AppName',1,$capabilities,'ApplicationName','SnapStep','Shell')
Add-InstallerRow Registry @('Description',1,$capabilities,'ApplicationDescription','Record and edit step-by-step tutorials.','Shell')
Add-InstallerRow Registry @('FileAssociation',1,"$capabilities\FileAssociations",'.snapstep','SnapStep.Project','Shell')
Add-InstallerRow Registry @('Registered',1,'Software\RegisteredApplications','SnapStep',$capabilities,'Shell')
Add-InstallerRow Shortcut @('StartMenu','ProgramMenuFolder','SnapStep','Shell','[#SnapStepExe]','','SnapStep Studio','','SnapStep.ico',0,1,'INSTALLDIR','','','','')

$cab = [Collections.Generic.List[string]]::new()
$cab.AddRange([string[]]@('.OPTION EXPLICIT','.Set CabinetNameTemplate=SnapStep.cab','.Set DiskDirectory1=.',
    '.Set MaxDiskSize=0','.Set MaxCabinetSize=0','.Set Cabinet=ON','.Set Compress=ON','.Set CompressionType=MSZIP'))
$dirs = @{ $app = 'INSTALLDIR' }
$demoPath = Join-Path $app 'Assets\Guides\Getting started with SnapStep.snapstep'
$sequence = 0
$folders = @((Get-Item -LiteralPath $app)) + @(Get-ChildItem -LiteralPath $app -Directory -Recurse | Sort-Object FullName)
foreach ($folder in $folders) {
    if ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked payload directory.' }
    $relative = [IO.Path]::GetRelativePath($app,$folder.FullName)
    if ($relative -ne '.') {
        $id = 'D' + $dirs.Count
        $dirs[$folder.FullName] = $id
        Add-InstallerRow Directory @($id,$dirs[$folder.Parent.FullName],"$id|$($folder.Name)")
    }
    $directory = $dirs[$folder.FullName]
    $component = "C$directory"
    Add-InstallerComponent $component "files/$relative" $directory "K$directory"
    Add-InstallerRow Registry @("K$directory",1,'Software\SnapStep\Installer',(Get-ComponentCode "files/$relative"),$Version,$component)
    Add-InstallerRow RemoveFile @("R$directory",$component,'',$directory,2)
    foreach ($file in Get-ChildItem -LiteralPath $folder.FullName -File | Sort-Object Name) {
        if ($file.Name -eq '.lock') { continue }
        if (($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            $file.Name -match '\.(pdb|tmp|pyc)$' -or
            ($file.Extension -eq '.snapstep' -and $file.FullName -cne $demoPath)) {
            throw "Unexpected file in publish: $($file.Name)"
        }
        $sequence++
        $key = if ($file.FullName -eq (Join-Path $app 'SnapStep.exe')) { 'SnapStepExe' } else { "F$sequence" }
        $source = [IO.Path]::GetRelativePath($Stage,$file.FullName)
        $cab.Add('"' + $source + '" ' + $key)
        $fv = if ($file.Extension -in '.dll','.exe','.pyd') { $installer.FileVersion($file.FullName,$false) }
        Add-InstallerRow File @($key,$component,"F$sequence|$($file.Name)",$file.Length,$fv,'',512,$sequence)
    }
}
Add-InstallerRow Media @(1,$sequence,'','#SnapStep.cab','','')

# A checked, synchronous close before file validation. Launch only after the transaction commits.
$helper = Join-Path $Stage 'CloseSnapStep.exe'
& "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /warnaserror+ "/out:$helper" "$PSScriptRoot\CloseSnapStep.cs"
if ($LASTEXITCODE) { throw 'Upgrade helper compilation failed.' }
New-InstallerTable CustomAction 'Action Type Source Target' 's72 i2 S72 S0' 'Action'
Add-InstallerRow CustomAction @('CloseSnapStep',2,'CloseEditor','[UILevel]')
# Reuse the scoped helper only after commit. A custom or inaccessible legacy shortcut can stay as-is.
Add-InstallerRow CustomAction @('MigrateLegacyShortcuts',66,'CloseEditor','migrate-shortcuts')
# Type 18 plus async + continue. The editor has its own lifetime after a successful upgrade.
Add-InstallerRow CustomAction @('LaunchSnapStep',210,'SnapStepExe','')
$legacy = '(LEGACY_SNAPSTEPS_VERSION << "1." AND LEGACY_SNAPSTEPS_PUBLISHER = "SnapSteps")'
$freshInstall = 'NOT Installed AND NOT REMOVE AND NOT UPGRADINGPRODUCTCODE'
$upgradeOnly = "(OLDER_SNAPSTEP OR $legacy) AND $freshInstall"
$conditions = @{
    CloseSnapStep = $upgradeOnly
    MigrateLegacyShortcuts = "$legacy AND $freshInstall AND NOT ReplacedInUseFiles"
    LaunchSnapStep = "$upgradeOnly AND UILevel >= 3 AND NOT ReplacedInUseFiles"
}
$cost = @{CostInitialize=800; FileCost=900; CostFinalize=1000}
$actions = @{
    CloseSnapStep=1350; MigrateLegacyShortcuts=6650; LaunchSnapStep=6700
    FindRelatedProducts=25; AppSearch=50; LaunchConditions=100; InstallValidate=1400
    InstallInitialize=1500; RemoveExistingProducts=1520; ProcessComponents=1600; UnpublishFeatures=1800
    RemoveRegistryValues=2600; RemoveShortcuts=3200; RemoveFiles=3500; InstallFiles=4000
    CreateShortcuts=4500; WriteRegistryValues=5000; RegisterUser=6000; RegisterProduct=6100
    PublishFeatures=6300; PublishProduct=6400; InstallFinalize=6600
}
$sequences = @{
    InstallExecuteSequence = $cost + $actions
    InstallUISequence = $cost + @{FindRelatedProducts=25; AppSearch=50; LaunchConditions=100; ExecuteAction=1300}
    AdminExecuteSequence = $cost + @{InstallValidate=1400; InstallInitialize=1500; InstallAdminPackage=3900; InstallFiles=4000; InstallFinalize=6600}
    AdminUISequence = $cost + @{ExecuteAction=1300}
}
foreach ($table in $sequences.Keys) {
    New-InstallerTable $table 'Action Condition Sequence' 's72 S255 I2' 'Action'
    foreach ($action in $sequences[$table].GetEnumerator()) {
        Add-InstallerRow $table @($action.Key,$conditions[$action.Key],$action.Value)
    }
}
foreach ($table in $tables.Keys) {
    [IO.File]::WriteAllLines((Join-Path $Stage "$table.idt"),$tables[$table],[Text.Encoding]::ASCII)
    try { $db.Import($Stage,"$table.idt") } catch { throw "Import failed for $table. $_" }
}

Push-Location -LiteralPath $Stage
try {
    [IO.File]::WriteAllLines((Join-Path $Stage 'Files.ddf'),$cab,[Text.Encoding]::ASCII)
    & "$env:SystemRoot\System32\makecab.exe" /V0 /F Files.ddf > cabinet.log
    if ($LASTEXITCODE) { Get-Content cabinet.log -Tail 5; throw 'MakeCab failed.' }
}
finally { Pop-Location }

function Add-InstallerStream($Table,$Name,$Source) {
    $record = $installer.CreateRecord(2)
    $record.StringData(1) = $Name
    $record.SetStream(2,$Source)
    $view = $db.OpenView("INSERT INTO $Table (Name, Data) VALUES (?, ?)")
    $view.Execute($record)
    $view.Close()
}
$db.OpenView('CREATE TABLE Binary (Name CHAR(72) NOT NULL, Data OBJECT NOT NULL PRIMARY KEY Name)').Execute()
Add-InstallerStream 'Binary' 'CloseEditor' $helper
$db.OpenView('CREATE TABLE Icon (Name CHAR(72) NOT NULL, Data OBJECT NOT NULL PRIMARY KEY Name)').Execute()
Add-InstallerStream 'Icon' 'SnapStep.ico' (Resolve-Path "$PSScriptRoot\..\src\SnapStep.Studio\Assets\SnapStep.ico").Path
Add-InstallerStream '_Streams' 'SnapStep.cab' (Join-Path $Stage 'SnapStep.cab')
$db.Commit()
Write-Output "Packaged $sequence files for SnapStep $Version."
