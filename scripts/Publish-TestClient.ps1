param(
    [Parameter(Mandatory = $true)]
    [string]$ServerUrl,
    [string]$OutputDirectory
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
dotnet publish $project -c Release -r win-x64 --self-contained true -o $OutputDirectory /p:PublishSingleFile=false
if ($LASTEXITCODE -ne 0) { throw 'The Windows client publish failed.' }

@{ ServerUrl = $ServerUrl.TrimEnd('/') } | ConvertTo-Json |
    Set-Content -LiteralPath (Join-Path $OutputDirectory 'server.json') -Encoding UTF8
@'
Extract the complete folder to a writable location, then run AcademicSentinel.exe.
Use separate instructor and student test accounts on different computers.
This package includes .NET; no separate runtime installation is needed.
server.json selects the shared server. An ACADEMIC_SENTINEL_SERVER_URL environment
variable overrides that file; remove an old override if the app connects elsewhere.
'@ | Set-Content -LiteralPath (Join-Path $OutputDirectory 'START-HERE.txt') -Encoding UTF8

$archive = $OutputDirectory.TrimEnd('\') + '.zip'
Compress-Archive -Path (Join-Path $OutputDirectory '*') -DestinationPath $archive -Force
Write-Output "Windows test package: $archive"
