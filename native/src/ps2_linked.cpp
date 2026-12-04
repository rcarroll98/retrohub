#include "retrohub_emu_internal.h"
#include "rh_settings_profile.h"

#include <atomic>
#include <chrono>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <memory>
#include <filesystem>
#include <string>
#include <thread>

#if defined(__APPLE__)
#include <CoreFoundation/CoreFoundation.h>
#include <dlfcn.h>
#include <pthread.h>
#elif defined(__ANDROID__)
#include <dlfcn.h>
#elif defined(_WIN32)
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#endif

#include "Host.h"
#include "ImGui/ImGuiManager.h"
#include "INISettingsInterface.h"
#include "MTGS.h"
#include "VMManager.h"
#include "common/Error.h"
#include "common/FileSystem.h"
#include "common/Path.h"

extern "C" void rh_ps2_log(const char* message);
extern "C" void rh_ps2_set_log_path(const char* path);
extern "C" void rh_ps2_bind_settings(INISettingsInterface* base, INISettingsInterface* secrets);
extern "C" void rh_ps2_copy_host_error(char* dest, int space);
extern "C" void rh_ps2_set_cpu_thread(void);
extern "C" void rh_ps2_clear_cpu_thread(void);

static std::thread g_thread;
static std::atomic<bool> g_stop{false};
static std::atomic<int> g_boot{0};
static std::unique_ptr<INISettingsInterface> g_base;
static std::unique_ptr<INISettingsInterface> g_secrets;
static bool g_layers_ready = false;
static std::string Ps2SettingReadOnly(const std::string& section,const std::string& key)
{
    auto reason=rhsettings::hosted(section,key);
    if(!reason.empty())return reason;
    if(key=="Renderer"||key=="Backend"||key=="EnableFastmem"||section=="UI"||section.rfind("Pad",0)==0||section=="InputSources")
        return "Fixed by the embedded renderer, audio or controller integration.";
    return "";
}
static std::vector<rhsettings::Row> Ps2SettingRows()
{
    INISettingsInterface defaults("");
    VMManager::SetDefaultSettings(defaults,false,true,true,false,false);
    std::vector<rhsettings::Row> result;
    for(auto& section:defaults.GetSectionNames()) for(auto& pair:defaults.GetKeyValueList(section.c_str())) {
        rhsettings::Row row;row.key=section+"/"+pair.first;row.section=section;row.label=pair.first;row.type=rhsettings::infer(pair.second);
        row.value=row.defaultValue=pair.second;row.readOnly=Ps2SettingReadOnly(section,pair.first);result.push_back(std::move(row));
    }return result;
}
extern "C" RH_EMU_API int rh_ps2_settings_json(char* output,int capacity)
{
    return rhsettings::copy(rhsettings::json(Ps2SettingRows()),output,capacity);
}
static void Ps2ApplyProfile(const char* directory)
{
    auto profile=rhsettings::profile(directory);
    for(auto& row:Ps2SettingRows()) if(row.readOnly.empty()) {
        auto value=profile.find(row.key);if(value==profile.end())continue;
        auto slash=row.key.rfind('/');g_base->SetStringValue(row.key.substr(0,slash).c_str(),row.key.substr(slash+1).c_str(),value->second.c_str());
    }
}
extern "C" RH_EMU_API int rh_ps2_resolution(int value)
{
    if (!VMManager::HasValidVM() || !g_base || (value != -1 && (value < 1 || value > 4))) return 0;
    int result = 0;
    Host::RunOnCPUThread([&] {
        if (value != -1) {
            g_base->SetFloatValue("EmuCore/GS", "upscale_multiplier", static_cast<float>(value));
            VMManager::ApplySettings();
        }
        result = static_cast<int>(g_base->GetFloatValue("EmuCore/GS", "upscale_multiplier", 1.0f));
    }, true);
    return result;
}

extern "C" RH_EMU_API int rh_ps2_state(const char* path, int load, char* error, int capacity)
{
    if (error && capacity > 0)
        error[0] = 0;
    if (!path || !path[0] || !VMManager::HasValidVM())
        return 0;
    bool ok = false;
    std::string why;
    Host::RunOnCPUThread([&] {
        if (load) {
            Error failure;
            ok = VMManager::LoadState(path, &failure);
            if (!ok)
                why = failure.GetDescription();
        } else {
            VMManager::SaveState(path, false, false, [&](const std::string& message) { why = message; });
            VMManager::WaitForSaveStateFlush();
            std::error_code ec;
            ok = why.empty() && std::filesystem::file_size(std::filesystem::u8path(path), ec) > 0 && !ec;
        }
    }, true);
    if (!ok && error && capacity > 0)
        std::snprintf(error, static_cast<size_t>(capacity), "%s", why.empty() ? "The PS2 state operation failed." : why.c_str());
    return ok ? 1 : 0;
}

static std::string DylibDirectory()
{
#if defined(__APPLE__)
	Dl_info info{};
	if (dladdr(reinterpret_cast<void*>(&rh_ps2_start), &info) && info.dli_fname)
		return std::string(Path::GetDirectory(info.dli_fname));
#elif defined(_WIN32)
	HMODULE module = nullptr;
	if (GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
			reinterpret_cast<LPCWSTR>(reinterpret_cast<void*>(&rh_ps2_start)), &module)) {
		wchar_t path[MAX_PATH];
		const DWORD length = GetModuleFileNameW(module, path, MAX_PATH);
		if (length > 0 && length < MAX_PATH)
			return std::filesystem::path(path).parent_path().string();
	}
#endif
	return {};
}

static std::string FindResources()
{
	if (const char* env = std::getenv("RH_ARMSX2_RESOURCES")) {
		if (env[0] && FileSystem::DirectoryExists(env))
			return env;
	}
	const std::string dir = DylibDirectory();
	if (!dir.empty()) {
		const std::string next = Path::Combine(dir, "resources");
		if (FileSystem::DirectoryExists(next.c_str()))
			return next;
	}
	return {};
}

static const char* StateName(VMState state)
{
	switch (state) {
	case VMState::Shutdown: return "Shutdown";
	case VMState::Initializing: return "Initializing";
	case VMState::Running: return "Running";
	case VMState::Paused: return "Paused";
	case VMState::Resetting: return "Resetting";
	case VMState::Stopping: return "Stopping";
	}
	return "Unknown";
}

static bool PrepareHost(const std::string& bios, const std::string& save, std::string& error)
{
	const std::string resources = FindResources();
	if (resources.empty()) {
		error = "ARMSX2 resources directory is missing.";
		return false;
	}

	const std::string settings = Path::Combine(save, "inis");
	const std::string memcards = Path::Combine(save, "memcards");
	EmuFolders::AppRoot = Path::GetDirectory(resources);
	EmuFolders::Resources = resources;
	EmuFolders::DataRoot = save;
	EmuFolders::Settings = settings;
	if (!FileSystem::EnsureDirectoryExists(save.c_str(), true) ||
		!FileSystem::EnsureDirectoryExists(settings.c_str(), true) ||
		!FileSystem::EnsureDirectoryExists(memcards.c_str(), true)) {
		error = "The PlayStation 2 save directory could not be created.";
		return false;
	}

	rh_ps2_set_log_path(Path::Combine(save, "armsx2-retrohub.log").c_str());
	rh_ps2_log(("resources " + resources).c_str());
	rh_ps2_log(("bios " + bios).c_str());

	if (!g_layers_ready) {
		const char* hardware_error = nullptr;
		if (!VMManager::PerformEarlyHardwareChecks(&hardware_error)) {
			error = hardware_error ? hardware_error : "This machine cannot run ARMSX2.";
			return false;
		}

		const std::string font = EmuFolders::GetOverridableResourcePath("fonts" FS_OSPATH_SEPARATOR_STR "Roboto-Regular.ttf");
		const std::span<const u8> font_data = FileSystem::MapBinaryFileForRead(font.c_str());
		if (font_data.empty()) {
			error = "ARMSX2 font resource is missing.";
			return false;
		}
		std::vector<ImGuiManager::FontInfo> fonts;
		ImGuiManager::FontInfo info{};
		info.data = font_data;
		info.face_name = nullptr;
		info.is_emoji_font = false;
		fonts.push_back(info);
		ImGuiManager::SetFonts(std::move(fonts));

		const std::string ini_path = Path::Combine(settings, "PCSX2.ini");
		const std::string secrets_path = Path::Combine(settings, "secrets.ini");
		const bool ini_exists = FileSystem::FileExists(ini_path.c_str());
		g_base = std::make_unique<INISettingsInterface>(ini_path);
		g_secrets = std::make_unique<INISettingsInterface>(secrets_path);
		rh_ps2_bind_settings(g_base.get(), g_secrets.get());
		Host::Internal::SetBaseSettingsLayer(g_base.get());
		Host::Internal::SetSecretsSettingsLayer(g_secrets.get());
		if (!ini_exists || !g_base->Load() || !VMManager::Internal::CheckSettingsVersion())
			VMManager::SetDefaultSettings(*g_base, true, true, true, true, true);
		if (FileSystem::FileExists(secrets_path.c_str()))
			g_secrets->Load();
		g_layers_ready = true;
	}

	Host::SetBaseStringSettingValue("Folders", "Bios", bios.c_str());
	Host::SetBaseStringSettingValue("Folders", "MemoryCards", memcards.c_str());
#if defined(_WIN32)
	Host::SetBaseStringSettingValue("SPU2/Output", "Backend", "Cubeb");
	// Use the corrected explicit-memory ABI path until the fastmem
	// backpatch thunks are also validated with the MinGW runtime.
	Host::SetBaseBoolSettingValue("EmuCore/CPU/Recompiler", "EnableFastmem", false);
#elif defined(__ANDROID__)
	Host::SetBaseStringSettingValue("SPU2/Output", "Backend", "Oboe");
#else
	Host::SetBaseStringSettingValue("SPU2/Output", "Backend", "Null");
#endif
#if defined(__APPLE__)
	Host::SetBaseIntSettingValue("EmuCore/GS", "Renderer", static_cast<int>(GSRendererType::Metal));
#elif defined(_WIN32)
	Host::SetBaseIntSettingValue("EmuCore/GS", "Renderer", static_cast<int>(GSRendererType::DX11));
#else
	Host::SetBaseIntSettingValue("EmuCore/GS", "Renderer", static_cast<int>(GSRendererType::OGL));
#endif
	Host::CommitBaseSettingChanges();
	Ps2ApplyProfile(save.c_str());
	if (g_layers_ready)
		VMManager::Internal::LoadStartupSettings();
	return true;
}

static void FailBoot(const std::string& message)
{
	char host_error[512];
	host_error[0] = 0;
	rh_ps2_copy_host_error(host_error, static_cast<int>(sizeof host_error));
	if (!message.empty())
		rh_emu_set_error(message.c_str());
	else if (host_error[0])
		rh_emu_set_error(host_error);
	else
		rh_emu_set_error("The PlayStation 2 emulator could not start.");
	rh_ps2_log(rh_emu_last_error());
	g_boot.store(-1);
}

extern "C" int rh_ps2_start(const char* game, const char* bios_dir, const char* save_dir, int host)
{
	(void)host;
	if (g_thread.joinable()) {
		rh_emu_set_error("The PlayStation 2 emulator is already running.");
		return 0;
	}
	if (!bios_dir || !bios_dir[0]) {
		rh_emu_set_error("A PS2 BIOS directory is required.");
		return 0;
	}

	const std::string game_path = game ? game : "";
	const std::string bios_path = bios_dir;
	const std::string save_path = save_dir ? save_dir : "";
	std::string prepare_error;
	if (!PrepareHost(bios_path, save_path, prepare_error)) {
		rh_emu_set_error(prepare_error.c_str());
		rh_ps2_log(prepare_error.c_str());
		return 0;
	}

	g_stop.store(false);
	g_boot.store(0);

	g_thread = std::thread([game_path] {
		rh_ps2_set_cpu_thread();
		if (!VMManager::Internal::CPUThreadInitialize()) {
			FailBoot("The PlayStation 2 emulator could not start its CPU thread.");
			rh_ps2_clear_cpu_thread();
			return;
		}
		VMBootParameters params;
		params.filename = game_path;
		Error error;
		const VMBootResult result = VMManager::Initialize(params, &error);
		if (result != VMBootResult::StartupSuccess) {
			const std::string why = error.GetDescription();
			if (VMManager::GetState() != VMState::Shutdown)
				VMManager::Shutdown(false);
			VMManager::Internal::CPUThreadShutdown();
			FailBoot(why);
			rh_ps2_clear_cpu_thread();
			return;
		}
		if (g_stop.load()) {
			if (VMManager::GetState() != VMState::Shutdown)
				VMManager::Shutdown(false);
			VMManager::Internal::CPUThreadShutdown();
			FailBoot("The PlayStation 2 emulator was stopped.");
			rh_ps2_clear_cpu_thread();
			return;
		}
		VMManager::SetState(VMState::Running);
		const VMState state = VMManager::GetState();
		char line[128];
		std::snprintf(line, sizeof line, "VMManager reached %s", StateName(state));
		rh_ps2_log(line);
		if (state != VMState::Running) {
			if (VMManager::GetState() != VMState::Shutdown)
				VMManager::Shutdown(false);
			VMManager::Internal::CPUThreadShutdown();
			FailBoot(line);
			rh_ps2_clear_cpu_thread();
			return;
		}
		g_boot.store(1);
		while (!g_stop.load()) {
			const VMState now = VMManager::GetState();
			if (now == VMState::Stopping || now == VMState::Shutdown)
				break;
			if (now == VMState::Running)
				VMManager::Execute();
			else
				VMManager::IdlePollUpdate();
		}
		if (VMManager::GetState() != VMState::Shutdown)
			VMManager::Shutdown(false);
		VMManager::Internal::CPUThreadShutdown();
		rh_ps2_clear_cpu_thread();
	});

	// A true last argument makes CFRunLoopRunInMode return as soon as one source
	// runs. A busy UI then spends the attempt count in a few seconds and reports
	// a timeout while BIOS open is still blocked, including on a Downloads prompt.
	const auto deadline = std::chrono::steady_clock::now() + std::chrono::seconds(120);
	while (g_boot.load() == 0 && std::chrono::steady_clock::now() < deadline) {
#if defined(__APPLE__)
		if (pthread_main_np())
			CFRunLoopRunInMode(kCFRunLoopDefaultMode, 0.05, false);
		else
#endif
			std::this_thread::sleep_for(std::chrono::milliseconds(50));
	}
	if (g_boot.load() == -1) {
		if (g_thread.joinable())
			g_thread.join();
		return 0;
	}
	if (g_boot.load() == 1)
		return 1;
	rh_emu_set_error("ARMSX2 did not finish starting in time.");
	rh_ps2_log(rh_emu_last_error());
	return 0;
}

extern "C" void rh_ps2_pause(void)
{
	if (VMManager::HasValidVM())
		VMManager::SetState(VMState::Paused);
}

extern "C" void rh_ps2_resume(void)
{
	if (VMManager::HasValidVM())
		VMManager::SetState(VMState::Running);
}

extern "C" void rh_ps2_stop(void)
{
	g_stop.store(true);
	const VMState state = VMManager::GetState();
	if (state != VMState::Shutdown && state != VMState::Stopping)
		VMManager::SetState(VMState::Stopping);
	if (g_thread.joinable())
		g_thread.join();
	g_boot.store(0);
}

extern "C" void rh_ps2_resize(void)
{
	if (!VMManager::HasValidVM() || !MTGS::IsOpen())
		return;
	Host::RunOnCPUThread([] {
		if (MTGS::IsOpen())
			MTGS::UpdateDisplayWindow();
	});
}

#if defined(__APPLE__)
static std::atomic<int> g_view_acquire_depth{0};
static std::atomic<int> g_view_pixel_gen{0};

extern "C" void rh_ps2_acquire_push(void)
{
	g_view_acquire_depth.fetch_add(1, std::memory_order_acq_rel);
}

extern "C" void rh_ps2_acquire_pop(void)
{
	g_view_acquire_depth.fetch_sub(1, std::memory_order_acq_rel);
}

extern "C" void rh_ps2_note_view_pixels(int width, int height)
{
	if (width < 2 || height < 2)
		return;
	int current_w = 0;
	int current_h = 0;
	rh_emu_current_surface(nullptr, nullptr, &current_w, &current_h);
	if (std::abs(width - current_w) <= 2 && std::abs(height - current_h) <= 2)
		return;
	rh_emu_set_surface_size(width, height);
	char line[96];
	std::snprintf(line, sizeof line, "present pixels %dx%d", width, height);
	rh_ps2_log(line);
	// AcquireRenderWindow reads the size after the view is placed and creates
	// the layer from it. Queuing another resize from that call deadlocks the
	// GS thread on the main queue.
	if (g_view_acquire_depth.load(std::memory_order_acquire) > 0)
		return;
	if (!VMManager::HasValidVM() || !MTGS::IsOpen())
		return;
	const int generation = g_view_pixel_gen.fetch_add(1, std::memory_order_acq_rel) + 1;
	Host::RunOnCPUThread([width, height, generation] {
		if (generation != g_view_pixel_gen.load(std::memory_order_acquire))
			return;
		if (MTGS::IsOpen())
			MTGS::ResizeDisplayWindow(static_cast<u32>(width), static_cast<u32>(height), 1.0f);
	});
}
#endif
