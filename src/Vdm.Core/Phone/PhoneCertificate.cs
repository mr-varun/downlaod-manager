using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace Vdm.Core;

/// <summary>
/// The certificate that keeps the phone link private on a Wi-Fi other people use too. The phone is told once to trust
/// <see cref="Root"/>. The key that signed it is thrown away as soon as <see cref="Server"/> is signed, so trusting it
/// can never vouch for anything but this PC's own name.
/// </summary>
public sealed class PhoneCertificate : IDisposable
{
    /// <summary>iPhones refuse a certificate that is valid for longer than 825 days.</summary>
    private const int Days = 820;

    /// <summary>The PC's name on the local network, like "my-pc.local": Windows answers for it on every network.</summary>
    public string Host { get; }
    public X509Certificate2 Server { get; }
    /// <summary>What the phone installs (DER).</summary>
    public byte[] Root { get; }
    private readonly byte[] _pfx;

    private PhoneCertificate(string host, byte[] pfx, byte[] root)
    {
        (Host, _pfx, Root) = (host, pfx, root);
        // Windows can't use a key that is only in memory for HTTPS; this one is deleted again when it's disposed.
        Server = new X509Certificate2(pfx, (string?)null, X509KeyStorageFlags.UserKeySet);
    }

    public bool IsGoodFor(string host, DateTimeOffset now) =>
        string.Equals(Host, host, StringComparison.OrdinalIgnoreCase) && now >= Server.NotBefore && now < Server.NotAfter.AddDays(-7);

    public static PhoneCertificate Create(string host, DateTimeOffset now)
    {
        var (from, to) = (now.AddDays(-1), now.AddDays(Days));
        using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var ca = new CertificateRequest("CN=Saathi on " + host.Split('.')[0], rootKey, HashAlgorithmName.SHA256);
        ca.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        ca.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        var id = new X509SubjectKeyIdentifierExtension(ca.PublicKey, false);
        ca.CertificateExtensions.Add(id);
        using var root = ca.CreateSelfSigned(from, to);

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var r = new CertificateRequest("CN=" + host, key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(host);
        r.CertificateExtensions.Add(names.Build());
        r.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        r.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        r.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") /* web server */ }, false));
        r.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromSubjectKeyIdentifier(id));
        using var signed = r.Create(root, from, to, RandomNumberGenerator.GetBytes(16));
        using var full = signed.CopyWithPrivateKey(key);
        return new PhoneCertificate(host, full.Export(X509ContentType.Pfx), root.Export(X509ContentType.Cert));
    }

    /// <summary>Holds the server's private key: encrypt it before writing it to a file.</summary>
    public byte[] Save() => JsonSerializer.SerializeToUtf8Bytes(new Saved(Host, _pfx, Root));

    public static PhoneCertificate Load(byte[] saved)
    {
        var s = JsonSerializer.Deserialize<Saved>(saved) ?? throw new JsonException("empty");
        return new PhoneCertificate(s.Host, s.Pfx, s.Root);
    }

    private sealed record Saved(string Host, byte[] Pfx, byte[] Root);

    public void Dispose() => Server.Dispose();
}
