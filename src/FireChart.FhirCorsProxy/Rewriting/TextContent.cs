namespace FireChart.FhirCorsProxy.Rewriting;

internal static class TextContent
{
    // application/fhir+json, application/json, application/xml, text/html, a form: what an address can be read in
    public static bool IsText(string? mediaType, string? contentEncoding)
        => !string.IsNullOrEmpty(mediaType)
           && string.IsNullOrEmpty(contentEncoding)
           && (mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
               || mediaType.Contains("json", StringComparison.OrdinalIgnoreCase)
               || mediaType.Contains("xml", StringComparison.OrdinalIgnoreCase)
               || mediaType.Contains("x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase));
}
