using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Configuration;
using PeFi.Proxy;
using Xunit;

namespace PeFi.Proxy.Tests;

public class TlsCertificateSelectorTests
{
    [Fact]
    public async Task FromDirectory_ReloadsCertificatesWhenFilesChange()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"pefi-tls-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);

        try
        {
            var initialThumbprint = WriteCertificate(directory);
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Tls:Directory"] = directory
                })
                .Build();

            using var selector = TlsCertificateSelector.FromDirectory(configuration.GetSection("Tls"));
            var initialCertificate = selector.Select("renewal.example.test");
            Assert.NotNull(initialCertificate);
            Assert.Equal(initialThumbprint, initialCertificate.Thumbprint);

            var expectedThumbprint = WriteCertificate(directory);
            var timeout = DateTime.UtcNow.AddSeconds(10);

            while (DateTime.UtcNow < timeout)
            {
                if (selector.Select("renewal.example.test")?.Thumbprint == expectedThumbprint)
                    return;

                await Task.Delay(200);
            }

            Assert.Equal(expectedThumbprint, selector.Select("renewal.example.test")?.Thumbprint);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string WriteCertificate(string directory)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=renewal.example.test",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        var subjectAlternativeNames = new SubjectAlternativeNameBuilder();
        subjectAlternativeNames.AddDnsName("renewal.example.test");
        request.CertificateExtensions.Add(subjectAlternativeNames.Build());

        using var certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddMinutes(-1),
            DateTimeOffset.UtcNow.AddDays(1));

        File.WriteAllText(Path.Combine(directory, "privkey.pem"), rsa.ExportPkcs8PrivateKeyPem());
        var certificatePath = Path.Combine(directory, "fullchain.pem");
        File.WriteAllText(certificatePath, certificate.ExportCertificatePem());
        using var loadedCertificate = X509Certificate2.CreateFromPemFile(certificatePath, Path.Combine(directory, "privkey.pem"));
        return loadedCertificate.Thumbprint;
    }
}
