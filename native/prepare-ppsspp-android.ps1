$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$psp = Join-Path $repo 'retro/third_party/ppsspp'
& git -C $psp submodule update --init --recursive ext/libadrenotools ext/oboe
if ($LASTEXITCODE -ne 0) { throw 'PPSSPP Android dependencies could not be initialized.' }
foreach ($relative in @('Common/File/AndroidStorage.h', 'Common/File/AndroidStorage.cpp')) {
    $path = Join-Path $psp $relative
    $source = [IO.File]::ReadAllText($path)
    $needle = '#if PPSSPP_PLATFORM(ANDROID) && !defined(__LIBRETRO__)'
    if (!$source.Contains($needle + ' && !defined(RH_EMBEDDED_ANDROID)')) {
        [IO.File]::WriteAllText($path, $source.Replace($needle, $needle + ' && !defined(RH_EMBEDDED_ANDROID)'))
    }
}
$path = Join-Path $psp 'Common/Render/Text/draw_text.cpp'
$source = [IO.File]::ReadAllText($path)
if (!$source.Contains('#if defined(__LIBRETRO__) || defined(RH_EMBEDDED_ANDROID)')) {
    [IO.File]::WriteAllText($path, $source.Replace('#if defined(__LIBRETRO__)', '#if defined(__LIBRETRO__) || defined(RH_EMBEDDED_ANDROID)'))
}
