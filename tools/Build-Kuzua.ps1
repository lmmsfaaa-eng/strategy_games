param(
    [Parameter(Mandatory)][string]$GodotPath,
    [Parameter(Mandatory)][string]$GodotProfile,
    [Parameter(Mandatory)][string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'client'
$editor = (Resolve-Path -LiteralPath $GodotPath).Path
$godotUserData = (Resolve-Path -LiteralPath $GodotProfile).Path
$output = [IO.Path]::GetFullPath($OutputDirectory)
$packages = Join-Path ([Environment]::GetFolderPath('UserProfile')) '.nuget/packages'
$template = 'Godot/export_templates/4.4.1.stable.mono/windows_release_x86_64.exe'
if (!(Test-Path -LiteralPath (Join-Path $godotUserData $template) -PathType Leaf)) {
    throw 'The Godot 4.4.1 Mono Windows x64 template is missing from the profile.'
}
$config = Get-Content -LiteralPath (Join-Path $project 'project.godot') -Raw
if ($config -notmatch '(?m)^config/version="([0-9A-Za-z.-]+)"\r?$') { throw 'Missing game version in project.godot.' }
$version = $Matches[1]
$name = "Kuzua-$version-Windows-x64"
$stage = Join-Path $output $name
$archive = "$stage.zip"
if ((Test-Path -LiteralPath $stage) -or (Test-Path -LiteralPath $archive)) { throw "Choose a fresh build directory: $output" }
New-Item -Path $stage -ItemType Directory -Force | Out-Null
$exe = Join-Path $stage 'Kuzua.exe'
$exportLog = Join-Path $output 'Godot-export.log'
$oldAppData = $env:APPDATA
$oldSharedCompilation = $env:UseSharedCompilation
try {
    # Don't leave a compiler server holding the console exporter's output pipe.
    $env:UseSharedCompilation = 'false'
    $env:APPDATA = $godotUserData
    & $editor --headless --path $project --export-release 'Windows Desktop' $exe *> $exportLog
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $exe) -or
        !(Select-String -LiteralPath $exportLog -Pattern 'savepack: end' -Quiet)) {
        throw "Godot could not export the Windows executable. See $exportLog"
    }
} finally {
    $env:UseSharedCompilation = $oldSharedCompilation
    $env:APPDATA = $oldAppData
}

# Publish the Windows runtime explicitly so the package works without a system .NET installation.
& dotnet publish (Join-Path $project 'IH.Client.csproj') -c ExportRelease -r win-x64 --self-contained true -m:1 `
    /p:UseSharedCompilation=false /p:DebugType=none "-p:RestoreSources=$packages" `
    -o (Join-Path $stage 'data_IH.Client_windows_x86_64')
if ($LASTEXITCODE -ne 0) { throw 'Publishing the Windows x64 runtime failed.' }
foreach ($required in @('Kuzua.exe','data_IH.Client_windows_x86_64/IH.Client.dll','data_IH.Client_windows_x86_64/coreclr.dll')) {
    if (!(Test-Path -LiteralPath (Join-Path $stage $required) -PathType Leaf)) { throw "Incomplete build: $required" }
}
Copy-Item -LiteralPath (Join-Path $root 'PLAY_KUZUA.md') -Destination (Join-Path $stage 'КАК ИГРАТЬ.md')
Set-Content -LiteralPath (Join-Path $stage 'version.txt') -Value $version -Encoding ascii

$smokeLog = Join-Path $output 'Packaged-start.log'
$testProfile = (New-Item -ItemType Directory -Path (Join-Path $output 'build-check-profile') -Force).FullName
try {
    $env:APPDATA = $testProfile
    $process = Start-Process -FilePath $exe -ArgumentList @('--headless','--log-file',('"' + $smokeLog + '"'),'--','--verify-release') -WindowStyle Hidden -PassThru
    if (!$process.WaitForExit(25000)) {
        Stop-Process -Id $process.Id
        throw 'The packaged executable did not finish its startup check.'
    }
    if ($process.ExitCode -ne 0 -or !(Select-String -LiteralPath $smokeLog -Pattern "Release: version=$([regex]::Escape($version)), menu=True" -Quiet) -or
        (Select-String -LiteralPath $smokeLog -Pattern 'ERROR:' -Quiet)) {
        throw "Startup check failed. See $smokeLog"
    }
} finally {
    $env:APPDATA = $oldAppData
}
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $archive -CompressionLevel Fastest
$hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath "$archive.sha256" -Value "$hash  $([IO.Path]::GetFileName($archive))" -Encoding ascii
Write-Output "Archive: $archive"
