namespace FireChart.FhirCorsProxy.Settings;

internal sealed class ProxySettingsException : Exception
{
    public ProxySettingsException()
        : this([])
    {
    }

    public ProxySettingsException(string message)
        : this([message])
    {
    }

    public ProxySettingsException(string message, Exception innerException)
        : base(message, innerException)
    {
        Errors = [message];
    }

    public ProxySettingsException(IReadOnlyList<string> errors)
        : base("The configuration of the proxy is wrong:" + string.Concat(errors.Select(error => Environment.NewLine + "  - " + error)))
    {
        Errors = errors;
    }

    public IReadOnlyList<string> Errors { get; }
}
