#include "retrohub_emu_internal.h"

#include <atomic>
#include <condition_variable>
#include <cstdio>
#include <cstring>
#include <deque>
#include <functional>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

#include "Achievements.h"
#include "Host.h"
#include "INISettingsInterface.h"
#include "IopThread/OwnerAsserts.h"
#include "ImGui/ImGuiFullscreen.h"
#include "Input/InputManager.h"
#include "MTGS.h"
#include "VMManager.h"
#include "common/Error.h"
#include "common/ProgressCallback.h"
#include "common/SmallString.h"
#if defined(__ANDROID__) || defined(_WIN32)
#include <array>
#include <cmath>
#include "SIO/Pad/Pad.h"
#include "SIO/Pad/PadDualshock2.h"
static std::mutex g_android_pad_lock;
static std::array<float, PadDualshock2::LENGTH> g_android_pad{};
#if defined(_WIN32)
static bool g_pad_reported = false;
#endif
extern "C" RH_EMU_API void rh_ps2_pad_set(const float* values, int count)
{
    std::lock_guard lock(g_android_pad_lock);
    g_android_pad.fill(0);
    if (!values || count != PadDualshock2::LENGTH) return;
    for (int i = 0; i < count; ++i)
        g_android_pad[i] = std::isfinite(values[i]) ? std::clamp(values[i], 0.0f, 1.0f) : 0.0f;
}
#endif

#if defined(__APPLE__)
extern "C" void* rh_ps2_macos_view(void* surface);
#endif

static std::mutex g_cpu_queue_lock;
static std::deque<std::function<void()>> g_cpu_queue;
static std::condition_variable g_cpu_queue_cv;
static std::atomic<std::thread::id> g_cpu_thread_id{};

static std::mutex g_host_error_lock;
static std::string g_last_host_error;
static std::string g_log_path;
static INISettingsInterface* g_base_settings = nullptr;
static INISettingsInterface* g_secrets_settings = nullptr;

extern "C" void rh_ps2_log(const char* message)
{
	if (!message)
		return;
	std::fprintf(stderr, "retrohub-ps2: %s\n", message);
	std::fflush(stderr);
	if (g_log_path.empty())
		return;
	if (std::FILE* file = std::fopen(g_log_path.c_str(), "a")) {
		std::fprintf(file, "%s\n", message);
		std::fclose(file);
	}
}

extern "C" void rh_ps2_set_log_path(const char* path)
{
	g_log_path = path ? path : "";
}

extern "C" void rh_ps2_bind_settings(INISettingsInterface* base, INISettingsInterface* secrets)
{
	g_base_settings = base;
	g_secrets_settings = secrets;
}

extern "C" void rh_ps2_copy_host_error(char* dest, int space)
{
	std::lock_guard<std::mutex> lock(g_host_error_lock);
	if (!dest || space <= 0)
		return;
	dest[0] = 0;
	if (!g_last_host_error.empty())
		std::snprintf(dest, static_cast<size_t>(space), "%s", g_last_host_error.c_str());
}

extern "C" void rh_ps2_set_cpu_thread(void)
{
	g_cpu_thread_id.store(std::this_thread::get_id(), std::memory_order_release);
}

extern "C" void rh_ps2_clear_cpu_thread(void)
{
	g_cpu_thread_id.store(std::thread::id{}, std::memory_order_release);
}

static void RememberHostError(const std::string_view title, const std::string_view message)
{
	std::string text;
	if (!title.empty()) {
		text.assign(title);
		text.append(": ");
	}
	text.append(message);
	{
		std::lock_guard<std::mutex> lock(g_host_error_lock);
		g_last_host_error = text;
	}
	rh_ps2_log(text.c_str());
}

static void DrainCPUThreadQueue(void)
{
	for (;;) {
		std::function<void()> function;
		{
			std::lock_guard<std::mutex> lock(g_cpu_queue_lock);
			if (g_cpu_queue.empty())
				return;
			function = std::move(g_cpu_queue.front());
			g_cpu_queue.pop_front();
		}
		if (function)
			function();
	}
}

namespace Host {

void CommitBaseSettingChanges()
{
	Error error;
	if (g_base_settings && !g_base_settings->Save(&error))
		rh_ps2_log(error.GetDescription().c_str());
	if (g_secrets_settings && g_secrets_settings->IsDirty() && !g_secrets_settings->Save(&error))
		rh_ps2_log(error.GetDescription().c_str());
}

void LoadSettings(SettingsInterface&, std::unique_lock<std::mutex>&) {}
void CheckForSettingsChanges(const Pcsx2Config&) {}

bool RequestResetSettings(bool, bool, bool, bool, bool)
{
	return false;
}

void SetDefaultUISettings(SettingsInterface& si)
{
	si.SetBoolValue("UI", "StartBigPictureMode", false);
}

std::unique_ptr<ProgressCallback> CreateHostProgressCallback()
{
	return ProgressCallback::CreateNullProgressCallback();
}

void ReportInfoAsync(const std::string_view title, const std::string_view message)
{
	RememberHostError(title, message);
}

void ReportErrorAsync(const std::string_view title, const std::string_view message)
{
	RememberHostError(title, message);
}

void OpenURL(const std::string_view) {}
bool CopyTextToClipboard(const std::string_view) { return false; }
std::string GetTextFromClipboard() { return {}; }
void BeginTextInput() {}
void EndTextInput() {}

std::optional<WindowInfo> AcquireRenderWindow(bool)
{
	void* surface = nullptr;
	int host = 0;
	int width = 0;
	int height = 0;
	rh_emu_current_surface(&surface, &host, &width, &height);

	WindowInfo info;
	info.surface_width = width > 0 ? static_cast<u32>(width) : 640;
	info.surface_height = height > 0 ? static_cast<u32>(height) : 448;
	info.surface_scale = 1.0f;
	if (!surface) {
		info.type = WindowInfo::Type::Surfaceless;
		rh_ps2_log("render window is surfaceless");
		return info;
	}
#if defined(__APPLE__)
	(void)host;
	info.type = WindowInfo::Type::MacOS;
	// Place the NSView first. Its pixel size is the drawable size, so a later
	// fullscreen frame cannot keep the short play-slot aspect.
	rh_ps2_acquire_push();
	void* view = rh_ps2_macos_view(surface);
	rh_ps2_acquire_pop();
	info.window_handle = view;
	info.surface_handle = view;
	if (view) {
		int placed_w = 0;
		int placed_h = 0;
		rh_emu_current_surface(nullptr, nullptr, &placed_w, &placed_h);
		if (placed_w > 0 && placed_h > 0) {
			info.surface_width = static_cast<u32>(placed_w);
			info.surface_height = static_cast<u32>(placed_h);
		}
	}
#elif defined(RH_HAVE_ARMSX2)
	if (host == RH_HOST_ANDROID)
		info.type = WindowInfo::Type::Android;
	else if (host == RH_HOST_WINDOWS)
		info.type = WindowInfo::Type::Win32;
	else
		info.type = WindowInfo::Type::Surfaceless;
	info.window_handle = surface;
	info.surface_handle = surface;
#else
	if (host == RH_HOST_WINDOWS)
		info.type = WindowInfo::Type::Win32;
	else
		info.type = WindowInfo::Type::Surfaceless;
	info.window_handle = surface;
	info.surface_handle = surface;
#endif
	return info;
}

std::optional<WindowInfo> GetTopLevelWindowInfo()
{
	return AcquireRenderWindow(false);
}

void ReleaseRenderWindow() {}
void BeginPresentFrame() {}
void RequestResizeHostDisplay(s32, s32) {}

void OnInputDeviceConnected(const std::string_view, const std::string_view) {}
void OnInputDeviceDisconnected(const InputBindingKey, const std::string_view) {}
void SetMouseMode(bool, bool) {}
void SetMouseLock(bool) {}

void OnVMStarting()
{
	rh_ps2_log("VMManager OnVMStarting");
}

void OnVMStarted()
{
	rh_ps2_log("VMManager OnVMStarted");
}

void OnVMDestroyed()
{
	rh_ps2_log("VMManager OnVMDestroyed");
}

void OnVMPaused() {}
void OnVMResumed() {}

void OnGameChanged(const std::string& title, const std::string&, const std::string&, const std::string& serial, u32, u32 crc)
{
	std::string line = "game changed";
	if (!title.empty()) {
		line.append(": ");
		line.append(title);
	}
	if (!serial.empty()) {
		line.append(" serial ");
		line.append(serial);
	}
	char crc_text[32];
	std::snprintf(crc_text, sizeof crc_text, " crc %08X", crc);
	line.append(crc_text);
	rh_ps2_log(line.c_str());
}

void OnPerformanceMetricsUpdated() {}
void OnSaveStateLoading(const std::string_view) {}
void OnSaveStateLoaded(const std::string_view, bool)
{
#if defined(_WIN32)
    g_pad_reported = false;
#endif
}
void OnSaveStateSaved(const std::string_view) {}

void PumpMessagesOnCPUThread()
{
	DrainCPUThreadQueue();
#if defined(__ANDROID__) || defined(_WIN32)
    if (VMManager::HasValidVM()) {
        std::array<float, PadDualshock2::LENGTH> sample;
        { std::lock_guard lock(g_android_pad_lock); sample = g_android_pad; }
        for (u32 i = 0; i < sample.size(); ++i) Pad::SetControllerState(0, i, sample[i]);
#if defined(_WIN32)
        // Log the first input that actually reaches the guest pad, including
        // after state restore. This distinguishes detection from delivery.
        if (!g_pad_reported) {
            const auto* pad = Pad::GetPad(static_cast<u8>(0));
            for (u32 i = 0; pad && i < sample.size(); ++i) {
                if (sample[i] > 0 && pad->GetEffectiveInput(i) > 0) {
                    rh_ps2_log("controller bridge delivered input to PS2 port 1");
                    g_pad_reported = true;
                    break;
                }
            }
        }
#endif
    }
#endif
}

void RunOnCPUThread(std::function<void()> function, bool block)
{
	BLOCKING_HOST_CALL_ASSERT(block);
	if (!function)
		return;
	if (g_cpu_thread_id.load(std::memory_order_acquire) == std::this_thread::get_id()) {
		function();
		return;
	}
	if (!block) {
		{
			std::lock_guard<std::mutex> lock(g_cpu_queue_lock);
			g_cpu_queue.emplace_back(std::move(function));
		}
		g_cpu_queue_cv.notify_all();
		return;
	}

	std::mutex done_lock;
	std::condition_variable done_cv;
	bool done = false;
	auto wrapped = [&function, &done_lock, &done_cv, &done]() {
		function();
		std::lock_guard<std::mutex> lock(done_lock);
		done = true;
		done_cv.notify_all();
	};
	{
		std::lock_guard<std::mutex> lock(g_cpu_queue_lock);
		g_cpu_queue.emplace_back(std::move(wrapped));
	}
	g_cpu_queue_cv.notify_all();
	std::unique_lock<std::mutex> wait(done_lock);
	done_cv.wait(wait, [&done]() { return done; });
}

void RunOnGSThread(std::function<void()> function)
{
	RunOnCPUThread([fn = std::move(function)]() mutable {
		if (MTGS::IsOpen())
			MTGS::RunOnGSThread(std::move(fn));
		else if (fn)
			fn();
	});
}

void RefreshGameListAsync(bool) {}
void CancelGameListRefresh() {}
bool IsFullscreen() { return false; }
void SetFullscreen(bool) {}

void RequestExitApplication(bool)
{
	if (VMManager::GetState() != VMState::Shutdown && VMManager::GetState() != VMState::Stopping)
		VMManager::SetState(VMState::Stopping);
}

void RequestExitBigPicture() {}

void RequestVMShutdown(bool, bool, bool)
{
	if (VMManager::HasValidVM() || VMManager::GetState() == VMState::Initializing)
		VMManager::SetState(VMState::Stopping);
}

bool InBatchMode() { return true; }
bool InNoGUIMode() { return true; }
bool LocaleCircleConfirm() { return false; }
bool ShouldPreferHostFileSelector() { return false; }

void OpenHostFileSelectorAsync(std::string_view, bool, FileSelectorCallback callback, FileSelectorFilters, std::string_view)
{
	if (callback)
		callback(std::string());
}

int LocaleSensitiveCompare(std::string_view lhs, std::string_view rhs)
{
	return lhs.compare(rhs);
}

void OnAchievementsLoginRequested(Achievements::LoginRequestReason) {}
void OnAchievementsLoginSuccess(const char*, u32, u32, u32) {}
void OnAchievementsRefreshed() {}
void OnAchievementsHardcoreModeChanged(bool) {}
bool HasNativeAchievementNotifications() { return false; }
void OnAchievementNotification(const char*, float, const char*, const char*, const char*) {}
void OnCoverDownloaderOpenRequested() {}
void OnCreateMemoryCardOpenRequested() {}

namespace Internal {

s32 GetTranslatedStringImpl(const std::string_view, const std::string_view msg, char* buffer, size_t space)
{
	if (msg.size() > space)
		return -1;
	if (msg.empty() || !buffer)
		return 0;
	std::memcpy(buffer, msg.data(), msg.size());
	return static_cast<s32>(msg.size());
}

} // namespace Internal

std::string TranslatePluralToString(const char*, const char* msg, const char*, int count)
{
	const TinyString count_str = TinyString::from_format("{}", count);
	std::string text(msg ? msg : "");
	for (;;) {
		const std::string::size_type pos = text.find("%n");
		if (pos == std::string::npos)
			break;
		text.replace(pos, 2, std::string(count_str.view()));
	}
	return text;
}

} // namespace Host

std::optional<u32> InputManager::ConvertHostKeyboardStringToCode(const std::string_view)
{
	return std::nullopt;
}

std::optional<std::string> InputManager::ConvertHostKeyboardCodeToString(u32)
{
	return std::nullopt;
}

const char* InputManager::ConvertHostKeyboardCodeToIcon(u32)
{
	return nullptr;
}

BEGIN_HOTKEY_LIST(g_host_hotkeys)
END_HOTKEY_LIST()
