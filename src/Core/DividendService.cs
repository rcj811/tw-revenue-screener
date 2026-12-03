using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TwScreener.Core;

/// <summary>個股歷年股利（FinMind 開放資料，免金鑰），依盈餘所屬年度加總（季配息合併為一年）</summary>
public class DividendService
{
    static readonly HttpClient Http = new(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(30) };
    readonly string cacheDir;

    public DividendService(string cacheDir) { this.cacheDir = cacheDir; Directory.CreateDirectory(cacheDir); }

    public async Task<List<DividendYear>> GetAsync(string code, CancellationToken ct)
    {
        var file = Path.Combine(cacheDir, $"div_{code}.json");
        if (File.Exists(file) && DateTime.Now - File.GetLastWriteTime(file) < TimeSpan.FromDays(1))
        {
            try { return JsonSerializer.Deserialize<List<DividendYear>>(File.ReadAllText(file)) ?? new(); } catch { }
        }
        var url = $"https://api.finmindtrade.com/api/v4/data?dataset=TaiwanStockDividend&data_id={Uri.EscapeDataString(code)}&start_date={DateTime.Today.Year - 9}-01-01";
        string json;
        try { json = await Http.GetStringAsync(url, ct); }
        catch (Exception) when (File.Exists(file) && !ct.IsCancellationRequested)
        {
            return JsonSerializer.Deserialize<List<DividendYear>>(File.ReadAllText(file)) ?? new(); // 離線時用舊資料
        }
        var list = Parse(json);
        File.WriteAllText(file, JsonSerializer.Serialize(list), Encoding.UTF8);
        return list;
    }

    static readonly Regex YearRe = new(@"^(\d{2,3})", RegexOptions.Compiled);

    public static List<DividendYear> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("status", out var st) && st.GetInt32() != 200)
            throw new Exception(root.TryGetProperty("msg", out var msg) ? msg.GetString() : "FinMind 回應錯誤");
        var acc = new SortedDictionary<int, (decimal Cash, decimal Stock)>();
        foreach (var e in root.GetProperty("data").EnumerateArray())
        {
            var ys = e.TryGetProperty("year", out var yv) ? yv.GetString() ?? "" : "";
            var m = YearRe.Match(ys);
            if (!m.Success) continue;
            int year = int.Parse(m.Groups[1].Value) + 1911; // 民國 → 西元（盈餘所屬年度）
            decimal D(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : 0m;
            var cash = D("CashEarningsDistribution") + D("CashStatutorySurplus");
            var stock = D("StockEarningsDistribution") + D("StockStatutorySurplus");
            acc.TryGetValue(year, out var cur);
            acc[year] = (cur.Cash + cash, cur.Stock + stock);
        }
        return acc.Select(kv => new DividendYear(kv.Key, Math.Round(kv.Value.Cash, 4), Math.Round(kv.Value.Stock, 4))).ToList();
    }
}
