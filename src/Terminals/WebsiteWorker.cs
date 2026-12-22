using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Kpos;

// Supervised by the local website server. Never launch setup, create a database,
// expose LAN checkout or acquire the interactive register's exclusive session.
internal static class WebsiteWorker
{
    private const string EventName = @"Local\kPOS-Website-Worker-48171";
    internal static bool Active
    {
        get
        {
            if (!EventWaitHandle.TryOpenExisting(EventName, out var active)) return false;
            using (active) return active.WaitOne(0);
        }
    }

    internal static void MarkCompatible(RegisterFolders folders, string executable)
    {
        try
        {
            if (!string.Equals(Path.Combine(folders.Root, "kPOS.exe"), executable, StringComparison.OrdinalIgnoreCase)) return;
            var marker = Path.Combine(folders.Root, "website-host.version");
            var version = new FileInfo(executable).Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!File.Exists(marker) || File.ReadAllText(marker) != version)
                File.WriteAllText(marker, version);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    internal static async Task<WebApplication> StartAsync(string database, string key)
    {
        var web = new Storefront(database, key, 0);
        if (!web.Enabled || !File.Exists(database)) throw new InvalidOperationException("Website setup incomplete.");
        using (var data = RegisterData.OpenHomeConnection(database)) _ = data.WebAvailability();
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 131072;
            options.Limits.MaxConcurrentConnections = 32;
            options.Listen(IPAddress.Loopback, Storefront.Port);
        });
        var app = builder.Build();
        app.Run(async context =>
        {
            context.Response.Headers.CacheControl = "no-store";
            await web.HandleAsync(context, Encoding.ASCII.GetBytes(context.Request.Headers.Authorization.ToString()));
        });
        try { await app.StartAsync(); return app; }
        catch { await app.DisposeAsync(); throw; }
    }

    internal static async Task<int> RunAsync()
    {
        try
        {
            var key = Environment.GetEnvironmentVariable("KPOS_WEB_KEY") ?? "";
            string settings = RegisterInstallation.SettingsPath;
#if !KPOS_SINGLE_FILE
            settings = Environment.GetEnvironmentVariable("KPOS_TEST_WORKER_SETTINGS") ?? settings;
#endif
            var folders = new RegisterFolders(File.ReadAllText(settings).Trim());
            var marker = Path.Combine(folders.Root, "website-host.version");
            var version = File.GetLastWriteTimeUtc(marker);
            bool Current() => string.Equals(folders.Root, Path.GetFullPath(File.ReadAllText(settings).Trim()),
                StringComparison.OrdinalIgnoreCase) && File.GetLastWriteTimeUtc(marker) == version;
            if (!Path.IsPathFullyQualified(File.ReadAllText(settings).Trim()) || !Current()) return 2;
            await using var app = await StartAsync(folders.Database, key);
            using var active = new EventWaitHandle(true, EventResetMode.ManualReset, EventName);
            // The parent owns the input pipe. EOF also shuts us down after a parent crash.
            var end = Task.Run(() => Console.OpenStandardInput().ReadByte());
            while (!end.IsCompleted && Current() && File.Exists(folders.Database))
                await Task.WhenAny(end, Task.Delay(2000));
            await app.StopAsync();
            return 0;
        }
        catch (Exception) { return 1; }
    }
}
