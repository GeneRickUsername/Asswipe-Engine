using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Asswipe.Shared.Network.Messages;

namespace Asswipe.Shared.Network.Accounts;

public sealed record Credentials(bool Register, string Username, string Password);

/// <summary>
/// Gets a username and password to the server unreadable by anyone in between. Each side makes a one-time ECDH key, and
/// the credentials are sealed with AES-GCM under the key they share. The server signs its one-time key with its
/// <see cref="ServerKey"/>, which the client remembers (<see cref="KnownServers"/>), so another machine can't stand in
/// for a server it has seen. Only the login is encrypted, not gameplay.
/// </summary>
public static class LoginChannel
{
    private const int NonceSize = 12, TagSize = 16;
    private static readonly byte[] Purpose = Encoding.ASCII.GetBytes("asswipe-login-v1");

    public static ECDiffieHellman NewExchange() => ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

    public static AccountHelloMessage Hello(ServerKey server, ECDiffieHellman exchange)
    {
        byte[] oneTime = exchange.PublicKey.ExportSubjectPublicKeyInfo();
        return new AccountHelloMessage { IdentityKey = server.PublicKey, ExchangeKey = oneTime, Signature = server.Sign(oneTime) };
    }

    /// <summary>Client side. Null if the hello is not signed by the identity key it carries.</summary>
    public static AccountLoginMessage? Seal(AccountHelloMessage hello, Credentials credentials)
    {
        if (!ServerKey.Verify(hello.IdentityKey, hello.ExchangeKey, hello.Signature)) return null;
        using var exchange = NewExchange();
        byte[] mine = exchange.PublicKey.ExportSubjectPublicKeyInfo();
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(credentials);
        var login = new AccountLoginMessage
        {
            ExchangeKey = mine,
            Nonce = RandomNumberGenerator.GetBytes(NonceSize),
            Sealed = new byte[plain.Length],
            Tag = new byte[TagSize],
        };
        using var aes = new AesGcm(SharedKey(exchange, hello.ExchangeKey, hello.ExchangeKey, mine), TagSize);
        aes.Encrypt(login.Nonce, plain, login.Sealed, login.Tag);
        return login;
    }

    /// <summary>Server side. Null if the message was changed or wasn't sealed for this exchange.</summary>
    public static Credentials? Open(ECDiffieHellman exchange, AccountLoginMessage login)
    {
        if (login.Nonce.Length != NonceSize || login.Tag.Length != TagSize) return null;
        try
        {
            byte[] mine = exchange.PublicKey.ExportSubjectPublicKeyInfo();
            byte[] plain = new byte[login.Sealed.Length];
            using var aes = new AesGcm(SharedKey(exchange, login.ExchangeKey, mine, login.ExchangeKey), TagSize);
            aes.Decrypt(login.Nonce, login.Sealed, login.Tag, plain);
            var credentials = JsonSerializer.Deserialize<Credentials>(plain);
            return credentials is { Username: not null, Password: not null } ? credentials : null;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException) { return null; }
    }

    private static byte[] SharedKey(ECDiffieHellman mine, byte[] theirs, byte[] serverPublic, byte[] clientPublic)
    {
        using var other = ECDiffieHellman.Create();
        other.ImportSubjectPublicKeyInfo(theirs, out _);
        return mine.DeriveKeyFromHash(other.PublicKey, HashAlgorithmName.SHA256, null, [.. Purpose, .. serverPublic, .. clientPublic]);
    }
}
