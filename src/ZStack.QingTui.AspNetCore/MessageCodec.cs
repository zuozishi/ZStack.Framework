using System.Security.Cryptography;
using System.Text;

namespace ZStack.QingTui.AspNetCore;

/// <summary>按目标部署的回调协议提取签名原文并解密已通过签名校验的密文。</summary>
public interface IQingTuiMessageCodec
{
    /// <summary>提取 POST 签名使用的密文原文，默认把完整请求体视为 UTF-8 字符串。</summary>
    string ReadCiphertext(ReadOnlyMemory<byte> requestBody) => new UTF8Encoding(false, true).GetString(requestBody.Span);

    /// <summary>解密并校验封装，返回 GET 验证明文或 POST 的消息 JSON。解密失败时抛出异常。</summary>
    string Decrypt(string ciphertext, bool isChallenge);
}

/// <summary>
/// 仅适用于已确认采用 Base64(IV + AES-CBC 密文)、PKCS7 填充、UTF-8 明文的部署。
/// 使用每条消息开头的 16 字节 IV。其他格式请实现 <see cref="IQingTuiMessageCodec"/>。
/// </summary>
public sealed class QingTuiAesCbcMessageCodec : IQingTuiMessageCodec
{
    private readonly byte[] _key;

    /// <summary>传入消息服务器配置的 Base64 AES 密钥。</summary>
    public QingTuiAesCbcMessageCodec(string base64Key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(base64Key);
        _key = Convert.FromBase64String(base64Key);
        if (_key.Length is not (16 or 24 or 32))
        {
            throw new ArgumentException("AES 密钥长度无效。", nameof(base64Key));
        }
    }

    /// <inheritdoc/>
    public string Decrypt(string ciphertext, bool isChallenge)
    {
        var bytes = Convert.FromBase64String(ciphertext);
        if (bytes.Length < 32 || bytes.Length % 16 != 0)
        {
            throw new CryptographicException();
        }
        using var aes = Aes.Create();
        aes.Key = _key;
        var plaintext = aes.DecryptCbc(bytes.AsSpan(16), bytes.AsSpan(0, 16), PaddingMode.PKCS7);
        try
        {
            return new UTF8Encoding(false, true).GetString(plaintext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }
}
