using System.Security.Cryptography;

namespace Asswipe.Shared.Network.Accounts;

/// <summary>A server's long-lived identity: a key pair made on first start and kept with its data.</summary>
public sealed class ServerKey
{
    private readonly ECDsa _key;

    public byte[] PublicKey => _key.ExportSubjectPublicKeyInfo();

    private ServerKey(ECDsa key) => _key = key;

    /// <summary>A damaged file throws: a new key would make every client refuse this server.</summary>
    public static ServerKey LoadOrCreate(string path)
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        if (File.Exists(path)) key.ImportPkcs8PrivateKey(File.ReadAllBytes(path), out _);
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var file = new FileStream(path, options);
            file.Write(key.ExportPkcs8PrivateKey());
        }
        return new ServerKey(key);
    }

    public byte[] Sign(byte[] data) => _key.SignData(data, HashAlgorithmName.SHA256);

    public static bool Verify(byte[] publicKey, byte[] data, byte[] signature)
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(publicKey, out _);
            return key.VerifyData(data, signature, HashAlgorithmName.SHA256);
        }
        catch (CryptographicException) { return false; }
    }
}
