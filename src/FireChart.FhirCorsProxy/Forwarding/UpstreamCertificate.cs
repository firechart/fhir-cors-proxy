using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FireChart.FhirCorsProxy.Settings;

namespace FireChart.FhirCorsProxy.Forwarding;

// How the certificate of one upstream server is checked: pinned, by the authority of the installation, else by the system roots
internal static partial class UpstreamCertificate
{
    public static RemoteCertificateValidationCallback Check(UpstreamSettings upstream, ILogger log)
        => (_, certificate, chain, errors) =>
        {
            var refusal = Refusal(upstream, certificate, chain, errors);
            if (refusal is null)
            {
                return true;
            }

            Refused(log, upstream.Name, refusal);
            return false;
        };

    private static string? Refusal(UpstreamSettings upstream, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (certificate is null)
        {
            return "the server sent no certificate";
        }

        if (upstream.CertificateSha256 is not null)
        {
            return certificate.GetCertHashString(HashAlgorithmName.SHA256) == upstream.CertificateSha256
                ? null
                : "the certificate is not the one of CertificateSha256";
        }

        if (upstream.CertificateAuthority is null)
        {
            return errors == SslPolicyErrors.None ? null : Describe(errors, chain);
        }

        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
        {
            return "the certificate is for another host name";
        }

        using var own = new X509Chain();
        own.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        own.ChainPolicy.CustomTrustStore.AddRange(upstream.CertificateAuthority);
        own.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        if (chain is not null)
        {
            foreach (var element in chain.ChainElements)
            {
                own.ChainPolicy.ExtraStore.Add(element.Certificate);
            }
        }

        using var leaf = new X509Certificate2(certificate);
        return own.Build(leaf) ? null : Describe(SslPolicyErrors.RemoteCertificateChainErrors, own);
    }

    private static string Describe(SslPolicyErrors errors, X509Chain? chain)
    {
        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
        {
            return "the certificate is for another host name";
        }

        var status = chain?.ChainStatus.Aggregate(X509ChainStatusFlags.NoError, (all, one) => all | one.Status) ?? X509ChainStatusFlags.NoError;
        if (status.HasFlag(X509ChainStatusFlags.NotTimeValid))
        {
            return "the certificate is expired or not valid yet";
        }

        return status.HasFlag(X509ChainStatusFlags.UntrustedRoot) || status.HasFlag(X509ChainStatusFlags.PartialChain)
            ? "the certificate is not issued by a trusted authority"
            : $"the certificate chain is not valid ({status})";
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Upstream '{Upstream}': the TLS certificate is refused, {Reason}")]
    private static partial void Refused(ILogger log, string upstream, string reason);
}
