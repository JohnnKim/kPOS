using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Kpos;

internal static class StoreChanges
{
    internal static Task Map(WebApplication app, string database)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var subscribers = new ConcurrentDictionary<Guid, Channel<long>>();
        var gate = new object();
        long latest = -1;
        CancellationToken stopping = app.Lifetime.ApplicationStopping;
        var registration = app.Lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        Task worker = Task.Run(async () =>
        {
            RegisterData? data = null;
            int heartbeat = 0;
            try
            {
                await started.Task.WaitAsync(stopping).ConfigureAwait(false);
                while (!stopping.IsCancellationRequested)
                {
                    try
                    {
                        data ??= RegisterData.OpenHomeConnection(database);
                        long revision = data.Revision();
                        lock (gate)
                        {
                            if (revision != latest || ++heartbeat >= 20)
                            {
                                foreach (var channel in subscribers.Values) channel.Writer.TryWrite(revision);
                                latest = revision;
                                heartbeat = 0;
                            }
                        }
                    }
                    catch (Microsoft.Data.Sqlite.SqliteException)
                    {
                        // Reopen after transient failures, including a failed initial connection.
                        data?.Dispose();
                        data = null;
                        await Task.Delay(500, stopping).ConfigureAwait(false);
                        continue;
                    }
                    await Task.Delay(250, stopping).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
            finally
            {
                registration.Dispose();
                data?.Dispose();
                foreach (var channel in subscribers.Values) channel.Writer.TryComplete();
            }
        });
        app.MapGet("/api/v1/changes", async (HttpContext context) =>
        {
            using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(stopping, context.RequestAborted);
            var channel = Channel.CreateBounded<long>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });
            Guid id = Guid.NewGuid();
            lock (gate)
            {
                subscribers[id] = channel;
                if (latest >= 0) channel.Writer.TryWrite(latest);
            }
            context.Response.ContentType = "text/event-stream";
            try
            {
                await foreach(long revision in channel.Reader.ReadAllAsync(cancelled.Token))
                {
                    await context.Response.WriteAsync($"data: {revision}\n\n", cancelled.Token);
                    await context.Response.Body.FlushAsync(cancelled.Token);
                }
            }
            catch(OperationCanceledException) when(cancelled.IsCancellationRequested) { }
            finally { subscribers.TryRemove(id, out _); channel.Writer.TryComplete(); }
        });
        return worker;
    }
}

internal sealed partial class HomeTerminalClient
{
    internal async Task WatchChangesAsync(Action<long> changed, CancellationToken token)
    {
        long previous = -1;
        while(!token.IsCancellationRequested)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "api/v1/changes");
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false));
                while(await reader.ReadLineAsync(token).ConfigureAwait(false) is string line)
                    if(line.StartsWith("data: ", StringComparison.Ordinal) && long.TryParse(line.AsSpan(6), out long revision) && revision != previous)
                    { previous = revision; changed(revision); }
            }
            catch(Exception error) when(error is HttpRequestException or IOException or OperationCanceledException or ObjectDisposedException)
            { if(token.IsCancellationRequested) return; }
            try { await Task.Delay(1000, token).ConfigureAwait(false); } catch(OperationCanceledException) { return; }
        }
    }
}

internal sealed class LocalDataWatch : IDisposable
{
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 400 };
    internal LocalDataWatch(Form form, RegisterData data, Action changed)
        : this(form, data, revision => changed()) { }

    internal LocalDataWatch(Form form, RegisterData data, Action<long> changed)
    {
        long revision = data.Revision();
        timer.Tick += (_, _) =>
        {
            if(form.IsDisposed || !form.Visible) return;
            long current; try { current=data.Revision(); } catch(Microsoft.Data.Sqlite.SqliteException) { return; }
            if(current != revision) { revision = current; changed(current); }
        };
        form.Shown += (_, _) => timer.Start(); form.Disposed += (_, _) => Dispose();
    }
    public void Dispose() => timer.Dispose();
}

internal sealed class RemoteChangeWatch : IDisposable
{
    private CancellationTokenSource? lifetime;
    internal Task Completion { get; }

    internal RemoteChangeWatch(HomeTerminalClient client, Action<long> changed, CancellationToken token)
    {
        lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        Completion = client.WatchChangesAsync(changed, lifetime.Token);
    }

    public void Dispose()
    {
        var source = Interlocked.Exchange(ref lifetime, null);
        if (source is null) return;
        source.Cancel();
        _ = ReleaseAsync(source);
    }

    private async Task ReleaseAsync(CancellationTokenSource source)
    {
        try { await Completion.ConfigureAwait(false); }
        finally { source.Dispose(); }
    }
}

internal static class LiveUi
{
    internal static void WatchRemoteChanges(this Form form, HomeTerminalClient client, Action<long> changed, CancellationToken token)
    {
        RemoteChangeWatch? watch = null;
        form.Disposed += (_, _) => watch?.Dispose();
        form.Shown += (_, _) => watch ??= new RemoteChangeWatch(client, revision => form.PostIfOpen(() => changed(revision)), token);
    }

    internal static void PostIfOpen(this Control control, Action action)
    {
        if(control.IsDisposed || !control.IsHandleCreated) return;
        try { control.BeginInvoke(() => { if(!control.IsDisposed) action(); }); }
        catch(InvalidOperationException) when(control.IsDisposed || !control.IsHandleCreated) { }
    }
}
