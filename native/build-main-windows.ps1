param([string]$ToolRoot='C:/msys64/ucrt64/bin')
$ErrorActionPreference='Stop'
$repo=Split-Path -Parent $PSScriptRoot
Push-Location $repo
try {
    function Compile([string]$compiler,[string[]]$arguments) {
        & (Join-Path $ToolRoot $compiler) @arguments
        if($LASTEXITCODE -ne 0){throw 'Windows emulator bridge build failed.'}
    }
    Compile gcc.exe @('-std=c11','-O2','-DRH_EMU_BUILD','-DRH_HAVE_XEMU','-DRH_HAVE_DOLPHIN','-I','native/include','-I','native/src','-c','native/src/retrohub_emu.c','-o','native/build/settings-main.o')
    Compile gcc.exe @('-std=c11','-O2','-DRH_EMU_BUILD','-I','native/include','-I','native/src','-c','native/src/xemu_linked.c','-o','native/build/settings-xemu.o')
    Compile g++.exe @('-O2','-DRH_EMU_BUILD','-I','native/include','-I','native/src','-c','native/src/dolphin_linked.cpp','-o','native/build/settings-dolphin-adapter.o')
    Compile dlltool.exe @('-d','native/src/dolphin_runtime.def','-D','dolphin_runtime.dll','-l','native/build/settings-dolphin-import.a')
    Compile g++.exe @('-shared','-o','native/build/settings-retrohub_emu.dll','native/build/settings-main.o','native/build/settings-xemu.o','native/build/settings-dolphin-adapter.o','native/build/settings-dolphin-import.a','native/build/windows-x64/libxemu_runtime.dll.a','-static-libgcc','-static-libstdc++')
    Copy-Item -LiteralPath native/build/settings-retrohub_emu.dll -Destination dotnet/RetroHub.App/Platforms/Windows/libs/x64/retrohub_emu.dll -Force
} finally { Pop-Location }
