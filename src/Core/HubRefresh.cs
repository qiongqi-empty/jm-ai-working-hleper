namespace Assistant.Core;

// UI refreshes and SSE invalidations share one request. While it runs,
// any number of newer signals require just one more snapshot.
public sealed class HubRefresh
{
    private readonly object gate = new();
    private Task? active;
    private bool pending;

    public Task Request(Func<CancellationToken, Task<HubState>> sync, Action<HubState> apply,
        Action<Exception> report, CancellationToken token, Func<int, CancellationToken, Task>? delay = null)
    {
        lock (gate)
        {
            if (token.IsCancellationRequested) return Task.CompletedTask;
            if (active != null) { pending = true; return active; }
            return active = Pump();
        }

        async Task Pump()
        {
            // Publish active before the first possibly synchronous response.
            await Task.Yield();
            int failures = 0;
            try
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    HubState? state = null;
                    Exception? error = null;
                    try { state = await sync(token); }
                    catch (Exception ex) { error = ex; }
                    token.ThrowIfCancellationRequested();
                    lock (gate)
                    {
                        if (pending) { pending = false; failures = 0; continue; }
                    }
                    if (error is null) apply(state!);
                    else
                    {
                        report(error);
                        if (error is HttpRequestException or IOException or OperationCanceledException && failures < 2)
                        {
                            await (delay ?? Task.Delay)(1000 << failures++, token);
                            lock (gate) pending = false;
                            continue;
                        }
                    }
                    lock (gate)
                    {
                        if (pending) { pending = false; failures = 0; continue; }
                        active = null;
                        return;
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                lock (gate) { active = null; pending = false; }
            }
            catch
            {
                lock (gate) { active = null; pending = false; }
                throw;
            }
        }
    }
}
