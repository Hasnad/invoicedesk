using Microsoft.AspNetCore.SignalR;

namespace InvoiceDesk.Features.PublicDemo;

// Bounded per-session traffic state; expired entries are evicted before new sessions enter.
public sealed class DemoHubFilter(DemoSessions sessions, DemoOptions options, TimeProvider clock) : IHubFilter
{
    private sealed class Window(DateTime expires)
    {
        public DateTime Expires = expires;
        public long Second;
        public int Calls;
        public HashSet<string> Connections = [];
    }
    private readonly Dictionary<Guid, Window> windows = [];
    private readonly object gate = new();
    private async Task<Window> Validate(HubCallerContext context, bool connect)
    {
        var session = await sessions.FindAsync(context.User ?? new(), context.ConnectionAborted);
        if (session is null) { context.Abort(); throw new HubException("Demo session expired or reset."); }
        lock (gate)
        {
            var now = clock.GetUtcNow();
            foreach (var id in windows.Where(x => x.Value.Expires <= now.UtcDateTime).Select(x => x.Key).ToArray()) windows.Remove(id);
            if (!windows.TryGetValue(session.Id, out var window))
            {
                if (windows.Count >= options.MaxSessions) { context.Abort(); throw new HubException("Demo connection capacity reached."); }
                windows[session.Id] = window = new(session.ExpiresUtc);
            }
            if (connect)
            {
                if (window.Connections.Count >= 3) { context.Abort(); throw new HubException("A demo visit permits three live connections."); }
                window.Connections.Add(context.ConnectionId);
            }
            var second = now.ToUnixTimeSeconds(); if (window.Second != second) { window.Second = second; window.Calls = 0; }
            if (++window.Calls > 30) { context.Abort(); throw new HubException("Demo message rate limit reached."); }
            return window;
        }
    }
    public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext context, Func<HubInvocationContext, ValueTask<object?>> next)
    {
        await Validate(context.Context, false); return await next(context);
    }
    public async Task OnConnectedAsync(HubLifetimeContext context, Func<HubLifetimeContext, Task> next)
    {
        await Validate(context.Context, true); await next(context);
    }
    public async Task OnDisconnectedAsync(HubLifetimeContext context, Exception? exception, Func<HubLifetimeContext, Exception?, Task> next)
    {
        if (context.Context.User is not null && DemoSessions.TryIds(context.Context.User, out var id, out _)) lock (gate) { if (windows.TryGetValue(id, out var window)) window.Connections.Remove(context.Context.ConnectionId); }
        await next(context, exception);
    }
}
