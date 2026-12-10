using System.Security.Cryptography;
using System.Text;

namespace Strom;

/// <summary>P5 and P6: secrets sealed in their cells with AES-256-GCM, under the newest of the server's keys, and unsealed with any of them.</summary>
/// <remarks>A sealed value consists of the key's id, the nonce, the encrypted JSON of the secret, and the tag. The id identifies what a key sealed, so that it can be sealed again or forgotten.</remarks>
internal sealed class Sealing : IDisposable
{
    private const int IdLength = 4, NonceLength = 12, TagLength = 16;

    private readonly (byte[] Id, AesGcm Aes)[] _keys;

    /// <param name="keys">The newest first.</param>
    public Sealing(IReadOnlyList<byte[]> keys)
    {
        if (keys.Count == 0 || keys.Any(k => k.Length != 32))
            throw new ArgumentException("A server has one or more 256-bit keys.", nameof(keys));
        _keys = [.. keys.Select(k => (SHA256.HashData(k)[..IdLength], new AesGcm(k, TagLength)))];
    }

    /// <summary>The name of the newest key's check value, among the store's own values.</summary>
    public string Newest => NameOf(_keys[0].Id);

    public static string NameOf(byte[] id) => "Key." + Convert.ToHexStringLower(id);

    public static byte[] IdOf(string name) => Convert.FromHexString(name.AsSpan("Key.".Length));

    /// <summary>What a cell's secret is bound to: the node's 16 bytes, the property's name and the key. No name contains the zero byte that separates them.</summary>
    public static byte[] Cell(Uuid node, string property, string key)
    {
        var bytes = new byte[16 + Encoding.UTF8.GetByteCount(property) + 1 + Encoding.UTF8.GetByteCount(key)];
        node.WriteBytes(bytes);
        var end = 16 + Encoding.UTF8.GetBytes(property, bytes.AsSpan(16));
        Encoding.UTF8.GetBytes(key, bytes.AsSpan(end + 1));
        return bytes;
    }

    /// <summary>With the newest key.</summary>
    public byte[] Seal(string json, ReadOnlySpan<byte> boundTo)
    {
        var plain = Encoding.UTF8.GetBytes(json);
        var sealedValue = new byte[IdLength + NonceLength + plain.Length + TagLength];
        var (id, aes) = _keys[0];
        id.CopyTo(sealedValue, 0);
        var nonce = sealedValue.AsSpan(IdLength, NonceLength);
        RandomNumberGenerator.Fill(nonce);
        aes.Encrypt(nonce, plain, sealedValue.AsSpan(IdLength + NonceLength, plain.Length), sealedValue.AsSpan(^TagLength), boundTo);
        return sealedValue;
    }

    /// <returns>Null: none of the keys unseals it, because it was sealed with another key, altered, or bound to another cell.</returns>
    public string? Open(byte[] sealedValue, ReadOnlySpan<byte> boundTo)
    {
        if (sealedValue.Length < IdLength + NonceLength + TagLength)
            return null;
        var plain = new byte[sealedValue.Length - IdLength - NonceLength - TagLength];
        foreach (var (_, aes) in _keys)
        {
            try
            {
                aes.Decrypt(sealedValue.AsSpan(IdLength, NonceLength), sealedValue.AsSpan(IdLength + NonceLength, plain.Length), sealedValue.AsSpan(^TagLength), plain, boundTo);
                return Encoding.UTF8.GetString(plain);
            }
            catch (CryptographicException)
            {
            }
        }
        return null;
    }

    /// <summary>The newest key's check value: an empty value, sealed and bound to its name, which only that key unseals.</summary>
    public byte[] Check() => Seal("", Encoding.UTF8.GetBytes(Newest));

    /// <summary>Whether one of the keys unseals the check value of that name.</summary>
    public bool Opens(string name, byte[] check) => Open(check, Encoding.UTF8.GetBytes(name)) is not null;

    public void Dispose()
    {
        foreach (var (_, aes) in _keys)
            aes.Dispose();
    }
}
