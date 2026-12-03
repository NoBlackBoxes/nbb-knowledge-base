# Optional GPU setup for the Bonsai Dots demo. Run after Setup.ps1.
#
# The script installs two sets of NVIDIA runtime DLLs into the demo's lib
# folder, which Bonsai.config already puts on the DLL search path. No
# system-wide CUDA install is needed. Both sets come from NVIDIA's
# per-component redistributable zips.
#
# 1. CUDA 11.8 and cuDNN 8.9 for the GPU build of TensorFlow 2.8, which
#    Setup.ps1 installs when an NVIDIA card is present. TensorFlow runs the
#    wrist tracking version. About 1.6 GB of download.
# 2. CUDA 13 and cuDNN 9 for the CUDA provider of ONNX Runtime 1.31, which
#    runs the outline tracking versions. The GPU build of the ONNX Runtime
#    library also replaces the CPU build next to Bonsai.exe. About 2.2 GB of
#    download.
#
# The whole download is about 3.8 GB. The lib folder ends at about 4.7 GB on
# disk. The two sets coexist because every DLL name differs between them.
#
# CUDA 11.8 and cuDNN 8.9 are used instead of 11.2 and 8.1 because they keep
# the DLL names TensorFlow 2.8 links against while adding native kernels for
# Ada generation GPUs (RTX 40xx). cuDNN 8.3 and newer on Windows also need a
# zlib DLL named zlibwapi.dll. On x64 the stock zlib DLL from the Anaconda
# zlib package works under that name.
#
# Each part is skipped when the files it provides are already in this demo
# folder, so the script is safe to run again. Downloads go to a work folder in
# %TEMP% and are deleted once their files are installed.

Push-Location $PSScriptRoot
$ProgressPreference = 'SilentlyContinue'
$ErrorActionPreference = 'Stop'

# Any error stops the script with a message and a non-zero exit code.
trap {
    Write-Host ""
    Write-Host "GPU setup failed: $_"
    Write-Host "Close Bonsai if it is open, check the internet connection and the free disk space, then run powershell -ExecutionPolicy Bypass -File .bonsai\Setup-Gpu.ps1 again."
    Pop-Location
    exit 1
}

# The version of the ONNX Runtime package that Bonsai.config pins.
$ortVersion = '1.31.0'

$bonsaiDir = (Get-Location).Path
$lib = Resolve-Path "../lib" -ErrorAction SilentlyContinue
if (-not $lib) {
    Write-Host "lib/ not found. Run .\.bonsai\Setup.cmd first."
    Pop-Location
    exit 1
}
$lib = $lib.Path

# The check for the GPU build of ONNX Runtime compares against the CPU build in
# the package folder. Without that folder any onnxruntime.dll would pass.
if (-not (Test-Path (Join-Path $bonsaiDir "Packages\Microsoft.ML.OnnxRuntime.$ortVersion"))) {
    Write-Host "The Bonsai packages are not installed. Run .\.bonsai\Setup.cmd first."
    Pop-Location
    exit 1
}

# Detect an NVIDIA card the same way as Setup.ps1.
$gpuAvailable = $false
if (Get-CimInstance -ClassName Win32_VideoController -ErrorAction SilentlyContinue | Where-Object { $_.Name -like '*NVIDIA*' }) {
    $gpuAvailable = $true
}
elseif (Get-Command "nvidia-smi" -ErrorAction SilentlyContinue) {
    $gpuAvailable = $true
}
if (-not $gpuAvailable) {
    Write-Host "No NVIDIA card found. GPU setup skipped."
    Pop-Location
    exit 0
}

# Returns the major version of the NVIDIA driver as nvidia-smi reports it, or
# $null when nvidia-smi is missing or gives no readable answer.
function Get-NvidiaDriverMajorVersion {
    $ErrorActionPreference = 'Continue'
    if (-not (Get-Command "nvidia-smi" -ErrorAction SilentlyContinue)) {
        return $null
    }
    try {
        $output = @(& nvidia-smi --query-gpu=driver_version --format=csv,noheader 2>$null)
    }
    catch {
        return $null
    }
    foreach ($line in $output) {
        if ("$line" -match '^\s*(\d+)\.') {
            return [int]$Matches[1]
        }
    }
    return $null
}

# CUDA 13 needs driver 580 or newer. The setup still runs on an older driver,
# because the wrist tracking version uses CUDA 11.8, which an older driver supports.
$driverMajor = Get-NvidiaDriverMajorVersion
if (($null -ne $driverMajor) -and ($driverMajor -lt 580)) {
    Write-Host "Warning: the NVIDIA driver is version $driverMajor. The outline-tracking versions need driver 580 or newer to run on the GPU."
    Write-Host "Update the driver from the NVIDIA website and run this command again, or run the outline-tracking versions on the processor as described in the guide under Running without an NVIDIA GPU."
}

$work = Join-Path $env:TEMP "nbb-bonsai-dots-gpu"
New-Item -ItemType Directory -Force $work | Out-Null
# An interrupted download leaves a .part file behind, which is never resumed.
# Remove any that an earlier run left.
Get-ChildItem -Path $work -Filter *.part -File -ErrorAction SilentlyContinue | Remove-Item -Force

# Each component lists the DLLs it must provide. A component counts as
# installed only when all of them are in lib.
$components = @(
    # CUDA 11.8 and cuDNN 8.9 for TensorFlow 2.8.
    @{ name = 'cuda_cudart'; version = '11.8.89'; files = @('cudart64_110.dll') },
    @{ name = 'libcublas'; version = '11.11.3.6'; files = @('cublas64_11.dll', 'cublasLt64_11.dll') },
    @{ name = 'libcufft'; version = '10.9.0.58'; files = @('cufft64_10.dll') },
    @{ name = 'libcurand'; version = '10.3.0.86'; files = @('curand64_10.dll') },
    @{ name = 'libcusolver'; version = '11.4.1.48'; files = @('cusolver64_11.dll') },
    @{ name = 'libcusparse'; version = '11.7.5.86'; files = @('cusparse64_11.dll') },
    @{ name = 'cudnn'; version = '8.9.7.29_cuda11'; files = @(
            'cudnn64_8.dll', 'cudnn_adv_infer64_8.dll', 'cudnn_adv_train64_8.dll',
            'cudnn_cnn_infer64_8.dll', 'cudnn_cnn_train64_8.dll',
            'cudnn_ops_infer64_8.dll', 'cudnn_ops_train64_8.dll') },
    # CUDA 13 and cuDNN 9 for the ONNX Runtime 1.31 CUDA provider. Its
    # provider DLL imports cudart64_13, cublas64_13, cublasLt64_13, cufft64_12
    # and cudnn64_9. cuDNN 9 loads its sub-libraries at run time.
    @{ name = 'cuda_cudart'; version = '13.0.48'; files = @('cudart64_13.dll') },
    @{ name = 'libcublas'; version = '13.0.0.19'; files = @('cublas64_13.dll', 'cublasLt64_13.dll') },
    @{ name = 'libcufft'; version = '12.0.0.15'; files = @('cufft64_12.dll') },
    @{ name = 'libnvjitlink'; version = '13.0.39'; files = @('nvJitLink_130_0.dll') },
    @{ name = 'cudnn'; version = '9.28.1.4_cuda13'; files = @(
            'cudnn64_9.dll', 'cudnn_adv64_9.dll', 'cudnn_cnn64_9.dll',
            'cudnn_engines_precompiled64_9.dll', 'cudnn_engines_runtime_compiled64_9.dll',
            'cudnn_engines_tensor_ir64_9.dll', 'cudnn_ext64_9.dll', 'cudnn_graph64_9.dll',
            'cudnn_heuristic64_9.dll', 'cudnn_ops64_9.dll') }
)

# The ONNX Runtime GPU files that go next to Bonsai.exe.
$ortFiles = @('onnxruntime.dll', 'onnxruntime_providers_shared.dll', 'onnxruntime_providers_cuda.dll')

function Get-MissingFiles {
    param ([string]$folder, [string[]]$files)
    return @($files | Where-Object { -not (Test-Path (Join-Path $folder $_)) })
}

# Downloads a file, or reuses a complete download from an earlier run. A
# download in progress has a .part name, so an interrupted one is never reused.
function Get-Download {
    param ([string]$url, [string]$path)
    if (Test-Path $path) {
        Write-Host "  Using the archive already downloaded to $path"
        return
    }
    $part = "$path.part"
    Invoke-WebRequest $url -OutFile $part
    Move-Item $part $path -Force
}

# Unpacks a zip archive. A damaged archive is deleted so that the next run
# downloads it again.
function Expand-Download {
    param ([string]$zip, [string]$destination)
    try {
        Expand-Archive $zip -DestinationPath $destination -Force
    }
    catch {
        Remove-Item $zip -Force -ErrorAction SilentlyContinue
        throw
    }
}

function Install-CudaComponent {
    param ([string]$name, [string]$version, [string[]]$files)
    if ((Get-MissingFiles $lib $files).Count -eq 0) {
        Write-Host "$name $version is already installed."
        return
    }
    $archive = "$name-windows-x86_64-$version-archive"
    $url = "https://developer.download.nvidia.com/compute/cuda/redist/$name/windows-x86_64/$archive.zip"
    if ($name -eq 'cudnn') {
        $url = "https://developer.download.nvidia.com/compute/cudnn/redist/cudnn/windows-x86_64/$archive.zip"
    }
    $zip = Join-Path $work "$archive.zip"
    $dest = Join-Path $work $archive
    Write-Host "Downloading $name $version"
    Get-Download $url $zip
    if (Test-Path $dest) {
        Remove-Item $dest -Recurse -Force
    }
    Expand-Download $zip $work
    # The CUDA 11 archives keep their DLLs in bin. The CUDA 13 and cuDNN 9
    # archives keep them in bin\x64. Take them from anywhere under bin.
    $dlls = @(Get-ChildItem (Join-Path $dest 'bin') -Recurse -Filter *.dll -ErrorAction SilentlyContinue)
    if ($dlls.Count -eq 0) {
        throw "the $name $version archive has no DLLs under bin."
    }
    $dlls | Copy-Item -Destination $lib -Force
    Remove-Item $dest -Recurse -Force
    $missing = Get-MissingFiles $lib $files
    if ($missing.Count -gt 0) {
        throw "$name $version did not provide $($missing -join ', ')."
    }
    Remove-Item $zip
}

# SHA-256 of a file through .NET. Get-FileHash is not used because it fails when
# Windows PowerShell is started through cmd or a .cmd file from PowerShell 7.
# Windows PowerShell then inherits the PSModulePath of PowerShell 7.
function Get-Sha256 {
    param ([string]$path)
    $stream = [System.IO.File]::OpenRead($path)
    try {
        $sha = [System.Security.Cryptography.SHA256]::Create()
        try {
            return [System.BitConverter]::ToString($sha.ComputeHash($stream))
        }
        finally {
            $sha.Dispose()
        }
    }
    finally {
        $stream.Dispose()
    }
}

# The GPU build counts as installed when its files are next to Bonsai.exe and
# onnxruntime.dll is not the CPU build. Setup.ps1 copies the CPU build there
# from the package folder, so a copy that matches it is the CPU build.
function Test-OrtGpuInstalled {
    if ((Get-MissingFiles $bonsaiDir $ortFiles).Count -gt 0) {
        return $false
    }
    $cpuBuild = Join-Path $bonsaiDir "Packages\Microsoft.ML.OnnxRuntime.$ortVersion\runtimes\win-x64\native\onnxruntime.dll"
    if (Test-Path $cpuBuild) {
        $installed = Join-Path $bonsaiDir 'onnxruntime.dll'
        if ((Get-Sha256 $cpuBuild) -eq (Get-Sha256 $installed)) {
            return $false
        }
    }
    return $true
}

foreach ($component in $components) {
    Install-CudaComponent -name $component.name -version $component.version -files $component.files
}

# The GPU build of the ONNX Runtime native library replaces the CPU one next
# to Bonsai.exe. It includes the CPU provider as well.
if (Test-OrtGpuInstalled) {
    Write-Host "ONNX Runtime GPU $ortVersion is already installed."
}
else {
    Write-Host "Downloading ONNX Runtime GPU $ortVersion"
    $ortZip = Join-Path $work "microsoft.ml.onnxruntime.gpu.windows.$ortVersion.zip"
    Get-Download "https://api.nuget.org/v3-flatcontainer/microsoft.ml.onnxruntime.gpu.windows/$ortVersion/microsoft.ml.onnxruntime.gpu.windows.$ortVersion.nupkg" $ortZip
    $ortDir = Join-Path $work "ort-gpu"
    if (Test-Path $ortDir) {
        Remove-Item $ortDir -Recurse -Force
    }
    Expand-Download $ortZip $ortDir
    Copy-Item (Join-Path $ortDir "runtimes\win-x64\native\*.dll") $bonsaiDir -Force
    Remove-Item $ortDir -Recurse -Force
    Remove-Item $ortZip
}

if (-not (Test-Path (Join-Path $lib "zlibwapi.dll"))) {
    Write-Host "Downloading zlib (for cuDNN 8)"
    $zlib = Join-Path $work "zlib-1.2.13.tar.bz2"
    Get-Download "https://anaconda.org/anaconda/zlib/1.2.13/download/win-64/zlib-1.2.13-h8cc25b3_0.tar.bz2" $zlib
    $zlibDir = Join-Path $work "zlib"
    New-Item -ItemType Directory -Force $zlibDir | Out-Null
    tar -xjf $zlib -C $zlibDir
    if ($LASTEXITCODE -ne 0) {
        Remove-Item $zlib -Force -ErrorAction SilentlyContinue
        throw "tar could not unpack $zlib."
    }
    Copy-Item (Join-Path $zlibDir "Library\bin\zlib.dll") (Join-Path $lib "zlibwapi.dll") -Force
    Remove-Item $zlib
    Remove-Item $zlibDir -Recurse -Force
}

# Report success only when every file is in place.
$expected = @()
foreach ($component in $components) {
    $expected += $component.files
}
$expected += 'zlibwapi.dll'
$missing = @()
foreach ($file in (Get-MissingFiles $lib $expected)) {
    $missing += "$file (in lib)"
}
foreach ($file in (Get-MissingFiles $bonsaiDir $ortFiles)) {
    $missing += "$file (next to Bonsai.exe)"
}
if (($missing.Count -eq 0) -and -not (Test-OrtGpuInstalled)) {
    $missing += "the GPU build of onnxruntime.dll (next to Bonsai.exe)"
}
if ($missing.Count -gt 0) {
    Write-Host "GPU setup is incomplete. These files are missing:"
    foreach ($file in $missing) {
        Write-Host "  $file"
    }
    Write-Host "Run powershell -ExecutionPolicy Bypass -File .bonsai\Setup-Gpu.ps1 again."
    Pop-Location
    exit 1
}
Write-Host "GPU runtime installed into $lib. First run may pause while kernels are JIT-compiled."
Pop-Location
