using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace TwScreener.Core;

public class PriceInfo
{
    public decimal? Close { get; set; }
    public decimal? PE { get; set; }
    public decimal? Yield { get; set; }
    public decimal? PB { get; set; }
}

/// <summary>從證交所/櫃買中心 OpenAPI 取最新收盤價、本益比、殖利率、股價淨值比</summary>
public static class PriceSource
{
    public const string TwseQuote = "https://openapi.twse.com.tw/v1/exchangeReport/STOCK_DAY_ALL";
    public const string TwsePe = "https://openapi.twse.com.tw/v1/exchangeReport/BWIBBU_ALL";
    public const string TpexQuote = "https://www.tpex.org.tw/openapi/v1/tpex_mainboard_daily_close_quotes";
    public const string TpexPe = "https://www.tpex.org.tw/openapi/v1/tpex_mainboard_peratio_analysis";

    static readonly string[] CodeKeys = { "Code", "SecuritiesCompanyCode", "證券代號", "股票代號" };
    static readonly string[] CloseKeys = { "ClosingPrice", "Close", "收盤價" };
    static readonly string[] PeKeys = { "PEratio", "PriceEarningRatio", "本益比" };
    static readonly string[] YieldKeys = { "DividendYield", "YieldRatio", "殖利率(%)", "殖利率" };
    static readonly string[] PbKeys = { "PBratio", "PriceBookRatio", "股價淨值比" };

    public static async Task FillAsync(Dictionary<string, PriceInfo> dict, Func<string, Task<string?>> fetch)
    {
        foreach (var url in new[] { TwseQuote, TpexQuote, TwsePe, TpexPe })
        {
            var json = await fetch(url);
            if (string.IsNullOrWhiteSpace(json)) continue;
            JsonDocument doc;
            try { doc = JsonDocument.Parse(json); } catch { continue; }
            using (doc)
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Array) continue;
                foreach (var e in doc.RootElement.EnumerateArray())
                {
                    var code = Get(e, CodeKeys)?.Trim();
                    if (string.IsNullOrEmpty(code)) continue;
                    if (!dict.TryGetValue(code, out var p)) dict[code] = p = new PriceInfo();
                    p.Close ??= Pos(Get(e, CloseKeys));
                    p.PE ??= Pos(Get(e, PeKeys));
                    p.Yield ??= Pos(Get(e, YieldKeys));
                    p.PB ??= Pos(Get(e, PbKeys));
                }
            }
        }
    }

    static decimal? Pos(string? s) => s == null ? null : MopsParser.Num(s) is decimal d && d > 0 ? d : null;

    public static string? Get(JsonElement e, string[] keys)
    {
        foreach (var k in keys)
            if (e.TryGetProperty(k, out var v)) return v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString();
        return null;
    }
}
