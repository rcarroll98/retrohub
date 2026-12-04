// RetroHub supplies ordinary controller input through rh_dolphin_pad_set.
// Dolphin's standalone Android USB adapter requires org.dolphinemu Java
// classes and its own JNI bootstrap, neither of which exists in this host.
#include "InputCommon/GCAdapter.h"
#include "InputCommon/GCPadStatus.h"

namespace GCAdapter {
void Init() {}
void ResetRumble() {}
void Shutdown() {}
void SetAdapterCallback(std::function<void()>) {}
GCPadStatus Input(int)
{
    GCPadStatus state{};
    state.isConnected = false;
    return state;
}
void Output(int, u8) {}
bool IsDetected(const char** error)
{
    if (error) *error = "USB GameCube adapters are not supported by this Android host.";
    return false;
}
bool DeviceConnected(int) { return false; }
void ResetDeviceType(int) {}
double GetCurrentPollRate() { return 0.0; }
}
