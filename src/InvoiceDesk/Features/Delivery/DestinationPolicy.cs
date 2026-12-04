using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using InvoiceDesk.Features.Invoices;

namespace InvoiceDesk.Features.Delivery;

public sealed class WebhookOptions
{
    public bool AllowComposeReceiver { get; set; }
    public string[] AllowedHosts { get; set; } = [];
    public Dictionary<string, string> SigningKeys { get; set; } = new(StringComparer.Ordinal);
    public bool HasKey(string name) => Regex.IsMatch(name, "\\A[A-Za-z0-9_]{1,32}\\z") && SigningKeys.TryGetValue(name, out var key) && key.Length is >= 32 and <= 256 && !key.Any(char.IsControl);
}
public interface IWebhookDns { Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct); }
public sealed class WebhookDns : IWebhookDns
{
    public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct) => Dns.GetHostAddressesAsync(host, ct);
}

public sealed class DestinationPolicy(WebhookOptions options, IWebhookDns dns, bool development)
{
    public const string ComposeUrl = "http://receiver:8090/invoices";
    public bool IsCompose(Uri uri) => development && options.AllowComposeReceiver && uri.AbsoluteUri == ComposeUrl;
    public Uri Validate(string value)
    {
        if (value.Length > 2048 || !Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 || value.Any(char.IsControl)) throw Invalid();
        if (IsCompose(uri)) return uri;
        if (uri.Scheme != "https" || uri.Port != 443 || IPAddress.TryParse(uri.Host, out _) || uri.Host.EndsWith('.') ||
            !uri.Host.All(char.IsAscii) || Uri.CheckHostName(uri.Host) != UriHostNameType.Dns ||
            !options.AllowedHosts.Contains(uri.IdnHost, StringComparer.OrdinalIgnoreCase)) throw Invalid();
        return uri;
    }
    public async Task<IPAddress[]> ResolveAsync(Uri uri, CancellationToken ct)
    {
        Validate(uri.AbsoluteUri);
        var addresses = await dns.ResolveAsync(uri.IdnHost, ct);
        if (addresses.Length == 0 || (!IsCompose(uri) && addresses.Any(a => !IsPublic(a)))) throw Invalid();
        return addresses;
    }
    // The same policy runs at connection time; sockets use a validated address directly.
    public async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var uri = context.InitialRequestMessage.RequestUri ?? throw Invalid();
        var addresses = await ResolveAsync(uri, ct);
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try { await socket.ConnectAsync(new IPEndPoint(address, uri.Port), ct); return new NetworkStream(socket, ownsSocket: true); }
            catch (SocketException) { socket.Dispose(); }
            catch { socket.Dispose(); throw; }
        }
        throw new HttpRequestException("Destination connection unavailable.");
    }
    public static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var ranges = address.AddressFamily == AddressFamily.InterNetwork
            ? new[] { "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12", "192.0.0.0/24", "192.0.2.0/24", "192.88.99.0/24", "192.168.0.0/16", "198.18.0.0/15", "198.51.100.0/24", "203.0.113.0/24", "224.0.0.0/4", "240.0.0.0/4" }
            : new[] { "2001::/23", "2001:db8::/32", "2002::/16", "3fff::/20" };
        if (address.AddressFamily == AddressFamily.InterNetworkV6 && !IPNetwork.Parse("2000::/3").Contains(address)) return false;
        return !ranges.Any(r => IPNetwork.Parse(r).Contains(address));
    }
    private static InvoiceException Invalid() => new("Destination blocked. Use an allowed HTTPS host on port 443 with public DNS, without credentials, query or fragment. Local Compose delivery requires the explicit development profile.");
}
