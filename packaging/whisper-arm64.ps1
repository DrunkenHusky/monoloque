param([Parameter(Mandatory)][string]$PublishPath)
$ErrorActionPreference = 'Stop'
$commit = '9386f239401074690479731c1e41683fbbeac557' # whisper.cpp v1.8.4
$archive = Join-Path $env:RUNNER_TEMP 'whisper-arm64-source.zip'
Invoke-WebRequest "https://codeload.github.com/ggml-org/whisper.cpp/zip/$commit" -OutFile $archive
if ((Get-FileHash $archive -Algorithm SHA256).Hash -ne 'dd20e461047f3861bce5ca43436b3ea2e16fbb3a1d898c7338144b07444a2f87') {
    throw 'ARM64 Whisper source checksum mismatch'
}
Expand-Archive $archive -DestinationPath $env:RUNNER_TEMP
$source = Join-Path $env:RUNNER_TEMP "whisper.cpp-$commit"
$build = Join-Path $env:RUNNER_TEMP 'whisper-arm64-build'
cmake -S $source -B $build -A ARM64 -T ClangCL -DBUILD_SHARED_LIBS=OFF -DGGML_NATIVE=OFF -DGGML_OPENMP=OFF `
    -DWHISPER_BUILD_TESTS=OFF -DWHISPER_BUILD_SERVER=OFF -DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded
if ($LASTEXITCODE) { throw 'ARM64 Whisper configuration failed' }
cmake --build $build --config Release --target whisper-cli --parallel
if ($LASTEXITCODE) { throw 'ARM64 Whisper build failed' }
$folder = (New-Item -ItemType Directory -Force "$PublishPath/engines/cpu").FullName
Copy-Item "$build/bin/Release/whisper-cli.exe" $folder
Copy-Item "$PSScriptRoot/LICENSE-whisper.txt","$PSScriptRoot/LICENSE-Whisper-model.txt" "$PublishPath/engines/"
