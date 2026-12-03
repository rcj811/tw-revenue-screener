using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TwScreener.Core;

/// <summary>某月份的股價（月底收盤、月最高、月最低）</summary>
public record MonthPrice(int Year, int Month, decimal Close, decimal High, decimal Low)
{
    public int Key => Year * 100 + Month;
}

/// <summary>個股歷史股價（FinMind 日資料，免金鑰）整理成每月收盤，快取 12 小時</summary>
public class PriceHistoryService
{
    static readonly HttpClient Http = new(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(40) };
    readonly string cacheDir;
    public PriceHistoryService(string cacheDir) { this.cacheDir = cacheDir; Directory.CreateDirectory(cacheDir); }

    public async Task<List<MonthPrice>> GetMonthlyAsync(string code, int years, CancellationToken ct)
    {
        var file = Path.Combine(cacheDir, $"px_{code}.json");
        List<MonthPrice>? cached = null;
        if (File.Exists(file))
        {
            try { cached = JsonSerializer.Deserialize<List<MonthPrice>>(File.ReadAllText(file)); } catch { }
            if (cached != null && DateTime.Now - File.GetLastWriteTime(file) < TimeSpan.FromHours(12)) return cached;
        }
        try
        {
            var url = $"https://api.finmindtrade.com/api/v4/data?dataset=TaiwanStockPrice&data_id={Uri.EscapeDataString(code)}&start_date={DateTime.Today.AddYears(-years):yyyy-MM-01}";
            var list = ParseMonthly(await Http.GetStringAsync(url, ct));
            if (list.Count > 0) File.WriteAllText(file, JsonSerializer.Serialize(list));
            return list.Count > 0 ? list : cached ?? list;
        }
        catch when (cached != null && !ct.IsCancellationRequested) { return cached; } // 連不上時用舊資料
    }

    public static List<MonthPrice> ParseMonthly(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("status", out var st) && st.GetInt32() != 200)
            throw new Exception(root.TryGetProperty("msg", out var msg) ? msg.GetString() : "FinMind 回應錯誤");
        var days = new List<(DateTime D, decimal C, decimal H, decimal L)>();
        foreach (var e in root.GetProperty("data").EnumerateArray())
        {
            if (!DateTime.TryParse(e.GetProperty("date").GetString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)) continue;
            decimal N(string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : 0m;
            var c = N("close");
            if (c <= 0) continue; // 停牌日
            days.Add((d, c, N("max"), N("min")));
        }
        return days.GroupBy(x => x.D.Year * 100 + x.D.Month).OrderBy(g => g.Key)
            .Select(g =>
            {
                var last = g.OrderBy(x => x.D).Last();
                return new MonthPrice(g.Key / 100, g.Key % 100, last.C, g.Max(x => x.H > 0 ? x.H : x.C), g.Min(x => x.L > 0 ? x.L : x.C));
            }).ToList();
    }
}
