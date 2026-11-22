using System.IO;
using System.Text;

namespace HarnessProxy.Core;

public sealed record ClientHelloInfo(string? ServerName, byte[] RawBytes, string RandomKey);

/// <summary>
/// 读取 TLS ClientHello 并解析 SNI（只读取明文握手头，不解密任何流量）。
/// </summary>
public static class TlsSniParser
{
    private const int MaxHelloSize = 64 * 1024;

    public static async Task<ClientHelloInfo> ReadClientHelloAsync(Stream s, CancellationToken ct)
    {
        var raw = new MemoryStream();
        var handshake = new MemoryStream();
        int? handshakeLength = null;

        while (true)
        {
            var header = await UpstreamConnector.ReadExactAsync(s, 5, ct);
            raw.Write(header);

            if (header[0] != 0x16) // Handshake
                throw new InvalidDataException(header[0] == (byte)'G' || header[0] == (byte)'P' || header[0] == (byte)'C'
                    ? "收到明文 HTTP 请求（非 TLS）"
                    : "不是 TLS 握手数据");

            int recLen = (header[3] << 8) | header[4];
            if (recLen == 0 || recLen > 18432) throw new InvalidDataException("TLS 记录长度无效");

            var body = await UpstreamConnector.ReadExactAsync(s, recLen, ct);
            raw.Write(body);
            handshake.Write(body);

            if (handshakeLength is null && handshake.Length >= 4)
            {
                var hb = handshake.GetBuffer();
                if (hb[0] != 0x01) throw new InvalidDataException("首个握手消息不是 ClientHello");
                handshakeLength = (hb[1] << 16) | (hb[2] << 8) | hb[3];
                if (handshakeLength > MaxHelloSize) throw new InvalidDataException("ClientHello 过大");
            }

            if (handshakeLength is not null && handshake.Length >= handshakeLength + 4) break;
            if (raw.Length > MaxHelloSize) throw new InvalidDataException("ClientHello 过大");
        }

        var data = handshake.ToArray();
        var (sni, random) = Parse(data.AsSpan(4, handshakeLength!.Value));
        return new ClientHelloInfo(sni, raw.ToArray(), random);
    }

    private static (string? Sni, string Random) Parse(ReadOnlySpan<byte> hello)
    {
        int p = 0;
        Need(hello, p, 2 + 32);
        p += 2; // client_version
        var random = Convert.ToHexString(hello.Slice(p, 32));
        p += 32;

        Need(hello, p, 1);
        int sessionIdLen = hello[p];
        p += 1 + sessionIdLen;

        Need(hello, p, 2);
        int cipherLen = (hello[p] << 8) | hello[p + 1];
        p += 2 + cipherLen;

        Need(hello, p, 1);
        int compLen = hello[p];
        p += 1 + compLen;

        if (p + 2 > hello.Length) return (null, random); // 无扩展

        int extTotal = (hello[p] << 8) | hello[p + 1];
        p += 2;
        int end = Math.Min(hello.Length, p + extTotal);

        while (p + 4 <= end)
        {
            int type = (hello[p] << 8) | hello[p + 1];
            int len = (hello[p + 2] << 8) | hello[p + 3];
            p += 4;
            if (p + len > end) break;

            if (type == 0x0000) // server_name
            {
                var ext = hello.Slice(p, len);
                int q = 2; // server_name_list length
                while (q + 3 <= ext.Length)
                {
                    int nameType = ext[q];
                    int nameLen = (ext[q + 1] << 8) | ext[q + 2];
                    q += 3;
                    if (q + nameLen > ext.Length) break;
                    if (nameType == 0)
                        return (Encoding.ASCII.GetString(ext.Slice(q, nameLen)).ToLowerInvariant(), random);
                    q += nameLen;
                }
            }
            p += len;
        }
        return (null, random);
    }

    private static void Need(ReadOnlySpan<byte> s, int p, int n)
    {
        if (p + n > s.Length) throw new InvalidDataException("ClientHello 数据不完整");
    }
}
