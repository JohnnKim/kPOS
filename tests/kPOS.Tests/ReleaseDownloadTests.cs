using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Kpos.Tests;

[TestClass]
public sealed class ReleaseDownloadTests
{
    [TestMethod]
    [DataRow("valid")]
    [DataRow("checksum")]
    [DataRow("short")]
    [DataRow("oversize")]
    [DataRow("cancel")]
    public async Task DownloadReplacesExistingFileOnlyAfterValidation(string scenario)
    {
        string root = Directory.CreateTempSubdirectory("kpos-download-").FullName;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        byte[] payload = Encoding.UTF8.GetBytes("verified replacement archive");
        var serving = Task.Run(async () =>
        {
            using var peer = await server.AcceptTcpClientAsync(timeout.Token);
            await using var stream = peer.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            while (!string.IsNullOrEmpty(await reader.ReadLineAsync(timeout.Token))) { }
            byte[] header = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(header, timeout.Token);
            await stream.WriteAsync(payload, timeout.Token);
        });
        string destination = Path.Combine(root, "update.zip");
        byte[] previous = Encoding.UTF8.GetBytes("previous archive");
        try
        {
            await File.WriteAllBytesAsync(destination, previous);
            string digest = Convert.ToHexString(SHA256.HashData(payload));
            var package = new ReleasePackage("v1.0.0", "update.zip",
                new Uri($"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/update.zip"),
                scenario == "checksum" ? new string('0', 64) : digest,
                payload.Length + (scenario == "short" ? 1 : scenario == "oversize" ? -1 : 0));
            var progress = new CallbackProgress(value => { if (scenario == "cancel") cancellation.Cancel(); });
            if (scenario == "valid")
            {
                Assert.AreEqual(destination, await ReleaseUpdates.Download(package, root, progress, cancellation.Token));
                CollectionAssert.AreEqual(payload, await File.ReadAllBytesAsync(destination));
            }
            else
            {
                if (scenario == "cancel")
                    await Assert.ThrowsAsync<OperationCanceledException>(() => ReleaseUpdates.Download(package, root, progress, cancellation.Token));
                else
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(() => ReleaseUpdates.Download(package, root, progress, cancellation.Token));
                CollectionAssert.AreEqual(previous, await File.ReadAllBytesAsync(destination));
            }
            Assert.AreEqual(0, Directory.GetFiles(root, "*.tmp").Length);
            await serving;
        }
        finally
        {
            timeout.Cancel();
            server.Stop();
            try { await serving; } catch (OperationCanceledException) { }
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class CallbackProgress(Action<int> callback) : IProgress<int>
    {
        public void Report(int value) => callback(value);
    }
}
