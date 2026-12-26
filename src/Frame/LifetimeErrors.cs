using System.Runtime.ExceptionServices;

namespace Frame;

// A teardown stage must never prevent later cleanup or replace an earlier failure.
// Keep the original exception and stack for the usual single-failure case.
internal sealed class LifetimeErrors
{
    private List<Exception>? failures;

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
