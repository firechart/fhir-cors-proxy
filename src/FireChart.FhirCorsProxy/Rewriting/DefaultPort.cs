namespace FireChart.FhirCorsProxy.Rewriting;

// https://host/fhir and https://host:443/fhir are one address, and so are http://host and http://host:80
internal static class DefaultPort
{
    // The same address written the other way, with the default port of its scheme or without it; null for an address with another port
    public static string? OtherForm(string address)
    {
        var schemeEnd = address.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd < 0)
        {
            return null;
        }

        var scheme = address[..schemeEnd];
        var port = scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ? "443" : scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ? "80" : null;
        if (port is null)
        {
            return null;
        }

        var start = schemeEnd + 3;
        var end = address.IndexOf('/', start);
        end = end < 0 ? address.Length : end;
        var authority = address.AsSpan(start, end - start);
        var colon = authority.LastIndexOf(':');

        // A colon inside the brackets is of an IPv6 address
        if (colon <= authority.LastIndexOf(']'))
        {
            return string.Concat(address.AsSpan(0, end), ":", port, address.AsSpan(end));
        }

        return authority[(colon + 1)..].SequenceEqual(port) ? string.Concat(address.AsSpan(0, start + colon), address.AsSpan(end)) : null;
    }

    public static IEnumerable<string> Forms(string address) => OtherForm(address) is { } other ? [address, other] : [address];
}
