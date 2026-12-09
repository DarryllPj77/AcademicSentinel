param(
    [Parameter(Mandatory = $true)]
    [string]$ServerUrl,
    [string]$OutputDirectory,
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version,
    [string]$ReleaseNotesFile
)

$ErrorActionPreference = 'Stop'
$repoPath = Split-Path $PSScriptRoot -Parent
$serverUri = $null
if (![Uri]::TryCreate($ServerUrl, [UriKind]::Absolute, [ref]$serverUri) -or
    $serverUri.Scheme -ne 'https' -or $serverUri.UserInfo -or
    $serverUri.Query -or $serverUri.Fragment) {
    throw 'Supply the deployed HTTPS server URL without credentials, query, or fragment.'
}
if (!$OutputDirectory) {
    $OutputDirectory = Join-Path $repoPath 'artifacts\AcademicSentinel-Windows-x64'
}
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
$project = Join-Path $repoPath 'AcademicSentinel.Client\AcademicSentinel.Client.csproj'
if (!$Version) {
    [xml]$projectXml = Get-Content -LiteralPath $project
    $Version = [string]$projectXml.Project.PropertyGroup.Version
}
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Set the client Version to major.minor.patch.' }
$releaseNotes = "Academic Sentinel $Version"
if ($ReleaseNotesFile) { $releaseNotes = Get-Content -LiteralPath $ReleaseNotesFile -Raw }
if ([Text.Encoding]::UTF8.GetByteCount($releaseNotes) -gt 32 * 1024) { throw 'Keep release notes below 32 KB so every client can read the update manifest.' }
dotnet publish $project -c Release -r win-x64 --self-contained true -o $OutputDirectory /p:PublishSingleFile=false "/p:Version=$Version" "/p:AssemblyVersion=$Version.0" "/p:FileVersion=$Version.0"
if ($LASTEXITCODE -ne 0) { throw 'The Windows client publish failed.' }

@{ ServerUrl = $ServerUrl.TrimEnd('/') } | ConvertTo-Json |
    Set-Content -LiteralPath (Join-Path $OutputDirectory 'server.json') -Encoding UTF8
@'
Extract the complete folder to a writable location, then run AcademicSentinel.exe.
Use separate instructor and student test accounts on different computers.
This package includes .NET; no separate runtime installation is needed.
For future updates, use Update now in the app, then Restart and install.
Finish any exam or monitoring session first. No manual extraction is needed.
For the one-time installer option, use AcademicSentinel-Setup.exe instead.
Accounts, courses, and archives remain on the shared server.
server.json selects the shared server. An ACADEMIC_SENTINEL_SERVER_URL environment
variable overrides that file; remove an old override if the app connects elsewhere.
'@ | Set-Content -LiteralPath (Join-Path $OutputDirectory 'START-HERE.txt') -Encoding UTF8

$archive = $OutputDirectory.TrimEnd('\') + '.zip'
$artifactDirectory = Split-Path $OutputDirectory -Parent
$packDirectory = Join-Path $artifactDirectory ('.velopack-pack-' + [Guid]::NewGuid().ToString('N'))
Push-Location $repoPath
try {
    dotnet tool restore
    if ($LASTEXITCODE -ne 0) { throw 'Could not restore the pinned Velopack packaging tool.' }
    $packArguments = @('pack', '--packId', 'AcademicSentinel', '--packVersion', $Version,
        '--packDir', $OutputDirectory, '--mainExe', 'AcademicSentinel.exe', '--outputDir', $packDirectory,
        '--channel', 'win', '--runtime', 'win-x64', '--packTitle', 'Academic Sentinel', '--delta', 'None',
        '--icon', (Join-Path $repoPath 'AcademicSentinel.Client\Assets\FourCUDAIcon256.ico'))
    if ($ReleaseNotesFile) { $packArguments += @('--releaseNotes', (Resolve-Path -LiteralPath $ReleaseNotesFile).Path) }
    dotnet tool run vpk -- @packArguments
    if ($LASTEXITCODE -ne 0) { throw 'Velopack packaging failed.' }
}
finally { Pop-Location }
$portable = @(Get-ChildItem -LiteralPath $packDirectory -Filter '*-Portable.zip')
$setup = @(Get-ChildItem -LiteralPath $packDirectory -Filter '*-Setup.exe')
$updatePackage = @(Get-ChildItem -LiteralPath $packDirectory -Filter '*-full.nupkg')
if ($portable.Count -ne 1 -or $setup.Count -ne 1 -or $updatePackage.Count -ne 1) { throw 'Unexpected Velopack package outputs.' }
Copy-Item -LiteralPath $portable[0].FullName -Destination $archive -Force
Copy-Item -LiteralPath $setup[0].FullName -Destination (Join-Path $artifactDirectory 'AcademicSentinel-Setup.exe') -Force
Copy-Item -LiteralPath $updatePackage[0].FullName -Destination (Join-Path $artifactDirectory $updatePackage[0].Name) -Force
Copy-Item -LiteralPath (Join-Path $packDirectory 'releases.win.json') -Destination (Join-Path $artifactDirectory 'releases.win.json') -Force
$repositoryUrl = 'https://github.com/DarryllPj77/AcademicSentinel'
$tag = 'client-v' + $Version
$manifest = [ordered]@{
    version = $Version
    downloadUrl = "$repositoryUrl/releases/download/$tag/AcademicSentinel-Windows-x64.zip"
    releaseUrl = "$repositoryUrl/releases/tag/$tag"
    releaseNotes = $releaseNotes.Trim()
    sha256 = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
    installerUrl = "$repositoryUrl/releases/download/$tag/AcademicSentinel-Setup.exe"
    updatePackageName = $updatePackage[0].Name
    updatePackageSha256 = (Get-FileHash -LiteralPath $updatePackage[0].FullName -Algorithm SHA256).Hash.ToLowerInvariant()
}
$manifestPath = Join-Path (Split-Path $OutputDirectory -Parent) 'academic-sentinel-update.json'
$manifest | ConvertTo-Json | Set-Content -LiteralPath $manifestPath -Encoding UTF8
Write-Output "Windows test package: $archive"
Write-Output "App version: $Version"
Write-Output "Release manifest: $manifestPath"
Write-Output "Installer: $(Join-Path $artifactDirectory 'AcademicSentinel-Setup.exe')"
