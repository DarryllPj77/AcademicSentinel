param(
    [Parameter(Mandatory = $true)]
    [string]$ReleaseNotesFile,
    [string]$ServerUrl = 'https://academic-sentinel-testing.onrender.com',
    [switch]$Publish
)

$ErrorActionPreference = 'Stop'
$repoPath = Split-Path $PSScriptRoot -Parent
Push-Location $repoPath
try {
    $branch = (git branch --show-current).Trim()
    if (!$branch -or $branch -in @('main', 'master')) { throw 'Publish from a feature/deployment branch, not main or master.' }
    git diff --quiet HEAD -- AcademicSentinel.Client scripts .config/dotnet-tools.json
    if ($LASTEXITCODE -ne 0) { throw 'Commit client and publishing-script changes before creating a release.' }
    $commit = (git rev-parse HEAD).Trim()
    $remoteRef = @(git ls-remote --heads origin $branch)
    if ($LASTEXITCODE -ne 0 -or !$remoteRef -or ($remoteRef[0] -split '\s+')[0] -ne $commit) {
        throw 'Push this branch before publishing; the remote commit must match the packaged source.'
    }
    [xml]$project = Get-Content AcademicSentinel.Client/AcademicSentinel.Client.csproj
    $version = [string]$project.Project.PropertyGroup.Version
    if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Set the client Version to major.minor.patch.' }
    $tag = 'client-v' + $version
    $releasesJson = gh release list --limit 100 --json tagName,isDraft
    if ($LASTEXITCODE -ne 0) { throw 'Could not check existing releases.' }
    $existingReleases = @($releasesJson | ConvertFrom-Json)
    if ($existingReleases | Where-Object { $_.tagName -eq $tag }) { throw "Release $tag already exists. Increase the client version; published releases are not overwritten." }
    foreach ($release in $existingReleases) {
        if (!$release.isDraft -and $release.tagName -match '^client-v(\d+\.\d+\.\d+)$') {
            if ([version]$Matches[1] -ge [version]$version) { throw 'Increase the client version above all published client releases.' }
        }
    }
    $existingTag = @(git ls-remote --tags origin "refs/tags/$tag")
    if ($LASTEXITCODE -ne 0 -or $existingTag.Count) { throw 'The release tag already exists or could not be checked.' }
    $notesPath = (Resolve-Path -LiteralPath $ReleaseNotesFile).Path
    $output = Join-Path $repoPath 'artifacts\AcademicSentinel-Windows-x64'
    & (Join-Path $PSScriptRoot 'Publish-TestClient.ps1') -ServerUrl $ServerUrl -OutputDirectory $output -ReleaseNotesFile $notesPath
    $archive = $output + '.zip'
    $manifest = Join-Path $repoPath 'artifacts\academic-sentinel-update.json'
    $metadata = Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json
    $installer = Join-Path $repoPath 'artifacts\AcademicSentinel-Setup.exe'
    $updatePackage = Join-Path $repoPath ('artifacts\' + $metadata.updatePackageName)
    $feed = Join-Path $repoPath 'artifacts\releases.win.json'
    gh release create $tag $archive $manifest $installer $updatePackage $feed --target $commit --title "Academic Sentinel $version" --notes-file $notesPath --draft
    if ($LASTEXITCODE -ne 0) { throw 'Release creation/upload failed. Check GitHub before retrying.' }
    if ($Publish) {
        gh release edit $tag --draft=false --latest
        if ($LASTEXITCODE -ne 0) { throw 'The release is still a draft. Review it in GitHub.' }
        Write-Output 'Published the release. Update-enabled apps will find it on their next check.'
    }
    else {
        Write-Output 'Created a draft release. Review it in GitHub, then publish it as the latest release to notify users.'
    }
}
finally { Pop-Location }
