using Microsoft.Extensions.Logging;

namespace CloudSSD.App.Gemini;

/// <summary>
/// Background scheduler that runs user-defined Gemini Scheduled Tasks on their configured interval
/// (with Cloud Control tools available) and notifies the desktop UI when a task completes.
/// </summary>
public sealed class GeminiSchedulerService : IDisposable
{
    private readonly AppHost _host;
    private readonly ILogger _log;
    private Timer? _timer;
    private int _running;

    public event Action<GeminiScheduledTask, string>? TaskCompleted;

    public GeminiSchedulerService(AppHost host, ILogger<GeminiSchedulerService> log)
    {
        _host = host;
        _log = log;
    }

    public void Start()
    {
        _timer ??= new Timer(_ => _ = TickAsync(), null, TimeSpan.FromSeconds(45), TimeSpan.FromMinutes(1));
    }

    public async Task TickAsync(CancellationToken ct = default)
    {
        if (!_host.Gemini.IsConfigured) return;
        if (Interlocked.Exchange(ref _running, 1) == 1) return;
        try
        {
            var now = DateTimeOffset.UtcNow;
            var due = _host.GeminiStore.ListTasks().Where(t => t.Enabled && t.NextRunAt <= now).ToList();
            foreach (var task in due)
            {
                await RunTaskNowAsync(task, ct);
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Gemini scheduler tick failed");
        }
        finally
        {
            Interlocked.Exchange(ref _running, 0);
        }
    }

    public async Task<string> RunTaskNowAsync(GeminiScheduledTask task, CancellationToken ct = default)
    {
        var thread = new GeminiChatThread { Id = "task_" + task.Id, Title = $"[Task] {task.Title}" };
        try
        {
            var reply = await _host.GeminiChat.SendChatTurnAsync(thread, task.Prompt, Array.Empty<ChatAttachment>(), GeminiChatMode.Normal, null, ct);
            task.LastRunAt = DateTimeOffset.UtcNow;
            task.NextRunAt = task.LastRunAt.Value.AddMinutes(Math.Max(1, task.IntervalMinutes));
            task.LastResult = reply.Text;
            _host.GeminiStore.SaveTask(task);
            TaskCompleted?.Invoke(task, reply.Text);
            return reply.Text;
        }
        catch (Exception ex)
        {
            task.LastRunAt = DateTimeOffset.UtcNow;
            task.NextRunAt = task.LastRunAt.Value.AddMinutes(Math.Max(5, task.IntervalMinutes));
            task.LastResult = "Error: " + ex.Message;
            _host.GeminiStore.SaveTask(task);
            return task.LastResult;
        }
    }

    public void Dispose() => _timer?.Dispose();
}
