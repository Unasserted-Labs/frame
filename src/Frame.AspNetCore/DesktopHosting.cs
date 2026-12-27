using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Frame;

/// <summary>Coordinate the lifetime of a FRAME desktop loop and an application-owned .NET host.</summary>
public static class DesktopHosting
{
    /// <summary>Starts, stops and disposes a fresh host. Call on the process main thread.</summary>
    public static int RunDesktop(this IHost host, FrameApp app, Action<FrameApp> open,
        CancellationToken cancellation = default) =>
        RunOwned(host, app, open, cancellation, parallel: false);

    /// <summary>
    /// Own the host for the duration of the desktop loop. Start services on a worker
    /// while initializing the platform loop on the caller. The open callback always
    /// runs on the dispatcher after host startup.
    /// </summary>
    public static int RunDesktopParallel(this IHost host, FrameApp app, Action<FrameApp> open,
        CancellationToken cancellation = default) =>
        RunOwned(host, app, open, cancellation, parallel: true);

    private static int RunOwned(IHost host, FrameApp app, Action<FrameApp> open,
        CancellationToken cancellation, bool parallel)
    {
        ArgumentNullException.ThrowIfNull(host);
        var errors = new LifetimeErrors();
        int result = 0;
        try
        {
            ArgumentNullException.ThrowIfNull(app);
            ArgumentNullException.ThrowIfNull(open);
            var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation, lifetime.ApplicationStopping);

            // Both modes must enter FrameApp.Run on the original process thread.
            var startup = parallel
                ? Task.Run(() => host.StartAsync(stop.Token), stop.Token)
                : host.StartAsync(cancellation);
            try
            {
                if (parallel)
                    result = app.Run(ui => PostWhenStarted(startup, ui, open, stop.Token), stop.Token);
                else
                {
                    startup.GetAwaiter().GetResult();
                    result = app.Run(open, stop.Token);
                }
            }
            catch (Exception error) { errors.Record(error); }

            if (parallel) FinishStartup(startup, stop, errors);
            if (startup.IsCompletedSuccessfully)
                host.StopAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
        }
        catch (Exception error) { errors.Record(error); }
        finally
        {
            if (host is IAsyncDisposable asyncHost)
                errors.Attempt(() => asyncHost.DisposeAsync().AsTask().GetAwaiter().GetResult());
            else errors.Attempt(host.Dispose);
        }
        errors.ThrowIfAny();
        return result;
    }

    private static void PostWhenStarted(Task startup, FrameApp ui, Action<FrameApp> open, CancellationToken stop)
    {
        _ = startup.ContinueWith(start => ui.PostRequired(() =>
        {
            // No working host exists to continue running if a quit handler vetoes.
            if (!start.IsCompletedSuccessfully || stop.IsCancellationRequested) ui.Stop();
            else open(ui);
        }), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private static void FinishStartup(Task startup, CancellationTokenSource stop, LifetimeErrors errors)
    {
        // If the dispatcher failed or exited early, let services unwind before disposal.
        // Observe the startup exception here on the caller, outside the native callback.
        if (!startup.IsCompleted) errors.Attempt(stop.Cancel);
        try { startup.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    /// <summary>Call after StartAsync. Reject unexpected extra listeners or a nonlocal address.</summary>
    public static Uri DesktopOrigin(this WebApplication web)
    {
        if (web.Urls.Count != 1 || !Uri.TryCreate(web.Urls.Single(), UriKind.Absolute, out var uri) ||
            uri.Host != "127.0.0.1" || uri.Scheme != "http" || uri.Port == 0 || uri.UserInfo.Length > 0)
            throw new InvalidOperationException("Expected exactly one started 127.0.0.1 HTTP listener.");
        return uri;
    }

    /// <summary>Serve the FRAME JavaScript bridge at <c>/frame.js</c> on this web application.</summary>
    public static void MapFrameScript(this WebApplication web) =>
        web.MapGet("/frame.js", () => Results.Text(FrameScript.Source, "application/javascript"));
}
