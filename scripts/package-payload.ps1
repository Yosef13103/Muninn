# Package inventory and portable archive verification, shared by real packaging and offline tests.
function Get-PackagePayloadPins([string]$App) {
    $appRoot = (Get-Item -LiteralPath $App -ErrorAction Stop).FullName.TrimEnd('\')
    if ((Get-Item -LiteralPath $appRoot).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw 'Redirected packaging payload is not supported.'
    }
    $pending = [Collections.Generic.Stack[string]]::new()
    $pending.Push($appRoot)
    $items = [Collections.Generic.List[object]]::new()
    while ($pending.Count) {
        foreach ($item in (Get-ChildItem -LiteralPath ($pending.Pop()) -Force -ErrorAction Stop)) {
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Redirected packaging payload is not supported.' }
            if ($item.PSIsContainer) { $pending.Push($item.FullName) } else { $items.Add($item) }
        }
    }
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($file in ($items | Where-Object { !$_.PSIsContainer } | Sort-Object FullName)) {
        $relative = $file.FullName.Substring($appRoot.Length + 1).Replace('\','/')
        if (!$seen.Add($relative)) { throw 'Case-colliding payload paths.' }
        [pscustomobject]@{
            path = $relative
            bytes = $file.Length
            sha256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        }
    }
}
function Write-PersonalInstallInventory([string]$App) {
    $inventory = Join-Path $App 'quickclip-install-files.txt'
    if (Test-Path -LiteralPath $inventory) { throw 'An install inventory already exists.' }
    $files = @(Get-PackagePayloadPins $App)
    if (!$files.Count) { throw 'Cannot inventory an empty payload.' }
    [IO.File]::WriteAllLines($inventory, [string[]]@($files | ForEach-Object { $_.path.Replace('/','\') }), [Text.UTF8Encoding]::new($false))
}
function Write-StandardInstallInventory([string]$App, [string]$Destination) {
    # Older workers validate the installed list before the new app can run.
    $full = [IO.File]::ReadAllLines((Join-Path $App 'quickclip-install-files.txt'))
    $standard = @($full | Where-Object { $_ -notlike 'Hrimthur\*' })
    if ($standard -notcontains 'Muninn.exe' -or $standard.Count -eq $full.Count) {
        throw 'Expected a complete Muninn inventory with the optional payload.'
    }
    [IO.File]::WriteAllLines($Destination, [string[]]$standard, [Text.UTF8Encoding]::new($false))
}

function Assert-PortableArchive([string]$Zip, [string]$Name, [object[]]$Pins) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $expected = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
    $allowedDirs = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $null = $allowedDirs.Add("$Name/")
    foreach ($pin in $Pins) {
        $full = "$Name/$($pin.path)"
        $expected.Add($full,$pin)
        for ($i = $full.IndexOf('/'); $i -ge 0; $i = $full.IndexOf('/', $i + 1)) {
            $null = $allowedDirs.Add($full.Substring(0,$i+1))
        }
    }
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $archive = [IO.Compression.ZipFile]::OpenRead($Zip)
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        foreach ($entry in $archive.Entries) {
            $path = $entry.FullName
            if (!$seen.Add($path)) { throw 'Duplicate or case-colliding archive entry.' }
            if ($path.EndsWith('/')) {
                if (!$allowedDirs.Contains($path)) {
                    throw 'Unexpected archive directory.'
                }
                continue
            }
            if (!$expected.ContainsKey($path)) { throw 'Unexpected archive file.' }
            $pin = $expected[$path]
            if ($entry.Length -ne $pin.bytes) { throw 'Archive file length mismatch.' }
            $stream = $entry.Open()
            try { $hash = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','').ToLowerInvariant() }
            finally { $stream.Dispose() }
            if ($hash -cne $pin.sha256) { throw 'Archive file hash mismatch.' }
            $null = $expected.Remove($path)
        }
        if ($expected.Count) { throw 'Archive omitted payload files.' }
    } finally {
        $sha.Dispose()
        $archive.Dispose()
    }
}
