using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Hosting;

namespace Frame.Tests;

public class Hosting
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BoundBeforeTheFirstWindowAndReleasedEvenOnFailure(bool fail)
    {
        var web = WebApplication.CreateSlimBuilder().Build();
        web.Urls.Add("http://127.0.0.1:0");
        web.MapFrameScript();
        Assert.Throws<InvalidOperationException>(() => web.DesktopOrigin());
        var thread = Environment.CurrentManagedThreadId;
        var port = 0;
        void Run() => web.RunDesktop(new(new Backend()), ui =>
        {
            Assert.Equal(thread, Environment.CurrentManagedThreadId);
            var origin = web.DesktopOrigin();
            port = origin.Port;
            using var client = new WebClientForTest();
            Assert.Equal(FrameScript.Source, client.Get(new Uri(origin, "frame.js")));
            if (fail) throw new ApplicationException("UI failed");
            ui.Exit();
        });
        if (fail) Assert.Throws<ApplicationException>(Run);
        else Run();
        Assert.True(port > 0);
        using var probe = new TcpListener(IPAddress.Loopback, port);
        probe.Start();
    }

    [Fact]
    public void WorkerHostWithoutAServerCanStopTheLoop()
    {
        var host = Host.CreateApplicationBuilder().Build();
        var backend = new Backend();
        var lifetime = (IHostApplicationLifetime)host.Services.GetService(typeof(IHostApplicationLifetime))!;
        host.RunDesktop(new(backend, true), _ => lifetime.StopApplication());
        Assert.Equal(1, backend.Stops);
    }

    private sealed class WebClientForTest : IDisposable
    {
        private readonly HttpClient client = new(new HttpClientHandler { UseProxy = false });
        public string Get(Uri uri) => client.GetStringAsync(uri).GetAwaiter().GetResult();
        public void Dispose() => client.Dispose();
    }
}
