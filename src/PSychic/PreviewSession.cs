namespace PSychic;

public sealed class PreviewSession : IDisposable
{
    private readonly Func<Plan, string, int, CancellationToken, PanelContent?> read;
    private readonly Lazy<PreviewEngine>? engine;
    private readonly Lock gate = new();
    private CancellationTokenSource? pending;
    private (string Line, int Cursor, string Directory, int Rows)? key;
    private Task work = Task.CompletedTask;
    private volatile PanelContent? result;
    private bool disposed;

    internal PreviewSession(Func<Plan, string, CancellationToken, string?> read) =>
        this.read = (plan, directory, _, token) => read(plan, directory, token) is { } text ? new(text) : null;
    public PreviewSession()
    {
        engine = new();
        read = (plan, directory, rows, token) => Providers.Preview(engine, plan, directory, rows, token);
    }
    public string? Result => result?.Summary;
    public PanelContent? Panel => result;

    public Task Update(string line, int cursor, string directory, int rows = 1)
    {
        lock (gate)
        {
            if (disposed || key == (line, cursor, directory, rows)) return work;
            Cancel();
            key = (line, cursor, directory, rows);
            if (rows < 1 || string.IsNullOrWhiteSpace(line)) return work;
            if (Plan.Parse(line, cursor) is not { } plan) return work;
            // Only the calling thread owns this tab's runspace. Copy the requested
            // metadata here, never a runspace, PSObject, or live value.
            if (plan.Read is { } step && SessionReads.Handles(step.Op))
                plan = plan with { Snapshot = SessionReads.Capture(step) };
            pending = new();
            var token = pending.Token;
            // Serialize reads. A superseded request never starts another concurrent traversal.
            return work = work.ContinueWith(_ => Refresh(plan, directory, rows, token),
                CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    private void Refresh(Plan plan, string directory, int rows, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var text = read(plan, directory, rows, token);
            lock (gate)
            {
                if (!token.IsCancellationRequested) result = text;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Update or Dispose already cleared the display.
        }
    }

    private void Cancel()
    {
        pending?.Cancel();
        pending?.Dispose();
        pending = null;
        key = null;
        result = null;
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            Cancel();
            if (engine != null)
                _ = work.ContinueWith(_ =>
                {
                    if (engine.IsValueCreated) engine.Value.Dispose();
                }, TaskScheduler.Default);
        }
    }
}
