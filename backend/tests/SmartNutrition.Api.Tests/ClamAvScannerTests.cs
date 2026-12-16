using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Options;
using SmartNutrition.Api.Features.LabReports;

namespace SmartNutrition.Api.Tests;

public sealed class ClamAvScannerTests
{
    [Theory]
    [InlineData("stream: OK\0", LabDocumentScanResult.Clean)]
    [InlineData("stream: Synthetic.Signature FOUND\0", LabDocumentScanResult.Rejected)]
    [InlineData("stream: scan failed ERROR\0", LabDocumentScanResult.Unavailable)]
    [InlineData("OK\0", LabDocumentScanResult.Unavailable)]
    [InlineData("stream: OK", LabDocumentScanResult.Unavailable)]
    public async Task StreamsBoundedBytesAndOnlyAcceptsACompleteCleanResponse(string reply, LabDocumentScanResult expected)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var bytes = new byte[70000]; Random.Shared.NextBytes(bytes);
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(timeout.Token); await using var stream = client.GetStream();
            var command = new byte[10]; await stream.ReadExactlyAsync(command, timeout.Token); Assert.Equal("zINSTREAM\0", Encoding.ASCII.GetString(command));
            using var received = new MemoryStream(); var header = new byte[4];
            while (true)
            {
                await stream.ReadExactlyAsync(header, timeout.Token); var count = BinaryPrimitives.ReadInt32BigEndian(header);
                if (count == 0) break; Assert.InRange(count, 1, 65536);
                var chunk = new byte[count]; await stream.ReadExactlyAsync(chunk, timeout.Token); received.Write(chunk);
            }
            Assert.Equal(bytes, received.ToArray()); await stream.WriteAsync(Encoding.ASCII.GetBytes(reply), timeout.Token);
        }, timeout.Token);
        var scanner = new ClamAvLabDocumentScanner(Options.Create(new LabDocumentScannerOptions { Enabled = true, Port = ((IPEndPoint)listener.LocalEndpoint).Port }));
        Assert.Equal(expected, await scanner.ScanAsync(new MemoryStream(bytes), timeout.Token)); await server;
    }

    [Theory]
    [InlineData(false, "127.0.0.1", 3310)]
    [InlineData(true, "8.8.8.8", 3310)]
    [InlineData(true, "example.com", 3310)]
    [InlineData(true, "127.0.0.1", 0)]
    public async Task DisabledOrNonLocalConfigurationNeverOpensAccess(bool enabled, string address, int port)
    {
        var scanner = new ClamAvLabDocumentScanner(Options.Create(new LabDocumentScannerOptions { Enabled = enabled, Address = address, Port = port }));
        Assert.Equal(LabDocumentScanResult.Unavailable, await scanner.ScanAsync(new MemoryStream([1]), default));
    }

    [LocalClamAvFact]
    public async Task RealLocalDaemonAcceptsCleanImageAndRejectsStandardAntivirusTestBytes()
    {
        var scanner = LocalScanner();
        Assert.Equal(LabDocumentScanResult.Clean, await scanner.ScanAsync(new MemoryStream(LabDocumentTests.Png()), default));
        var test = Encoding.ASCII.GetBytes("X5O!P%@AP[4\\PZX54(P^)7CC)7}$" + "EICAR-STANDARD-ANTIVIRUS-TEST-FILE!$H+H*");
        Assert.Equal(LabDocumentScanResult.Rejected, await scanner.ScanAsync(new MemoryStream(test), default));
    }

    internal static ClamAvLabDocumentScanner LocalScanner() => new(Options.Create(new LabDocumentScannerOptions
    { Enabled = true, Port = int.Parse(Environment.GetEnvironmentVariable(LocalClamAvFactAttribute.PortVariable)!, System.Globalization.CultureInfo.InvariantCulture) }));
}

public sealed class LocalClamAvPostgresFactAttribute : FactAttribute
{
    public LocalClamAvPostgresFactAttribute() => Skip = new PostgresFactAttribute().Skip ?? new LocalClamAvFactAttribute().Skip;
}

public sealed class LocalClamAvFactAttribute : FactAttribute
{
    internal const string PortVariable = "SMART_NUTRITION_TEST_CLAMAV_PORT";
    public LocalClamAvFactAttribute()
    { if (!int.TryParse(Environment.GetEnvironmentVariable(PortVariable), out var port) || port is < 1 or > 65535) Skip = "Set the dedicated local ClamAV test port to run real scanning."; }
}
