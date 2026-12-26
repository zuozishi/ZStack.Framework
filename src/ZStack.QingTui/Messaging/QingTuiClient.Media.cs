using System.Net.Http.Headers;

namespace ZStack.QingTui;

/// <summary>上传媒体文件的用途。</summary>
public enum QingTuiMediaType
{
    /// <summary>JPEG 或 PNG 图片，最多 300 KiB。</summary>
    Image,
    /// <summary>普通文件，最多 30 MiB。</summary>
    File
}

public sealed partial class QingTuiClient
{
    /// <summary>从当前位置上传媒体文件并返回可复用的媒体 ID。流由调用方持有。</summary>
    public async Task<string> UploadMediaAsync(QingTuiMediaType type, Stream stream, string fileName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        if (fileName is "." or ".." || fileName.Any(c => c is '/' or '\\' or '"' || char.IsControl(c)))
        {
            throw new ArgumentException("请提供不带路径的文件名。", nameof(fileName));
        }
        var (wireType, limit) = type switch
        {
            QingTuiMediaType.Image => ("image", 300 * 1024),
            QingTuiMediaType.File => ("file", 30 * 1024 * 1024),
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
        if (!stream.CanRead || (stream.CanSeek && stream.Length - stream.Position > limit))
        {
            throw new ArgumentException("无法读取媒体流或文件超过本次上传上限。", nameof(stream));
        }

        // 在请求发出前验证全部长度。不可定位的流最多读取上限再加一个字节。
        using var media = new MemoryStream();
        var buffer = new byte[64 * 1024];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var remaining = limit - (int)media.Length;
            int count = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, remaining + 1)), cancellationToken);
            if (count == 0)
                break;
            if (count > remaining)
                throw new ArgumentException("媒体文件超过上传上限。", nameof(stream));
            media.Write(buffer.AsSpan(0, count));
        }
        if (media.Length == 0)
            throw new ArgumentException("媒体文件为空。", nameof(stream));

        var mime = type == QingTuiMediaType.Image
            ? GetImageMediaType(fileName, media.GetBuffer().AsSpan(0, (int)media.Length))
            : "application/octet-stream";
        using var multipart = new MultipartFormDataContent();
        var file = new ByteArrayContent(media.GetBuffer(), 0, (int)media.Length);
        file.Headers.ContentType = new MediaTypeHeaderValue(mime);
        multipart.Add(file, "media", fileName);

        return await RequestAsync("media.upload", HttpMethod.Post, "/v1/media/upload", cancellationToken,
            static response => RequiredString(response, "media_id"), multipart,
            query: [new("type", wireType)], messageType: wireType);
    }

    private static string GetImageMediaType(string fileName, ReadOnlySpan<byte> content)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (extension is ".jpg" or ".jpeg" && content is [0xff, 0xd8, 0xff, ..])
            return "image/jpeg";
        if (extension == ".png" && content is [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, ..])
            return "image/png";
        throw new ArgumentException("图片格式必须为 JPG、JPEG 或 PNG，文件头须与扩展名匹配。", nameof(fileName));
    }
}
