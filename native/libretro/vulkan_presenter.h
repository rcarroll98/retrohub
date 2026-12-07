#pragma once

#define VK_NO_PROTOTYPES
#if defined(_WIN32)
#ifndef NOMINMAX
#define NOMINMAX
#endif
#define VK_USE_PLATFORM_WIN32_KHR
#else
#define VK_USE_PLATFORM_ANDROID_KHR
#endif
#include <vulkan/vulkan.h>
#include <libretro_vulkan.h>
#include <mutex>
#include <vector>

// The emulator and the presenter share Vulkan's graphics queue. A single
// synchronized frame in flight keeps core image ownership and surface swaps
// deterministic across the desktop window and Android SurfaceView.
class VulkanPresenter {
public:
    VulkanPresenter();
    ~VulkanPresenter();
    VulkanPresenter(const VulkanPresenter&) = delete;
    VulkanPresenter& operator=(const VulkanPresenter&) = delete;

    bool Available() const { return getInstance != nullptr; }
    bool Environment(unsigned command, void* data);
    bool Start(void* window);
    void Stop();
    void Present(void* window, unsigned width, unsigned height, double aspect);
    bool Requested() const { return render.context_type == RETRO_HW_CONTEXT_VULKAN; }

private:
    bool StartDevice();
    bool CreateSurface(void* window);
    bool CreateSwapchain();
    void DropSurface();
    void DropSwapchain();

    void* loader{};
    PFN_vkGetInstanceProcAddr getInstance{};
    const retro_hw_render_context_negotiation_interface_vulkan* negotiation{};
    retro_hw_render_callback render{};
    retro_hw_render_interface_vulkan renderInterface{};
    retro_vulkan_context context{};
    VkInstance instance{};
    VkSurfaceKHR surface{};
    VkSwapchainKHR swapchain{};
    VkExtent2D extent{};
    void* nativeWindow{};
    VkCommandPool pool{};
    VkCommandBuffer command{};
    VkSemaphore acquired{}, rendered{}, signal{};
    std::mutex queueLock;
    retro_vulkan_image frame{};
    uint32_t sourceQueue = VK_QUEUE_FAMILY_IGNORED;
    std::vector<VkImage> images;
    std::vector<VkSemaphore> coreWait;
    std::vector<VkCommandBuffer> coreCommands;
    bool ready{};
    bool coreDevice{};
};
