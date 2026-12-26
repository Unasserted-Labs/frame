using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Frame;

public static class DesktopHosting
{
    /// <summary>Starts, stops and disposes a fresh host. Call on the process main thread.</summary>
    public static int RunDesktop(this IHost host, FrameApp app, Action<FrameApp> open,
        CancellationToken cancellation = default)
    {
        try
        {
            var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation, lifetime.ApplicationStopping);
            // Do not move the entry point to a thread-pool continuation on Unix.
            host.StartAsync(cancellation).GetAwaiter().GetResult();
            try { return app.Run(open, stop.Token); }
            finally { host.StopAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult(); }
        }
        finally
        {
            if (host is IAsyncDisposable asyncHost) asyncHost.DisposeAsync().AsTask().GetAwaiter().GetResult();
            else host.Dispose();
        }
    }

    /// <summary>
    /// Start services on a worker while initializing the platform loop on the
    /// caller. The open callback always runs on the dispatcher after host startup.
    /// </summary>
    public static int RunDesktopParallel(this IHost host, FrameApp app, Action<FrameApp> open,
        CancellationToken cancellation = default)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellation,
            host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping);
        var ready = Task.Run(() => host.StartAsync(lifetime.Token), lifetime.Token);
        try
        {
            return app.Run(ui =>
            {
                _ = ready.ContinueWith(start => ui.Post(() =>
                {
                    if (!start.IsCompletedSuccessfully || lifetime.IsCancellationRequested) ui.Exit();
                    else open(ui);
                }), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }, lifetime.Token);
        }
        finally
        {
            try
            {
                if (!ready.IsCompleted) lifetime.Cancel();
                try { ready.GetAwaiter().GetResult(); }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
                if (ready.IsCompletedSuccessfully)
                    host.StopAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
            }
            finally
            {
                if (host is IAsyncDisposable asyncHost) asyncHost.DisposeAsync().AsTask().GetAwaiter().GetResult();
                else host.Dispose();
            }
        }
    }

    /// <summary>Call after StartAsync. Reject unexpected extra listeners or a nonlocal address.</summary>
    public static Uri DesktopOrigin(this WebApplication web)
    {
        if (web.Urls.Count != 1 || !Uri.TryCreate(web.Urls.Single(), UriKind.Absolute, out var uri) ||
            uri.Host != "127.0.0.1" || uri.Scheme != "http" || uri.Port == 0 || uri.UserInfo.Length > 0)
            throw new InvalidOperationException("Expected exactly one started 127.0.0.1 HTTP listener.");
        return uri;
    }

    public static void MapFrameScript(this WebApplication web) =>
        web.MapGet("/frame.js", () => Results.Text(FrameScript.Source, "application/javascript"));
}
