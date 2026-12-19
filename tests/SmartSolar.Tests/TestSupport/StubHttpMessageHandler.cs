using System.Net;
using System.Text;

namespace SmartSolar.Tests.TestSupport;

/// <summary>
/// Primary HTTP handler for provider tests: replays queued responses and records every
/// request. No network access happens in tests that use it.
/// </summary>
public sealed class StubHttpMessageHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> _responses = new();
    private Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? _fallback;

    private readonly object _gate = new();

    /// <summary>Every request received (written under a lock: regional tests send concurrent requests).</summary>
    public List<HttpRequestMessage> Requests { get; } = new();

    /// <summary>A snapshot of <see cref="Requests"/> that is safe to read while requests are still arriving.</summary>
    public IReadOnlyList<HttpRequestMessage> RequestsSnapshot()
    {
        lock (_gate) return Requests.ToList();
    }

    public StubHttpMessageHandler Enqueue(HttpStatusCode status, string body)
    {
        _responses.Enqueue((_, _) => Task.FromResult(Json(status, body)));
        return this;
    }

    public StubHttpMessageHandler Always(HttpStatusCode status, string body)
    {
        _fallback = (_, _) => Task.FromResult(Json(status, body));
        return this;
    }

    /// <summary>Every request that has no queued response is answered by <paramref name="responder"/> (e.g. per URL).</summary>
    public StubHttpMessageHandler Respond(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
    {
        _fallback = responder;
        return this;
    }

    /// <summary>The next request fails like a transport error (e.g. a connection reset by the peer).</summary>
    public StubHttpMessageHandler EnqueueThrow(Exception error)
    {
        _responses.Enqueue((_, _) => Task.FromException<HttpResponseMessage>(error));
        return this;
    }

    /// <summary>A transport failure exactly as SocketsHttpHandler reports a TCP RST: HttpRequestException → IOException → SocketException(ConnectionReset).</summary>
    public static HttpRequestException ConnectionReset()
        => new("An error occurred while sending the request.",
            new IOException("Unable to read data from the transport connection: Connection reset by peer.",
                new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionReset)));

    public static HttpResponseMessage JsonResponse(HttpStatusCode status, string body) => Json(status, body);

    /// <summary>Every request waits (honoring cancellation) longer than any test timeout.</summary>
    public StubHttpMessageHandler AlwaysHang()
    {
        _fallback = async (_, token) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), token);
            return Json(HttpStatusCode.OK, "{}");
        };
        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder;
        lock (_gate)
        {
            Requests.Add(request);
            responder = _responses.Count > 0 ? _responses.Dequeue() : _fallback
                ?? throw new InvalidOperationException("No stubbed response left.");
        }
        return responder(request, cancellationToken);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}
