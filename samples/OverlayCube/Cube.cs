using System.Runtime.InteropServices;
using Brutal;
using Brutal.GlfwApi;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;

sealed unsafe class Cube : IDisposable
{
    readonly Stack<Action> cleanup = new(), views = new();
    readonly PhysicalDevice gpu;
    readonly Device device;
    readonly Brutal.VulkanApi.Queue queue;
    readonly VkSurfaceKHR surface;
    readonly VkCommandBuffer cmd;
    readonly VkFence fence;
    readonly VkSemaphore ready;
    VkSemaphore[] done = [];
    VkSwapchainKHR chain;
    VkExtent2D extent;
    VkFramebuffer[] frames = [];
    VkPipelineLayout layout;
    VkPipeline pipeline;
    VkRenderPass pass;
    public string Adapter { get; }
    public VkPresentModeKHR Mode { get; private set; }

    static void Check(VkResult result)
    {
        if ((int)result != 0) throw new InvalidOperationException(result.ToString());
    }

    public Cube(GlfwWindow window)
    {
        try
        {
            HashSet<string> extensions = [];
            var names = Glfw.GetRequiredInstanceExtensions(out var count);
            for (int i = 0; i < count; ++i)
                extensions.Add(Marshal.PtrToStringUTF8((nint)names[i])!);
            var instance = Vulkan.CreateInstance(new Instance.CreateInfo
            {
                AppInfo = new VkApplicationInfo { ApiVersion = VK.API_VERSION_1_0 },
                EnabledExtensions = extensions, EnabledLayers = []
            });
            cleanup.Push(instance.Dispose);
            if (Glfw.CreateWindowSurface(instance.VkHandle, window, out var raw) != 0)
                throw new InvalidOperationException("Cannot create Vulkan surface");
            surface = new((nint)raw);
            cleanup.Push(() => instance.DestroySurfaceKHR(surface, null));
            var family = -1;
            foreach (var candidate in instance.PhysicalDevices)
            {
                if (!candidate.ExtensionNames.Contains("VK_KHR_swapchain")) continue;
                var families = new VkQueueFamilyProperties[candidate.GetQueueFamilyProperties_Count()];
                candidate.GetQueueFamilyProperties_Write(families);
                for (int i = 0; i < families.Length; i++)
                    if ((families[i].QueueFlags & VkQueueFlags.GraphicsBit) != 0 &&
                        candidate.GetSurfaceSupportKHR(i, surface)) { family = i; break; }
                if (family >= 0) { gpu = candidate; break; }
            }
            if (gpu == null) throw new NotSupportedException("A combined graphics/present queue is required.");
            var props = gpu.GetProperties();
            Adapter = Marshal.PtrToStringUTF8((nint)props.DeviceName)!;
            float priority = 1;
            VkDeviceQueueCreateInfo[] queues = [new() { QueueFamilyIndex = family, QueueCount = 1, QueuePriorities = &priority }];
            device = gpu.CreateDevice(new Device.CreateInfo { Extensions = ["VK_KHR_swapchain"], QueueCreateInfos = queues });
            cleanup.Push(device.Dispose);
            queue = device.GetQueue(family, 0);
            var pool = device.CreateCommandPool(new VkCommandPoolCreateInfo
            {
                QueueFamilyIndex = family, Flags = VkCommandPoolCreateFlags.ResetCommandBufferBit
            }, null);
            cleanup.Push(() => device.DestroyCommandPool(pool, null));
            cmd = device.AllocateCommandBuffer(new VkCommandBufferAllocateInfo { CommandPool = pool, Level = VkCommandBufferLevel.Primary });
            ready = device.CreateSemaphore(new VkSemaphoreCreateInfo(), null);
            cleanup.Push(() => device.DestroySemaphore(ready, null));
            fence = device.CreateFence(new VkFenceCreateInfo { Flags = VkFenceCreateFlags.SignaledBit }, null);
            cleanup.Push(() => device.DestroyFence(fence, null));
            Rebuild(window);
        }
        catch { Dispose(); throw; }
    }

    void ReleaseViews()
    {
        if (device != null) Check(device.PInvoke.vkDeviceWaitIdle.Invoke(device));
        while (views.TryPop(out var release)) release();
    }

    public void Dispose()
    {
        if (cleanup.Count == 0) return;
        ReleaseViews();
        while (cleanup.TryPop(out var release)) release();
    }

    void Rebuild(GlfwWindow window)
    {
        ReleaseViews();
        var caps = gpu.GetSurfaceCapabilitiesKHR(surface);
        extent = caps.CurrentExtent;
        if (extent.Width == -1) extent = new() { Width = window.FramebufferSize.X, Height = window.FramebufferSize.Y };
        var formats = new VkSurfaceFormatKHR[gpu.GetSurfaceFormatsKHR_Count(surface)];
        Check(gpu.GetSurfaceFormatsKHR_Write(surface, formats));
        var fmt = formats.FirstOrDefault(f => f.Format == VkFormat.B8G8R8A8UNorm, formats[0]);
        var modes = new VkPresentModeKHR[gpu.GetSurfacePresentModesKHR_Count(surface)];
        Check(gpu.GetSurfacePresentModesKHR_Write(surface, modes));
        Mode = modes.Contains(VkPresentModeKHR.ImmediateKHR) ? VkPresentModeKHR.ImmediateKHR : VkPresentModeKHR.FifoKHR;
        chain = device.CreateSwapchainKHR(new VkSwapchainCreateInfoKHR
        {
            Surface = surface, ImageFormat = fmt.Format, ImageColorSpace = fmt.ColorSpace,
            ImageExtent = extent, ImageArrayLayers = 1, ImageUsage = VkImageUsageFlags.ColorAttachmentBit,
            MinImageCount = Math.Clamp(caps.MinImageCount + 1, caps.MinImageCount, caps.MaxImageCount == 0 ? int.MaxValue : caps.MaxImageCount),
            PreTransform = caps.CurrentTransform, CompositeAlpha = VkCompositeAlphaFlagsKHR.OpaqueBitKHR,
            PresentMode = Mode, Clipped = true
        }, null);
        views.Push(() => device.DestroySwapchainKHR(chain, null));
        var images = new VkImage[device.GetSwapchainImagesKHR_Count(chain)];
        Check(device.GetSwapchainImagesKHR_Write(chain, images));
        var attachment = new VkAttachmentDescription
        {
            Format = fmt.Format, Samples = VkSampleCountFlags._1Bit, LoadOp = VkAttachmentLoadOp.Clear,
            StoreOp = VkAttachmentStoreOp.Store, FinalLayout = VkImageLayout.PresentSrcKHR
        };
        var color = new VkAttachmentReference { Layout = VkImageLayout.ColorAttachmentOptimal };
        var sub = new VkSubpassDescription { ColorAttachmentCount = 1, ColorAttachments = &color };
        var dep = new VkSubpassDependency
        {
            SrcSubpass = -1, DstSubpass = 0, SrcStageMask = VkPipelineStageFlags.ColorAttachmentOutputBit,
            DstStageMask = VkPipelineStageFlags.ColorAttachmentOutputBit, DstAccessMask = VkAccessFlags.ColorAttachmentWriteBit
        };
        pass = device.CreateRenderPass(new VkRenderPassCreateInfo
        {
            AttachmentCount = 1, Attachments = &attachment, SubpassCount = 1, Subpasses = &sub,
            DependencyCount = 1, Dependencies = &dep
        }, null);
        views.Push(() => device.DestroyRenderPass(pass, null));
        frames = new VkFramebuffer[images.Length];
        done = new VkSemaphore[images.Length];
        for (int i = 0; i < images.Length; ++i)
        {
            var view = device.CreateImageView(new VkImageViewCreateInfo
            {
                Image = images[i], Format = fmt.Format, ViewType = VkImageViewType._2D,
                SubresourceRange = new() { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = 1, LayerCount = 1 }
            }, null);
            var copy = view;
            views.Push(() => device.DestroyImageView(copy, null));
            var fb = frames[i] = device.CreateFramebuffer(new VkFramebufferCreateInfo
            {
                RenderPass = pass, Width = extent.Width, Height = extent.Height, Layers = 1,
                AttachmentCount = 1, Attachments = &view
            }, null);
            views.Push(() => device.DestroyFramebuffer(fb, null));
            var signal = done[i] = device.CreateSemaphore(new VkSemaphoreCreateInfo(), null);
            views.Push(() => device.DestroySemaphore(signal, null));
        }
        BuildPipeline();
    }

    VkShaderModule Shader(string name)
    {
        var bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, name));
        fixed (byte* code = bytes)
        {
            var shader = device.CreateShaderModule(new VkShaderModuleCreateInfo { CodeSize = (ByteSize64)bytes.Length, Code = (int*)code }, null);
            views.Push(() => device.DestroyShaderModule(shader, null));
            return shader;
        }
    }

    void BuildPipeline()
    {
        var push = new VkPushConstantRange { Size = (ByteSize32)16, StageFlags = VkShaderStageFlags.VertexBit };
        layout = device.CreatePipelineLayout(new VkPipelineLayoutCreateInfo { PushConstantRangeCount = 1, PushConstantRanges = &push }, null);
        views.Push(() => device.DestroyPipelineLayout(layout, null));
        var viewport = new VkViewport { Width = extent.Width, Height = extent.Height, MaxDepth = 1 };
        var scissor = new VkRect2D { Extent = extent };
        var vp = new VkPipelineViewportStateCreateInfo { ViewportCount = 1, Viewports = &viewport, ScissorCount = 1, Scissors = &scissor };
        var vertex = new VkPipelineVertexInputStateCreateInfo();
        var assembly = new VkPipelineInputAssemblyStateCreateInfo { Topology = VkPrimitiveTopology.TriangleList };
        var raster = new VkPipelineRasterizationStateCreateInfo { LineWidth = 1, CullMode = VkCullModeFlags.BackBit, FrontFace = VkFrontFace.CounterClockwise };
        var samples = new VkPipelineMultisampleStateCreateInfo { RasterizationSamples = VkSampleCountFlags._1Bit };
        var color = new VkPipelineColorBlendAttachmentState { ColorWriteMask = (VkColorComponentFlags)15 };
        var blend = new VkPipelineColorBlendStateCreateInfo { AttachmentCount = 1, Attachments = &color };
        fixed (byte* main = "main\0"u8)
        {
            VkPipelineShaderStageCreateInfo* stages = stackalloc VkPipelineShaderStageCreateInfo[2];
            stages[0] = new() { Stage = VkShaderStageFlags.VertexBit, Module = Shader("cube.vert.spv"), Name = main };
            stages[1] = new() { Stage = VkShaderStageFlags.FragmentBit, Module = Shader("cube.frag.spv"), Name = main };
            var info = new VkGraphicsPipelineCreateInfo
            {
                Layout = layout, RenderPass = pass, StageCount = 2, Stages = stages, VertexInputState = &vertex,
                InputAssemblyState = &assembly, ViewportState = &vp, RasterizationState = &raster,
                MultisampleState = &samples, ColorBlendState = &blend
            };
            VkPipeline result;
            Check(device.PInvoke.vkCreateGraphicsPipelines.Invoke(device, default, 1, &info, null, &result));
            pipeline = result;
            views.Push(() => device.DestroyPipeline(pipeline, null));
        }
    }

    readonly int[][] logo = System.Text.Json.JsonSerializer.Deserialize<int[][]>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "dist/logo.json")))!;

    void Splash()
    {
        VkClearAttachment ink = new() { AspectMask = VkImageAspectFlags.ColorBit };
        var rgba = (float*)&ink.ClearValue;
        rgba[3] = 1;
        foreach (var run in logo)
        {
            int x = (extent.Width - 512) / 2 + run[0], y = (extent.Height - 112) / 2 + run[1];
            if (x < 0 || y < 0 || x + run[2] > extent.Width || y >= extent.Height) continue;
            float a = run[3] / 255f;
            rgba[0] = .039f + .961f * a;
            rgba[1] = .055f + .945f * a;
            rgba[2] = .086f + .914f * a;
            var rect = new VkClearRect { LayerCount = 1, Rect = new() {
                Offset = new() { X = x, Y = y }, Extent = new() { Width = run[2], Height = 1 } } };
            device.PInvoke.vkCmdClearAttachments.Invoke(cmd, 1, &ink, 1, &rect);
        }
    }

    public bool Draw(GlfwWindow window, float yaw, float pitch, int palette, bool splash = false)
    {
        var size = window.FramebufferSize;
        if (size.X <= 0 || size.Y <= 0) { Glfw.WaitEventsTimeout(.05); return false; }
        if (extent.Width != size.X || extent.Height != size.Y) Rebuild(window);
        var vk = device.PInvoke;
        var wait = fence;
        Check(vk.vkWaitForFences.Invoke(device, 1, &wait, true, -1));
        int index;
        var acquire = vk.vkAcquireNextImageKHR.Invoke(device, chain, -1, ready, default, &index);
        if (acquire == VkResult.ErrorOutOfDateKHR) { Rebuild(window); return false; }
        if (acquire != VkResult.SuboptimalKHR) Check(acquire);
        Check(vk.vkResetCommandBuffer.Invoke(cmd, default));
        var begin = new VkCommandBufferBeginInfo();
        Check(vk.vkBeginCommandBuffer.Invoke(cmd, &begin));
        VkClearValue clear = default;
        float* bg = (float*)&clear;
        bg[0] = .039f; bg[1] = .055f; bg[2] = .086f; bg[3] = 1;
        var render = new VkRenderPassBeginInfo
        {
            RenderPass = pass, Framebuffer = frames[index], RenderArea = new() { Extent = extent },
            ClearValueCount = 1, ClearValues = &clear
        };
        vk.vkCmdBeginRenderPass.Invoke(cmd, &render, VkSubpassContents.Inline);
        vk.vkCmdBindPipeline.Invoke(cmd, VkPipelineBindPoint.Graphics, pipeline);
        float* data = stackalloc float[] { yaw, pitch, (float)extent.Width / extent.Height, palette };
        vk.vkCmdPushConstants.Invoke(cmd, layout, VkShaderStageFlags.VertexBit, 0, 16, data);
        if (splash) Splash();
        else vk.vkCmdDraw.Invoke(cmd, 36, 1, 0, 0);
        vk.vkCmdEndRenderPass.Invoke(cmd);
        Check(vk.vkEndCommandBuffer.Invoke(cmd));
        Check(vk.vkResetFences.Invoke(device, 1, &wait));
        var signal = done[index];
        var command = cmd;
        var available = ready;
        var stage = VkPipelineStageFlags.ColorAttachmentOutputBit;
        var submit = new VkSubmitInfo
        {
            WaitSemaphoreCount = 1, WaitSemaphores = &available, WaitDstStageMask = &stage,
            CommandBufferCount = 1, CommandBuffers = &command, SignalSemaphoreCount = 1, SignalSemaphores = &signal
        };
        Check(vk.vkQueueSubmit.Invoke(queue, 1, &submit, fence));
        var swap = chain;
        var present = new VkPresentInfoKHR { WaitSemaphoreCount = 1, WaitSemaphores = &signal, SwapchainCount = 1, Swapchains = &swap, ImageIndices = &index };
        var status = vk.vkQueuePresentKHR.Invoke(queue, &present);
        if (status is VkResult.ErrorOutOfDateKHR or VkResult.SuboptimalKHR) Rebuild(window);
        else Check(status);
        return true;
    }
}
