param([Parameter(Mandatory)][string]$PublishPath, [ValidateSet('x64','arm64')][string]$Arch)
$ErrorActionPreference = 'Stop'
$folder = (New-Item -ItemType Directory -Force "$PublishPath/engines/language").FullName
$model = "$folder/ggml-tiny-q5_1.bin"
Invoke-WebRequest 'https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-tiny-q5_1.bin' -OutFile $model
if ((Get-FileHash $model).Hash -ne '818710568da3ca15689e31a743197b520007872ff9576237bda97bd1b469c3d7') { throw 'Language model checksum mismatch' }
$package = Join-Path $env:RUNNER_TEMP 'whisper-runtime.nupkg'
Invoke-WebRequest 'https://api.nuget.org/v3-flatcontainer/whisper.net.runtime/1.9.1/whisper.net.runtime.1.9.1.nupkg' -OutFile $package
if ((Get-FileHash $package).Hash -ne 'b5224f0dad44d5eb8233e5d83f4333a8a3fccadc77095f50f361f06d65e0736b') { throw 'Language runtime checksum mismatch' }
$archive = [IO.Compression.ZipFile]::OpenRead($package)
try {
    foreach ($file in 'whisper.dll','ggml-base-whisper.dll','ggml-cpu-whisper.dll','ggml-whisper.dll') {
        [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry("build/win-$Arch/$file"), "$folder/$file", $true)
    }
} finally { $archive.Dispose() }
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vs = & $vswhere -latest -products '*' -property installationPath
$crt = Get-ChildItem "$vs/VC/Redist/MSVC/*/$Arch/Microsoft.VC*.CRT" -Directory |
    Sort-Object { [version]$_.Parent.Parent.Name } -Descending | Select-Object -First 1
if (!$crt) { throw "Missing $Arch VC++ runtime" }
Copy-Item "$($crt.FullName)/*.dll" $folder
Copy-Item "$PSScriptRoot/LICENSE-whisper.txt","$PSScriptRoot/LICENSE-Whisper-model.txt","$PSScriptRoot/LICENSE-Whisper-net.txt" $folder
