using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace TwScreener.Core;

public record NewsItem(string Title, string Link, string Source, DateTime? Published);

/// <summary>個股新聞：Google 新聞 RSS（繁體中文、台灣）</summary>
public static class NewsService
{
    static readonly HttpClient Http = CreateClient();
    static readonly Dictionary<string, (DateTime At, List<NewsItem> Items)> Cache = new();

    static HttpClient CreateClient()
    {
        var c = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36");
        return c;
    }

    public static string FeedUrl(string query) =>
        "https://news.google.com/rss/search?q=" + Uri.EscapeDataString(query) + "&hl=zh-TW&gl=TW&ceid=TW:zh-Hant";

    /// <summary>取得個股近期新聞（新到舊），10 分鐘內同一檔重複查詢走記憶體快取</summary>
    public static async Task<List<NewsItem>> GetAsync(string code, string name, CancellationToken ct)
    {
        lock (Cache)
            if (Cache.TryGetValue(code, out var c) && DateTime.Now - c.At < TimeSpan.FromMinutes(10)) return c.Items;

        var shortName = name.Replace("*", "").Replace("-KY", "").Replace("-創", "").Trim();
        var items = await FetchAsync($"{shortName} {code}", ct);
        if (items.Count < 5)
        {
            // 代號+名稱太少時，只用名稱加「股」再查一次
            var more = await FetchAsync($"{shortName} 股", ct);
            items = items.Concat(more).GroupBy(i => i.Title).Select(g => g.First()).ToList();
        }
        items = items.OrderByDescending(i => i.Published ?? DateTime.MinValue).Take(40).ToList();
        lock (Cache) Cache[code] = (DateTime.Now, items);
        return items;
    }

    /// <summary>不顯示的新聞來源</summary>
    public static readonly string[] ExcludedSources = { "cmoney", "股市爆料同學會" };

    static bool IsExcluded(string source, string url, string title) =>
        ExcludedSources.Any(x => source.Contains(x, StringComparison.OrdinalIgnoreCase)
                              || url.Contains(x, StringComparison.OrdinalIgnoreCase)
                              || title.EndsWith(x, StringComparison.OrdinalIgnoreCase));

    public static void Invalidate(string code) { lock (Cache) Cache.Remove(code); }

    static async Task<List<NewsItem>> FetchAsync(string query, CancellationToken ct)
    {
        var xml = await Http.GetStringAsync(FeedUrl(query), ct);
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
            var source = (string?)it.Element("source") ?? "";
            var srcUrl = (string?)it.Element("source")?.Attribute("url") ?? "";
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
