#include "Core/Host.h"

#include <memory>
#include <string>
#include <vector>

// The core calls these back into the frontend. RetroHub has no Dolphin window
// of its own, so they stay quiet while BootCore runs.

std::vector<std::string> Host_GetPreferredLocales()
{
    return {};
}

void Host_PPCSymbolsChanged()
{
}

void Host_PPCBreakpointsChanged()
{
}

bool Host_UIBlocksControllerState()
{
    return false;
}

void Host_Message(HostMessageID)
{
}

void Host_UpdateTitle(const std::string&)
{
}

void Host_UpdateDisasmDialog()
{
}

void Host_JitCacheInvalidation()
{
}

void Host_JitProfileDataWiped()
{
}

void Host_RequestRenderWindowSize(int, int)
{
}

bool Host_RendererHasFocus()
{
    return true;
}

bool Host_RendererHasFullFocus()
{
    return true;
}

bool Host_RendererIsFullscreen()
{
    return false;
}

bool Host_TASInputHasFocus()
{
    return false;
}

void Host_YieldToUI()
{
}

void Host_TitleChanged()
{
}

void Host_UpdateDiscordClientID(const std::string&)
{
}

bool Host_UpdateDiscordPresenceRaw(const std::string&, const std::string&, const std::string&,
                                   const std::string&, const std::string&, const std::string&,
                                   const int64_t, const int64_t, const int, const int)
{
    return false;
}

std::unique_ptr<GBAHostInterface> Host_CreateGBAHost(std::weak_ptr<HW::GBA::Core>)
{
    return nullptr;
}
