using System.Net;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using FarmInventory.Shared;

[SupportedOSPlatform("windows")]
sealed class ManagedHost : IDisposable
{
    public const int Port = 5443;
    readonly Mutex instance;
    public X509Certificate2 Certificate { get; }
    public PairingProfile Pairing { get; }

    sealed record Identity(string Certificate, string ViewerKey, string EditorKey);

    public static ManagedHost? Start(WebApplicationBuilder builder)
    {
        var installation = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "installation.txt"));
        if (installation.Length != 2 || installation[0] != "Primary")
            return null;

        var mutex = new Mutex(true, @"Local\PartsShed.MobileServer", out bool owner);
        if (!owner)
        {
            mutex.Dispose();
            return null;
        }

        try
        {
            return new ManagedHost(builder, installation[1], mutex);
        }
        catch
        {
            mutex.Dispose();
            throw;
        }
    }

    ManagedHost(WebApplicationBuilder builder, string sqlServer, Mutex mutex)
    {
        instance = mutex;
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FarmPartsInventory");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "mobile-identity.dat");
        Identity identity;
        if (File.Exists(path))
        {
            identity = JsonSerializer.Deserialize<Identity>(ProtectedData.Unprotect(
                File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser))
                ?? throw new InvalidDataException("The Parts Shed mobile identity is invalid.");
        }
        else
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=Parts Shed", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
                new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName("localhost");
            names.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(names.Build());
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
            identity = new Identity(Convert.ToBase64String(certificate.Export(X509ContentType.Pkcs12)),
                Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(identity),
                    null, DataProtectionScope.CurrentUser));
                File.Move(temporary, path);
            }
            finally { File.Delete(temporary); }
        }

        Certificate = X509CertificateLoader.LoadPkcs12(Convert.FromBase64String(identity.Certificate), null,
            X509KeyStorageFlags.UserKeySet);
        Pairing = new PairingProfile($"https://127.0.0.1:{Port}", identity.ViewerKey, identity.EditorKey,
            Certificate.GetCertHashString(HashAlgorithmName.SHA256));
        builder.Configuration["Inventory:SqlServer"] = sqlServer;
        builder.Configuration["Inventory:AccessKey"] = identity.ViewerKey;
        builder.Configuration["Inventory:EditKey"] = identity.EditorKey;
        builder.WebHost.ConfigureKestrel(server => server.ListenAnyIP(Port, listener => listener.UseHttps(Certificate)));
    }

    public void Dispose()
    {
        Certificate.Dispose();
        instance.Dispose();
    }
}
