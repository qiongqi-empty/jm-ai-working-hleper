namespace Assistant.Core;

public sealed record Observation(nint Window, string Url, string[] Names, int Unreadable)
{
    public bool Same(Observation other) => Window == other.Window && Url == other.Url &&
        Names.SequenceEqual(other.Names) && Unreadable == other.Unreadable;
}

// Only the UI thread calls Observe. Two stable observations arm one batch.
// The survivors of a partial batch must not cause endless automatic retries.
public sealed class ContinuousGate
{
    private Observation? previous, attempted;

    private nint stoppedBeforeScan;

    public void Record(Observation remaining)
    {
        previous = null;
        stoppedBeforeScan = 0;
        attempted = remaining;
    }

    public void StopBeforeScan(nint window)
    {
        previous = null;
        stoppedBeforeScan = window;
    }

    public void Pause() => previous = null;

    public bool Observe(Observation next)
    {
        var last = previous;
        previous = next;
        if (last == null || !next.Same(last)) return false;
        if (stoppedBeforeScan != 0)
        {
            bool sameWindow = next.Window == stoppedBeforeScan;
            stoppedBeforeScan = 0;
            if (sameWindow) attempted = next;
        }
        if (next.Names.Length == 0 && next.Unreadable == 0)
        {
            attempted = null;
            return false;
        }
        if (attempted != null && next.Window == attempted.Window && next.Url == attempted.Url &&
            next.Unreadable <= attempted.Unreadable &&
            next.Names.GroupBy(n => n).All(g => g.Count() <= attempted.Names.Count(n => n == g.Key)))
            return false;
        attempted = next;
        return true;
    }
}
