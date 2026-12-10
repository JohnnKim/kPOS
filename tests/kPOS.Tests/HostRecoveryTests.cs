using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Kpos.Tests;

[TestClass]
public sealed class HostRecoveryTests
{
    [TestMethod]
    public async Task ChangeWorkerStopsWhenHostNeverStarts()
    {
        await using var app = WebApplication.CreateSlimBuilder().Build();
        Task worker = StoreChanges.Map(app, "unused.db");
        app.Lifetime.StopApplication();
        await worker.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.IsTrue(worker.IsCompletedSuccessfully);
    }

    [TestMethod]
    public async Task ChangeStreamRecoversWhenInitialDatabaseOpenFails()
    {
        string path = Path.Combine(Path.GetTempPath(), "kpos-stream-" + Guid.NewGuid().ToString("N") + ".db");
        var builder = WebApplication.CreateSlimBuilder();
        string url = $"http://127.0.0.1:{StoreCheckoutTests.Port()}";
        builder.WebHost.UseUrls(url);
        await using var app = builder.Build();
        Task worker = StoreChanges.Map(app, path);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var http = new HttpClient { BaseAddress = new(url) };
        try
        {
            await app.StartAsync(timeout.Token);
            Task<HttpResponseMessage> pending = http.GetAsync("/api/v1/changes", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            await Task.Delay(700, timeout.Token);
            Assert.IsFalse(worker.IsCompleted, "Database failures must not terminate the worker.");
            using var data = new RegisterData(path);
            using var response = await pending;
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
            Assert.AreEqual($"data: {data.Revision()}", await reader.ReadLineAsync(timeout.Token));
            // New subscribers receive a snapshot without waiting for a change or heartbeat.
            using var second = await http.GetAsync("/api/v1/changes", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            using var secondReader = new StreamReader(await second.Content.ReadAsStreamAsync(timeout.Token));
            Assert.AreEqual($"data: {data.Revision()}", await secondReader.ReadLineAsync(timeout.Token));
        }
        finally
        {
            app.Lifetime.StopApplication();
            await worker.WaitAsync(TimeSpan.FromSeconds(3));
            await app.StopAsync();
            File.Delete(path);
        }
    }

    [TestMethod]
    public async Task NullContactFieldsAreRejectedWithoutSavingAndValidRequestsStillWork()
    {
        using var store = new StoreCheckoutTests.Fixture();
        await using var host = await HomeTerminalHost.StartAsync(store.Path, IPAddress.Loopback, StoreCheckoutTests.Port());
        using var handler = new HttpClientHandler { UseProxy = false, ServerCertificateCustomValidationCallback = (_, certificate, _, _) => certificate?.GetCertHashString(HashAlgorithmName.SHA256) == host.Fingerprint };
        using var http = new HttpClient(handler) { BaseAddress = new(host.Url), Timeout = TimeSpan.FromSeconds(5) };
        http.DefaultRequestHeaders.Authorization = new("Bearer", host.Token);
        foreach (string route in new[] { "business", "distributor", "vendor" })
        {
            foreach (string field in new[] { "Name", "Contact", "Phone", "Email", "Address", "Account", "Details" })
            {
                if (route == "business" && field == "Details") continue;
                var contact = new Dictionary<string, string?> { ["Name"] = "Supplier", ["Contact"] = "", ["Phone"] = "", ["Email"] = "", ["Address"] = "", ["Account"] = "" };
                if (field != "Details") contact[field] = null;
                object payload = route == "business" ? contact : new { Details = field == "Details" ? null : contact };
                using var response = await http.PostAsync("api/v1/purchasing/" + route, new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"));
                Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode, $"{route}: {field}");
            }
        }
        Assert.HasCount(0, store.Data.ReadDistributors());
        foreach (string route in new[] { "business", "distributor", "vendor" })
        {
            object payload = route == "business" ? new OrderContact("Store") : new { Details = new OrderContact(route) };
            using var response = await http.PostAsync("api/v1/purchasing/" + route, new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"));
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        }
        Assert.HasCount(2, store.Data.ReadDistributors());
    }
}
