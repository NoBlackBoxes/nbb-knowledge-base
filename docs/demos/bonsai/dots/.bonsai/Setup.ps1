Push-Location $PSScriptRoot
# Windows PowerShell redraws a progress bar for every chunk, which makes big downloads slow.
$ProgressPreference = 'SilentlyContinue'
$release = "https://github.com/bonsai-rx/bonsai/releases/latest/download/Bonsai.zip"
$version = $null
$configPath = "./Bonsai.config"
if (Test-Path $configPath) {
    [xml]$config = Get-Content $configPath
    $bootstrapper = $config.PackageConfiguration.Packages.Package.where{$_.id -eq 'Bonsai'}
    if ($bootstrapper) {
        $version = $bootstrapper.version
        $release = "https://github.com/bonsai-rx/bonsai/releases/download/$version/Bonsai.zip"
    }
}
# Replace a Bonsai.exe left over from an earlier pin instead of reusing it.
if ((Test-Path "./Bonsai.exe") -and $version) {
    $installed = (Get-Item "./Bonsai.exe").VersionInfo.ProductVersion
    if (-not $installed.StartsWith($version)) {
        Write-Host "Bonsai.exe is $installed but Bonsai.config pins $version. Replacing it."
        Remove-Item -Path "./Bonsai.exe" -Force
        Remove-Item -Path "./Packages" -Recurse -Force -ErrorAction SilentlyContinue
    }
}
if (!(Test-Path "./Bonsai.exe")) {
    Invoke-WebRequest $release -OutFile "temp.zip"
    Move-Item -Path "NuGet.config" "temp.config" -ErrorAction SilentlyContinue
    Expand-Archive "temp.zip" -DestinationPath "." -Force
    Move-Item -Path "temp.config" "NuGet.config" -Force -ErrorAction SilentlyContinue
    Remove-Item -Path "temp.zip"
    Remove-Item -Path "Bonsai32.exe" -ErrorAction SilentlyContinue
}
& .\Bonsai.exe --no-editor

# Returns the pinned packages in Bonsai.config that have no folder in the
# packages folder. A package folder is named after the package id and version.
# NuGet takes the version from the package itself, which can carry an extra .0,
# as in openal.redist.2.0.7.0 for the pinned 2.0.7.
function Get-MissingPackages {
    param (
        [xml]$config,
        [string]$packagesPath
    )
    $missingPackages = @()
    foreach ($package in $config.PackageConfiguration.Packages.Package) {
        $folder = Join-Path $packagesPath "$($package.id).$($package.version)"
        if (-not ((Test-Path $folder) -or (Test-Path "$folder.0"))) {
            $missingPackages += "$($package.id) $($package.version)"
        }
    }
    return $missingPackages
}

# The exit code of Bonsai.exe does not reliably show a failed package restore.
# Check the packages folder directly and stop before any further download.
if ($config) {
    $missingPackages = @(Get-MissingPackages -config $config -packagesPath "./Packages")
    if ($missingPackages.Count -gt 0) {
        Write-Host ""
        Write-Host "Setup failed. These Bonsai packages did not install:"
        foreach ($package in $missingPackages) {
            Write-Host "  $package"
        }
        Write-Host "Check the internet connection and run .\.bonsai\Setup.cmd again."
        Write-Host "If packages are still missing, see the Troubleshooting section of guide.md."
        Pop-Location
        exit 1
    }
}

# Windows ships its own older onnxruntime.dll in System32, which wins the DLL
# search over the package folder and breaks the YOLO operators. A copy next to
# Bonsai.exe takes precedence over System32. Once Setup-Gpu.ps1 has put the
# GPU build there, keep it. It includes the CPU provider as well.
$onnxNative = "Packages/Microsoft.ML.OnnxRuntime.1.31.0/runtimes/win-x64/native"
if (Test-Path "./onnxruntime_providers_cuda.dll") {
    Write-Host "The GPU build of ONNX Runtime from Setup-Gpu.ps1 is next to Bonsai.exe. Keeping it."
}
elseif (Test-Path "$onnxNative/onnxruntime.dll") {
    Copy-Item "$onnxNative/onnxruntime.dll", "$onnxNative/onnxruntime_providers_shared.dll" . -Force
}

# The MoveNet package behind the pose demos needs the native TensorFlow 2.8 runtime, which
# is not on NuGet. Bonsai.config lists the lib folder next to .bonsai, at the top of the
# demo folder, as a library folder, so put tensorflow.dll there. A machine with an NVIDIA card
# gets the GPU build; it falls back to the CPU by itself when CUDA is not installed.

function Extract-Folder-in-Archive {
    param (
        [string]$archivePath,
        [string]$folderEntry,
        [string]$destinationPath
    )
    # .NET resolves relative paths against the process directory, not the PowerShell location
    $archivePath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($archivePath)
    $destinationPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($destinationPath)
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::OpenRead($archivePath)
    foreach ($entry in $zip.Entries) {
        if ($entry.FullName.StartsWith($folderEntry)) {
            $destination = Join-Path $destinationPath ($entry.FullName.Substring($folderEntry.Length))
            if ($entry.Name) {
                [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $destination, $true)
            }
            else {
                New-Item -ItemType Directory -Path $destination -Force | Out-Null
            }
        }
    }
    $zip.Dispose()
}

$gpuAvailable = $false
if (Get-CimInstance -ClassName Win32_VideoController -ErrorAction SilentlyContinue | Where-Object { $_.Name -like '*NVIDIA*' }) {
    $gpuAvailable = $true
}
elseif (Get-Command "nvidia-smi" -ErrorAction SilentlyContinue) {
    $gpuAvailable = $true
}

if (!(Test-Path "../lib/tensorflow.dll")) {
    if ($gpuAvailable) {
        $tensorflowUrl = "https://storage.googleapis.com/tensorflow/libtensorflow/libtensorflow-gpu-windows-x86_64-2.8.0.zip"
        Write-Host "NVIDIA card found. Downloading the TensorFlow 2.8.0 GPU runtime (about 243 MB)."
    }
    else {
        $tensorflowUrl = "https://storage.googleapis.com/tensorflow/libtensorflow/libtensorflow-cpu-windows-x86_64-2.8.0.zip"
        Write-Host "Downloading the TensorFlow 2.8.0 CPU runtime (about 63 MB)."
    }
    New-Item -ItemType Directory -Path "../lib" -Force | Out-Null
    # The download goes to a .part file that is renamed once it is complete, so
    # an interrupted download is never unpacked.
    Remove-Item -Path "temp_tensorflow.zip", "temp_tensorflow.zip.part" -Force -ErrorAction SilentlyContinue
    try {
        Invoke-WebRequest $tensorflowUrl -OutFile "temp_tensorflow.zip.part" -ErrorAction Stop
        Move-Item -Path "temp_tensorflow.zip.part" -Destination "temp_tensorflow.zip" -Force -ErrorAction Stop
        Extract-Folder-in-Archive -archivePath "temp_tensorflow.zip" -folderEntry "lib/" -destinationPath "../lib"
    }
    catch {
        Write-Host ""
        Write-Host "Setup failed. The TensorFlow runtime could not be downloaded or unpacked: $_"
        Write-Host "Check the internet connection and the free disk space, then run .\.bonsai\Setup.cmd again."
        Remove-Item -Path "temp_tensorflow.zip", "temp_tensorflow.zip.part" -Force -ErrorAction SilentlyContinue
        Pop-Location
        exit 1
    }
    Remove-Item -Path "temp_tensorflow.zip" -Force -ErrorAction SilentlyContinue
}

# Report failure when the TensorFlow runtime is still missing at the end.
if (!(Test-Path "../lib/tensorflow.dll")) {
    Write-Host ""
    Write-Host "Setup failed. lib\tensorflow.dll is missing after the TensorFlow download."
    Write-Host "Check the internet connection and the free disk space, then run .\.bonsai\Setup.cmd again."
    Pop-Location
    exit 1
}
Pop-Location
