using System.Diagnostics;
using System.Text.Json;
using Brutal.GlfwApi;
using Brutal.GlfwApi.Win32;
using Brutal.GlfwApi.X11;
using Brutal.VulkanApi;
using Frame;
using Frame.Overlay;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        bool overlay = !args.Contains("--bare");
        int seconds = Array.IndexOf(args, "--seconds") is >= 0 and var at ? int.Parse(args[at+1]) : 0;
        int fps = 0, palette = 0, paused = 0, mounts = 0, updates = 0;
        _ = Vulkan.GetInstanceProcAddr;
        if (!Glfw.Init()) throw new InvalidOperationException("GLFW startup failed");
        try
        {
            Glfw.WindowHint(GlfwWindowHint.ClientApi, 0);
            using var window = Glfw.CreateWindow(new GlfwWindow.CreateInfo { Title = "FRAME / Overlay Cube", Size = new(960, 600) });
            Glfw.PInvoke.ShowWindow(window);
            using var cube = new Cube(window);
            Console.Error.WriteLine($"{cube.Adapter} / {cube.Mode}");
            window.Title = "BRUTAL game development framework is Copyright (c) 2024 Ahwoo Limited.";
            var intro = Stopwatch.StartNew();
            do
            {
                Glfw.PollEvents();
                if (window.ShouldClose) return;
                cube.Draw(window, 0, 0, 0, splash: true);
                Thread.Sleep(40);
            } while (intro.Elapsed.TotalSeconds < 2);
            window.Title = "FRAME / Overlay Cube";
            var clock = Stopwatch.StartNew();
            var samples = new List<double>(100000);
            double previous = 0, last = 0, measured = 0, fpsTime = 0, warm = -1;
            int frames = 0, startUpdates = 0;
            float yaw = .3f, pitch = -.45f;
            var cursor = window.CursorPos;
            var restoreSize = window.Size;
            var restorePosition = window.Position;
            bool toggle = false, exit = false;
            window.OnKey += (_, key, _, action, _) =>
            {
                if (action != GlfwKeyAction.Press) return;
                if (key == GlfwKey.Escape) exit = true;
                if (key == GlfwKey.F11) toggle = true;
            };

            bool Tick()
            {
                if (window.ShouldClose) return false;
                Glfw.PollEvents();
                if (exit) return false;
                if (toggle)
                {
                    toggle = false;
                    if (window.IsWindowed)
                    {
                        restoreSize = window.Size;
                        restorePosition = window.Position;
                        window.Monitor = Glfw.PrimaryMonitor;
                    }
                    else
                    {
                        window.Monitor = default;
                        window.Size = restoreSize;
                        window.Position = restorePosition;
                    }
                }
                var pos = window.CursorPos;
                double now = clock.Elapsed.TotalSeconds;
                if (window.GetMouseButton((GlfwMouseButton)0) == GlfwButtonAction.Press)
                {
                    yaw += (float)(pos.X - cursor.X) * .01f;
                    pitch += (float)(pos.Y - cursor.Y) * .01f;
                }
                else if (paused == 0) yaw += (float)(now - last) * .78f;
                cursor = pos;
                last = now;
                if (!cube.Draw(window, yaw, pitch, palette)) return true;
                frames++;
                if (now - fpsTime >= .25)
                {
                    fps = (int)Math.Round(frames / (now - fpsTime));
                    fpsTime = now;
                    frames = 0;
                }
                if (overlay && mounts == 0)
                {
                    if (now > 25) throw new TimeoutException("React did not mount.");
                    return true;
                }
                if (warm < 0) { warm = now; Console.Error.WriteLine("Ready"); }
                if (seconds <= 0 || now - warm < 2) return true;
                if (measured == 0) { previous = measured = now; startUpdates = updates; return true; }
                samples.Add((now - previous) * 1000);
                if (now - measured < seconds) { previous = now; return true; }
                int calls = updates - startUpdates;
                if (overlay && calls == 0) throw new InvalidOperationException("React stopped polling");
                samples.Sort();
                double P(double q) => samples[(int)((samples.Count - 1) * q)];
                Console.WriteLine(JsonSerializer.Serialize(new {
                    overlay, cube.Adapter, mode = cube.Mode.ToString(), width = window.FramebufferSize.X,
                    height = window.FramebufferSize.Y, duration = now - measured, frames = samples.Count, calls,
                    fps = samples.Count / (now - measured), p50 = P(.5), p95 = P(.95), p99 = P(.99)
                }));
                return false;
            }

            if (!overlay)
            {
                while (Tick()) { }
                return;
            }

            // GTK/WebKit and GLFW share the process main thread. Post exactly one
            // frame per turn so web messages can be dispatched between frames.
            var owner = OperatingSystem.IsWindows() ? window.GetWin32Window() : (nint)window.GetX11Window();
            var source = new Uri(Path.Combine(AppContext.BaseDirectory, "index.html"));
            var app = FrameOverlay.Create("OverlayCube");
            void Next()
            {
                if (!Tick()) app.Exit();
                else if (!app.Post(Next)) throw new InvalidOperationException("Dispatcher stopped");
            }
            var result = app.Run(ui =>
            {
                ui.Attach("controls", owner, source, 210, 178, 18, 18, panel =>
                {
                    panel.Bind("mounted", () => { mounts++; return "ok"; });
                    panel.Bind("palette", () => (palette = 1 - palette).ToString());
                    panel.Bind("pause", () => (paused = 1 - paused).ToString());
                    panel.Bind("status", () => { updates++; return fps.ToString(); });
                });
                Next();
            });
            if (result != 0) throw new InvalidOperationException("Overlay stopped unexpectedly");
        }
        finally { Glfw.Terminate(); }
    }
}
