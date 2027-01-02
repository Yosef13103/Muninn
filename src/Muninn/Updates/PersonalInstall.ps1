param([switch]$Recover, [string]$ConfirmVersion, [string]$RepairSetup, [switch]$Retry)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3

function Assert-OrdinaryPath([string]$Path) {
    if ($Path -notmatch '^[A-Za-z]:\\') { throw 'Expected a local drive path.' }
    for ($item = $Path; $item; $item = [IO.Path]::GetDirectoryName($item)) {
        try { $attributes = [IO.File]::GetAttributes($item) }
        catch [IO.FileNotFoundException], [IO.DirectoryNotFoundException] { continue }
        if ($attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw 'The installation or staging folder contains a redirected path.'
        }
    }
}

# The first 0.0.1 installer shipped these files. Reinstalling the OTA-enabled
# 0.0.1 replaced its inventory without removing them. Only claim the original bytes.
function Test-LegacyPayload([string]$Relative, [string]$Path) {
    $hashes = @{
        'Microsoft.Web.WebView2.Core.xml' = '21cb257eee30b17c2c5c3731a2eeaf327be36d8069e9a6f4057c73c49e301f08'
        'Microsoft.Web.WebView2.WinForms.xml' = '6a8ec199373824fdebceda7b3d780d0b31c82edceae04d92391027c971dea6c2'
        'Microsoft.Web.WebView2.Wpf.xml' = '0eff898556c2010ad07f29d9ada70fb1e14255c6ae574df8be4396de0f397c3a'
        'onnxruntime.lib' = 'b9fc3cd678257d88a111b0773ede4bfceaf0fe95daab4379f2b2b37348a68781'
        'onnxruntime_providers_shared.lib' = '8f8ee251580eabd4374c11f59df8b4bfe397b638a78f0f438df68442e95030a7'
        'QuickClipCapture.dll' = '331f05fdc197c91f6b16a58af05e443913fe0037bc615be441fb4ef74e19624f'
    }
    return $hashes.ContainsKey($Relative) -and [IO.File]::Exists($Path) -and
        (Get-OwnedFileDigest $Path).Replace('-', '') -eq $hashes[$Relative]
}

function Read-OwnedFiles([string]$Root, [string[]]$AllowedExtra = @()) {
    $inventory = 'quickclip-install-files.txt'
    Assert-OrdinaryPath (Join-Path $Root $inventory)
    $files = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $dirs = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($name in [IO.File]::ReadAllLines((Join-Path $Root $inventory))) {
        if ($name -notmatch '^[^\\/:*?"<>|\x00-\x1F]+(\\[^\\/:*?"<>|\x00-\x1F]+)*$' -or
            ($name.Split('\') | Where-Object { $_ -match '[. ]$|^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)' })) {
            throw 'The installation inventory contains an unsafe path.'
        }
        if (!$files.Add($name)) { throw 'Duplicate installation inventory entry.' }
        for ($parent = [IO.Path]::GetDirectoryName($name); $parent; $parent = [IO.Path]::GetDirectoryName($parent)) {
            $null = $dirs.Add($parent)
        }
    }
    if (!$files.Contains('Muninn.exe')) { throw 'The installation inventory is incomplete.' }
    $null = $files.Add($inventory)
    # Inno may use a different numeric suffix if an existing log belongs to another application.
    foreach ($item in [IO.Directory]::EnumerateFiles($Root, 'unins*')) {
        $name = [IO.Path]::GetFileName($item)
        if ($name -match '^unins\d{3}\.(exe|dat|msg)$') { $null = $files.Add($name) }
    }
    if (!($files | Where-Object { $_ -match '^unins\d{3}\.exe$' })) {
        throw 'The Personal uninstaller is missing.'
    }

    $extra = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($name in $AllowedExtra) {
        $null = $extra.Add($name)
        for ($parent = [IO.Path]::GetDirectoryName($name); $parent; $parent = [IO.Path]::GetDirectoryName($parent)) {
            $null = $extra.Add($parent)
        }
    }

    # Only enter directories owned by the package. An unexpected item means this
    # location needs manual installation, even if the item is next to app files.
    foreach ($dir in (@('') + @($dirs))) {
        $folder = if ($dir) { Join-Path $Root $dir } else { $Root }
        Assert-OrdinaryPath $folder
        foreach ($entry in [IO.Directory]::EnumerateFileSystemEntries($folder)) {
            Assert-OrdinaryPath $entry
            $relative = $entry.Substring($Root.Length + 1)
            if (!$files.Contains($relative) -and !$dirs.Contains($relative) -and !$extra.Contains($relative)) {
                # During post-install validation the previous inventory is already in
                # $extra, so the transaction retires obsolete files after setup succeeds.
                # Setup leaves this beside a file that a running program still had loaded.
                # It is tolerated and never deleted here, so a repair is not blocked by it.
                if ($relative -match '^(.+)~RF[0-9A-F]+\.TMP$' -and $files.Contains($Matches[1])) { continue }
                if (Test-LegacyPayload $relative $entry) {
                    $null = $files.Add($relative)
                    continue
                }
                throw 'The installation folder contains files outside the installer inventory. Use the manual setup.'
            }
        }
    }
    foreach ($name in $files) {
        $path = Join-Path $Root $name
        Assert-OrdinaryPath $path
        if (![IO.File]::Exists($path)) { throw 'The installation inventory names a missing file.' }
    }
    return $files
}

function Copy-OwnedFiles([string]$From, [string]$To, [string[]]$Files, [bool]$Overwrite) {
    foreach ($name in $Files) {
        $source = Join-Path $From $name
        $target = Join-Path $To $name
        Assert-OrdinaryPath $source
        Assert-OrdinaryPath $target
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
        if (!$Overwrite) {
            [IO.File]::Copy($source, $target, $false)
            $copied = [IO.File]::Open($target, 'Open', 'Write', 'Read')
            try { $copied.Flush($true) } finally { $copied.Dispose() }
            continue
        }
        # A file Setup never replaced needs no restore, and may still be loaded by a game.
        if ([IO.File]::Exists($target) -and (Get-OwnedFileDigest $target) -eq (Get-OwnedFileDigest $source)) { continue }
        $staged = Join-Path ([IO.Path]::GetDirectoryName($target)) ('.muninn-restore-' + [Guid]::NewGuid().ToString('N'))
        [IO.File]::Copy($source, $staged, $false)
        try {
            if ([IO.File]::Exists($target)) {
                try { [IO.File]::Replace($staged, $target, [NullString]::Value) }
                catch {
                    # A loaded binary can be moved but not overwritten. Keep it outside the
                    # installation, beside the backup it is being restored from.
                    # Only a move within one drive moves a loaded file, so fall back beside the installation.
                    $aside = [IO.Path]::GetDirectoryName($From)
                    if ([IO.Path]::GetPathRoot($aside) -ne [IO.Path]::GetPathRoot($target)) {
                        $aside = [IO.Path]::GetDirectoryName($To.TrimEnd('\'))
                    }
                    [IO.File]::Move($target, (Join-Path $aside ('Muninn-locked-' + [Guid]::NewGuid().ToString('N'))))
                    [IO.File]::Move($staged, $target)
                }
            }
            else { [IO.File]::Move($staged, $target) }
        } finally { [IO.File]::Delete($staged) }
    }
}

function Assert-Version([string]$File, [string]$Version, [string]$Description) {
    Assert-OrdinaryPath $File
    if (![IO.File]::Exists($File)) { throw 'A required executable is missing.' }
    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($File)
    $numeric = '{0}.{1}.{2}.{3}' -f $info.FileMajorPart, $info.FileMinorPart, $info.FileBuildPart, $info.FilePrivatePart
    $identity = if ($Description -eq 'Muninn') { $info.ProductName } else { $info.FileDescription }
    # Inno's PE strings are padded with ASCII spaces.
    if ($numeric -cne "$Version.0" -or ([string]$identity).TrimEnd(' ') -cne $Description) {
        throw "Expected $Description $Version.0 but found $identity ($numeric)."
    }
}

function Wait-ForMuninnExit([int]$Id, [long]$Start, [string]$Exe, [string]$Ready, [int]$TimeoutMs) {
    $parent = [Diagnostics.Process]::GetProcessById($Id)
    try {
        # Open and keep a real handle before telling Muninn it can shut down.
        $null = $parent.Handle
        if ($parent.StartTime.ToFileTimeUtc() -ne $Start -or $parent.MainModule.FileName -ine $Exe) {
            throw 'The Muninn process changed before the update could begin.'
        }
        [IO.File]::WriteAllText($Ready, '')
        if (!$parent.WaitForExit($TimeoutMs)) { throw 'Muninn did not exit. Setup was not started.' }
        return $parent.ExitCode
    } finally { $parent.Dispose() }
}

function Confirm-ApprovedExit([int]$ExitCode, [string]$Commit) {
    if ($ExitCode -ne 0 -or ![IO.File]::Exists($Commit)) {
        throw 'Muninn did not complete the approved shutdown. Setup was not started.'
    }
}

function Restore-Installation([string]$Root, [string]$Backup, [string]$Version) {
    $files = @(Read-OwnedFiles $Backup)
    Copy-OwnedFiles $Backup $Root $files $true
    Assert-Version (Join-Path $Root 'Muninn.exe') $Version 'Muninn'
}

# Restoring the previous binaries is not sufficient if a failed setup left
# files outside the previous inventory. Preserve unknown files and the recovery
# marker instead of reporting a complete rollback or launching mixed binaries.
function Get-OwnedFileDigest([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($stream)) }
    finally { $sha.Dispose(); $stream.Dispose() }
}

function Complete-Restoration([string]$Root, [string]$Backup, [string]$Pending) {
    $restored = @(Read-OwnedFiles $Root)
    $expected = @(Read-OwnedFiles $Backup)
    if ($restored.Count -ne $expected.Count -or ($restored | Where-Object { $_ -notin $expected })) {
        throw 'Restored installation inventory differs from the backup.'
    }
    foreach ($name in $expected) {
        if ((Get-OwnedFileDigest (Join-Path $Root $name)) -ne
            (Get-OwnedFileDigest (Join-Path $Backup $name))) {
            throw 'Restored installation file content differs from the backup.'
        }
    }
    [IO.File]::Delete($Pending)
}

function Remove-EmptyParents([string]$Root, [string[]]$Files) {
    $dirs = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($name in $Files) {
        for ($parent = [IO.Path]::GetDirectoryName($name); $parent; $parent = [IO.Path]::GetDirectoryName($parent)) {
            $null = $dirs.Add($parent)
        }
    }
    foreach ($dir in ($dirs | Sort-Object Length -Descending)) {
        $path = Join-Path $Root $dir
        Assert-OrdinaryPath $path
        if ([IO.Directory]::Exists($path) -and !([IO.Directory]::EnumerateFileSystemEntries($path) | Select-Object -First 1)) {
            [IO.Directory]::Delete($path)
        }
    }
}

function Invoke-InstallTransaction([string]$Root, [string]$Backup, [string]$Pending, [string]$Id,
    [string]$Previous, [string]$Version, [scriptblock]$Install, [scriptblock]$RestoreRegistration) {
    $owned = @(Read-OwnedFiles $Root)
    Copy-OwnedFiles $Root $Backup $owned $false
    $marker = [IO.File]::Open($Pending, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try {
        $bytes = [Text.Encoding]::ASCII.GetBytes($Id)
        $marker.Write($bytes, 0, $bytes.Length)
        $marker.Flush($true)
    } finally { $marker.Dispose() }
    try {
        & $Install
        Assert-Version (Join-Path $Root 'Muninn.exe') $Version 'Muninn'
        $updated = @(Read-OwnedFiles $Root $owned)
        $obsolete = @($owned | Where-Object { $_ -notin $updated })
        foreach ($name in $obsolete) {
            $path = Join-Path $Root $name
            Assert-OrdinaryPath $path
            [IO.File]::Delete($path)
        }
        Remove-EmptyParents $Root $obsolete
        [IO.File]::Delete($Pending)
    } catch {
        $errorMessage = $_.Exception.Message
        try {
            Restore-Installation $Root $Backup $Previous
            & $RestoreRegistration
            Complete-Restoration $Root $Backup $Pending
        } catch {
            throw "$errorMessage Recovery was incomplete. Keep the update files. Close Setup, then run the latest Muninn setup manually in the same folder. $($_.Exception.Message)"
        }
        throw "$errorMessage The previous installation was restored."
    }
}

function Save-UninstallRegistration([string]$BackupFile, [string]$Root, [string]$Version) {
    $keyName = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{6E0B7C3A-52D8-4B1F-9A64-C3F18D2E75B9}_is1'
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($keyName)
    if (!$key) { throw 'The per-user Personal uninstall registration is missing.' }
    try {
        $uninstaller = $key.GetValue('UninstallString')
        if ($key.GetValue('InstallLocation') -ine ($Root + '\') -or $key.GetValue('DisplayVersion') -cne $Version -or
            $uninstaller -notmatch '^"(.+\\unins\d{3}\.exe)"$' -or [IO.Path]::GetDirectoryName($Matches[1]) -ine $Root) {
            throw 'The existing Personal installer registration does not match this application.'
        }
        Assert-OrdinaryPath $Matches[1]
        if (![IO.File]::Exists($Matches[1])) { throw 'The registered Personal uninstaller is missing.' }
        $values = foreach ($name in $key.GetValueNames()) {
            [pscustomobject]@{ Name = $name; Kind = $key.GetValueKind($name).ToString()
                Data = $key.GetValue($name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) }
        }
        [IO.File]::WriteAllText($BackupFile, (ConvertTo-Json -InputObject @($values) -Depth 4))
    } finally { $key.Dispose() }
}

function Restore-UninstallRegistration([string]$BackupFile) {
    Assert-OrdinaryPath $BackupFile
    $values = [IO.File]::ReadAllText($BackupFile) | ConvertFrom-Json
    $keyName = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{6E0B7C3A-52D8-4B1F-9A64-C3F18D2E75B9}_is1'
    $key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($keyName)
    try {
        $expected = @($values | ForEach-Object { $_.Name })
        foreach ($name in $key.GetValueNames()) {
            if ($name -notin $expected) { $key.DeleteValue($name, $false) }
        }
        foreach ($entry in $values) {
            $value = $entry.Data
            switch ($entry.Kind) {
                'DWord' { $value = [int]$value }
                'QWord' { $value = [long]$value }
                'Binary' { $value = [byte[]]$value }
                'MultiString' { $value = [string[]]$value }
            }
            $key.SetValue($entry.Name, $value, [Microsoft.Win32.RegistryValueKind]$entry.Kind)
        }
    } finally { $key.Dispose() }
}

# The update window is a separate process that only watches. Nothing here may fail or wait on it.
function Start-UpdateWindow([string]$Work) {
    try {
        $script = Join-Path $Work 'window.ps1'
        if (![IO.File]::Exists($script)) { return }
        $start = [Diagnostics.ProcessStartInfo]::new(
            (Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\powershell.exe'),
            ('-NoProfile -NonInteractive -STA -ExecutionPolicy Bypass -File "{0}" -WorkerId {1}' -f $script, $PID))
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $start.WorkingDirectory = $Work
        [Diagnostics.Process]::Start($start).Dispose()
    } catch { }
}

function Test-UpdateWindow([string]$Work) {
    try {
        $window = [Diagnostics.Process]::GetProcessById([int][IO.File]::ReadAllText((Join-Path $Work 'window-ready')))
        try { return !$window.HasExited -and $window.ProcessName -eq 'powershell' } finally { $window.Dispose() }
    } catch { return $false }
}

function Write-UpdateResult([string]$Work, [string]$State, [string]$Kind = '') {
    try {
        $result = Join-Path $Work 'result.json'
        [IO.File]::WriteAllText("$result.new", (ConvertTo-Json @{ State = $State; Kind = $Kind } -Compress))
        if ([IO.File]::Exists($result)) { [IO.File]::Delete($result) }
        [IO.File]::Move("$result.new", $result)
    } catch { }
}

function Invoke-PersonalSetup([string]$Setup, [string]$Work, [string]$Root, [string]$Previous, [switch]$Quiet) {
    $setupLog = Join-Path $Work 'setup.log'
    $update = if ($Previous) { " /QCUPDATE=$Previous" } else { '' }
    # The update window replaces Setup's progress window only when it is actually running.
    $mode = if ($Quiet) { '/VERYSILENT' } else { '/SILENT' }
    $arguments = '/SP- {3} /SUPPRESSMSGBOXES /NOCANCEL /NORESTART /RESTARTEXITCODE=20 /NOCLOSEAPPLICATIONS /NORESTARTAPPLICATIONS{0} /DIR="{1}" /LOG="{2}"' -f $update, $Root, $setupLog, $mode
    $start = [Diagnostics.ProcessStartInfo]::new($Setup, $arguments)
    $start.WorkingDirectory = $Work
    $start.UseShellExecute = $false
    $process = [Diagnostics.Process]::Start($start)
    try {
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) { throw "Setup returned exit code $($process.ExitCode)." }
    } finally { $process.Dispose() }
}

# Only the pinned 0.5.2 setup shipped by the repair tool needs this correction.
# Never relax Read-OwnedFiles for a missing runtime or a partial add-on.
function Repair-052Inventory([string]$Root) {
    $folder = Join-Path $Root 'Hrimthur'
    $inventory = Join-Path $Root 'quickclip-install-files.txt'
    Assert-OrdinaryPath $folder
    Assert-OrdinaryPath $inventory
    if ([IO.Directory]::Exists($folder) -and ([IO.Directory]::EnumerateFileSystemEntries($folder) | Select-Object -First 1)) { return }
    $names = [IO.File]::ReadAllLines($inventory)
    $optional = @($names | Where-Object { $_ -like 'Hrimthur\*' })
    if (!$optional.Count) { return }
    $exe = Join-Path $Root 'Muninn.exe'
    Assert-Version $exe '0.5.2' 'Muninn'
    if ([Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($exe)).Contains('Muninn.Hrimthur')) {
        throw 'The optional launcher is missing its required files.'
    }
    $expected = @('Hrimthur\app-48.png','Hrimthur\app-64.png','Hrimthur\Muninn.Hrimthur.exe',
        'Hrimthur\Muninn.Hrimthur.Cleanup.exe','Hrimthur\Muninn.Hrimthur.msix')
    if (Compare-Object $expected $optional) { throw 'Unexpected optional payload in the 0.5.2 inventory.' }
    Remove-EmptyParents $Root $optional
    $temp = Join-Path $Root ('.muninn-inventory-' + [Guid]::NewGuid().ToString('N'))
    try {
        [IO.File]::WriteAllLines($temp, [string[]]@($names | Where-Object { $_ -notin $optional }), [Text.UTF8Encoding]::new($false))
        [IO.File]::Replace($temp, $inventory, [NullString]::Value)
    } finally { [IO.File]::Delete($temp) }
}

function Complete-ManualRepair([string]$Root, [string]$Backup, [string]$Pending, [string]$Id, [string]$Version) {
    if ([IO.File]::ReadAllText($Pending) -cne $Id) { throw 'The pending update changed.' }
    Assert-Version (Join-Path $Root 'Muninn.exe') $Version 'Muninn'
    $old = @(Read-OwnedFiles $Backup)
    $new = @(Read-OwnedFiles $Root $old)
    $obsolete = @($old | Where-Object { $_ -notin $new })
    foreach ($name in $obsolete) {
        $path = Join-Path $Root $name
        Assert-OrdinaryPath $path
        if (![IO.File]::Exists($path)) { continue }
        if ((Get-OwnedFileDigest $path) -ne (Get-OwnedFileDigest (Join-Path $Backup $name))) {
            throw 'An older application file was modified. The file and backup were kept.'
        }
        [IO.File]::Delete($path)
    }
    Remove-EmptyParents $Root $obsolete
    $null = Read-OwnedFiles $Root
    if ([IO.File]::ReadAllText($Pending) -cne $Id) { throw 'The pending update changed.' }
    [IO.File]::Delete($Pending)
}

function Invoke-ManualRepair([string]$Updates, [string]$Version, [string]$Setup) {
    $pending = Join-Path $updates 'pending'
    $lock = Join-Path $updates 'install.lock'
    Assert-OrdinaryPath $pending
    Assert-OrdinaryPath $lock
    if (![IO.File]::Exists($pending)) { throw 'There is no interrupted Muninn update for this account.' }
    $lease = [IO.File]::Open($lock, 'OpenOrCreate', 'ReadWrite', 'None')
    try {
        $id = [IO.File]::ReadAllText($pending)
        if ($id -cnotmatch '\A[0-9a-f]{32}\z') { throw 'The pending update marker is damaged.' }
        $work = Join-Path $updates $id
        $planPath = Join-Path $work 'plan.json'
        Assert-OrdinaryPath $planPath
        $plan = [IO.File]::ReadAllText($planPath) | ConvertFrom-Json
        $exe = (Get-ItemProperty -LiteralPath 'HKCU:\Software\Muninn\Install' -Name Executable).Executable
        Assert-OrdinaryPath $exe
        if ($plan.Executable -ine $exe -or [IO.Path]::GetFileName($exe) -ine 'Muninn.exe' -or
            [IO.Path]::GetFullPath($exe) -ine $exe -or $plan.CurrentVersion -notmatch '\A\d+\.\d+\.\d+\z' -or
            $plan.Version -notmatch '\A\d+\.\d+\.\d+\z' -or [version]$plan.CurrentVersion -ge [version]$plan.Version -or
            [version]$Version -lt [version]$plan.Version) { throw 'This repair does not match the interrupted update.' }
        $root = [IO.Path]::GetDirectoryName($exe)
        $backup = Join-Path $work 'backup'
        Assert-Version (Join-Path $backup 'Muninn.exe') $plan.CurrentVersion 'Muninn'
        if ($Setup) {
            if ($Version -cne '0.5.2' -or $plan.Version -cne $Version) { throw 'This tool repairs only version 0.5.2.' }
            try { Assert-Version $exe $plan.CurrentVersion 'Muninn' }
            catch { Assert-Version $exe $Version 'Muninn' }
            if (Get-Process -Name Muninn -ErrorAction SilentlyContinue | Where-Object { $_.Path -ieq $exe }) {
                throw 'Close Muninn before repairing the update.'
            }
            $null = Read-OwnedFiles $backup
            # Do not let Setup write through a link left in a partial installation.
            $folders = [Collections.Generic.Stack[string]]::new()
            $folders.Push($root)
            while ($folders.Count) {
                foreach ($entry in [IO.Directory]::EnumerateFileSystemEntries($folders.Pop())) {
                    if ([IO.File]::GetAttributes($entry) -band [IO.FileAttributes]::ReparsePoint) {
                        throw 'The installation contains a redirected path.'
                    }
                    if ([IO.Directory]::Exists($entry)) { $folders.Push($entry) }
                }
            }
            Assert-OrdinaryPath $Setup
            $package = [IO.File]::Open($Setup, 'Open', 'Read', 'Read')
            try {
                if ((Get-OwnedFileDigest $Setup).Replace('-', '') -ine '65c5307d9e8b216d6ce00faeb88cc5c59aaeeb561f49249f00d09391d181d3bc') {
                    throw 'The Muninn 0.5.2 setup did not pass verification.'
                }
                Invoke-PersonalSetup $Setup ([IO.Path]::GetDirectoryName($Setup)) $root ''
            } finally { $package.Dispose() }
        }
        $registration = Get-ItemProperty -LiteralPath 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{6E0B7C3A-52D8-4B1F-9A64-C3F18D2E75B9}_is1'
        if ($registration.DisplayVersion -cne $Version -or $registration.InstallLocation.TrimEnd('\') -ine $root -or
            (Get-ItemProperty -LiteralPath 'HKCU:\Software\Muninn\Install' -Name Executable).Executable -ine $exe) {
            throw 'The repaired installation was not registered.'
        }
        if ($Setup) { Repair-052Inventory $root }
        Complete-ManualRepair $root $backup $pending $id $Version
    } finally { $lease.Dispose() }
}

function Invoke-PersonalInstall {
    $work = $PSScriptRoot
    $updates = [IO.Path]::GetDirectoryName($work)
    $pending = Join-Path $updates 'pending'
    $backup = Join-Path $work 'backup'
    $registration = Join-Path $work 'registration.json'
    $lease = $null
    $packageLock = $null
    $recoveryMutex = $null
    $restart = $false
    $onExit = $false
    $failure = $null
    # Set once Muninn has closed: from here the update window reports failures.
    $handedOver = [bool]$Retry

    try {
        Assert-OrdinaryPath $work
        Assert-OrdinaryPath (Join-Path $work 'plan.json')
        $plan = [IO.File]::ReadAllText((Join-Path $work 'plan.json')) | ConvertFrom-Json
        $installed = (Get-ItemProperty -LiteralPath 'HKCU:\Software\Muninn\Install' -Name Executable).Executable
        if ($installed -ine $plan.Executable -or [IO.Path]::GetFileName($installed) -ine 'Muninn.exe') {
            throw 'The registered Muninn installation changed.'
        }
        Assert-OrdinaryPath $installed
        $root = [IO.Path]::GetDirectoryName($installed)
        $leasePath = Join-Path $updates 'install.lock'
        Assert-OrdinaryPath $leasePath
        $lease = [IO.File]::Open($leasePath, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
        Assert-OrdinaryPath $pending
        if ($Recover) {
            $created = $false
            $recoveryMutex = [Threading.Mutex]::new($false, 'Local\Muninn.Setup', [ref]$created)
            if (!$created) { throw 'Close Muninn Setup before restoring the backup.' }
            if (![IO.File]::Exists($pending) -or [IO.File]::ReadAllText($pending) -ne [IO.Path]::GetFileName($work)) {
                throw 'There is no interrupted update in this staging folder.'
            }
            if (Get-Process -Name Muninn -ErrorAction SilentlyContinue | Where-Object { $_.Path -ieq $installed }) {
                throw 'Close Muninn before restoring the backup.'
            }
            Restore-Installation $root $backup $plan.CurrentVersion
            Restore-UninstallRegistration $registration
            Complete-Restoration $root $backup $pending
            $restart = $true
            return
        }
        if ([IO.File]::Exists($pending)) { throw 'Close Muninn and run the latest Muninn setup manually in the same folder to finish the interrupted update.' }
        if ($plan.Package -cne "Muninn-$($plan.Version)-setup.exe" -or
            $plan.Version -notmatch '^\d+\.\d+\.\d+$' -or $plan.CurrentVersion -notmatch '^\d+\.\d+\.\d+$' -or
            [version]$plan.Version -le [version]$plan.CurrentVersion) { throw 'Invalid Personal upgrade version.' }
        $setup = Join-Path $work $plan.Package
        $onExit = $null -ne $plan.PSObject.Properties['OnExit'] -and $plan.OnExit -eq $true
        Assert-Version $setup $plan.Version 'Muninn setup (in-place update v1)'
        $packageLock = [IO.File]::Open($setup, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
        $sha = [Security.Cryptography.SHA256]::Create()
        try {
            if ($packageLock.Length -ne $plan.Size -or
                [BitConverter]::ToString($sha.ComputeHash($packageLock)).Replace('-', '') -ine $plan.Sha256) {
                throw 'The staged installer did not pass length and SHA-256 verification.'
            }
        } finally { $sha.Dispose() }

        Assert-Version $installed $plan.CurrentVersion 'Muninn'
        $null = Read-OwnedFiles $root
        Save-UninstallRegistration $registration $root $plan.CurrentVersion
        if ($Retry) {
            # A retry has no Muninn to wait for, so it must find none running.
            if (Get-Process -Name Muninn -ErrorAction SilentlyContinue | Where-Object { $_.Path -ieq $installed }) {
                throw 'Muninn is open. Quit it before trying the update again.'
            }
            # No pending marker: the installation was restored and verified, so the old copy is spare.
            Assert-OrdinaryPath $backup
            if ([IO.Directory]::Exists($backup)) { [IO.Directory]::Delete($backup, $true) }
        } else {
            Start-UpdateWindow $work
            $exitCode = Wait-ForMuninnExit $plan.ParentId ([long]$plan.ParentStart) $installed (Join-Path $work 'ready') 300000
            $handedOver = $true
            Confirm-ApprovedExit $exitCode (Join-Path $work 'commit')
        }

        Assert-Version $installed $plan.CurrentVersion 'Muninn'
        Invoke-InstallTransaction $root $backup $pending ([IO.Path]::GetFileName($work)) $plan.CurrentVersion $plan.Version {
            Invoke-PersonalSetup $setup $work $root $plan.CurrentVersion -Quiet:(Test-UpdateWindow $work)
        } { Restore-UninstallRegistration $registration }
        $restart = $true
    } catch {
        $failure = $_.Exception.Message
        try { [IO.File]::WriteAllText((Join-Path $work 'error.txt'), $failure) } catch { }
    } finally {
        if ($packageLock) { $packageLock.Dispose() }
        if ($recoveryMutex) { $recoveryMutex.Dispose() }
        if ($lease) { $lease.Dispose() }
        # Someone who pressed Try again is waiting for Muninn, whichever way the update began.
        if ($restart -and (!$onExit -or $Retry)) {
            Write-UpdateResult $work 'installed'
            try {
                $application = Start-Process -FilePath $installed -WorkingDirectory $root -PassThru
                try {
                    if ($application.WaitForExit(3000)) { throw "Muninn exited during restart ($($application.ExitCode))." }
                } finally { $application.Dispose() }
            } catch {
                $failure = 'Installation completed, but Muninn did not stay running. Open it from the Start menu. The update backup has been retained.'
                try { [IO.File]::WriteAllText((Join-Path $work 'error.txt'), $failure + ' ' + $_.Exception.Message) } catch { }
            }
        }
        $inWindow = $handedOver -and (Test-UpdateWindow $work)
        if ($failure -and $inWindow) {
            $kind = if ($restart) { 'restart' } elseif ([IO.File]::Exists($pending)) { 'interrupted' } else { 'restored' }
            Write-UpdateResult $work 'failed' $kind
        } elseif (!$failure -and $restart) { Write-UpdateResult $work 'done' }
        if ($failure -and !$inWindow -and ($Recover -or [IO.File]::Exists((Join-Path $work 'ready')))) {
            Add-Type -AssemblyName System.Windows.Forms
            [Windows.Forms.MessageBox]::Show("$failure" + [Environment]::NewLine + [Environment]::NewLine +
                "Update files: $work", 'Muninn update') | Out-Null
        }
        # Successful handoffs and recovery need no backup or installer after restart.
        if ($restart -and !$failure) {
            try {
                $files = @(Read-OwnedFiles $backup)
                foreach ($name in $files) { [IO.File]::Delete((Join-Path $backup $name)) }
                Remove-EmptyParents $backup $files
                [IO.Directory]::Delete($backup)
                [IO.File]::Delete((Join-Path $work $plan.Package))
                [IO.File]::Delete($registration)
            } catch { }
        }
    }
}

if ($MyInvocation.InvocationName -ne '.') {
    if ($ConfirmVersion) {
        try {
            $updates = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Muninn\updates'
            Invoke-ManualRepair $updates $ConfirmVersion $RepairSetup
        }
        catch {
            Add-Type -AssemblyName System.Windows.Forms
            [Windows.Forms.MessageBox]::Show($_.Exception.Message + ' Keep the update files and backup.', 'Muninn repair') | Out-Null
            exit 1
        }
    } else { Invoke-PersonalInstall }
}
