$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$destination = Join-Path $PSScriptRoot 'build/hakux-deps'
New-Item -ItemType Directory -Force $destination | Out-Null
$dependencies = @(
    @{ Name='volk'; Url='https://github.com/zeux/volk.git'; Ref='1.4.304'; Commit='0b17a763ba5643e32da1b2152f8140461b3b7345' },
    @{ Name='glslang'; Url='https://github.com/KhronosGroup/glslang.git'; Ref='16.1.0'; Commit='b5782e52ee2f7b3e40bb9c80d15b47016e008bc9' },
    @{ Name='spirv_reflect'; Url='https://github.com/KhronosGroup/SPIRV-Reflect.git'; Ref='vulkan-sdk-1.4.328.0'; Commit='ef913b3ab3da1becca3cf46b15a10667c67bebe5' },
    @{ Name='vma'; Url='https://github.com/GPUOpen-LibrariesAndSDKs/VulkanMemoryAllocator.git'; Ref='v3.3.0'; Commit='1d8f600fd424278486eade7ed3e877c99f0846b1' },
    @{ Name='libslirp'; Url='https://gitlab.freedesktop.org/slirp/libslirp.git'; Ref='v4.7.0'; Commit='3ad1710a96678fe79066b1469cead4058713a1d9' }
)
foreach ($dependency in $dependencies) {
    $target = Join-Path $destination $dependency.Name
    if (!(Test-Path -LiteralPath $target)) {
        & git clone --depth 1 --branch $dependency.Ref $dependency.Url $target
        if ($LASTEXITCODE -ne 0) { throw "Could not fetch $($dependency.Name)" }
    }
    $revision = & git -C $target rev-parse HEAD
    if ($LASTEXITCODE -ne 0 -or $revision -ne $dependency.Commit) { throw "Unexpected revision for $($dependency.Name); expected $($dependency.Commit)" }
}
$fex = Join-Path $repo 'retro/third_party/hakux/external/fex'
if (!(Test-Path -LiteralPath (Join-Path $fex 'CMakeLists.txt'))) { throw 'Initialize the hakuX external/fex submodule first.' }
& git -C $fex submodule update --init External/fmt External/range-v3 External/rpmalloc External/unordered_dense External/xxhash Source/Common/cpp-optparse
if ($LASTEXITCODE -ne 0) { throw 'Could not initialize FEX build dependencies.' }
# FEX detects Python via CMake, but these generators otherwise invoke the
# Windows Store's python3 alias rather than that detected interpreter.
$generator = Join-Path $fex 'FEXCore/Source/CMakeLists.txt'
$contents = [IO.File]::ReadAllText($generator)
$patched = $contents.Replace('COMMAND "python3"', 'COMMAND "${Python_EXECUTABLE}"')
if ($patched -ne $contents) { [IO.File]::WriteAllText($generator, $patched) }
$vsh = Join-Path $destination 'root/subprojects/nv2a_vsh_cpu'
if (!(Test-Path -LiteralPath (Join-Path $vsh 'src/nv2a_vsh_cpu.c'))) {
    New-Item -ItemType Directory -Force (Split-Path -Parent $vsh) | Out-Null
    Copy-Item -LiteralPath (Join-Path $repo 'retro/third_party/xemu/subprojects/nv2a_vsh_cpu') -Destination $vsh -Recurse
}
Write-Output 'hakuX Android build dependencies are ready.'
