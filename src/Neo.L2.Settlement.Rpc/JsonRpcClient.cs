using System.Buffers;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using Neo.Json;
using Neo.L2.Telemetry;

namespace Neo.L2.Settlement.Rpc;

/// <summary>
/// Minimal JSON-RPC 2.0 client over HTTP. Built on <see cref="HttpClient"/> + Neo's
/// <see cref="JToken"/> serializer; no third-party dependency.
/// </summary>
public sealed class JsonRpcClient : IDisposable
{
    /// <summary>Default maximum HTTP response payload accepted from a JSON-RPC server (16 MiB).</summary>
    public const int DefaultMaxResponseBytes = 16 * 1024 * 1024;

    private readonly HttpClient _http;
    private readonly Uri _endpoint;
    private readonly CircuitBreaker? _circuitBreaker;
    private readonly int _maxResponseBytes;
    private long _nextId;
    private int _disposed;
    private bool _ownsHttp;

    /// <summary>Construct against an endpoint URI; allocates a default <see cref="HttpClient"/>.</summary>
    public JsonRpcClient(string endpoint, CircuitBreaker? circuitBreaker = null)
        : this(ParseEndpoint(endpoint), httpClient: null, circuitBreaker)
    { }

    private static Uri ParseEndpoint(string endpoint)
    {
        // Without this pre-check, a null endpoint surfaces as "Value cannot be null.
        // (Parameter 'uriString')" — confusing because the caller's parameter is named
        // `endpoint`, not `uriString`. Same for an empty string (UriFormatException).
        ArgumentException.ThrowIfNullOrEmpty(endpoint);
        return new Uri(endpoint);
    }

    /// <summary>Construct with an explicit endpoint, optional caller-owned <see cref="HttpClient"/>,
    /// optional <see cref="CircuitBreaker"/>, and optional bounded response payload limit.</summary>
    public JsonRpcClient(
        Uri endpoint,
        HttpClient? httpClient,
        CircuitBreaker? circuitBreaker = null,
        int maxResponseBytes = DefaultMaxResponseBytes)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        // Relative URIs throw InvalidOperationException on .Scheme access; reject
        // them at the ctor with a clear ArgumentException so callers see a config
        // error rather than a confusing "operation not supported on relative URI".
        if (!endpoint.IsAbsoluteUri)
            throw new ArgumentException(
                $"endpoint must be an absolute URI; got '{endpoint}'",
                nameof(endpoint));
        // Reject non-HTTP schemes at construction so a misconfigured endpoint
        // (file://, mailto:, ftp://, etc.) doesn't surface as an obscure HttpClient
        // SendAsync error at first request. JsonRpcClient is HTTP/HTTPS only.
        if (endpoint.Scheme is not ("http" or "https"))
            throw new ArgumentException(
                $"endpoint scheme '{endpoint.Scheme}' must be http or https",
                nameof(endpoint));
        if (!string.IsNullOrEmpty(endpoint.UserInfo))
            throw new ArgumentException(
                "endpoint URI must not embed credentials in userinfo",
                nameof(endpoint));
        if (maxResponseBytes <= 0)
            throw new ArgumentOutOfRangeException(
                nameof(maxResponseBytes), "maxResponseBytes must be positive");
        _endpoint = endpoint;
        _circuitBreaker = circuitBreaker;
        _maxResponseBytes = maxResponseBytes;
        if (httpClient is null)
        {
            var handler = new SocketsHttpHandler
            {
                // Limit concurrent connections to the L1 RPC endpoint while recycling
                // pooled connections periodically for DNS refresh under HTTP/1.1 + HTTP/2.
                MaxConnectionsPerServer = 10,
                AllowAutoRedirect = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            };
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
            _ownsHttp = true;
        }
        else
        {
            _http = httpClient;
            _ownsHttp = false;
        }
    }

    /// <summary>The endpoint URI this client targets.</summary>
    public Uri Endpoint => _endpoint;

    /// <summary>
    /// Send a single JSON-RPC 2.0 request. Returns the <c>result</c> token on success;
    /// throws <see cref="JsonRpcException"/> on RPC error.
    /// </summary>
    public async ValueTask<JToken?> CallAsync(string method, JArray @params, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(@params);

        var id = Interlocked.Increment(ref _nextId);

        // Circuit breaker: fail fast if the circuit is open, avoiding wasted
        // network calls to a known-degraded endpoint.
        var enteredBreaker = false;
        if (_circuitBreaker is not null)
        {
            if (!_circuitBreaker.TryEnter())
            {
                throw new JsonRpcException(-32603,
                    $"RPC circuit breaker open for '{_circuitBreaker.Name}' — endpoint is degraded");
            }
            enteredBreaker = true;
        }

        var recordedOutcome = false;
        try
        {
            var envelope = new JObject();
            envelope["jsonrpc"] = "2.0";
            envelope["method"] = method;
            envelope["params"] = @params;
            envelope["id"] = id;

            var requestBody = envelope.ToString();
            using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint)
            {
                Content = new StringContent(requestBody, Encoding.UTF8, "application/json"),
            };
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Caller-driven cancellation: propagate so they get the OperationCanceledException
                // they expected. Don't count as a circuit breaker failure — the caller cancelled.
                throw;
            }
            catch (OperationCanceledException ex)
            {
                // Timeout — caller didn't cancel, but the SendAsync gave up (HttpClient.Timeout).
                recordedOutcome = true;
                _circuitBreaker?.RecordFailure();
                throw new JsonRpcException(-32603, $"RPC timeout: {ex.Message}", ex);
            }
            catch (HttpRequestException ex)
            {
                // Network-level failure (connection refused, DNS, TLS).
                recordedOutcome = true;
                _circuitBreaker?.RecordFailure();
                throw new JsonRpcException(-32603, $"HTTP send failed: {ex.Message}", ex);
            }
            using var _response = response;
            string responseBody;
            try
            {
                responseBody = await ReadBoundedResponseStringAsync(
                    response.Content, _maxResponseBytes, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is not JsonRpcException)
            {
                recordedOutcome = true;
                _circuitBreaker?.RecordFailure();
                throw new JsonRpcException(-32603, $"failed reading RPC response: {ex.Message}");
            }
            catch (JsonRpcException)
            {
                recordedOutcome = true;
                _circuitBreaker?.RecordFailure();
                throw;
            }
            if (!response.IsSuccessStatusCode)
            {
                recordedOutcome = true;
                _circuitBreaker?.RecordFailure();
                // Symmetric with the parse-error wrapping below: a non-2xx status (proxy 502,
                // server 500, etc.) gets a JsonRpcException so callers handle one type.
                // -32603 is the JSON-RPC 2.0 spec code for "Internal error".
                var snippet = responseBody.Length <= 200 ? responseBody : responseBody[..200];
                throw new JsonRpcException(-32603, $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}: {snippet}");
            }

            JToken? parsed;
            try { parsed = JToken.Parse(responseBody); }
            catch (Exception ex)
            {
                // -32700 is the JSON-RPC 2.0 spec code for "Parse error". Wrapping here gives
                // callers a uniform exception type to handle (JsonRpcException) regardless of
                // whether the failure originated server-side or in the response body.
                // Count application-level failures so a node that returns 200 + garbage cannot
                // keep the circuit closed forever.
                recordedOutcome = true;
                _circuitBreaker?.RecordFailure();
                throw new JsonRpcException(-32700, $"failed to parse RPC response: {ex.Message}");
            }
            if (parsed is not JObject obj)
            {
                recordedOutcome = true;
                _circuitBreaker?.RecordFailure();
                throw new JsonRpcException(-32600, $"unexpected response: {responseBody.Substring(0, Math.Min(200, responseBody.Length))}");
            }

            // Validate the response's id matches the request's. JSON-RPC 2.0 spec §5
            // mandates this for response correlation. Although we rely on HTTP one-request-
            // at-a-time correlation here (so a mismatch can't actually misroute a response),
            // accepting a mismatched id silently masks server bugs / proxy misconfiguration
            // / a confused upstream that's interleaving streams. Reject loudly.
            var responseIdToken = obj["id"];
            long? responseId = null;
            if (responseIdToken is JNumber rn)
            {
                var rawId = rn.AsNumber();
                if (double.IsFinite(rawId)
                    && rawId >= long.MinValue
                    && rawId <= long.MaxValue
                    && rawId == Math.Truncate(rawId))
                {
                    responseId = (long)rawId;
                }
            }
            else if (responseIdToken is JString rs
                && long.TryParse(rs.AsString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var rsi))
            {
                responseId = rsi;
            }
            if (responseId is null || responseId.Value != id)
            {
                recordedOutcome = true;
                _circuitBreaker?.RecordFailure();
                throw new JsonRpcException(-32603,
                    $"response id {responseIdToken} does not match request id {id}");
            }

            if (obj["error"] is JObject err)
            {
                // Bound-check the server-supplied code before casting double → int. A
                // pathological server response with code = 1e100 or 2^32 would wrap to
                // int.MinValue (or undefined behavior) — the JsonRpcException would carry
                // the wrong code and operators chasing the value in dashboards see a
                // confusing -2147483648. Clamp to the JSON-RPC 2.0 spec error-code range.
                var code = -32603;
                if (err["code"] is JNumber n)
                {
                    var d = n.AsNumber();
                    if (d >= int.MinValue && d <= int.MaxValue) code = (int)d;
                    // Out-of-range: keep the -32603 internal-error sentinel as a stand-in.
                }
                var message = err["message"]?.AsString() ?? "rpc error";
                // Unknown-transaction lookups (-100 / -105) happen routinely during confirmation
                // polling and are healthy RPC responses, not endpoint failures.
                if (code is -100 or -105
                    || message.Contains("Unknown transaction", StringComparison.OrdinalIgnoreCase))
                {
                    throw new JsonRpcException(code, message);
                }

                // JSON-RPC application errors are still endpoint failures from a resilience
                // standpoint (degraded node, wrong method surface, overloaded handler).
                recordedOutcome = true;
                _circuitBreaker?.RecordFailure();
                throw new JsonRpcException(code, message);
            }

            recordedOutcome = true;
            _circuitBreaker?.RecordSuccess();
            return obj["result"];
        }
        finally
        {
            if (enteredBreaker && !recordedOutcome)
                _circuitBreaker?.CancelProbe();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_ownsHttp)
        {
            _http.Dispose();
            _ownsHttp = false;
        }
    }

    private static async ValueTask<string> ReadBoundedResponseStringAsync(
        HttpContent content,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        var declaredLength = content.Headers.ContentLength;
        if (declaredLength > maxBytes)
            throw new JsonRpcException(-32603, $"RPC response length {declaredLength} exceeds {maxBytes} byte limit");

        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var bufferStream = declaredLength is > 0 and <= 1024 * 1024
            ? new MemoryStream((int)declaredLength)
            : new MemoryStream();
        var rent = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            var total = 0;
            while (true)
            {
                var read = await stream.ReadAsync(rent, cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                total += read;
                if (total > maxBytes)
                    throw new JsonRpcException(-32603, $"RPC response exceeds {maxBytes} byte limit");
                bufferStream.Write(rent, 0, read);
            }
            var charset = content.Headers.ContentType?.CharSet;
            var encoding = Encoding.UTF8;
            if (!string.IsNullOrWhiteSpace(charset))
            {
                try { encoding = Encoding.GetEncoding(charset.Trim('"', ' ')); }
                catch (ArgumentException) { encoding = Encoding.UTF8; }
            }
            return encoding.GetString(bufferStream.GetBuffer(), 0, (int)bufferStream.Length);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rent);
        }
    }
}

/// <summary>RPC-side error returned by a JSON-RPC peer.</summary>
public sealed class JsonRpcException : Exception
{
    /// <summary>RPC error code (per JSON-RPC 2.0 spec).</summary>
    public int Code { get; }

    /// <summary>Construct.</summary>
    public JsonRpcException(int code, string message, Exception? innerException = null)
        : base($"jsonrpc {code}: {message}", innerException)
    {
        Code = code;
    }
}
