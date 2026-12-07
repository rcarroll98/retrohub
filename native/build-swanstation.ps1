[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidateSet('Windows', 'Android')] [string] $Target,
    [string] $Ndk,
    [ValidateRange(1, 32)] [int] $Jobs = 4
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$source = Join-Path $root 'retro/third_party/swanstation'
$revision = '631f0fb31b809e0f889d7c551fe695788e39c1d3'
if (!(Test-Path -LiteralPath (Join-Path $source '.git'))) {
    New-Item -ItemType Directory -Force -Path $source | Out-Null
    git -C $source init
    if ($LASTEXITCODE) { throw 'Could not initialize the SwanStation checkout.' }
    git -C $source fetch --depth 1 https://github.com/libretro/swanstation.git $revision
    if ($LASTEXITCODE) { throw 'Could not fetch the pinned SwanStation source.' }
    git -C $source checkout --detach FETCH_HEAD
    if ($LASTEXITCODE) { throw 'Could not check out the pinned SwanStation source.' }
}

if ($Target -eq 'Android') {
    if (!$Ndk) { throw 'Pass the Android NDK directory with -Ndk.' }
    $ndkPath = (Resolve-Path -LiteralPath $Ndk).Path
    $suffix = 'android'
    $flags = @("-DCMAKE_TOOLCHAIN_FILE=$ndkPath/build/cmake/android.toolchain.cmake",
        '-DANDROID_ABI=arm64-v8a', '-DANDROID_PLATFORM=android-28', '-DANDROID_STL=c++_static')
    $coreBinary = 'swanstation_libretro_android.so'
    $coreInstall = 'libswanstation_libretro.so'
    $hostBinary = 'libretrohub_libretro.so'
    $destination = Join-Path $root 'dotnet/RetroHub.App/Platforms/Android/libs/arm64-v8a'
}
else {
    $suffix = 'win'
    $c = (Get-Command gcc.exe -ErrorAction Stop).Source
    $cpp = (Get-Command g++.exe -ErrorAction Stop).Source
    $flags = @("-DCMAKE_C_COMPILER=$c", "-DCMAKE_CXX_COMPILER=$cpp",
        '-DCMAKE_SHARED_LINKER_FLAGS=-static -static-libgcc -static-libstdc++')
    $coreBinary = $coreInstall = 'swanstation_libretro.dll'
    $hostBinary = 'retrohub_libretro.dll'
    $destination = Join-Path $root 'dotnet/RetroHub.App/Platforms/Windows/libs/x64/libretro'
}

$coreBuild = Join-Path $PSScriptRoot "build/swanstation-$suffix"
$hostBuild = Join-Path $PSScriptRoot "build/retrohub-libretro-$suffix"
function Build-Library($project, $directory, $configuration) {
    cmake -S $project -B $directory -G Ninja "-DCMAKE_BUILD_TYPE=$configuration" '-DCMAKE_POLICY_VERSION_MINIMUM:STRING=3.5' @flags
    if ($LASTEXITCODE) { throw "CMake configuration failed for $project." }
    cmake --build $directory --parallel $Jobs
    if ($LASTEXITCODE) { throw "Compilation failed for $project." }
}

Build-Library $source $coreBuild 'RelWithDebInfo'
Build-Library (Join-Path $PSScriptRoot 'libretro') $hostBuild 'Release'
New-Item -ItemType Directory -Force -Path $destination | Out-Null
Copy-Item -LiteralPath (Join-Path $coreBuild $coreBinary) -Destination (Join-Path $destination $coreInstall)
Copy-Item -LiteralPath (Join-Path $hostBuild $hostBinary) -Destination (Join-Path $destination $hostBinary)
