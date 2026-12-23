using System.Text.Json;

namespace Frame;

// Only compiled into the isolated CI feed. No native runtime, browser or display.
internal sealed class Probe : IDesktopBackend
{
    public Features Features => Features.Windows | Features.MultipleWindows | Features.DocumentMessages;
    public int Run(Action started, bool background) { started(); return 0; }
    public bool Post(Action action) { action(); return true; }
    public void Stop() { }
    public INativeWindow Create(WindowOptions options) => new Window(options.Source);

    private sealed class Window(Uri uri) : INativeWindow
    {
        public event Func<Uri, bool>? Navigating;
        public event Action<Uri>? Loading;
        public event Action<Uri>? Loaded;
        public event Action<Uri>? Popup { add { } remove { } }
        public event Action<Uri, string>? Message;
        public event Action? Closed;
        public void Show()
        {
            if (Navigating?.Invoke(uri) != true) throw new InvalidOperationException();
            Loading?.Invoke(uri);
            Loaded?.Invoke(uri);
        }
        public void Hide() { }
        public void Minimize() { }
        public void Focus() { }
        public void Resize(int width, int height) { }
        public void Close() => Closed?.Invoke();
        public void Send(string message)
        {
            using var doc = JsonDocument.Parse(message);
            if (doc.RootElement.TryGetProperty("token", out var token))
                Message?.Invoke(uri, JsonSerializer.Serialize(new { v = 1, token, id = 1, command = "mounted" }));
            else if (doc.RootElement.GetProperty("value").GetString() == "ok")
                Console.WriteLine("FRAME_PROBE_MOUNTED");
        }
    }
}
