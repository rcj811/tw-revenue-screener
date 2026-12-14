using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace TwScreener.Core;

public class Preset
{
    public string Name { get; set; } = "";
    public ScreenCriteria Criteria { get; set; } = new();
}

public class AppSettings
{
    public int HistoryMonths { get; set; } = 36;
    public float FontSize { get; set; } = 9.5f;
    /// <summary>資料（營收、EPS、日線、新聞…）存放的資料夾；空白 = 預設位置</summary>
    public string DataDir { get; set; } = "";
    public BacktestSettings Backtest { get; set; } = new();
    /// <summary>內建策略版本；程式新增內建策略時，舊設定檔自動補上（不會加回使用者刪掉的舊策略）</summary>
    public int PresetsVersion { get; set; }
    public const int CurrentPresetsVersion = 2;
    public bool HighlightTop10 { get; set; } = true;
    public int EpsQuarters { get; set; } = 12;
    public bool DownloadPrices { get; set; } = true;
    /// <summary>EPS 成長率以歸屬母公司淨利計算（排除增資、股票股利、減資的影響）</summary>
    public bool GrowthByNetIncome { get; set; } = true;
    public ScreenCriteria Current { get; set; } = new();
    public List<Preset> Presets { get; set; } = new();
    public List<string> Watchlist { get; set; } = new();
    public string SortColumn { get; set; } = "YoY";
    public bool SortDescending { get; set; } = true;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TwRevenueScreener", "settings.json");

    static readonly JsonSerializerOptions Opt = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static AppSettings Load(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            if (File.Exists(path))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path, Encoding.UTF8), Opt);
                if (s != null)
                {
                    if (s.Presets.Count == 0) s.Presets = BuiltInPresets();
                    else if (s.PresetsVersion < CurrentPresetsVersion)
                        foreach (var p in BuiltInPresets().Where(p => p.Criteria.UseTech3 && !s.Presets.Any(x => x.Name == p.Name)))
                            s.Presets.Add(p); // v2 新增：技術面策略
                    s.PresetsVersion = CurrentPresetsVersion;
                    return s;
                }
            }
        }
        catch { }
        return new AppSettings { Presets = BuiltInPresets(), PresetsVersion = CurrentPresetsVersion };
    }

    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, Opt), Encoding.UTF8);
    }

    public static List<Preset> BuiltInPresets() => new()
    {
        new Preset { Name = "營收高成長（年增≥20%、連3月年增≥10%）", Criteria = new ScreenCriteria
            { UseYoY = true, YoYMin = 20, UseYoYMax = true, YoYMax = 500, UseStreak = true, StreakMonths = 3, StreakYoYMin = 10 } },
        new Preset { Name = "營收創12個月新高", Criteria = new ScreenCriteria
            { UseYoY = true, YoYMin = 10, UseStreak = false, UseHigh = true, HighMonths = 12, UseRevenueMin = true, RevenueMinYi = 1 } },
        new Preset { Name = "營收創24月新高＋連3月年增＞5%（小型成長股）", Criteria = new ScreenCriteria
            { UseYoY = false, UseHigh = true, HighMonths = 24, UseStreak = true, StreakMonths = 3, StreakYoYMin = 5,
              UseAvg3 = true, AvgMonths = 3, Avg3Min = 10, UseRevenueMin = true, RevenueMinYi = 1 } },
        new Preset { Name = "營收＋EPS 雙成長", Criteria = new ScreenCriteria
            { UseYoY = true, YoYMin = 15, UseStreak = false, UseCumYoY = true, CumYoYMin = 10,
              UseQEpsYoY = true, QEpsYoYMin = 20, UseEps4QYoY = true, Eps4QYoYMin = 15 } },
        new Preset { Name = "成長加速（年增率比上月高且月增）", Criteria = new ScreenCriteria
            { UseYoY = true, YoYMin = 10, UseStreak = false, UseYoYAccel = true, UseMoM = true, MoMMin = 0 } },
        new Preset { Name = "成長且價格合理（PEG≤1）", Criteria = new ScreenCriteria
            { UseYoY = true, YoYMin = 10, UseStreak = false, UseEps4QYoY = true, Eps4QYoYMin = 20, UsePegMax = true, PegMax = 1 } },
        new Preset { Name = "MACD 翻正＋布林開口＋站上 20 日線（技術面三條件）", Criteria = new ScreenCriteria
            { UseYoY = false, UseStreak = false, UseTech3 = true } },
        new Preset { Name = "營收成長＋技術面三條件", Criteria = new ScreenCriteria
            { UseYoY = true, YoYMin = 10, UseYoYMax = true, YoYMax = 500, UseStreak = false, UseTech3 = true } },
        new Preset { Name = "EPS 連續 3 季年增", Criteria = new ScreenCriteria
            { UseYoY = false, UseStreak = false, UseEpsStreak = true, EpsStreakQuarters = 3, UseQEps = true, QEpsMin = 0.3m } },
    };
}

public static class CsvExporter
{
    public static void Export(string path, IEnumerable<StockMetrics> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", Columns.Select(c => c.Header)));
        foreach (var r in rows)
            sb.AppendLine(string.Join(",", Columns.Select(c => Esc(c.Format(r)))));
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true)); // BOM 讓 Excel 正確顯示中文
    }

    static string Esc(string s) => s.Contains(',') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    public record Col(string Key, string Header, Func<StockMetrics, string> Format);

    static string D(decimal? d, string fmt = "0.00") => d?.ToString(fmt, CultureInfo.InvariantCulture) ?? "";

    public static readonly List<Col> Columns = new()
    {
        new("Code", "代號", r => r.Code),
        new("Name", "名稱", r => r.Name),
        new("TechText", "技術訊號", r => r.TechText),
        new("Market", "市場", r => r.Market),
        new("Industry", "產業", r => r.Industry),
        new("DataMonth", "資料月份", r => $"{r.DataMonth / 100}/{r.DataMonth % 100:00}"),
        new("Revenue", "當月營收(百萬)", r => D(r.Revenue / 1000m, "0.0")),
        new("MoM", "月增率%", r => D(r.MoM)),
        new("YoY", "年增率%", r => D(r.YoY)),
        new("CumYoY", "累計年增%", r => D(r.CumYoY)),
        new("Avg3YoY", "近3月平均年增%", r => D(r.Avg3YoY)),
        new("YoYPositiveStreak", "連續年增月數", r => r.YoYPositiveStreak.ToString()),
        new("HighMonths", "創N月新高", r => r.HighMonths.ToString()),
        new("Ttm12YoY", "近12月營收年增%", r => D(r.Ttm12YoY)),
        new("EpsQuarterLabel", "EPS季別", r => r.EpsQuarterLabel ?? ""),
        new("QEps", "單季EPS", r => D(r.QEps)),
        new("QEpsYoY", "單季EPS年增%", r => r.QEpsYoYTurn ? "轉盈" : D(r.QEpsYoY)),
        new("QEpsQoQ", "單季EPS季增%", r => r.QEpsQoQTurn ? "轉盈" : D(r.QEpsQoQ)),
        new("Eps4Q", "近四季EPS", r => D(r.Eps4Q)),
        new("Eps4QYoY", "近四季EPS年增%", r => r.Eps4QYoYTurn ? "轉盈" : D(r.Eps4QYoY)),
        new("ShareChange", "股本變動%", r => D(r.ShareChange, "0.0")),
        new("EpsYoYStreak", "EPS連續年增季數", r => r.EpsYoYStreak.ToString()),
        new("YearEps", "年度EPS", r => r.LastFullYear == null ? "" : $"{D(r.YearEps)}({r.LastFullYear})"),
        new("YearEpsGrowth", "年度EPS成長%", r => r.YearEpsTurn ? "轉盈" : D(r.YearEpsGrowth)),
        new("Close", "收盤價", r => D(r.Close)),
        new("PE", "本益比", r => D(r.PE)),
        new("PEG", "PEG", r => D(r.PEG)),
        new("Yield", "殖利率%", r => D(r.Yield)),
        new("PB", "股價淨值比", r => D(r.PB)),
    };
}

public static class Sorter
{
    /// <summary>依欄位排序，空值永遠排在最後</summary>
    public static List<StockMetrics> Sort(IEnumerable<StockMetrics> rows, string key, bool desc)
    {
        if (key == "TechText") key = "TechScore"; // 技術訊號依強度排序
        var prop = typeof(StockMetrics).GetProperty(key);
        if (prop == null) return rows.ToList();
        // 空字串視同空值，一律排最後
        var withVal = rows.Select(r => (r, v: prop.GetValue(r) is string str && str.Length == 0 ? null : prop.GetValue(r))).ToList();
        var nonNull = withVal.Where(x => x.v != null).ToList();
        var nulls = withVal.Where(x => x.v == null).Select(x => x.r);
        IEnumerable<StockMetrics> sorted = desc
            ? nonNull.OrderByDescending(x => (IComparable)x.v!).Select(x => x.r)
            : nonNull.OrderBy(x => (IComparable)x.v!).Select(x => x.r);
        return sorted.Concat(nulls).ToList();
    }
}
