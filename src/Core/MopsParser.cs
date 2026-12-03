using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace TwScreener.Core;

/// <summary>解析公開資訊觀測站(舊版 mopsov)的 HTML 報表</summary>
public static class MopsParser
{
    static readonly Regex RowOrIndustry = new(@"產業別：\s*([^<]+)|<tr[^>]*>(.*?)</tr>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Cell = new(@"<t([dh])[^>]*>(.*?)</t\1>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex IndustryRe = new(@"產業別：\s*([^<]+)", RegexOptions.Compiled);
    static readonly Regex Tag = new(@"<[^>]+>", RegexOptions.Compiled);
    static readonly Regex CodeRe = new(@"^[0-9A-Z]{4,6}$", RegexOptions.Compiled);

    public static string Clean(string html) =>
        WebUtility.HtmlDecode(Tag.Replace(html, "")).Replace(' ', ' ').Trim();

    public static decimal? Num(string s)
    {
        s = s.Replace(",", "").Trim();
        if (s.Length == 0 || s == "-" || s == "--" || s == "N/A") return null;
        return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    static List<string> Cells(string rowHtml, out bool hasTh)
    {
        var list = new List<string>();
        hasTh = false;
        foreach (Match c in Cell.Matches(rowHtml))
        {
            if (c.Groups[1].Value.Equals("h", StringComparison.OrdinalIgnoreCase)) hasTh = true;
            list.Add(Clean(c.Groups[2].Value));
        }
        return list;
    }

    /// <summary>解析月營收統計表 t21sc03_{民國年}_{月}_{0|1}.html</summary>
    public static List<MonthlyRevenue> ParseRevenue(string html, int year, int month, string market)
    {
        var result = new List<MonthlyRevenue>();
        string industry = "";
        foreach (Match m in RowOrIndustry.Matches(html))
        {
            if (m.Groups[1].Success) { industry = m.Groups[1].Value.Trim(); continue; }
            var im = IndustryRe.Match(m.Groups[2].Value);
            if (im.Success) { industry = Clean(im.Groups[1].Value); continue; }
            var cells = Cells(m.Groups[2].Value, out var hasTh);
            if (hasTh || cells.Count < 10) continue;
            var code = cells[0].Trim();
            if (!CodeRe.IsMatch(code)) continue;
            var rev = Num(cells[2]);
            if (rev == null) continue;
            result.Add(new MonthlyRevenue
            {
                Code = code, Name = cells[1].Trim(), Market = market, Industry = industry,
                Year = year, Month = month, Revenue = rev.Value,
                PrevMonthRevenue = Num(cells[3]), LastYearRevenue = Num(cells[4]),
                MoM = Round(Num(cells[5])), YoY = Round(Num(cells[6])),
                CumRevenue = Num(cells[7]), CumLastYear = Num(cells[8]), CumYoY = Round(Num(cells[9])),
                Note = cells.Count > 10 ? cells[10].Trim() : "",
            });
        }
        return result;
    }

    static decimal? Round(decimal? d) => d == null ? null : Math.Round(d.Value, 2);

    /// <summary>解析綜合損益表彙總表 ajax_t163sb04，取「基本每股盈餘」(該年度累計)</summary>
    public static List<QuarterEps> ParseEps(string html, int year, int quarter, string market)
    {
        var result = new List<QuarterEps>();
        var seen = new HashSet<string>();
        // 一份報表內有多個表格（一般業、銀行業、證券業、保險業…），欄位不同，各自找 EPS 欄
        var tables = html.Split(new[] { "<table" }, StringSplitOptions.None);
        foreach (var t in tables)
        {
            int epsIdx = -1, niIdx = -1;
            foreach (Match m in RowOrIndustry.Matches(t))
            {
                if (!m.Groups[2].Success) continue;
                var cells = Cells(m.Groups[2].Value, out var hasTh);
                if (hasTh)
                {
                    int i = cells.FindIndex(c => c.Contains("每股盈餘"));
                    if (i >= 0) epsIdx = i;
                    int n = cells.FindIndex(c => c.StartsWith("淨利") && c.Contains("歸屬於母公司業主"));
                    if (n >= 0) niIdx = n;
                    continue;
                }
                if (epsIdx < 0 || cells.Count <= epsIdx) continue;
                var code = cells[0].Trim();
                if (!CodeRe.IsMatch(code) || !seen.Add(code)) continue;
                var eps = Num(cells[epsIdx]);
                if (eps == null) continue;
                result.Add(new QuarterEps { Code = code, Name = cells[1].Trim(), Market = market, Year = year, Quarter = quarter, CumEps = eps.Value,
                    CumNetIncome = niIdx >= 0 && cells.Count > niIdx ? Num(cells[niIdx]) : null });
            }
        }
        return result;
    }
}
