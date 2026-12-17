using System.Net;
using System.Net.Sockets;
using CodeSwitchLabel.Services.Common;

namespace CodeSwitchLabel.Services.Implementations;

public sealed class LlmHttpClient : HttpClient
{
    private static readonly HashSet<string> InternalHosts = new(
        (Environment.GetEnvironmentVariable("LLM_INTERNAL_HOSTS") ?? "")
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
        StringComparer.OrdinalIgnoreCase);

    internal static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectCallback = Connect
    };

    public LlmHttpClient() : base(CreateHandler())
    {
        Timeout = System.Threading.Timeout.InfiniteTimeSpan;
        MaxResponseContentBufferSize = 8 * 1024 * 1024;
    }

    internal static string Normalize(string endpoint)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
            uri.Scheme != "https" && !(uri.Scheme == "http" && InternalHosts.Contains(uri.IdnHost)) ||
            uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "" ||
            !InternalHosts.Contains(uri.IdnHost) && (uri.IsLoopback ||
                IPAddress.TryParse(uri.IdnHost, out var ip) && !IsPublic(ip)))
            throw new UnprocessableException("llm_endpoint", "Endpoint không hợp lệ hoặc chưa được phép.");
        return uri.AbsoluteUri.TrimEnd('/');
    }

    private static readonly IPNetwork[] Reserved = new[]
    {
        "0.0.0.0/8","10.0.0.0/8","100.64.0.0/10","127.0.0.0/8","169.254.0.0/16",
        "172.16.0.0/12","192.0.0.0/24","192.0.2.0/24","192.88.99.0/24","192.168.0.0/16",
        "198.18.0.0/15","198.51.100.0/24","203.0.113.0/24","224.0.0.0/3",
        "168.63.129.16/32","2001::/23","2001:db8::/32","2002::/16"
    }.Select(IPNetwork.Parse).ToArray();

    internal static bool IsPublic(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        return (ip.AddressFamily == AddressFamily.InterNetwork || IPNetwork.Parse("2000::/3").Contains(ip))
            && !Reserved.Any(net => net.Contains(ip));
    }

    internal static void ValidateAddresses(string host, IPAddress[] addresses, IReadOnlySet<string> trusted)
    {
        if (!trusted.Contains(host) && addresses.Any(ip => !IsPublic(ip)))
            throw new HttpRequestException("Endpoint nội bộ chưa được phép.");
    }

    // Connect to exactly the addresses checked here, even if DNS changes afterwards.
    private static async ValueTask<Stream> Connect(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var host = context.DnsEndPoint.Host;
        var addresses = await Dns.GetHostAddressesAsync(host, ct);
        ValidateAddresses(host, addresses, InternalHosts);
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch { socket.Dispose(); throw; }
    }
}
