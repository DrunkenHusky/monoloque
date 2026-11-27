param([Parameter(Mandatory)][string]$PublishPath)
$ErrorActionPreference = 'Stop'
$version = 'v1.8.4'
$digests = @{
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
    $files += if ($backend -eq 'npu') { 'flexmlrt.dll' } else { 'ggml-vulkan.dll' }
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        foreach ($file in $files) {
            [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry($file), "$folder/$file", $true)
        }
    } finally { $archive.Dispose() }
    Copy-Item "$($crt.FullName)/*.dll" $folder
}
Copy-Item "$PSScriptRoot/LICENSE-whisper.txt" "$PublishPath/engines/"
