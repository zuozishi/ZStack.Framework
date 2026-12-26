using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ZStack.QingTui;

// 沿用已部署的 Redis 格式，关联数据绑定完整存储键，防止跨应用或凭据类型替换密文。
internal sealed class CredentialProtector(byte[] key)
{
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int HeaderSize = NonceSize + TagSize;

    public byte[] Protect(QingTuiCredential record, string name)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(record);
        try
        {
            byte[] data = new byte[HeaderSize + plain.Length];
            var nonce = data.AsSpan(0, NonceSize);
            RandomNumberGenerator.Fill(nonce);
            using var cipher = new AesGcm(key, TagSize);
            cipher.Encrypt(nonce, plain, data.AsSpan(HeaderSize), data.AsSpan(NonceSize, TagSize), Encoding.UTF8.GetBytes(name));
            return data;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public QingTuiCredential Unprotect(byte[]? data, string name)
    {
        if (data is null || data.Length < HeaderSize)
            throw new InvalidOperationException("轻推凭据记录损坏。");
        byte[] plain = new byte[data.Length - HeaderSize];
        try
        {
            using var cipher = new AesGcm(key, TagSize);
            cipher.Decrypt(data.AsSpan(0, NonceSize), data.AsSpan(HeaderSize), data.AsSpan(NonceSize, TagSize),
                plain, Encoding.UTF8.GetBytes(name));
            return JsonSerializer.Deserialize<QingTuiCredential>(plain)
                ?? throw new InvalidOperationException("轻推凭据记录为空。");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }
}
