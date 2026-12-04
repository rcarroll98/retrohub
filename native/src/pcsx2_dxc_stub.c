/* ucrt64 has dxcapi.h but no dxcompiler import library.
   Direct3D 11 shader compile uses d3dcompiler. This satisfies the DXIL reference. */
#define WIN32_LEAN_AND_MEAN
#include <windows.h>

HRESULT WINAPI DxcCreateInstance(REFCLSID rclsid, REFIID riid, LPVOID* ppv)
{
    (void)rclsid;
    (void)riid;
    if (ppv)
        *ppv = 0;
    return E_NOTIMPL;
}

/* dxcapi.h declares a dllimport function. The DX11-only embed provides the
   import slot locally instead of depending on the unused DXIL compiler. */
HRESULT (WINAPI* __imp_DxcCreateInstance)(REFCLSID, REFIID, LPVOID*) = DxcCreateInstance;
