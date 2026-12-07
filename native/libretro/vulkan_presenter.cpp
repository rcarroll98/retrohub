#include "vulkan_presenter.h"

#include <algorithm>
#include <array>
#include <cstdint>
#if defined(__ANDROID__)
#include <android/native_window.h>
#include <dlfcn.h>
#endif

#define INSTANCE(name) reinterpret_cast<PFN_vk##name>(getInstance(instance, "vk" #name))
#define DEVICE(name) reinterpret_cast<PFN_vk##name>(renderInterface.get_device_proc_addr(context.device, "vk" #name))

VulkanPresenter::VulkanPresenter()
{
#ifdef _WIN32
    auto library = LoadLibraryExW(L"vulkan-1.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    loader = library;
    if (library) getInstance = reinterpret_cast<PFN_vkGetInstanceProcAddr>(GetProcAddress(library, "vkGetInstanceProcAddr"));
#else
    loader = dlopen("libvulkan.so", RTLD_NOW | RTLD_LOCAL);
    if (loader) getInstance = reinterpret_cast<PFN_vkGetInstanceProcAddr>(dlsym(loader, "vkGetInstanceProcAddr"));
#endif
}

VulkanPresenter::~VulkanPresenter()
{
    Stop();
    if (!loader) return;
#ifdef _WIN32
    FreeLibrary(static_cast<HMODULE>(loader));
#else
    dlclose(loader);
#endif
}

bool VulkanPresenter::Environment(unsigned commandId, void* data)
{
    if (!Available() || !data) return false;
    switch (commandId) {
    case RETRO_ENVIRONMENT_GET_PREFERRED_HW_RENDER:
        *static_cast<unsigned*>(data) = RETRO_HW_CONTEXT_VULKAN;
        return true;
    case RETRO_ENVIRONMENT_GET_HW_RENDER_CONTEXT_NEGOTIATION_INTERFACE_SUPPORT: {
        auto* version = static_cast<retro_hw_render_context_negotiation_interface*>(data);
        if (version->interface_type != RETRO_HW_RENDER_CONTEXT_NEGOTIATION_INTERFACE_VULKAN) return false;
        version->interface_version = 1;
        return true;
    }
    case RETRO_ENVIRONMENT_SET_HW_RENDER_CONTEXT_NEGOTIATION_INTERFACE: {
        auto* offered = static_cast<const retro_hw_render_context_negotiation_interface_vulkan*>(data);
        if (offered->interface_type != RETRO_HW_RENDER_CONTEXT_NEGOTIATION_INTERFACE_VULKAN) return false;
        negotiation = offered;
        return true;
    }
    case RETRO_ENVIRONMENT_SET_HW_RENDER: {
        auto* offered = static_cast<retro_hw_render_callback*>(data);
        if (offered->context_type != RETRO_HW_CONTEXT_VULKAN) return false;
        render = *offered;
        return true;
    }
    case RETRO_ENVIRONMENT_GET_HW_RENDER_INTERFACE:
        if (!context.device) return false;
        *static_cast<const retro_hw_render_interface**>(data) = reinterpret_cast<const retro_hw_render_interface*>(&renderInterface);
        return true;
    default:
        return false;
    }
}

bool VulkanPresenter::CreateSurface(void* window)
{
    if (!window) return false;
#ifdef _WIN32
    VkWin32SurfaceCreateInfoKHR info{VK_STRUCTURE_TYPE_WIN32_SURFACE_CREATE_INFO_KHR};
    info.hwnd = static_cast<HWND>(window);
    info.hinstance = reinterpret_cast<HINSTANCE>(GetWindowLongPtrW(info.hwnd, GWLP_HINSTANCE));
    auto create = INSTANCE(CreateWin32SurfaceKHR);
#else
    VkAndroidSurfaceCreateInfoKHR info{VK_STRUCTURE_TYPE_ANDROID_SURFACE_CREATE_INFO_KHR};
    info.window = static_cast<ANativeWindow*>(window);
    auto create = INSTANCE(CreateAndroidSurfaceKHR);
#endif
    if (!create || create(instance, &info, nullptr, &surface) != VK_SUCCESS) return false;
    nativeWindow = window;
#if defined(__ANDROID__)
    ANativeWindow_acquire(info.window);
#endif
    return true;
}

bool VulkanPresenter::StartDevice()
{
    const char* extension = VK_KHR_SWAPCHAIN_EXTENSION_NAME;
    if (negotiation && negotiation->create_device) {
        VkPhysicalDeviceFeatures features{};
        coreDevice = negotiation->create_device(&context, instance, VK_NULL_HANDLE, surface, getInstance,
                                                 &extension, 1, nullptr, 0, &features);
        if (coreDevice) return context.device && context.queue;
    }

    uint32_t count = 0;
    if (INSTANCE(EnumeratePhysicalDevices)(instance, &count, nullptr) != VK_SUCCESS || count == 0) return false;
    std::vector<VkPhysicalDevice> devices(count);
    if (INSTANCE(EnumeratePhysicalDevices)(instance, &count, devices.data()) != VK_SUCCESS) return false;
    for (auto gpu : devices) {
        uint32_t queueCount = 0;
        INSTANCE(GetPhysicalDeviceQueueFamilyProperties)(gpu, &queueCount, nullptr);
        std::vector<VkQueueFamilyProperties> queues(queueCount);
        INSTANCE(GetPhysicalDeviceQueueFamilyProperties)(gpu, &queueCount, queues.data());
        for (uint32_t family = 0; family < queueCount; ++family) {
            VkBool32 canPresent = VK_FALSE;
            constexpr auto flags = VK_QUEUE_GRAPHICS_BIT | VK_QUEUE_COMPUTE_BIT;
            if ((queues[family].queueFlags & flags) != flags ||
                INSTANCE(GetPhysicalDeviceSurfaceSupportKHR)(gpu, family, surface, &canPresent) != VK_SUCCESS || !canPresent)
                continue;
            const float priority = 1;
            VkDeviceQueueCreateInfo queueInfo{VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO};
            queueInfo.queueFamilyIndex = family;
            queueInfo.queueCount = 1;
            queueInfo.pQueuePriorities = &priority;
            VkDeviceCreateInfo deviceInfo{VK_STRUCTURE_TYPE_DEVICE_CREATE_INFO};
            deviceInfo.queueCreateInfoCount = 1;
            deviceInfo.pQueueCreateInfos = &queueInfo;
            deviceInfo.enabledExtensionCount = 1;
            deviceInfo.ppEnabledExtensionNames = &extension;
            if (INSTANCE(CreateDevice)(gpu, &deviceInfo, nullptr, &context.device) != VK_SUCCESS) continue;
            auto findProc = INSTANCE(GetDeviceProcAddr);
            reinterpret_cast<PFN_vkGetDeviceQueue>(findProc(context.device, "vkGetDeviceQueue"))(context.device, family, 0, &context.queue);
            context.gpu = gpu;
            context.queue_family_index = family;
            context.presentation_queue = context.queue;
            context.presentation_queue_family_index = family;
            return true;
        }
    }
    return false;
}

bool VulkanPresenter::CreateSwapchain()
{
    uint32_t count = 0;
    VkSurfaceCapabilitiesKHR caps{};
    if (INSTANCE(GetPhysicalDeviceSurfaceCapabilitiesKHR)(context.gpu, surface, &caps) != VK_SUCCESS ||
        (caps.supportedUsageFlags & VK_IMAGE_USAGE_TRANSFER_DST_BIT) == 0 ||
        INSTANCE(GetPhysicalDeviceSurfaceFormatsKHR)(context.gpu, surface, &count, nullptr) != VK_SUCCESS || count == 0)
        return false;
    std::vector<VkSurfaceFormatKHR> formats(count);
    if (INSTANCE(GetPhysicalDeviceSurfaceFormatsKHR)(context.gpu, surface, &count, formats.data()) != VK_SUCCESS)
        return false;
    auto format = formats.front();
    if (format.format == VK_FORMAT_UNDEFINED) format.format = VK_FORMAT_B8G8R8A8_UNORM;
    for (auto candidate : formats)
        if (candidate.format == VK_FORMAT_B8G8R8A8_UNORM || candidate.format == VK_FORMAT_R8G8B8A8_UNORM) {
            format = candidate;
            break;
        }
    extent = caps.currentExtent;
    if (extent.width == UINT32_MAX) {
#ifdef _WIN32
        RECT rect{};
        if (!GetClientRect(static_cast<HWND>(nativeWindow), &rect)) return false;
        auto width = static_cast<uint32_t>(rect.right);
        auto height = static_cast<uint32_t>(rect.bottom);
#else
        auto width = static_cast<uint32_t>(ANativeWindow_getWidth(static_cast<ANativeWindow*>(nativeWindow)));
        auto height = static_cast<uint32_t>(ANativeWindow_getHeight(static_cast<ANativeWindow*>(nativeWindow)));
#endif
        extent.width = std::clamp(width, caps.minImageExtent.width, caps.maxImageExtent.width);
        extent.height = std::clamp(height, caps.minImageExtent.height, caps.maxImageExtent.height);
    }
    if (extent.width == 0 || extent.height == 0) return false;

    uint32_t families[] = {context.queue_family_index, context.presentation_queue_family_index};
    VkSwapchainCreateInfoKHR info{VK_STRUCTURE_TYPE_SWAPCHAIN_CREATE_INFO_KHR};
    info.surface = surface;
    info.minImageCount = caps.maxImageCount ? std::min(caps.minImageCount + 1, caps.maxImageCount) : caps.minImageCount + 1;
    info.imageFormat = format.format;
    info.imageColorSpace = format.colorSpace;
    info.imageExtent = extent;
    info.imageArrayLayers = 1;
    info.imageUsage = VK_IMAGE_USAGE_TRANSFER_DST_BIT;
    if (families[0] != families[1]) {
        info.imageSharingMode = VK_SHARING_MODE_CONCURRENT;
        info.queueFamilyIndexCount = 2;
        info.pQueueFamilyIndices = families;
    }
    info.preTransform = caps.currentTransform;
#if defined(__ANDROID__)
    // The core's blit is already in app-window coordinates. Let Android's
    // compositor handle display rotation instead of claiming a pre-rotated image.
    if (caps.supportedTransforms & VK_SURFACE_TRANSFORM_IDENTITY_BIT_KHR)
        info.preTransform = VK_SURFACE_TRANSFORM_IDENTITY_BIT_KHR;
#endif
    const auto alpha = caps.supportedCompositeAlpha;
    if (!alpha) return false;
    info.compositeAlpha = static_cast<VkCompositeAlphaFlagBitsKHR>(alpha & (~alpha + 1u));
    info.presentMode = VK_PRESENT_MODE_FIFO_KHR;
    info.clipped = VK_TRUE;
    if (DEVICE(CreateSwapchainKHR)(context.device, &info, nullptr, &swapchain) != VK_SUCCESS) return false;
    count = 0;
    DEVICE(GetSwapchainImagesKHR)(context.device, swapchain, &count, nullptr);
    images.resize(count);
    return count && DEVICE(GetSwapchainImagesKHR)(context.device, swapchain, &count, images.data()) == VK_SUCCESS;
}

bool VulkanPresenter::Start(void* window)
{
    if (!Available() || !Requested()) return false;
#ifdef _WIN32
    const char* surfaceExtension = VK_KHR_WIN32_SURFACE_EXTENSION_NAME;
#else
    const char* surfaceExtension = VK_KHR_ANDROID_SURFACE_EXTENSION_NAME;
#endif
    const char* extensions[] = {VK_KHR_SURFACE_EXTENSION_NAME, surfaceExtension};
    VkApplicationInfo fallback{VK_STRUCTURE_TYPE_APPLICATION_INFO};
    fallback.pApplicationName = "RetroHub";
    fallback.apiVersion = VK_API_VERSION_1_1;
    VkInstanceCreateInfo instanceInfo{VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO};
    instanceInfo.pApplicationInfo = negotiation && negotiation->get_application_info ? negotiation->get_application_info() : &fallback;
    if (!instanceInfo.pApplicationInfo) instanceInfo.pApplicationInfo = &fallback;
    instanceInfo.enabledExtensionCount = 2;
    instanceInfo.ppEnabledExtensionNames = extensions;
    if (INSTANCE(CreateInstance)(&instanceInfo, nullptr, &instance) != VK_SUCCESS ||
        !CreateSurface(window) || !StartDevice())
        return false;

    renderInterface.interface_type = RETRO_HW_RENDER_INTERFACE_VULKAN;
    renderInterface.interface_version = RETRO_HW_RENDER_INTERFACE_VULKAN_VERSION;
    renderInterface.handle = this;
    renderInterface.instance = instance;
    renderInterface.gpu = context.gpu;
    renderInterface.device = context.device;
    renderInterface.get_device_proc_addr = INSTANCE(GetDeviceProcAddr);
    renderInterface.get_instance_proc_addr = getInstance;
    renderInterface.queue = context.queue;
    renderInterface.queue_index = context.queue_family_index;
    if (!context.presentation_queue) {
        context.presentation_queue = context.queue;
        context.presentation_queue_family_index = context.queue_family_index;
    }
    renderInterface.set_image = [](void* handle, const retro_vulkan_image* image, uint32_t waits, const VkSemaphore* semaphores, uint32_t family) {
        auto& presenter = *static_cast<VulkanPresenter*>(handle);
        presenter.frame = image ? *image : retro_vulkan_image{};
        presenter.sourceQueue = family;
        presenter.coreWait.clear();
        if (waits) presenter.coreWait.assign(semaphores, semaphores + waits);
    };
    renderInterface.get_sync_index = [](void*) -> uint32_t { return 0; };
    renderInterface.get_sync_index_mask = [](void*) -> uint32_t { return 1; };
    renderInterface.set_command_buffers = [](void* handle, uint32_t count, const VkCommandBuffer* commands) {
        auto& pending = static_cast<VulkanPresenter*>(handle)->coreCommands;
        pending.clear();
        if (count) pending.assign(commands, commands + count);
    };
    renderInterface.wait_sync_index = [](void*) {};
    renderInterface.lock_queue = [](void* handle) { static_cast<VulkanPresenter*>(handle)->queueLock.lock(); };
    renderInterface.unlock_queue = [](void* handle) { static_cast<VulkanPresenter*>(handle)->queueLock.unlock(); };
    renderInterface.set_signal_semaphore = [](void* handle, VkSemaphore semaphore) { static_cast<VulkanPresenter*>(handle)->signal = semaphore; };

    VkCommandPoolCreateInfo poolInfo{VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO};
    poolInfo.queueFamilyIndex = context.queue_family_index;
    poolInfo.flags = VK_COMMAND_POOL_CREATE_RESET_COMMAND_BUFFER_BIT;
    if (DEVICE(CreateCommandPool)(context.device, &poolInfo, nullptr, &pool) != VK_SUCCESS) return false;
    VkCommandBufferAllocateInfo allocate{VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO};
    allocate.commandPool = pool;
    allocate.commandBufferCount = 1;
    if (DEVICE(AllocateCommandBuffers)(context.device, &allocate, &command) != VK_SUCCESS) return false;
    VkSemaphoreCreateInfo semaphoreInfo{VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO};
    if (DEVICE(CreateSemaphore)(context.device, &semaphoreInfo, nullptr, &acquired) != VK_SUCCESS ||
        DEVICE(CreateSemaphore)(context.device, &semaphoreInfo, nullptr, &rendered) != VK_SUCCESS ||
        !CreateSwapchain())
        return false;

    ready = true;
    if (render.context_reset) render.context_reset();
    return true;
}

void VulkanPresenter::DropSwapchain()
{
    if (swapchain) DEVICE(DestroySwapchainKHR)(context.device, swapchain, nullptr);
    swapchain = {};
    images.clear();
}

void VulkanPresenter::DropSurface()
{
    DropSwapchain();
    if (surface) INSTANCE(DestroySurfaceKHR)(instance, surface, nullptr);
#if defined(__ANDROID__)
    if (nativeWindow) ANativeWindow_release(static_cast<ANativeWindow*>(nativeWindow));
#endif
    surface = {};
    nativeWindow = nullptr;
}

void VulkanPresenter::Stop()
{
    if (context.device && renderInterface.get_device_proc_addr) {
        DEVICE(DeviceWaitIdle)(context.device);
        if (ready && render.context_destroy) render.context_destroy();
        DEVICE(DeviceWaitIdle)(context.device);
        if (rendered) DEVICE(DestroySemaphore)(context.device, rendered, nullptr);
        if (acquired) DEVICE(DestroySemaphore)(context.device, acquired, nullptr);
        if (pool) DEVICE(DestroyCommandPool)(context.device, pool, nullptr);
        DropSurface();
        if (coreDevice && negotiation->destroy_device) negotiation->destroy_device();
        DEVICE(DestroyDevice)(context.device, nullptr);
    } else if (instance) {
        DropSurface();
    }
    if (instance) INSTANCE(DestroyInstance)(instance, nullptr);
    context = {};
    instance = {};
    sourceQueue = VK_QUEUE_FAMILY_IGNORED;
    ready = false;
}

void VulkanPresenter::Present(void* window, unsigned width, unsigned height, double aspect)
{
    if (!ready || !window || !frame.create_info.image || width == 0 || height == 0) return;
    std::lock_guard guard(queueLock);
    if (sourceQueue != VK_QUEUE_FAMILY_IGNORED && sourceQueue != context.queue_family_index) return;
    if (window != nativeWindow) {
        DropSurface();
        if (!CreateSurface(window)) return;
    }
    if (!swapchain && !CreateSwapchain()) return;
    uint32_t index = 0;
    // Android can temporarily stop returning swapchain images while a system
    // overlay is open. Keep the emulation thread able to process Stop.
    auto result = DEVICE(AcquireNextImageKHR)(context.device, swapchain, 50'000'000, acquired, VK_NULL_HANDLE, &index);
    if (result == VK_ERROR_OUT_OF_DATE_KHR) { DropSwapchain(); return; }
    if (result == VK_ERROR_SURFACE_LOST_KHR) { DropSurface(); return; }
    if (result != VK_SUCCESS && result != VK_SUBOPTIMAL_KHR) return;

    DEVICE(ResetCommandBuffer)(command, 0);
    VkCommandBufferBeginInfo begin{VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO};
    begin.flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT;
    if (DEVICE(BeginCommandBuffer)(command, &begin) != VK_SUCCESS) return;
    auto barrier = [this](VkImage image, VkImageLayout from, VkImageLayout to, VkAccessFlags src, VkAccessFlags dst,
                          VkPipelineStageFlags before, VkPipelineStageFlags after) {
        VkImageMemoryBarrier transition{VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER};
        transition.srcAccessMask = src;
        transition.dstAccessMask = dst;
        transition.oldLayout = from;
        transition.newLayout = to;
        transition.srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
        transition.dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
        transition.image = image;
        transition.subresourceRange = {VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1};
        DEVICE(CmdPipelineBarrier)(command, before, after, 0, 0, nullptr, 0, nullptr, 1, &transition);
    };
    auto source = frame.create_info.image;
    auto target = images[index];
    barrier(source, frame.image_layout, VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, VK_ACCESS_MEMORY_WRITE_BIT,
            VK_ACCESS_TRANSFER_READ_BIT, VK_PIPELINE_STAGE_ALL_COMMANDS_BIT, VK_PIPELINE_STAGE_TRANSFER_BIT);
    barrier(target, VK_IMAGE_LAYOUT_UNDEFINED, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, 0,
            VK_ACCESS_TRANSFER_WRITE_BIT, VK_PIPELINE_STAGE_TOP_OF_PIPE_BIT, VK_PIPELINE_STAGE_TRANSFER_BIT);
    VkClearColorValue black{{0.0f, 0.0f, 0.0f, 1.0f}};
    VkImageSubresourceRange range{VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1};
    DEVICE(CmdClearColorImage)(command, target, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, &black, 1, &range);
    barrier(target, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, VK_ACCESS_TRANSFER_WRITE_BIT,
            VK_ACCESS_TRANSFER_WRITE_BIT, VK_PIPELINE_STAGE_TRANSFER_BIT, VK_PIPELINE_STAGE_TRANSFER_BIT);
    int targetWidth = std::min<double>(extent.width, extent.height * aspect);
    int targetHeight = std::min<double>(extent.height, extent.width / aspect);
    int x = (static_cast<int>(extent.width) - targetWidth) / 2;
    int y = (static_cast<int>(extent.height) - targetHeight) / 2;
    VkImageBlit blit{};
    blit.srcSubresource = blit.dstSubresource = {VK_IMAGE_ASPECT_COLOR_BIT, 0, 0, 1};
    blit.srcOffsets[1] = {static_cast<int32_t>(width), static_cast<int32_t>(height), 1};
    blit.dstOffsets[0] = {x, y, 0};
    blit.dstOffsets[1] = {x + targetWidth, y + targetHeight, 1};
    DEVICE(CmdBlitImage)(command, source, VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, target,
                         VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, 1, &blit, VK_FILTER_LINEAR);
    barrier(source, VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, frame.image_layout, VK_ACCESS_TRANSFER_READ_BIT,
            VK_ACCESS_MEMORY_READ_BIT, VK_PIPELINE_STAGE_TRANSFER_BIT, VK_PIPELINE_STAGE_ALL_COMMANDS_BIT);
    barrier(target, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, VK_IMAGE_LAYOUT_PRESENT_SRC_KHR, VK_ACCESS_TRANSFER_WRITE_BIT,
            0, VK_PIPELINE_STAGE_TRANSFER_BIT, VK_PIPELINE_STAGE_BOTTOM_OF_PIPE_BIT);
    if (DEVICE(EndCommandBuffer)(command) != VK_SUCCESS) return;

    coreWait.push_back(acquired);
    coreCommands.push_back(command);
    std::vector<VkPipelineStageFlags> stages(coreWait.size(), VK_PIPELINE_STAGE_ALL_COMMANDS_BIT);
    VkSemaphore signals[] = {rendered, signal};
    VkSubmitInfo submit{VK_STRUCTURE_TYPE_SUBMIT_INFO};
    submit.waitSemaphoreCount = static_cast<uint32_t>(coreWait.size());
    submit.pWaitSemaphores = coreWait.data();
    submit.pWaitDstStageMask = stages.data();
    submit.commandBufferCount = static_cast<uint32_t>(coreCommands.size());
    submit.pCommandBuffers = coreCommands.data();
    submit.signalSemaphoreCount = signal ? 2 : 1;
    submit.pSignalSemaphores = signals;
    result = DEVICE(QueueSubmit)(context.queue, 1, &submit, nullptr);
    coreWait.clear();
    coreCommands.clear();
    signal = {};
    if (result != VK_SUCCESS) return;
    VkPresentInfoKHR present{VK_STRUCTURE_TYPE_PRESENT_INFO_KHR};
    present.waitSemaphoreCount = 1;
    present.pWaitSemaphores = &rendered;
    present.swapchainCount = 1;
    present.pSwapchains = &swapchain;
    present.pImageIndices = &index;
    result = DEVICE(QueuePresentKHR)(context.presentation_queue, &present);
    DEVICE(QueueWaitIdle)(context.presentation_queue);
    if (context.queue != context.presentation_queue) DEVICE(QueueWaitIdle)(context.queue);
    if (result == VK_SUCCESS) return;
#if defined(__ANDROID__)
    if (result == VK_SUBOPTIMAL_KHR) {
        VkSurfaceCapabilitiesKHR caps{};
        if (INSTANCE(GetPhysicalDeviceSurfaceCapabilitiesKHR)(context.gpu, surface, &caps) == VK_SUCCESS &&
            caps.currentExtent.width == extent.width && caps.currentExtent.height == extent.height)
            return;
    }
#endif
    DropSwapchain();
}
