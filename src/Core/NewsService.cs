using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace TwScreener.Core;

public record NewsItem(string Title, string Link, string Source, DateTime? Published);

/// <summary>Stale=true 表示這次更新失敗，顯示的是之前暫存的新聞</summary>
public record NewsResult(List<NewsItem> Items, DateTime FetchedAt, bool Stale, string? Error);

/// <summary>個股新聞：Google 新聞 RSS（繁體中文、台灣）</summary>
public static class NewsService
{
    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var c = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36");
        return c;
    }

    public static string FeedUrl(string query) =>
        "https://news.google.com/rss/search?q=" + Uri.EscapeDataString(query) + "&hl=zh-TW&gl=TW&ceid=TW:zh-Hant";

    /// <summary>新聞快取多久後重新抓取</summary>
    public static TimeSpan CacheTtl { get; set; } = TimeSpan.FromMinutes(10);
    /// <summary>磁碟快取資料夾（null = 只用記憶體）</summary>
    public static string? CacheDir { get; set; }

    record CacheFile(DateTime FetchedAt, List<NewsItem> Items);

    /// <summary>
    /// 取得個股近期新聞（新到舊）。10 分鐘內讀暫存（記憶體＋磁碟）；超過才重新抓。
    /// 來源：Google 新聞，失敗（例如 429 查詢太頻繁）改用 Bing 新聞；都失敗時用舊的暫存並標示為舊資料。
    /// </summary>
    public static async Task<NewsResult> GetAsync(string code, string name, CancellationToken ct, bool forceRefresh = false)
    {
        var cached = ReadCache(code);
        if (!forceRefresh && cached != null && DateTime.Now - cached.FetchedAt < CacheTtl)
            return new NewsResult(cached.Items, cached.FetchedAt, false, null);

        var shortName = name.Replace("*", "").Replace("-KY", "").Replace("-創", "").Trim();
        var errors = new List<string>();
        List<NewsItem>? items = null;
        try
        {
            items = await FetchAsync(FeedUrl($"{shortName} {code}"), ct);
            if (items.Count < 5)
            {
                var more = await FetchAsync(FeedUrl($"{shortName} 股"), ct);
                items = items.Concat(more).ToList();
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested) { errors.Add("Google：" + Short(ex)); items = null; }
        if (items == null || items.Count == 0)
        {
            try { items = await FetchAsync(BingUrl($"{shortName} {code}"), ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { errors.Add("Bing：" + Short(ex)); }
        }
        if (items == null || items.Count == 0)
        {
            if (cached != null) return new NewsResult(cached.Items, cached.FetchedAt, true, string.Join("；", errors));
            if (errors.Count > 0) throw new Exception(string.Join("；", errors));
            items = new();
        }
        items = items.GroupBy(i => i.Title).Select(g => g.First())
                     .OrderByDescending(i => i.Published ?? DateTime.MinValue).Take(40).ToList();
        var fetchedAt = DateTime.Now;
        WriteCache(code, new CacheFile(fetchedAt, items));
        return new NewsResult(items, fetchedAt, false, null);
    }

    static string Short(Exception ex) => ex is HttpRequestException h && h.StatusCode != null ? $"HTTP {(int)h.StatusCode.Value}" : ex.Message;

    static readonly Dictionary<string, CacheFile> Mem = new();

    static CacheFile? ReadCache(string code)
    {
        lock (Mem) if (Mem.TryGetValue(code, out var m)) return m;
        if (CacheDir == null) return null;
        try
        {
            var f = Path.Combine(CacheDir, $"news_{code}.json");
            if (!File.Exists(f)) return null;
            var c = JsonSerializer.Deserialize<CacheFile>(File.ReadAllText(f));
            if (c != null) lock (Mem) Mem[code] = c;
            return c;
        }
        catch { return null; }
    }

    static void WriteCache(string code, CacheFile c)
    {
        lock (Mem) Mem[code] = c;
        if (CacheDir == null) return;
        try { Directory.CreateDirectory(CacheDir); File.WriteAllText(Path.Combine(CacheDir, $"news_{code}.json"), JsonSerializer.Serialize(c)); } catch { }
    }

    public static string BingUrl(string query) =>
        "https://www.bing.com/news/search?q=" + Uri.EscapeDataString(query) + "&format=rss&setlang=zh-TW&cc=TW";

    /// <summary>不顯示的新聞來源</summary>
    public static readonly string[] ExcludedSources = { "cmoney", "股市爆料同學會" };

    static bool IsExcluded(string source, string url, string title) =>
        ExcludedSources.Any(x => source.Contains(x, StringComparison.OrdinalIgnoreCase)
                              || url.Contains(x, StringComparison.OrdinalIgnoreCase)
                              || title.EndsWith(x, StringComparison.OrdinalIgnoreCase));

    static async Task<List<NewsItem>> FetchAsync(string url, CancellationToken ct)
    {
        var xml = await Http.GetStringAsync(url, ct);
        return Parse(xml);
    }

    public static List<NewsItem> Parse(string xml)
    {
        var list = new List<NewsItem>();
        var doc = XDocument.Parse(xml);
        foreach (var it in doc.Descendants("item"))
        {
            var title = (string?)it.Element("title") ?? "";
            var link = (string?)it.Element("link") ?? "";
            var srcEl = it.Element("source") ?? it.Elements().FirstOrDefault(e => e.Name.LocalName == "Source");
            var source = (string?)srcEl ?? "";
            var srcUrl = (string?)srcEl?.Attribute("url") ?? "";
            if (IsExcluded(source, srcUrl, title)) continue;
            DateTime? pub = ParseDate((string?)it.Element("pubDate"));
            // Google 標題格式「標題 - 來源」，去掉重複的來源
            if (source.Length > 0 && title.EndsWith(" - " + source)) title = title[..^(source.Length + 3)];
            if (title.Length > 0 && link.StartsWith("http")) list.Add(new NewsItem(title.Trim(), link, source, pub));
        }
        return list;
    }

    /// <summary>解析 RSS 時間（RFC 1123），忽略星期幾以免來源資料不一致而解析失敗</summary>
    public static DateTime? ParseDate(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        int comma = s.IndexOf(',');
        if (comma >= 0 && comma <= 4) s = s[(comma + 1)..].Trim();
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var st = System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AllowWhiteSpaces;
        s = s.Replace(" GMT", " +0000").Replace(" UTC", " +0000");
        if (DateTimeOffset.TryParseExact(s, new[] { "d MMM yyyy HH:mm:ss zzz", "d MMM yyyy HH:mm:ss zzzz", "d MMM yyyy HH:mm zzz" }, inv, st, out var d))
            return d.LocalDateTime;
        s = s.Replace(" +0000", "");
        if (DateTimeOffset.TryParse(s, inv, st, out d)) return d.LocalDateTime;
        return null;
    }

    public static string Ago(DateTime? t)
    {
        if (t == null) return "";
        var span = DateTime.Now - t.Value;
        if (span.TotalMinutes < 60) return $"{Math.Max(1, (int)span.TotalMinutes)} 分鐘前";
        if (span.TotalHours < 24) return $"{(int)span.TotalHours} 小時前";
        if (span.TotalDays < 7) return $"{(int)span.TotalDays} 天前";
        return t.Value.ToString("yyyy/MM/dd");
    }
}
