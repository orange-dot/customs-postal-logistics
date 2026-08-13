using System.Net.Sockets;

namespace CustomsPostalLogistics.PostalSorting.Tcp;

public sealed class PostalTcpClient : IAsyncDisposable
{
    private readonly PostalTcpOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _session = new(1, 1);
    private TcpClient? _client;
    private NetworkStream? _stream;

    public PostalTcpClient(PostalTcpOptions options, TimeProvider timeProvider)
    {
        options.Validate();
        _options = options;
        _timeProvider = timeProvider;
    }

    public async Task<PostalTcpEnvelope> ExchangeAsync(
        PostalTcpEnvelope request,
        CancellationToken cancellationToken) =>
        (await ExchangeManyAsync(request, 1, cancellationToken).ConfigureAwait(false))[0];

    public async Task<IReadOnlyList<PostalTcpEnvelope>> ExchangeManyAsync(
        PostalTcpEnvelope request,
        int responseCount,
        CancellationToken cancellationToken)
    {
        if (responseCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(responseCount));
        }
        using var timeout = new CancellationTokenSource(_options.OperationTimeout, _timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        await _session.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            await EnsureConnectedAsync(linked.Token).ConfigureAwait(false);
            await PostalTcpWire.WriteAsync(_stream!, request, linked.Token).ConfigureAwait(false);
            var responses = new List<PostalTcpEnvelope>(responseCount);
            for (var index = 0; index < responseCount; index++)
            {
                var response = await PostalTcpWire.ReadAsync(_stream!, linked.Token).ConfigureAwait(false);
                if (index == 0 && !string.Equals(response.ResponseCorrelationId, request.RequestMessageId, StringComparison.Ordinal))
                {
                    throw new PostalProtocolException("response-correlation-mismatch");
                }
                responses.Add(response);
            }
            return responses;
        }
        catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or PostalProtocolException)
        {
            ResetConnection();
            throw;
        }
        finally
        {
            _session.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _session.WaitAsync().ConfigureAwait(false);
        try
        {
            ResetConnection();
        }
        finally
        {
            _session.Release();
            _session.Dispose();
        }
    }

    private async Task EnsureConnectedAsync(CancellationToken cancellationToken)
    {
        if (_client is { Connected: true } && _stream is not null)
        {
            return;
        }
        ResetConnection();
        var client = new TcpClient();
        try
        {
            await client.ConnectAsync(_options.Host, _options.Port, cancellationToken).ConfigureAwait(false);
            _client = client;
            _stream = client.GetStream();
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private void ResetConnection()
    {
        _stream?.Dispose();
        _client?.Dispose();
        _stream = null;
        _client = null;
    }
}
