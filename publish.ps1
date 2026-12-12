param([Parameter(Mandatory=$true)][string]$Version, [string]$Dll = (Join-Path ([Environment]::GetFolderPath('UserProfile')) 'Downloads\melonityfix.dll'), [switch]$UsePrepared)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$taskRepo = 'dotafixdll/dotafix-updates'
$taskReleaseDir = Join-Path $PSScriptRoot 'release'
if (-not (Test-Path -LiteralPath 'bin\DotaFixPublisher.exe')) { & .\build.ps1 }
if (-not $UsePrepared) {
    if ((Test-Path -LiteralPath $taskReleaseDir) -and @(Get-ChildItem -LiteralPath $taskReleaseDir -Force).Count) {
        throw 'release already contains a prepared version. Move that directory before preparing a new version, or use -UsePrepared.'
    }
    & .\bin\DotaFixPublisher.exe prepare $Version $Dll $taskReleaseDir
    if ($LASTEXITCODE -ne 0) { throw 'Release preparation failed' }
}
& .\bin\DotaFixReleaseCheck.exe $taskReleaseDir (Join-Path $PSScriptRoot 'public-key.xml')
if ($LASTEXITCODE -ne 0) { throw 'Release validation failed' }
Copy-Item -LiteralPath 'bin\DotaFixLoader.exe' -Destination (Join-Path $taskReleaseDir 'DotaFixLoader.exe') -Force
$taskEnvelope = Get-Content -LiteralPath (Join-Path $taskReleaseDir 'update.json') -Raw | ConvertFrom-Json
$taskManifest = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($taskEnvelope.payload)) | ConvertFrom-Json
if ($taskManifest.version -ne $Version) { throw 'Prepared release has a different version' }
$taskAssetNames = @('update.json','DotaFixLoader.exe') + @($taskManifest.packages | ForEach-Object name)
$taskActualNames = @(Get-ChildItem -LiteralPath $taskReleaseDir -File | ForEach-Object Name)
if (@(Compare-Object $taskAssetNames $taskActualNames).Count) { throw 'Unexpected release contents' }

# Credentials stay in the OS credential manager and process memory, never in the client or repository.
$env:GCM_INTERACTIVE = 'never'
$env:GIT_TERMINAL_PROMPT = '0'
$taskCredentialText = "protocol=https`nhost=github.com`nusername=dotafixdll`n`n" | git credential-manager get 2>$null
if ($LASTEXITCODE -ne 0) { throw 'Sign in first: git credential-manager github login --username dotafixdll --device --no-ui' }
$taskToken = $null
foreach ($taskCredentialLine in $taskCredentialText) { if ($taskCredentialLine.StartsWith('password=')) { $taskToken = $taskCredentialLine.Substring(9) } }
if (-not $taskToken) { throw 'GitHub publishing credential is unavailable' }
$taskHeaders = @{ Authorization = "Bearer $taskToken"; Accept = 'application/vnd.github+json'; 'User-Agent' = 'DotaFix-Publisher/1.0' }
function Invoke-DotaFixApi([string]$Method,[string]$Path,$Body) {
    $taskArgs = @{Method=$Method; Uri=('https://api.github.com'+$Path); Headers=$taskHeaders; ErrorAction='Stop'}
    if ($null -ne $Body) { $taskArgs.Body = ConvertTo-Json $Body -Depth 20 -Compress; $taskArgs.ContentType='application/json' }
    Invoke-RestMethod @taskArgs
}
$taskUser = Invoke-DotaFixApi 'GET' '/user' $null
if ($taskUser.login -ne 'dotafixdll') { throw 'The authenticated GitHub account is not dotafixdll' }

# Stage an explicit source allowlist. Payloads, credentials and build outputs cannot be committed.
$taskSourceFiles = @('.gitignore','app.manifest','Updater.cs','Program.cs','Publisher.cs','Tests.cs','ReleaseCheck.cs','NetworkCheck.cs','build.ps1','publish.ps1','public-key.xml','README.md')
git config --local user.name DotaFix
git config --local user.email dotafixdll@users.noreply.github.com
git branch -M main
git add -- $taskSourceFiles
if ($LASTEXITCODE -ne 0) { throw 'Cannot stage source files' }
$taskStaged = @(git diff --cached --name-only)
foreach ($taskName in $taskStaged) { if ($taskName -notin $taskSourceFiles) { throw "Unexpected staged file: $taskName" } }
if ($taskStaged.Count) { git commit -m "Build signed DotaFix file updater"; if ($LASTEXITCODE -ne 0) { throw 'Source commit failed' } }
git push -u origin main
if ($LASTEXITCODE -ne 0) { throw 'Source push failed' }

$taskExisting = @(Invoke-DotaFixApi 'GET' "/repos/$taskRepo/releases?per_page=100" $null | ForEach-Object { $_ } | Where-Object tag_name -EQ $taskManifest.tag)
if ($taskExisting.Count) {
    $taskRelease = $taskExisting[0]
    if (-not $taskRelease.draft) { throw 'This version is already published; choose a new version' }
} else {
    $taskRelease = Invoke-DotaFixApi 'POST' "/repos/$taskRepo/releases" @{tag_name=$taskManifest.tag;name="DotaFix $Version";draft=$true;prerelease=$false;body='Automatic DLL and shared-file updates. Download DotaFixLoader.exe once; run it before starting Dota 2. Personal configurations are preserved.'}
}
$taskUploadBase = $taskRelease.upload_url.Split('{')[0]
foreach ($taskAssetName in $taskAssetNames) {
    $taskAssetPath = Join-Path $taskReleaseDir $taskAssetName
    $taskSha = (Get-FileHash -LiteralPath $taskAssetPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $taskOld = @($taskRelease.assets | Where-Object name -EQ $taskAssetName)
    if ($taskOld.Count) {
        if ($taskOld[0].digest -eq "sha256:$taskSha") { Write-Output "Already uploaded: $taskAssetName"; continue }
        $null = Invoke-DotaFixApi 'DELETE' "/repos/$taskRepo/releases/assets/$($taskOld[0].id)" $null
    }
    Write-Output "Uploading $taskAssetName"
    $taskUploaded = Invoke-RestMethod -Method Post -Uri ($taskUploadBase+'?name='+[Uri]::EscapeDataString($taskAssetName)) -Headers $taskHeaders -ContentType 'application/octet-stream' -InFile $taskAssetPath -TimeoutSec 1800
    if ($taskUploaded.size -ne (Get-Item -LiteralPath $taskAssetPath).Length -or ($taskUploaded.digest -and $taskUploaded.digest -ne "sha256:$taskSha")) { throw "Uploaded asset validation failed: $taskAssetName" }
}
$taskFinal = Invoke-DotaFixApi 'PATCH' "/repos/$taskRepo/releases/$($taskRelease.id)" @{draft=$false;make_latest='true'}
$taskToken=$null; $taskCredentialText=$null; $taskHeaders=$null
Write-Output "Published: $($taskFinal.html_url)"
& .\bin\DotaFixNetworkCheck.exe (Join-Path $PSScriptRoot 'public-key.xml') $Version
if ($LASTEXITCODE -ne 0) { throw 'The release is published, but public download verification failed; retry the network check' }
