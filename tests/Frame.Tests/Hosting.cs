using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Frame.Tests;

public class Hosting
{
    // The simple test backend executes Post inline. Exercise the real dispatch
    // contract here so a worker cannot silently run the UI callback.
    private sealed class Dispatcher : IDesktopBackend
    {
        private readonly BlockingCollection<Action> work = [];
        public Features Features => Features.Windows;
        public INativeWindow Create(WindowOptions options) => new Native();
        public bool Post(Action action) { work.Add(action); return true; }
        public void Stop() => work.CompleteAdding();
        public int Run(Action started, bool background)
        {
            started();
            while (!work.IsCompleted)
            {
                if (!work.TryTake(out var action, TimeSpan.FromSeconds(10)))
                    throw new TimeoutException("Dispatcher did not receive a startup result.");
                action();
            }
            return 0;
        }
    }

    [Fact]
    public void UnresponsiveDocumentTimesOutOnItsOwningDispatcher()
    {
        var app = new FrameApp(new Dispatcher());
        WindowFailure? observed = null;
        var code = app.Run(ui =>
        {
            var options = new WindowOptions("Stalled", new("http://127.0.0.1:5001/"))
            {
                StartupTimeout = TimeSpan.FromMilliseconds(25)
            };
            ui.Open("test", options, window => window.Failed += failure =>
            {
                Assert.True(ui.CheckAccess);
                observed = failure;
                window.Close();
                ui.Exit();
            });
        });
        Assert.Equal(0, code);
        Assert.Equal(WindowFailureKind.StartupTimeout, observed?.Kind);
    }

    private sealed class BrokenService : IHostedService
    {
        public Task StartAsync(CancellationToken token) =>
            Task.FromException(new ApplicationException("Service failed"));
        public Task StopAsync(CancellationToken token) => Task.CompletedTask;
    }

    [Fact]
    public void FailedParallelStartupUnwindsWithoutOpening()
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Services.AddHostedService<BrokenService>();
        var host = builder.Build();
        var error = Assert.Throws<ApplicationException>(() =>
            host.RunDesktopParallel(new(new Dispatcher()), _ => Assert.Fail("Opened before startup")));
        Assert.Equal("Service failed", error.Message);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void BoundBeforeTheFirstWindowAndReleasedEvenOnFailure(bool fail, bool parallel)
    {
        var web = WebApplication.CreateSlimBuilder().Build();
        web.Urls.Add("http://127.0.0.1:0");
        web.MapFrameScript();
        Assert.Throws<InvalidOperationException>(() => web.DesktopOrigin());
        var thread = Environment.CurrentManagedThreadId;
        var port = 0;
        void Open(FrameApp ui)
        {
            Assert.Equal(thread, Environment.CurrentManagedThreadId);
            var origin = web.DesktopOrigin();
            port = origin.Port;
            using var client = new WebClientForTest();
            Assert.Equal(FrameScript.Source, client.Get(new Uri(origin, "frame.js")));
            if (fail) throw new ApplicationException("UI failed");
            ui.Exit();
        }
        void Run()
        {
            if (parallel) web.RunDesktopParallel(new(new Dispatcher()), Open);
            else web.RunDesktop(new(new Backend()), Open);
        }
        if (fail) Assert.Throws<ApplicationException>(Run);
        else Run();
        Assert.True(port > 0);
        using var probe = new TcpListener(IPAddress.Loopback, port);
        probe.Start();
    }

    [Fact]
    public void WorkerHostWithoutAServerCanStopTheLoop()
    {
        var host = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder().Build();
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
