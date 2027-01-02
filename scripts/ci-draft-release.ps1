# This command never publishes, replaces assets, or moves an existing tag.
param([Parameter(Mandatory)][string]$Version,[Parameter(Mandatory)][string]$CandidateDirectory)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    $env:GITHUB_EVENT_NAME -ne 'workflow_dispatch' -or $env:GITHUB_REF -ne 'refs/heads/main' -or
    $env:GITHUB_REPOSITORY -cne 'Yosef13103/Muninn') { throw 'Draft releases require manual dispatch on canonical main.' }
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Supply exact numeric release version.' }
$tag = "v$Version"
$dir = (Resolve-Path -LiteralPath $CandidateDirectory).Path
$receipt = Get-Content -LiteralPath (Join-Path $dir 'build-provenance.json') -Raw | ConvertFrom-Json
if ($receipt.schema -ne 1 -or $receipt.version -cne $Version -or $receipt.source -cne $env:GITHUB_SHA -or $receipt.signing -ne 'unsigned') {
    throw 'Candidate version, signing state or source mismatch.'
}
$remoteHead = gh api "repos/$env:GITHUB_REPOSITORY/git/ref/heads/main" --jq .object.sha
if ($LASTEXITCODE -or $remoteHead -cne $env:GITHUB_SHA) { throw 'Main changed since the build; dispatch again.' }
$tags = gh api --paginate "repos/$env:GITHUB_REPOSITORY/tags" --jq '.[].name'
if ($LASTEXITCODE -or $tag -cin $tags) { throw 'Version already tagged or tag lookup failed.' }
$releases = gh api --paginate "repos/$env:GITHUB_REPOSITORY/releases" --jq '.[].tag_name'
if ($LASTEXITCODE -or $tag -cin $releases) { throw 'Version already released/drafted or release lookup failed.' }
$names = @("Muninn-$Version-setup.exe","Muninn-$Version-win-x64.zip")
if (@($receipt.files).Count -ne 2) { throw 'Expected only two release assets.' }
$assets = foreach ($name in $names) {
    $record = @($receipt.files | Where-Object name -ceq $name)
    $asset = Get-Item -LiteralPath (Join-Path $dir $name)
    if ($record.Count -ne 1 -or $asset.Length -ne $record[0].size -or
        (Get-FileHash -LiteralPath $asset.FullName).Hash -ine $record[0].sha256) { throw "Asset verification failed: $name" }
    $asset.FullName
}
$notesPath = Join-Path (Split-Path -Parent $PSScriptRoot) "docs\releases\$tag.md"
if (!(Test-Path -LiteralPath $notesPath -PathType Leaf)) { throw 'Add version-specific release notes before drafting.' }
$notes = Get-Content -LiteralPath $notesPath -Raw
$nl = [Environment]::NewLine
foreach ($file in $receipt.files) {
    $pattern = '(?im)^[0-9a-f]{64}\s+' + [regex]::Escape($file.name) + '\s*$'
    $notes = [regex]::Replace($notes,$pattern,"$($file.sha256)  $($file.name)")
}
$notes += $nl + $nl + '### Verified candidate checksums (SHA-256)' + $nl + $nl
foreach ($file in $receipt.files) { $notes += "- $($file.name): $($file.sha256)" + $nl }
$notes += $nl + 'These builds are unsigned; review the code signing policy before installation.' + $nl
$draftNotes = Join-Path $env:RUNNER_TEMP 'muninn-release-notes.md'
Set-Content -LiteralPath $draftNotes -Value $notes -Encoding utf8
gh release create $tag @assets --repo $env:GITHUB_REPOSITORY --target $env:GITHUB_SHA --title "Muninn $Version" --notes-file $draftNotes --draft
if ($LASTEXITCODE) { throw 'Draft creation failed; check GitHub, never clobber or retry existing versions.' }
# REST returns the server-computed asset digests; gh release view's JSON assets do not.
$records = @(gh api --paginate "repos/$env:GITHUB_REPOSITORY/releases" --jq '.[] | {id,tag_name}' | ForEach-Object { $_ | ConvertFrom-Json })
if ($LASTEXITCODE) { throw 'Draft lookup failed.' }
$matches = @($records | Where-Object tag_name -ceq $tag)
if ($matches.Count -ne 1) { throw 'Expected one draft.' }
$draft = gh api "repos/$env:GITHUB_REPOSITORY/releases/$($matches[0].id)" | ConvertFrom-Json
if ($LASTEXITCODE -or !$draft.draft -or $draft.tag_name -cne $tag -or $draft.target_commitish -cne $env:GITHUB_SHA -or @($draft.assets).Count -ne 2) { throw 'Draft metadata verification failed.' }
foreach ($file in $receipt.files) {
    $remote = @($draft.assets | Where-Object name -ceq $file.name)
    if ($remote.Count -ne 1 -or $remote[0].size -ne $file.size -or $remote[0].digest -ine "sha256:$($file.sha256)") {
        throw "Draft asset verification failed: $($file.name)"
    }
}
Write-Host "Draft ready for manual hardware acceptance and publication: $($draft.html_url)"
