using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace PeFi.Proxy;

public sealed class TlsCertificateSelector
    : IDisposable
{
    private const string SubjectAlternativeNameOid = "2.5.29.17";
    private static readonly Regex DnsNameRegex = new(@"DNS Name=(?<host>[^\r\n,]+)", RegexOptions.Compiled);
    private static readonly TimeSpan ReloadDelay = TimeSpan.FromSeconds(1);

    private readonly object _sync = new();
    private readonly List<X509Certificate2> _loadedCertificates;
    private CertificateSet _certificates;
    private FileSystemWatcher? _fileWatcher;
    private Timer? _reloadTimer;
    private bool _disposed;

    private TlsCertificateSelector(CertificateSet certificates)
    {
        _certificates = certificates;
        _loadedCertificates = certificates.LoadedCertificates.ToList();
    }

    public bool HasCertificates => Volatile.Read(ref _certificates).DefaultCertificate is not null;

    public X509Certificate2? Select(string? serverName)
    {
        var certificates = Volatile.Read(ref _certificates);
        X509Certificate2? certificate = null;

        if (!string.IsNullOrWhiteSpace(serverName))
        {
            var normalizedServerName = NormalizeHost(serverName);

            if (!certificates.HostCertificates.TryGetValue(normalizedServerName, out certificate))
            {
                var wildcardServerName = "*." + string.Join('.', normalizedServerName.Split('.').Skip(1));
                
                if (!certificates.HostCertificates.TryGetValue(wildcardServerName, out certificate))
                {
                    Console.WriteLine($"No TLS certificate found for server name '{serverName}' (normalized: '{normalizedServerName}', wildcard: '{wildcardServerName}').");
                }
            }
        }

        certificate ??= certificates.DefaultCertificate;

        Console.WriteLine($"TLS certificate selected for server name '{serverName}': {(certificate != null ? certificate.Subject : "none")}.");

        return certificate;
    }

    public static TlsCertificateSelector FromDirectory(IConfiguration tlsSection)
    {
        var certificateDirectoryPath = tlsSection.GetValue<string>("Directory");
        Console.WriteLine($"Certificate Directory Path {certificateDirectoryPath}");

        var selector = new TlsCertificateSelector(LoadCertificates(certificateDirectoryPath));
        if (!string.IsNullOrWhiteSpace(certificateDirectoryPath) && Directory.Exists(certificateDirectoryPath))
        {
            selector.StartWatching(certificateDirectoryPath);
        }

        return selector;
    }

    private static CertificateSet LoadCertificates(string? certificateDirectoryPath)
    {
        var hostCertificates = new Dictionary<string, X509Certificate2>(StringComparer.OrdinalIgnoreCase);
        var loadedCertificates = new List<X509Certificate2>();
        X509Certificate2? defaultCertificate = null;

        if (string.IsNullOrWhiteSpace(certificateDirectoryPath) || !Directory.Exists(certificateDirectoryPath))
            return new CertificateSet(hostCertificates, defaultCertificate, loadedCertificates);

        Console.WriteLine($"Certificate Directory Path {certificateDirectoryPath} - exists");

        try
        {
            var certificatePaths = Directory.EnumerateFiles(certificateDirectoryPath, "*", SearchOption.AllDirectories)
                .Where(path => Path.GetFileName(path).Equals("fullchain.pem", StringComparison.OrdinalIgnoreCase));

            foreach (var certificatePath in certificatePaths)
            {
                Console.WriteLine($" loading  {certificatePath}");

                X509Certificate2 certificate;
                try
                {
                    certificate = LoadCertificate(certificatePath)
                        ?? throw new InvalidOperationException($"Unsupported TLS certificate file '{certificatePath}'.");
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(
                        $"Unable to load TLS certificate from directory path '{certificatePath}'.",
                        ex);
                }

                loadedCertificates.Add(certificate);
                defaultCertificate ??= certificate;

                foreach (var host in GetCertificateHosts(certificate))
                    hostCertificates[NormalizeHost(host)] = certificate;
            }

            return new CertificateSet(hostCertificates, defaultCertificate, loadedCertificates);
        }
        catch
        {
            foreach (var certificate in loadedCertificates)
                certificate.Dispose();
            throw;
        }
    }

    private static X509Certificate2? LoadCertificate(string certificatePath)
    {
        var fileName = Path.GetFileName(certificatePath);
        var directory = Path.GetDirectoryName(certificatePath);

        if (!fileName.Equals("fullchain.pem", StringComparison.OrdinalIgnoreCase))
            return null;

        var effectiveKeyPath = Path.Combine(directory!, "privkey.pem");
        Console.WriteLine($"Loading PEM certificate with separate key file: cert={certificatePath}, key={effectiveKeyPath}");
        var certificate = X509Certificate2.CreateFromPemFile(certificatePath, effectiveKeyPath);

        if (!certificate.HasPrivateKey)
        {
            certificate.Dispose();
            throw new InvalidOperationException(
                $"TLS certificate '{certificatePath}' was loaded without a private key. " +
                "For PEM certificates, configure the matching key file via Tls:Certificates:*:KeyPath or place a matching .key file alongside the .pem file.");
        }

        return certificate;
    }

    private void StartWatching(string certificateDirectoryPath)
    {
        _reloadTimer = new Timer(ReloadCertificates, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _fileWatcher = new FileSystemWatcher(certificateDirectoryPath)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
        };
        _fileWatcher.Changed += OnCertificateFilesChanged;
        _fileWatcher.Created += OnCertificateFilesChanged;
        _fileWatcher.Deleted += OnCertificateFilesChanged;
        _fileWatcher.Renamed += OnCertificateFileRenamed;
        _fileWatcher.Error += OnFileWatcherError;
        _fileWatcher.EnableRaisingEvents = true;
        Console.WriteLine($"Watching TLS certificate directory '{certificateDirectoryPath}' for changes.");
    }

    private void OnCertificateFilesChanged(object sender, FileSystemEventArgs e) => ScheduleReload();

    private void OnCertificateFileRenamed(object sender, RenamedEventArgs e) => ScheduleReload();

    private void OnFileWatcherError(object sender, ErrorEventArgs e)
    {
        Console.Error.WriteLine($"TLS certificate file watcher error: {e.GetException()}");
        ScheduleReload();
    }

    private void ScheduleReload()
    {
        lock (_sync)
        {
            if (!_disposed)
                _reloadTimer?.Change(ReloadDelay, Timeout.InfiniteTimeSpan);
        }
    }

    private void ReloadCertificates(object? state)
    {
        lock (_sync)
        {
            if (_disposed)
                return;

            CertificateSet reloadedCertificates;
            try
            {
                reloadedCertificates = LoadCertificates(_fileWatcher!.Path);
                if (reloadedCertificates.LoadedCertificates.Count == 0)
                {
                    DisposeCertificates(reloadedCertificates.LoadedCertificates);
                    Console.Error.WriteLine("TLS certificate reload found no certificates; keeping the currently loaded certificates.");
                    return;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Unable to reload TLS certificates; keeping the currently loaded certificates. {ex}");
                return;
            }

            _loadedCertificates.AddRange(reloadedCertificates.LoadedCertificates);
            Volatile.Write(ref _certificates, reloadedCertificates);
            Console.WriteLine($"Reloaded {reloadedCertificates.LoadedCertificates.Count} TLS certificate(s).");
        }
    }

    private static string NormalizeHost(string host) => host.Trim().TrimEnd('.').ToLowerInvariant();

    private static void DisposeCertificates(IEnumerable<X509Certificate2> certificates)
    {
        foreach (var certificate in certificates)
            certificate.Dispose();
    }

    private static IEnumerable<string> GetCertificateHosts(X509Certificate2 certificate)
    {
        var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var dnsName = certificate.GetNameInfo(X509NameType.DnsName, false);
        if (!string.IsNullOrWhiteSpace(dnsName))
            hosts.Add(dnsName);

        var subjectAlternativeName = certificate.Extensions[SubjectAlternativeNameOid];
        if (subjectAlternativeName is null)
            return hosts;

        if (subjectAlternativeName is X509SubjectAlternativeNameExtension typedSubjectAlternativeName)
        {
            foreach (var host in typedSubjectAlternativeName.EnumerateDnsNames())
            {
                if (!string.IsNullOrWhiteSpace(host))
                    hosts.Add(host);
            }

            return hosts;
        }

        var matches = DnsNameRegex.Matches(subjectAlternativeName.Format(true));
        foreach (Match match in matches)
        {
            var host = match.Groups["host"].Value.Trim();
            if (!string.IsNullOrWhiteSpace(host))
                hosts.Add(host);
        }

        return hosts;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;

            _disposed = true;
            _fileWatcher?.Dispose();
            _reloadTimer?.Dispose();
            DisposeCertificates(_loadedCertificates);
            _loadedCertificates.Clear();
        }
    }

    private sealed record CertificateSet(
        IReadOnlyDictionary<string, X509Certificate2> HostCertificates,
        X509Certificate2? DefaultCertificate,
        IReadOnlyCollection<X509Certificate2> LoadedCertificates);

    public sealed class TlsCertificateConfiguration
    {
        public string? Path { get; set; }
        public string? Password { get; set; }
        public string? KeyPath { get; set; }
        public string[]? Hosts { get; set; }
    }
}
