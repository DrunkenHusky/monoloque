param([Parameter(Mandatory)][string]$PublishPath)
$ErrorActionPreference = 'Stop'
$version = 'v1.8.4'
$digests = @{
    cpu = '2f494218bce1ea61dfcd88c318c4747b44e497789c993f2e7f81feabe94dfd8d'
    npu = '7e191e6dc9a2407b4cb55df49f2582afba51d417b3409edf22552047d4f9b177'
    vulkan = 'e0d20a0f92e31b98adc0faf71172efc810b701e6391a9d858ca045bff26f77cd'
}
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
$crt = Get-ChildItem "$vs/VC/Redist/MSVC/*/x64/Microsoft.VC*.CRT" -Directory |
    Sort-Object { [version]$_.Parent.Parent.Name } -Descending | Select-Object -First 1
if (!$crt) { throw 'Missing redistributable Visual C++ runtime' }
foreach ($backend in $digests.Keys) {
    $asset = "whisper-$version-windows-$backend-x64.zip"
    $zip = Join-Path $env:RUNNER_TEMP $asset
    Invoke-WebRequest "https://github.com/lemonade-sdk/whisper.cpp-rocm/releases/download/$version/$asset" -OutFile $zip
    if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne $digests[$backend]) { throw "$asset checksum mismatch" }
    $folder = (New-Item -ItemType Directory -Force "$PublishPath/engines/$backend").FullName
    $files = @('ggml.dll', 'ggml-base.dll', 'ggml-cpu.dll', 'whisper.dll', 'whisper-cli.exe')
    if ($backend -eq 'npu') { $files += 'flexmlrt.dll' }
    if ($backend -eq 'vulkan') { $files += 'ggml-vulkan.dll' }
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        foreach ($file in $files) {
            [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry($file), "$folder/$file", $true)
        }
    } finally { $archive.Dispose() }
    Copy-Item "$($crt.FullName)/*.dll" $folder
}
Copy-Item "$PSScriptRoot/LICENSE-whisper.txt","$PSScriptRoot/LICENSE-Whisper-model.txt" "$PublishPath/engines/"

# Only ship the offline completion executable and the backends it needs.
$asset = 'llama-b12823-bin-win-vulkan-x64.zip'
$zip = Join-Path $env:RUNNER_TEMP $asset
Invoke-WebRequest "https://github.com/ggml-org/llama.cpp/releases/download/b12823/$asset" -OutFile $zip
if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne '57f0d96e28222142112cd47e49b6c3519b0df692caa837e2f7239456f1781110') { throw "$asset checksum mismatch" }
$folder = (New-Item -ItemType Directory -Force "$PublishPath/engines/translation").FullName
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    foreach ($file in 'llama-completion.exe', 'llama-completion-impl.dll', 'llama-common.dll', 'llama.dll', 'ggml.dll',
        'ggml-base.dll', 'ggml-cpu-x64.dll', 'ggml-vulkan.dll', 'libomp.dll', 'LICENSE-LLVM-OpenMP') {
        [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry($file), "$folder/$file", $true)
    }
} finally { $archive.Dispose() }
Copy-Item "$($crt.FullName)/*.dll" $folder
Copy-Item "$PSScriptRoot/LICENSE-llama.txt" $folder
