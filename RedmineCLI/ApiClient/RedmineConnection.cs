using System.Net;

using RedmineCLI.Credentials;
using RedmineCLI.Exceptions;
using RedmineCLI.Utils;

namespace RedmineCLI.ApiClient;

/// <summary>サーバーが転送 (3xx) を返した場合の扱い</summary>
internal enum RedirectPolicy
{
    /// <summary>転送先へ送らない。更新と接続確認に使う。</summary>
    Reject,

    /// <summary>接続先と同じオリジンにだけ従う</summary>
    SameOrigin,

    /// <summary>別のオリジンにも従う。その場合は API キーを付けない。</summary>
    AnyOrigin
}

/// <summary>
/// 接続先と API キーの組。キーは、接続先とオリジン (スキーム、ホスト、ポート) が一致するリクエストにだけ付ける。
/// </summary>
internal sealed class RedmineConnection
{
    private const string ApiKeyHeader = "X-Redmine-API-Key";
    private const int MaxRedirects = 10;

    private readonly HttpClient _httpClient;
    private readonly Uri _baseAddress;
    private readonly string _apiKey;

    /// <param name="httpClient"><see cref="CreateHandler"/> のハンドラーを使うもの。自動転送は独自ヘッダーを転送先へ送ってしまう。</param>
    public RedmineConnection(HttpClient httpClient, string url, string apiKey)
    {
        SecretRedactor.Register(apiKey);
        _httpClient = httpClient;
        _baseAddress = RedmineUrl.ToBaseAddress(url);
        _apiKey = apiKey;
    }

    public static HttpMessageHandler CreateHandler() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    };

    /// <param name="url">接続先 URL からの相対パス、または絶対 URL</param>
    public async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string url, HttpContent? content, RedirectPolicy redirectPolicy, CancellationToken cancellationToken)
    {
        var target = new Uri(_baseAddress, url);

        for (var redirects = 0; ; redirects++)
        {
            using var request = new HttpRequestMessage(method, target) { Content = content };
            if (IsSameOrigin(target))
                request.Headers.Add(ApiKeyHeader, _apiKey);

            var response = await _httpClient.SendAsync(request, cancellationToken);
            if (!IsRedirect(response.StatusCode) || response.Headers.Location is not { } location)
                return response;

            using (response)
            {
                var next = new Uri(target, location);
                if (redirects == MaxRedirects || !CanFollow(target, next, redirectPolicy))
                {
                    throw new RedmineApiException(
                        (int)response.StatusCode,
                        SecretRedactor.Redact($"The server redirected the request to '{next}', which was not followed. Please check the Redmine URL."));
                }

                target = next;
            }
        }
    }

    private bool CanFollow(Uri current, Uri next, RedirectPolicy policy) => policy switch
    {
        RedirectPolicy.SameOrigin => IsSameOrigin(next),
        // HTTPS から HTTP へは下げない
        RedirectPolicy.AnyOrigin => next.Scheme == Uri.UriSchemeHttps || (next.Scheme == Uri.UriSchemeHttp && current.Scheme == Uri.UriSchemeHttp),
        _ => false
    };

    private bool IsSameOrigin(Uri uri) =>
        uri.Scheme == _baseAddress.Scheme &&
        uri.Port == _baseAddress.Port &&
        uri.IdnHost.Equals(_baseAddress.IdnHost, StringComparison.OrdinalIgnoreCase);

    private static bool IsRedirect(HttpStatusCode statusCode) => statusCode is
        HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or
        HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;
}
