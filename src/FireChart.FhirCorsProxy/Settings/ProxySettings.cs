using System.Globalization;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;

namespace FireChart.FhirCorsProxy.Settings;

internal sealed record UpstreamSettings(
    string Name,
    string Address,
    X509Certificate2Collection? CertificateAuthority,
    string? CertificateSha256,
    TimeSpan Timeout,
    bool Redirect);

// The configuration of an installation, read once and checked as a whole
internal sealed partial class ProxySettings
{
    public const string HealthPath = "healthz";
    public const string AnyOrigin = "*";

    // The name of the upstream server that answers at the root of the proxy, without a name in the address
    public const string RootUpstream = "/";

    // The capability statement of a FHIR server, the one address of FHIR in small letters: no name beside a server at the root
    private const string Metadata = "metadata";

    private const string SubdomainMark = "://*.";

    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(5);

    private static readonly string[] s_upstreamKeys = ["Address", "CertificateAuthority", "CertificateSha256", "Timeout", "Redirect"];

    private ProxySettings(string publicAddress, bool checkPublicAddress, IReadOnlyList<string> allowedOrigins, IReadOnlyList<UpstreamSettings> upstreams,
                          IReadOnlyList<string> keepAddresses)
    {
        PublicAddress = publicAddress;
        CheckPublicAddress = checkPublicAddress;
        AllowedOrigins = allowedOrigins;
        Upstreams = upstreams;
        KeepAddresses = keepAddresses;
    }

    public string PublicAddress { get; }

    // At the start the proxy asks itself at PublicAddress
    public bool CheckPublicAddress { get; }

    public IReadOnlyList<string> AllowedOrigins { get; }

    public IReadOnlyList<UpstreamSettings> Upstreams { get; }

    // Addresses under an upstream that stay as they are in a response
    public IReadOnlyList<string> KeepAddresses { get; }

    // "*" in the list: a page of any site may use the proxy
    public bool AllowsAnyOrigin => AllowedOrigins.Contains(AnyOrigin);

    public bool Allows(string origin)
    {
        origin = origin.TrimEnd('/');
        return AllowsAnyOrigin
            || AllowedOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase)
            || AllowedOrigins.Any(allowed => IsSubdomainPattern(allowed) && MatchesSubdomain(allowed, origin));
    }

    // https://*.clinic.example: any one label in place of the star, the scheme and the port as written
    private static bool IsSubdomainPattern(string allowed) => allowed.Contains(SubdomainMark, StringComparison.Ordinal);

    private static bool MatchesSubdomain(string pattern, string origin)
    {
        var star = pattern.IndexOf('*', StringComparison.Ordinal);
        var prefix = pattern.AsSpan(0, star);
        var suffix = pattern.AsSpan(star + 1);
        var value = origin.AsSpan();
        if (value.Length <= prefix.Length + suffix.Length
            || !value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            || !value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        foreach (var character in value[prefix.Length..^suffix.Length])
        {
            if (!char.IsAsciiLetterOrDigit(character) && character != '-')
            {
                return false;
            }
        }

        return true;
    }

    public string PublicAddressOf(string upstream) => upstream == RootUpstream ? PublicAddress : $"{PublicAddress}/{upstream}";

    public static ProxySettings Read(IConfiguration configuration, string contentRoot)
    {
        var errors = new List<string>();
        var timeout = Timeout(configuration["Timeout"], "Timeout", errors) ?? DefaultTimeout;

        var upstreams = configuration.GetSection("Upstreams")
                                     .GetChildren()
                                     .Select(section => ReadUpstream(section, timeout, contentRoot, errors))
                                     .OfType<UpstreamSettings>()
                                     .ToList();

        foreach (var same in upstreams.GroupBy(upstream => upstream.Address, StringComparer.Ordinal).Where(group => group.Count() > 1))
        {
            errors.Add($"Upstreams: {string.Join(", ", same.Select(upstream => $"'{upstream.Name}'"))} have the same address.");
        }

        if (upstreams.Exists(upstream => upstream.Name == RootUpstream)
            && upstreams.Find(upstream => upstream.Name.Equals(Metadata, StringComparison.OrdinalIgnoreCase)) is { } hides)
        {
            errors.Add($"Upstreams:{hides.Name}: beside a server at the root ('{RootUpstream}') this name hides /{Metadata} of that server. Choose another name.");
        }

        var publicAddress = Address(configuration["PublicAddress"], "PublicAddress", errors) ?? "";
        if (publicAddress.Length == 0 && upstreams.Count > 0 && configuration["PublicAddress"] is null)
        {
            errors.Add("PublicAddress: the address the clients reach the proxy at is not set.");
        }

        var checkPublicAddress = true;
        if (configuration["CheckPublicAddress"] is { } check && !bool.TryParse(check, out checkPublicAddress))
        {
            errors.Add($"CheckPublicAddress: '{check}' is not true or false.");
        }

        var origins = Values(configuration, "AllowedOrigins").Select(origin => Origin(origin, errors)).OfType<string>().ToList();
        var keep = Values(configuration, "KeepAddresses").Select(address => Address(address, "KeepAddresses", errors)).OfType<string>().ToList();

        return errors.Count == 0
            ? new ProxySettings(publicAddress, checkPublicAddress, origins, upstreams, keep)
            : throw new ProxySettingsException(errors);
    }

    private static UpstreamSettings? ReadUpstream(IConfigurationSection section, TimeSpan commonTimeout, string contentRoot, List<string> errors)
    {
        var name = section.Key;
        var at = $"Upstreams:{name}";
        var before = errors.Count;

        if (name != RootUpstream && (!UpstreamName().IsMatch(name) || name.Equals(HealthPath, StringComparison.OrdinalIgnoreCase)))
        {
            errors.Add($"{at}: the name of an upstream is letters, digits, '.', '_' and '-', and is not '{HealthPath}'. "
                + $"'{RootUpstream}' is the server at the root of the proxy.");
        }

        // "main": "https://..." is the short form of "main": { "Address": "https://..." }
        var isShort = section.Value is not null;
        foreach (var unknown in section.GetChildren().Where(child => !s_upstreamKeys.Contains(child.Key, StringComparer.OrdinalIgnoreCase)))
        {
            errors.Add($"{at}:{unknown.Key}: an unknown setting. Known: {string.Join(", ", s_upstreamKeys)}.");
        }

        var address = Address(isShort ? section.Value : section["Address"], $"{at}:Address", errors);
        if (address is null && (isShort ? section.Value : section["Address"]) is null)
        {
            errors.Add($"{at}:Address: the address of the upstream server is not set.");
        }

        var authorityFile = section["CertificateAuthority"];
        var sha256 = section["CertificateSha256"];
        if (authorityFile is not null && sha256 is not null)
        {
            errors.Add($"{at}: CertificateAuthority and CertificateSha256 are both set, choose one.");
        }

        if ((authorityFile ?? sha256) is not null && address?.StartsWith("http://", StringComparison.Ordinal) == true)
        {
            errors.Add($"{at}: a certificate is set for an address without TLS (http://).");
        }

        var authority = authorityFile is null ? null : Authority(Path.Combine(contentRoot, authorityFile), $"{at}:CertificateAuthority", errors);

        if (sha256 is not null)
        {
            sha256 = sha256.Replace(":", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();
            if (!Sha256().IsMatch(sha256))
            {
                errors.Add($"{at}:CertificateSha256: not a SHA-256 fingerprint (64 hexadecimal digits, ':' between the bytes allowed).");
            }
        }

        var timeout = Timeout(section["Timeout"], $"{at}:Timeout", errors) ?? commonTimeout;

        var redirect = false;
        if (section["Redirect"] is { } value && !bool.TryParse(value, out redirect))
        {
            errors.Add($"{at}:Redirect: '{value}' is not true or false.");
        }

        return errors.Count == before ? new UpstreamSettings(name, address!, authority, sha256, timeout, redirect) : null;
    }

    private static IEnumerable<string> Values(IConfiguration configuration, string key)
        => configuration.GetSection(key).GetChildren().Select(child => child.Value).OfType<string>();

    // An absolute http(s) address without query and fragment, no slash at the end
    private static string? Address(string? value, string at, List<string> errors)
    {
        if (value is null)
        {
            return null;
        }

        var isHttp = value.StartsWith("http://", StringComparison.Ordinal) || value.StartsWith("https://", StringComparison.Ordinal);
        if (!isHttp || !Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.UserInfo.Length > 0)
        {
            errors.Add($"{at}: '{value}' is not an address of the form http://host/path or https://host/path, without a query.");
            return null;
        }

        return value.TrimEnd('/');
    }

    private static string? Origin(string value, List<string> errors)
    {
        if (value == AnyOrigin)
        {
            return value;
        }

        var origin = value.TrimEnd('/');
        if (origin.Contains('*', StringComparison.Ordinal))
        {
            return SubdomainPattern(origin, value, errors);
        }

        if (origin != "null" && (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || uri.AbsolutePath != "/" || uri.Query.Length > 0))
        {
            errors.Add($"AllowedOrigins: '{value}' is not an origin of the form https://host or https://host:port.");
            return null;
        }

        return origin;
    }

    // The star stands for one label, the leftmost, of a domain of two labels or more
    private static string? SubdomainPattern(string origin, string value, List<string> errors)
    {
        var mark = origin.IndexOf(SubdomainMark, StringComparison.Ordinal);
        var written = mark < 0 ? null : string.Concat(origin.AsSpan(0, mark), "://x.", origin.AsSpan(mark + SubdomainMark.Length));
        if (written is null
            || written.Contains('*', StringComparison.Ordinal)
            || !Uri.TryCreate(written, UriKind.Absolute, out var uri)
            || uri.AbsolutePath != "/"
            || uri.Query.Length > 0
            || uri.UserInfo.Length > 0
            || uri.HostNameType != UriHostNameType.Dns
            || uri.Host.Count(character => character == '.') < 2)
        {
            errors.Add($"AllowedOrigins: '{value}' is not a pattern of the form https://*.clinic.example or https://*.clinic.example:port. "
                + "The star stands for the leftmost label of a host, and '*' alone allows every origin.");
            return null;
        }

        return origin;
    }

    // 00:00:00 switches the timeout off
    private static TimeSpan? Timeout(string? value, string at, List<string> errors)
    {
        if (value is null)
        {
            return null;
        }

        if (!TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var timeout) || timeout < TimeSpan.Zero)
        {
            errors.Add($"{at}: '{value}' is not a time span of the form hh:mm:ss.");
            return null;
        }

        return timeout == TimeSpan.Zero ? System.Threading.Timeout.InfiniteTimeSpan : timeout;
    }

    private static X509Certificate2Collection? Authority(string file, string at, List<string> errors)
    {
        try
        {
            var certificates = new X509Certificate2Collection();
            certificates.ImportFromPemFile(file);
            if (certificates.Count == 0)
            {
                certificates.Add(X509CertificateLoader.LoadCertificateFromFile(file));
            }

            return certificates;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            errors.Add($"{at}: the file '{file}' cannot be read as a certificate ({e.GetType().Name}).");
            return null;
        }
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]*$")]
    private static partial Regex UpstreamName();

    [GeneratedRegex("^[0-9A-F]{64}$")]
    private static partial Regex Sha256();
}
