using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace Frame;

// A teardown stage must never prevent later cleanup or replace an earlier failure.
// Keep the original exception and stack for the usual single-failure case.
internal sealed class LifetimeErrors
{
    private List<Exception>? failures;

    // A consumer's trace listener is external code. Its failure must never
    // override a veto, stop dispatcher retries or fault the activation listener.
    internal static void Report(string format, Exception error)
    {
        try { Trace.TraceError(format, error.GetType().Name); }
        catch (Exception) { }
    }

    // A trace sink can block, including on a worker that just timed out.
    // Shutdown and dispatcher retries must still make progress.
    internal static void Warn(string message) =>
        ThreadPool.UnsafeQueueUserWorkItem(static text => WriteWarning(text), message, preferLocal: false);

    private static void WriteWarning(string message)
    {
        try { Trace.TraceWarning(message); }
        catch (Exception) { }
    }

    public void Record(Exception error) => (failures ??= []).Add(error);

    public void Attempt(Action cleanup)
    {
        try { cleanup(); }
        catch (Exception error) { Record(error); }
    }

    public void ThrowIfAny()
    {
        if (failures == null) return;
        if (failures.Count == 1) ExceptionDispatchInfo.Throw(failures[0]);
        throw new AggregateException("Multiple desktop lifetime operations failed.", failures);
    }
}
