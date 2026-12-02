using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;

namespace TwScreener.Core;

/// <summary>
/// 公開資訊觀測站(mopsov)只支援舊式 TLS_RSA 加密套件，新版 Windows 預設已停用，
/// 導致 Windows 內建 TLS 常出現 HandshakeFailure。此類別以 BouncyCastle 自行處理 TLS 作為備援。
/// </summary>
public static class BcHttps
{
    public record Response(int Status, Dictionary<string, string> Headers, byte[] Body);

    public static Task<Response> SendAsync(string url, string? postForm, string userAgent, TimeSpan timeout, CancellationToken ct) =>
        Task.Run(() => Send(url, postForm, userAgent, timeout), ct);

    static Response Send(string url, string? postForm, string userAgent, TimeSpan timeout)
    {
        var uri = new Uri(url);
        using var tcp = new TcpClient();
        if (!tcp.ConnectAsync(uri.Host, uri.Port).Wait(TimeSpan.FromSeconds(20)))
            throw new IOException("連線逾時：" + uri.Host);
        tcp.ReceiveTimeout = (int)timeout.TotalMilliseconds;
        tcp.SendTimeout = 30000;
        var protocol = new TlsClientProtocol(tcp.GetStream());
        try
        {
            protocol.Connect(new Client(uri.Host));
            var s = protocol.Stream;
            var body = postForm == null ? Array.Empty<byte>() : Encoding.ASCII.GetBytes(postForm);
            var sb = new StringBuilder();
            sb.Append(postForm == null ? "GET " : "POST ").Append(uri.PathAndQuery).Append(" HTTP/1.1\r\n");
            sb.Append("Host: ").Append(uri.Host).Append("\r\n");
            sb.Append("User-Agent: ").Append(userAgent).Append("\r\n");
            sb.Append("Accept: */*\r\nAccept-Encoding: gzip\r\nConnection: close\r\n");
            if (postForm != null)
                sb.Append("Content-Type: application/x-www-form-urlencoded\r\nContent-Length: ").Append(body.Length).Append("\r\n");
            sb.Append("\r\n");
            var head = Encoding.ASCII.GetBytes(sb.ToString());
            s.Write(head, 0, head.Length);
            if (body.Length > 0) s.Write(body, 0, body.Length);
            s.Flush();

            var ms = new MemoryStream();
            var buf = new byte[65536];
            try
            {
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    ms.Write(buf, 0, n);
                    if (IsComplete(ms)) break; // 伺服器可能不主動斷線，收齊就停止
                }
            }
            catch (TlsNoCloseNotifyException) { } // 伺服器沒送 close_notify 就斷線，資料已完整
            catch (IOException) when (IsComplete(ms)) { }
            return Parse(ms.ToArray());
        }
        finally
        {
            try { protocol.Close(); } catch { }
        }
    }

    /// <summary>依 Content-Length 或 chunked 結尾判斷回應是否已完整接收</summary>
    static bool IsComplete(MemoryStream ms)
    {
        var raw = ms.GetBuffer();
        int len = (int)ms.Length;
        int split = IndexOf(raw, new byte[] { 13, 10, 13, 10 }, 0, len);
        if (split < 0) return false;
        var head = Encoding.ASCII.GetString(raw, 0, split).ToLowerInvariant();
        int bodyLen = len - split - 4;
        var m = System.Text.RegularExpressions.Regex.Match(head, @"content-length:\s*(\d+)");
        if (m.Success) return bodyLen >= int.Parse(m.Groups[1].Value);
        if (head.Contains("transfer-encoding: chunked") || head.Contains("transfer-encoding:chunked"))
            return len >= 5 && raw[len - 5] == (byte)'0' && raw[len - 4] == 13 && raw[len - 3] == 10 && raw[len - 2] == 13 && raw[len - 1] == 10;
        return false;
    }

    static Response Parse(byte[] raw)
    {
        int split = IndexOf(raw, new byte[] { 13, 10, 13, 10 });
        if (split < 0) throw new IOException("HTTP 回應格式錯誤");
        var headerText = Encoding.ASCII.GetString(raw, 0, split);
        var lines = headerText.Split("\r\n");
        var statusParts = lines[0].Split(' ');
        int status = statusParts.Length > 1 && int.TryParse(statusParts[1], out var st) ? st : 0;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            int c = lines[i].IndexOf(':');
            if (c > 0) headers[lines[i][..c].Trim()] = lines[i][(c + 1)..].Trim();
        }
        var body = raw.AsSpan(split + 4).ToArray();
        if (headers.TryGetValue("Transfer-Encoding", out var te) && te.Contains("chunked", StringComparison.OrdinalIgnoreCase))
            body = Dechunk(body);
        if (headers.TryGetValue("Content-Encoding", out var ce) && ce.Contains("gzip", StringComparison.OrdinalIgnoreCase))
        {
            using var gz = new GZipStream(new MemoryStream(body), CompressionMode.Decompress);
            var o = new MemoryStream(); gz.CopyTo(o); body = o.ToArray();
        }
        return new Response(status, headers, body);
    }

    static byte[] Dechunk(byte[] data)
    {
        var o = new MemoryStream();
        int pos = 0;
        while (pos < data.Length)
        {
            int lineEnd = IndexOf(data, new byte[] { 13, 10 }, pos);
            if (lineEnd < 0) break;
            var sizeStr = Encoding.ASCII.GetString(data, pos, lineEnd - pos).Split(';')[0].Trim();
            if (!int.TryParse(sizeStr, System.Globalization.NumberStyles.HexNumber, null, out var size) || size == 0) break;
            pos = lineEnd + 2;
            o.Write(data, pos, Math.Min(size, data.Length - pos));
            pos += size + 2;
        }
        return o.ToArray();
    }

    static int IndexOf(byte[] data, byte[] pat, int start = 0, int length = -1)
    {
        int end = length < 0 ? data.Length : length;
        for (int i = start; i <= end - pat.Length; i++)
        {
            int j = 0;
            while (j < pat.Length && data[i + j] == pat[j]) j++;
            if (j == pat.Length) return i;
        }
        return -1;
    }

    class Client : DefaultTlsClient
    {
        readonly string host;
        public Client(string host) : base(new BcTlsCrypto(new SecureRandom())) { this.host = host; }

        protected override int[] GetSupportedCipherSuites() => TlsUtilities.GetSupportedCipherSuites(Crypto, new[]
        {
            CipherSuite.TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384,
            CipherSuite.TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256,
            CipherSuite.TLS_RSA_WITH_AES_256_GCM_SHA384,
            CipherSuite.TLS_RSA_WITH_AES_128_GCM_SHA256,
            CipherSuite.TLS_RSA_WITH_AES_256_CBC_SHA256,
            CipherSuite.TLS_RSA_WITH_AES_128_CBC_SHA256,
            CipherSuite.TLS_RSA_WITH_AES_256_CBC_SHA,
            CipherSuite.TLS_RSA_WITH_AES_128_CBC_SHA,
        });

        protected override ProtocolVersion[] GetSupportedVersions() => ProtocolVersion.TLSv12.Only();

        protected override IList<ServerName> GetSniServerNames() =>
            new List<ServerName> { new ServerName(NameType.host_name, Encoding.ASCII.GetBytes(host)) };

        public override TlsAuthentication GetAuthentication() => new Auth(host);
    }

    class Auth : TlsAuthentication
    {
        readonly string host;
        public Auth(string host) { this.host = host; }

        /// <summary>驗證伺服器憑證：主機名稱必須相符，並以 Windows 憑證存放區驗證憑證鏈</summary>
        public void NotifyServerCertificate(TlsServerCertificate serverCertificate)
        {
            var chain = serverCertificate.Certificate;
            if (chain == null || chain.IsEmpty) throw new TlsFatalAlert(AlertDescription.bad_certificate);
            var leaf = new X509Certificate2(chain.GetCertificateAt(0).GetEncoded());
            if (!leaf.MatchesHostname(host)) throw new TlsFatalAlert(AlertDescription.bad_certificate);
            using var x = new X509Chain();
            x.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            for (int i = 1; i < chain.Length; i++) x.ChainPolicy.ExtraStore.Add(new X509Certificate2(chain.GetCertificateAt(i).GetEncoded()));
            if (!x.Build(leaf)) throw new TlsFatalAlert(AlertDescription.bad_certificate);
        }

        public TlsCredentials GetClientCredentials(Org.BouncyCastle.Tls.CertificateRequest certificateRequest) => null!;
    }
}
