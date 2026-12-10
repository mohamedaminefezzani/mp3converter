param([string]$Destination = (Join-Path $PSScriptRoot 'tools'))
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$toolDir = [IO.Path]::GetFullPath($Destination)
New-Item -ItemType Directory -Force -Path $toolDir | Out-Null
$stageDir = Join-Path $toolDir ('staging-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stageDir | Out-Null
function Fetch-Verified($Url, $Path, $Expected) {
    Invoke-WebRequest -UseBasicParsing -Uri $Url -OutFile $Path
    if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $Expected) {
        throw "Checksum verification failed: $Url"
    }
}
function Fetch-Text($Url) {
    $content = (Invoke-WebRequest -UseBasicParsing $Url).Content
    if ($content -is [byte[]]) { return [Text.Encoding]::UTF8.GetString($content) }
    return [string]$content
}
Write-Host 'Downloading yt-dlp from its official GitHub release...'
$ytRelease = Invoke-RestMethod 'https://api.github.com/repos/yt-dlp/yt-dlp/releases/latest'
$ytBase = 'https://github.com/yt-dlp/yt-dlp/releases/download/' + $ytRelease.tag_name
$ytSums = Fetch-Text "$ytBase/SHA2-256SUMS"
$ytMatch = [regex]::Match([string]$ytSums, '(?m)^([a-fA-F0-9]{64})\s+\*?yt-dlp\.exe\s*$')
if (!$ytMatch.Success) { throw 'Cannot find yt-dlp checksum.' }
Fetch-Verified "$ytBase/yt-dlp.exe" (Join-Path $stageDir 'yt-dlp.exe') $ytMatch.Groups[1].Value
Write-Host 'Downloading FFmpeg essentials from Gyan (linked by ffmpeg.org)...'
$ffUrl = 'https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip'
$ffSum = [regex]::Match((Fetch-Text "$ffUrl.sha256"), '[a-fA-F0-9]{64}').Value
if (!$ffSum) { throw 'Cannot find FFmpeg checksum.' }
Fetch-Verified $ffUrl (Join-Path $stageDir 'ffmpeg.zip') $ffSum
Expand-Archive -LiteralPath (Join-Path $stageDir 'ffmpeg.zip') -DestinationPath (Join-Path $stageDir 'ffmpeg')
Write-Host 'Downloading Deno from its official GitHub release...'
$denoRelease = Invoke-RestMethod 'https://api.github.com/repos/denoland/deno/releases/latest'
$denoBase = 'https://github.com/denoland/deno/releases/download/' + $denoRelease.tag_name
$denoAsset = 'deno-x86_64-pc-windows-msvc.zip'
$denoSum = [regex]::Match((Fetch-Text "$denoBase/$denoAsset.sha256sum"), '[a-fA-F0-9]{64}').Value
if (!$denoSum) { throw 'Cannot find Deno checksum.' }
Fetch-Verified "$denoBase/$denoAsset" (Join-Path $stageDir 'deno.zip') $denoSum
Expand-Archive -LiteralPath (Join-Path $stageDir 'deno.zip') -DestinationPath (Join-Path $stageDir 'deno')
Copy-Item -LiteralPath (Join-Path $stageDir 'yt-dlp.exe') -Destination $toolDir -Force
Get-ChildItem -LiteralPath (Join-Path $stageDir 'ffmpeg') -Recurse -Filter '*.exe' | Where-Object { $_.Name -in 'ffmpeg.exe','ffprobe.exe' } | Copy-Item -Destination $toolDir -Force
Copy-Item -LiteralPath (Join-Path $stageDir 'deno\deno.exe') -Destination $toolDir -Force
$licenseDir = Join-Path $toolDir 'licenses'
New-Item -ItemType Directory -Force -Path $licenseDir | Out-Null
Get-ChildItem -LiteralPath (Join-Path $stageDir 'ffmpeg') -Recurse -File | Where-Object { $_.Name -match '^(LICENSE|COPYING|README)' } | Copy-Item -Destination $licenseDir -Force
Invoke-WebRequest -UseBasicParsing "$ytBase/SHA2-256SUMS" -OutFile (Join-Path $licenseDir 'yt-dlp-checksums.txt')
Invoke-WebRequest -UseBasicParsing 'https://raw.githubusercontent.com/yt-dlp/yt-dlp/master/LICENSE' -OutFile (Join-Path $licenseDir 'yt-dlp-LICENSE.txt')
Invoke-WebRequest -UseBasicParsing 'https://raw.githubusercontent.com/denoland/deno/main/LICENSE.md' -OutFile (Join-Path $licenseDir 'deno-LICENSE.md')
# Only delete the exact staging directory created above, within the selected tools directory.
if ((Split-Path -Parent ([IO.Path]::GetFullPath($stageDir))) -eq $toolDir) {
    Remove-Item -LiteralPath $stageDir -Recurse -Force
}
Write-Host 'Tools ready. Run this script again when YouTube support needs an update.'
& (Join-Path $toolDir 'yt-dlp.exe') --version
& (Join-Path $toolDir 'deno.exe') --version
