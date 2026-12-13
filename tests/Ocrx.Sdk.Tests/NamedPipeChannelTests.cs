using System.IO.Pipes;
using System.Text;
using Ocrx.Contracts.Proto;
using Xunit;

namespace Ocrx.Sdk.Tests;

/// <summary>
/// The dial's current-user check must accept the user's own engine. The refusal side needs a pipe
/// owned by a second Windows account, which a test run cannot create.
/// </summary>
public class NamedPipeChannelTests
{
    /// <summary>The first bytes of an HTTP/2 connection; arriving means the owner check passed.</summary>
    private const string Http2Preface = "PRI * HTTP/2.0";

    [Theory]
    [InlineData(PipeOptions.CurrentUserOnly)] // how Kestrel creates the engine's pipe
    [InlineData(PipeOptions.None)]
    public async Task Create_ConnectsToAPipeOwnedByTheCurrentUser(PipeOptions serverOptions)
    {
        var pipeName = $"ocrx-test-{Guid.NewGuid():N}";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, serverOptions | PipeOptions.Asynchronous);
        using var channel = NamedPipeChannel.Create(pipeName);
        var client = new CaptureEngineService.CaptureEngineServiceClient(channel);

        using var call = client.GetStatusAsync(new StatusRequest(), cancellationToken: timeout.Token);

        await server.WaitForConnectionAsync(timeout.Token);
        var preface = new byte[Http2Preface.Length];
        await server.ReadExactlyAsync(preface, timeout.Token);

        Assert.Equal(Http2Preface, Encoding.ASCII.GetString(preface));
    }
}
