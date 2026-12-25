# Windows x64, only the current user's application data directory is changed.
$ErrorActionPreference = 'Stop'
$bin = Join-Path $env:LOCALAPPDATA 'MaiForge\tools'
$target = Join-Path $bin 'ffmpeg.exe'
if (Test-Path -LiteralPath $target -PathType Leaf) { Write-Output $target; return }
$uri = 'https://files.pythonhosted.org/packages/d9/07/73b19acba7237928a8199c5526d9370b842bf51db457c4cbe835d7d2b9cd/imageio_ffmpeg-0.8.2-py3-none-win_amd64.whl'
$hash = 'c5d528e1daa9c17c71d7a600c31e1a0983ca739a20dd014159b2b7431b0b1ea7'
$wheel = Join-Path $env:TEMP 'maiforge-imageio_ffmpeg-0.8.2.whl'
if (!(Test-Path -LiteralPath $wheel) -or (Get-FileHash -LiteralPath $wheel -Algorithm SHA256).Hash -ne $hash) {
    Invoke-WebRequest -Uri $uri -OutFile $wheel -UseBasicParsing -TimeoutSec 180
}
if ((Get-FileHash -LiteralPath $wheel -Algorithm SHA256).Hash -ne $hash) { throw 'FFmpeg package verification failed.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($wheel)
try {
    $entry = $zip.Entries | Where-Object { $_.FullName -like 'imageio_ffmpeg/binaries/ffmpeg*.exe' } | Select-Object -First 1
    if (!$entry) { throw 'Missing Windows FFmpeg executable' }
    [void][IO.Directory]::CreateDirectory($bin)
    [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $false)
} finally { $zip.Dispose() }
& $target -version | Select-Object -First 1
