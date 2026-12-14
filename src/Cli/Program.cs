using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TwScreener.Core;

// 自我測試：先用假資料驗證計算邏輯，再用真實資料跑完整流程
Console.OutputEncoding = Encoding.UTF8;
int fail = 0, pass = 0;
void Check(bool ok, string name, string detail = "")
{
    if (ok) { pass++; Console.WriteLine($"  [PASS] {name} {detail}"); }
    else { fail++; Console.WriteLine($"  [FAIL] {name} {detail}"); }
}

bool offlineOnly = args.Contains("--offline");

Console.WriteLine("== 1. 計算邏輯（假資料）==");
{
    // 公司 A：24 個月，營收每月 +5%，去年同月營收為今年的 1/1.3（年增 30%）
    var a = new List<MonthlyRevenue>();
    var d = new DateTime(2024, 11, 1);
    decimal rev = 1000;
    for (int i = 0; i < 24; i++, d = d.AddMonths(1))
    {
        a.Add(new MonthlyRevenue { Code = "1111", Name = "甲公司", Market = "上市", Industry = "半導體業", Year = d.Year, Month = d.Month,
            Revenue = rev, PrevMonthRevenue = rev / 1.05m, LastYearRevenue = Math.Round(rev / 1.3m, 4), CumYoY = 30 });
        rev = Math.Round(rev * 1.05m, 4);
    }
    // 公司 B：上櫃，最近月營收衰退，年增率 -10%
    var b = new List<MonthlyRevenue>();
    d = new DateTime(2024, 11, 1);
    for (int i = 0; i < 24; i++, d = d.AddMonths(1))
        b.Add(new MonthlyRevenue { Code = "2222", Name = "乙公司", Market = "上櫃", Industry = "食品工業", Year = d.Year, Month = d.Month,
            Revenue = 500 - i, PrevMonthRevenue = 501 - i, LastYearRevenue = Math.Round((500 - i) / 0.9m, 4), YoY = -10, MoM = -0.2m });
    // 公司 C：只有最近 3 個月年增 > 10%，之前衰退；當月營收創 24 個月新高
    var c = new List<MonthlyRevenue>();
    d = new DateTime(2024, 11, 1);
    for (int i = 0; i < 24; i++, d = d.AddMonths(1))
        c.Add(new MonthlyRevenue { Code = "3333", Name = "丙公司", Market = "上市", Industry = "電子零組件業", Year = d.Year, Month = d.Month,
            Revenue = i == 23 ? 900 : 300, YoY = i == 23 ? 25 : i >= 21 ? 15 : -5, MoM = i == 23 ? 200 : 0 });

    var revs = new Dictionary<string, List<MonthlyRevenue>> { ["1111"] = a, ["2222"] = b, ["3333"] = c };
    var eps = new Dictionary<string, Dictionary<(int Y, int Q), EpsPoint>>
    {
        // 甲：2024 單季 1,1,1,1 ；2025 單季 1.5,1.5,1.5,1.5；2026 單季 2,2,2（累計值）
        ["1111"] = new() { [(2024, 1)] = 1, [(2024, 2)] = 2, [(2024, 3)] = 3, [(2024, 4)] = 4,
                           [(2025, 1)] = 1.5m, [(2025, 2)] = 3, [(2025, 3)] = 4.5m, [(2025, 4)] = 6,
                           [(2026, 1)] = 2, [(2026, 2)] = 4, [(2026, 3)] = 6 },
        // 丙：2025Q3 單季 -0.5 → 2026Q3 單季 +0.3（虧轉盈）
        ["3333"] = new() { [(2025, 1)] = 0.1m, [(2025, 2)] = 0.2m, [(2025, 3)] = -0.3m, [(2025, 4)] = 0,
                           [(2026, 1)] = 0.2m, [(2026, 2)] = 0.4m, [(2026, 3)] = 0.7m },
    };
    var prices = new Dictionary<string, PriceInfo> { ["1111"] = new() { Close = 120, PE = 15 } };
    var ms = Screener.Compute(revs, eps, 202610, prices);
    var A = ms.First(x => x.Code == "1111"); var B = ms.First(x => x.Code == "2222"); var C = ms.First(x => x.Code == "3333");

    Check(ms.Count == 3, "三家公司皆有 2026/10 資料");
    Check(A.YoY == 30m, "年增率由去年同月營收計算", $"{A.YoY}");
    Check(A.MoM == 5m, "月增率由上月營收計算", $"{A.MoM}");
    Check(A.YoYPositiveStreak == 24, "連續年增月數", $"{A.YoYPositiveStreak}");
    Check(A.HighMonths == 24, "創 24 個月新高", $"{A.HighMonths}");
    Check(A.MoMStreak == 23, "營收連續月增月數", $"{A.MoMStreak}");
    Check(A.Avg3YoY == 30m, "近 3 月平均年增", $"{A.Avg3YoY}");
    Check(A.Ttm12YoY == 30m, "近 12 月營收年增", $"{A.Ttm12YoY}");
    Check(B.HighMonths == 1 && B.YoYPositiveStreak == 0, "衰退公司不算新高/年增");
    Check(C.YoYPositiveStreak == 3 && C.HighMonths == 24, "丙：連 3 月年增、創 24 月新高", $"{C.YoYPositiveStreak}/{C.HighMonths}");
    Check(Screener.YoYStreak(C.RevenueHistory, 10) == 3 && Screener.YoYStreak(C.RevenueHistory, 20) == 1, "年增門檻 10%/20% 的連續月數");
    Check(Screener.AvgYoY(C.RevenueHistory, 6) == 6.67m, "近 6 月平均年增", $"{Screener.AvgYoY(C.RevenueHistory, 6)}");

    Check(A.EpsQuarterLabel == "2026Q3" && A.QEps == 2m, "單季 EPS 由累計值推算", $"{A.EpsQuarterLabel} {A.QEps}");
    Check(A.QEpsYoY == 33.33m, "單季 EPS 年增率", $"{A.QEpsYoY}");
    Check(A.QEpsQoQ == 0m, "單季 EPS 季增率", $"{A.QEpsQoQ}");
    Check(A.Eps4Q == 7.5m, "近四季 EPS (1.5+2+2+2)", $"{A.Eps4Q}");
    Check(A.Eps4QYoY == 36.36m, "近四季 EPS 年增 (7.5 vs 5.5)", $"{A.Eps4QYoY}");
    Check(A.EpsYoYStreak == 7, "EPS 連續年增季數", $"{A.EpsYoYStreak}");
    Check(A.LastFullYear == 2025 && A.YearEps == 6m && A.YearEpsGrowth == 50m, "年度 EPS 與成長率", $"{A.YearEps} {A.YearEpsGrowth}");
    Check(C.QEps == 0.3m && C.QEpsYoY == null && C.QEpsYoYTurn, "虧轉盈判斷", $"{C.QEps} turn={C.QEpsYoYTurn}");
    Check(A.PE == 15m && A.PEG == Math.Round(15m / 36.36m, 2), "本益比與 PEG", $"{A.PE} {A.PEG}");
    Check(B.QEps == null && B.EpsQuarterLabel == null, "沒有 EPS 資料的公司欄位為空");

    // 條件篩選
    bool M(StockMetrics s, Action<ScreenCriteria> set) { var cr = new ScreenCriteria { UseYoY = false, UseStreak = false }; set(cr); return Screener.Match(s, cr); }
    Check(M(A, x => { x.UseYoY = true; x.YoYMin = 20; }) && !M(B, x => { x.UseYoY = true; x.YoYMin = 20; }), "條件：年增率 ≥ 20%");
    Check(M(A, x => { x.UseMoM = true; x.MoMMin = 3; }) && !M(B, x => { x.UseMoM = true; x.MoMMin = 0; }), "條件：月增率");
    Check(M(C, x => { x.UseStreak = true; x.StreakMonths = 3; x.StreakYoYMin = 10; }) && !M(C, x => { x.UseStreak = true; x.StreakMonths = 4; x.StreakYoYMin = 10; }), "條件：連續 N 月年增 ≥ X%");
    Check(M(C, x => { x.UseHigh = true; x.HighMonths = 24; }) && !M(B, x => { x.UseHigh = true; x.HighMonths = 2; }), "條件：創 N 月新高");
    Check(M(A, x => { x.UseAvg3 = true; x.AvgMonths = 6; x.Avg3Min = 25; }) && !M(C, x => { x.UseAvg3 = true; x.AvgMonths = 6; x.Avg3Min = 7; }), "條件：近 N 月平均年增");
    Check(M(A, x => { x.UseMoMStreak = true; x.MoMStreakMonths = 6; }) && !M(B, x => { x.UseMoMStreak = true; x.MoMStreakMonths = 1; }), "條件：營收連續月增");
    Check(M(C, x => x.UseYoYAccel = true) && !M(A, x => x.UseYoYAccel = true), "條件：年增率加速");
    Check(M(A, x => { x.UseRevenueMin = true; x.RevenueMinYi = 0.01m; }) && !M(A, x => { x.UseRevenueMin = true; x.RevenueMinYi = 1; }), "條件：營收 ≥ X 億");
    Check(M(A, x => { x.UseQEpsYoY = true; x.QEpsYoYMin = 30; }) && !M(A, x => { x.UseQEpsYoY = true; x.QEpsYoYMin = 40; }), "條件：單季 EPS 年增");
    Check(M(C, x => { x.UseQEpsYoY = true; x.QEpsYoYMin = 50; }) && !M(C, x => { x.UseQEpsYoY = true; x.QEpsYoYMin = 50; x.TurnaroundCountsAsGrowth = false; }), "條件：虧轉盈視為成長（可關閉）");
    Check(M(A, x => { x.UseEps4Q = true; x.Eps4QMin = 7; }) && !M(B, x => { x.UseEps4Q = true; x.Eps4QMin = 0; }), "條件：近四季 EPS");
    Check(M(A, x => { x.UseEpsStreak = true; x.EpsStreakQuarters = 4; }), "條件：EPS 連續年增季數");
    Check(M(A, x => { x.UseYearEpsGrowth = true; x.YearEpsGrowthMin = 50; }), "條件：年度 EPS 成長");
    Check(M(A, x => { x.UsePegMax = true; x.PegMax = 1; }) && !M(C, x => { x.UsePegMax = true; x.PegMax = 1; }), "條件：PEG ≤ 1");
    Check(M(A, x => { x.UsePeMax = true; x.PeMax = 20; }) && !M(A, x => { x.UsePeMax = true; x.PeMax = 10; }), "條件：本益比上限");
    Check(M(B, x => x.Market = 2) && !M(A, x => x.Market = 2), "條件：市場別");
    Check(M(A, x => x.IndustryKeyword = "半導體,光電") && !M(B, x => x.IndustryKeyword = "半導體"), "條件：產業關鍵字");
    Check(M(A, x => x.CodeOrNameKeyword = "甲") && M(A, x => x.CodeOrNameKeyword = "111"), "條件：代號/名稱搜尋");
    Check(Screener.Match(A, new ScreenCriteria { UseYoY = false, UseStreak = false, WatchlistOnly = true }, new HashSet<string> { "1111" })
          && !Screener.Match(B, new ScreenCriteria { UseYoY = false, UseStreak = false, WatchlistOnly = true }, new HashSet<string> { "1111" }), "條件：只看自選股");

    // 股本變動：丁公司 2026Q3 辦理 1 股變 2 股（股票股利/分割），Q3 累計 EPS 以新股數追溯
    // 2025：每季淨利 200（千元），股數 100 → 累計 EPS 2,4,6,8
    // 2026：Q1、Q2 淨利 200；Q3 淨利 320，股數變 200 → Q3 累計 EPS = 720/200 = 3.6
    var epsD = new Dictionary<string, Dictionary<(int Y, int Q), EpsPoint>>
    {
        ["4444"] = new() {
            [(2025, 1)] = new(2, 200), [(2025, 2)] = new(4, 400), [(2025, 3)] = new(6, 600), [(2025, 4)] = new(8, 800),
            [(2026, 1)] = new(2, 200), [(2026, 2)] = new(4, 400), [(2026, 3)] = new(3.6m, 720) },
    };
    var revD = new Dictionary<string, List<MonthlyRevenue>> { ["4444"] = a.Select(r => new MonthlyRevenue { Code = "4444", Name = "丁公司", Market = "上市", Year = r.Year, Month = r.Month, Revenue = r.Revenue, LastYearRevenue = r.LastYearRevenue }).ToList() };
    var D1 = Screener.Compute(revD, epsD, 202610, null, true).Single();
    Check(D1.QEps == 1.6m, "股本變動：單季 EPS 用淨利÷新股數（舊算法會得到 -0.4）", $"{D1.QEps}");
    Check(D1.QEpsYoY == 60m && D1.QNetIncome == 320m, "股本變動：單季成長率以淨利計算 (320 vs 200)", $"{D1.QEpsYoY}");
    Check(D1.ShareChange == 100m, "股本變動%（100 → 200 千股）", $"{D1.ShareChange}");
    Check(D1.Eps4Q == 4.6m, "近四季 EPS = 近四季淨利 920 ÷ 最新股數 200", $"{D1.Eps4Q}");
    Check(D1.QEpsQoQ == 60m, "單季淨利季增 (320 vs 200)", $"{D1.QEpsQoQ}");
    Check(D1.YearEpsGrowth == null && D1.LastFullYear == 2025, "只有一個完整年度時年度成長為空");
    Check(D1.LatestShares == 200m && D1.RestatedEps(D1.QuarterEpsHistory.First(q => q.Year == 2025 && q.Quarter == 3)) == 1.0m,
        "依最新股數還原 EPS（2025Q3 淨利 200 ÷ 200 千股 = 1.0）");
    var D2 = Screener.Compute(revD, epsD, 202610, null, false).Single();
    Check(D2.QEpsYoY == -20m, "關閉淨利模式時以 EPS 計算 (1.6 vs 2.0)", $"{D2.QEpsYoY}");

    // 解析：EPS 與歸屬母公司淨利欄位
    var html = "<table class='hasBorder'><tr class='tblHead'><th>公司代號</th><th>公司名稱</th><th>營業收入</th><th>淨利（淨損）歸屬於母公司業主</th><th>綜合損益總額歸屬於母公司業主</th><th>基本每股盈餘（元）</th></tr>" +
               "<tr class='even'><td>6669</td><td>緯穎</td><td>989,278,016</td><td>52,447,797</td><td>53,320,202</td><td>94.04</td></tr></table>";
    var pe = MopsParser.ParseEps(html, 2026, 3, "上市").Single();
    Check(pe.CumEps == 94.04m && pe.CumNetIncome == 52447797m, "解析 EPS 與歸屬母公司淨利", $"{pe.CumEps} / {pe.CumNetIncome}");

    var rss = "<?xml version=\"1.0\"?><rss><channel><item><title>緯穎Q3獲利創高 - 經濟日報</title><link>https://news.google.com/rss/articles/abc</link>" +
              "<pubDate>Thu, 03 Dec 2026 01:30:00 GMT</pubDate><source url=\"https://money.udn.com\">經濟日報</source></item>" +
              "<item><title>無連結</title><link></link></item></channel></rss>";
    var news = NewsService.Parse(rss);
    Check(news.Count == 1 && news[0].Title == "緯穎Q3獲利創高" && news[0].Source == "經濟日報" && news[0].Published?.ToUniversalTime() == new DateTime(2026, 12, 3, 1, 30, 0, DateTimeKind.Utc),
        "解析新聞 RSS（標題去來源、時間）", news.Count > 0 ? $"{news[0].Title} / {news[0].Source} / {news[0].Published}" : "");
    Check(NewsService.ParseDate("Wed, 03 Dec 2026 01:30:00 GMT")?.ToUniversalTime() == new DateTime(2026, 12, 3, 1, 30, 0, DateTimeKind.Utc)
          && NewsService.ParseDate("Tue, 2 Dec 2026 23:05:00 +0800")?.ToUniversalTime() == new DateTime(2026, 12, 2, 15, 5, 0, DateTimeKind.Utc), "新聞時間格式容錯");

    var rss2 = "<rss><channel><item><title>A - CMoney</title><link>https://n/1</link><source url=\"https://www.cmoney.tw\">CMoney</source></item>" +
               "<item><title>B - 股市爆料同學會</title><link>https://n/2</link><source url=\"https://www.cmoney.tw/forum\">股市爆料同學會</source></item>" +
               "<item><title>C - 經濟日報</title><link>https://n/3</link><source url=\"https://money.udn.com\">經濟日報</source></item></channel></rss>";
    var n2 = NewsService.Parse(rss2);
    Check(n2.Count == 1 && n2[0].Source == "經濟日報", "新聞排除 CMoney 來源", string.Join(",", n2.Select(x => x.Source)));

    var divJson = "{\"msg\":\"success\",\"status\":200,\"data\":[" +
        "{\"year\":\"112年\",\"CashEarningsDistribution\":3.0,\"CashStatutorySurplus\":0.5,\"StockEarningsDistribution\":1.0,\"StockStatutorySurplus\":0.0}," +
        "{\"year\":\"113年第1季\",\"CashEarningsDistribution\":4.5,\"CashStatutorySurplus\":0.0,\"StockEarningsDistribution\":0.0,\"StockStatutorySurplus\":0.0}," +
        "{\"year\":\"113年第2季\",\"CashEarningsDistribution\":5.0,\"CashStatutorySurplus\":0.0,\"StockEarningsDistribution\":0.0,\"StockStatutorySurplus\":0.0}]}";
    var dv = DividendService.Parse(divJson);
    Check(dv.Count == 2 && dv[0] == new DividendYear(2023, 3.5m, 1.0m) && dv[1] == new DividendYear(2024, 9.5m, 0m), "股利依盈餘年度加總（季配息合併）",
        string.Join(" ", dv.Select(d => $"{d.Year}:{d.Cash}/{d.Stock}")));
    Check(A.AnnualEps.Count == 2 && A.AnnualEps[0] == new YearValue(2024, 4) && A.AnnualEps[1] == new YearValue(2025, 6), "年度 EPS 序列", string.Join(",", A.AnnualEps));

    var bingXml = "<rss xmlns:News=\"https://www.bing.com/news/search?q=x\"><channel><item><title>台積電法說會</title><link>https://www.bing.com/news/apiclick.aspx?url=x</link>" +
                  "<pubDate>Thu, 03 Dec 2026 05:00:00 GMT</pubDate><News:Source>中央社</News:Source></item>" +
                  "<item><title>某文章</title><link>https://www.bing.com/news/apiclick.aspx?url=y</link><News:Source>CMoney</News:Source></item></channel></rss>";
    var bn = NewsService.Parse(bingXml);
    Check(bn.Count == 1 && bn[0].Source == "中央社", "解析 Bing 新聞（含來源、排除 CMoney）");
    var pxJson = "{\"msg\":\"success\",\"status\":200,\"data\":[" +
        "{\"date\":\"2026-09-29\",\"close\":100.0,\"max\":105.0,\"min\":99.0},{\"date\":\"2026-09-30\",\"close\":102.0,\"max\":103.0,\"min\":98.0}," +
        "{\"date\":\"2026-10-01\",\"close\":0.0,\"max\":0.0,\"min\":0.0},{\"date\":\"2026-10-02\",\"close\":110.0,\"max\":112.0,\"min\":101.0}]}";
    var mp = PriceHistoryService.ParseMonthly(pxJson);
    Check(mp.Count == 2 && mp[0] == new MonthPrice(2026, 9, 102, 105, 98) && mp[1] == new MonthPrice(2026, 10, 110, 112, 101), "日股價整理成月收盤（略過停牌日）",
        string.Join(" ", mp.Select(m => $"{m.Year}/{m.Month}:{m.Close}/{m.High}/{m.Low}")));

    var sorted = Sorter.Sort(ms, "QEps", true);
    Check(sorted[0].Code == "1111" && sorted[^1].Code == "2222", "排序（空值排最後）", string.Join(",", sorted.Select(s => s.Code)));
    var sortedAsc = Sorter.Sort(ms, "YoY", false);
    Check(sortedAsc[0].Code == "2222", "排序（遞增）");

    var tmp = Path.Combine(Path.GetTempPath(), "tw_selftest");
    Directory.CreateDirectory(tmp);
    var csv = Path.Combine(tmp, "out.csv");
    CsvExporter.Export(csv, ms);
    var lines = File.ReadAllLines(csv, Encoding.UTF8);
    Check(lines.Length == 4 && lines[0].StartsWith("代號,名稱") && lines.Any(l => l.Contains("轉盈")), "匯出 CSV", $"{lines.Length} 行");

    var st = new AppSettings { Presets = AppSettings.BuiltInPresets() };
    st.Watchlist.Add("2330"); st.Current.YoYMin = 33;
    var sp = Path.Combine(tmp, "settings.json");
    st.Save(sp);
    var st2 = AppSettings.Load(sp);
    Check(st2.Watchlist.Contains("2330") && st2.Current.YoYMin == 33 && st2.Presets.Count == st.Presets.Count, "設定/策略/自選股存檔與讀回");
}


Console.WriteLine("\n== 1b. 技術指標、日線還原、回測（假資料）==");
{
    DailySeries Mk(string code, double[] c, double[]? v = null, int startDate = 20250102)
    {
        int n = c.Length;
        var s = new DailySeries { Code = code, Dates = new int[n], Open = new double[n], High = new double[n], Low = new double[n], Close = new double[n], Volume = new double[n], RawClose = new double[n] };
        var d = Backtester.ToDate(startDate);
        for (int i = 0; i < n; i++)
        {
            while (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) d = d.AddDays(1);
            s.Dates[i] = int.Parse(d.ToString("yyyyMMdd")); d = d.AddDays(1);
            s.Open[i] = s.Close[i] = s.RawClose[i] = c[i]; s.High[i] = c[i] * 1.005; s.Low[i] = c[i] * 0.995; s.Volume[i] = v?[i] ?? 1000;
        }
        return s;
    }

    // MACD：持平 60 天後開始上漲 → 翻正那天 f，f+2～f+4 有訊號，f+1、f+5 沒有
    var mc = Enumerable.Range(0, 80).Select(i => i < 60 ? 100.0 : 100 + (i - 59) * 1.0).ToArray();
    var ms1 = Mk("M", mc); var mi = Indicators.Compute(ms1);
    int flip = Enumerable.Range(1, 79).First(i => mi.Osc[i - 1] <= 0 && mi.Osc[i] > 0);
    Check(flip == 60 && !mi.Signal(ms1, flip + 1).MacdFlip && mi.Signal(ms1, flip + 2).MacdFlip && mi.Signal(ms1, flip + 4).MacdFlip && !mi.Signal(ms1, flip + 5).MacdFlip,
        "MACD 翻正後第 2～4 天才有訊號（2 根不縮回）", $"flip={flip}");
    var mc2 = (double[])mc.Clone(); mc2[61] = 99; // 翻正隔天就縮回
    var ms2 = Mk("M2", mc2); var mi2 = Indicators.Compute(ms2);
    Check(Enumerable.Range(60, 4).All(i => !mi2.Signal(ms2, i).MacdFlip), "MACD 翻正後立刻縮回不算");

    // 布林：前 150 天大波動、30 天盤整（壓縮），之後連漲 → 開口
    var bc = Enumerable.Range(0, 185).Select(i => i < 150 ? 100 + (i % 2 == 0 ? 5.0 : -5.0) : i < 180 ? 100.0 : 100 + (i - 179) * 1.5).ToArray();
    var bs = Mk("B", bc); var bi = Indicators.Compute(bs);
    Check(bi.Signal(bs, 182).BollOpen && !bi.Signal(bs, 170).BollOpen && !bi.Signal(bs, 100).BollOpen, "布林從壓縮低檔往上開口");
    Check(bi.Signal(bs, 182).Ma20Up && !bi.Signal(bs, 170).Ma20Up, "站上 20 日線且 20 日線向上");
    var bc2 = bc.Select((x, i) => i >= 180 ? 100 - (i - 179) * 1.5 : x).ToArray(); // 往下開口
    var bs2 = Mk("B2", bc2); var bi2 = Indicators.Compute(bs2);
    Check(!bi2.Signal(bs2, 182).BollOpen && bi2.Signal(bs2, 182).BelowMa20, "往下開口不算，且標示跌破 20 日線");

    // KD 低檔金叉、量增
    var kc = Enumerable.Range(0, 40).Select(i => i < 39 ? 100 - i * 0.5 : 95.0).ToArray();
    var ks = Mk("K", kc, Enumerable.Range(0, 40).Select(i => i == 39 ? 2000.0 : 1000.0).ToArray());
    var kss = Indicators.Compute(ks).Signal(ks, 39);
    Check(kss.KdGoldLow && kss.VolSurge, "KD 低檔金叉、成交量 > 5 日均量 1.5 倍");

    // 日線檔案、除權息還原：9999 在 2026/09/02 一股變三股（參考價 = 前收 ÷ 3）
    var tmpd = Path.Combine(Path.GetTempPath(), "tw_daily_" + Guid.NewGuid().ToString("N"));
    var st = new DailyStore(tmpd);
    DailyStore.WriteDay(st.DayFile(new DateTime(2026, 9, 1), "T"), new() { new("9999", 300, 310, 290, 300, 1000) });
    DailyStore.WriteDay(st.DayFile(new DateTime(2026, 9, 2), "T"), new() { new("9999", 100, 105, 99, 102, 3000) });
    DailyStore.WriteDay(st.DayFile(new DateTime(2026, 9, 3), "T"), new() { new("9999", 102, 104, 101, 103, 3000) });
    DailyStore.WriteDay(st.DayFile(new DateTime(2026, 9, 4), "T"), null);
    var built = st.Build(new DateTime(2026, 9, 1), new DateTime(2026, 9, 4), new() { new(20260902, "9999", 100.0 / 300) });
    var s9 = built["9999"];
    Check(s9.Count == 3 && Math.Abs(s9.Close[0] - 100) < 1e-9 && s9.RawClose[0] == 300 && s9.Close[1] == 102 && Math.Abs(s9.Volume[0] - 3000) < 1e-6,
        "除權息/分割還原（前一天 300 → 還原 100，成交量 ×3）", $"{s9.Close[0]} raw {s9.RawClose[0]}");
    Check(st.TradingDays(new DateTime(2026, 9, 1), new DateTime(2026, 9, 4)).Count == 3, "休市日不算交易日");

    var twJson = "{\"stat\":\"OK\",\"tables\":[{\"fields\":[\"證券代號\",\"證券名稱\",\"成交股數\",\"開盤價\",\"最高價\",\"最低價\",\"收盤價\",\"漲跌(+/-)\"]," +
                 "\"data\":[[\"2330\",\"台積電\",\"29,037,807\",\"2,330.00\",\"2,335.00\",\"2,255.00\",\"2,260.00\",\"<p style= color:green>-</p>\"],[\"0050\",\"元大台灣50\",\"100\",\"99.75\",\"99.85\",\"96.40\",\"96.40\",\"\"],[\"030001\",\"權證\",\"1\",\"1\",\"1\",\"1\",\"1\",\"\"],[\"1101\",\"台泥\",\"0\",\"--\",\"--\",\"--\",\"--\",\"\"]]}]}";
    var tw = DailyStore.ParseTwse(twJson)!;
    Check(tw.Count == 2 && tw[0].Code == "2330" && tw[0].C == 2260 && tw[0].V == 29037807 && tw.Any(b => b.Code == "0050"), "解析證交所日行情（排除權證、無成交）");
    Check(DailyStore.ParseTwse("{\"stat\":\"很抱歉，沒有符合條件的資料!\"}") == null, "證交所休市日");
    var tpJson = "{\"date\":\"20261204\",\"tables\":[{\"fields\":[\"代號\",\"名稱\",\"收盤\",\"漲跌\",\"開盤\",\"最高\",\"最低\",\"均價\",\"成交股數\"],\"data\":[[\"8299\",\"群聯\",\"1760.00\",\"-75.00 \",\"1880.00\",\"1890.00\",\"1760.00\",\"1819\",\"2,333,570\"]]}]}";
    Check(DailyStore.ParseTpex(tpJson, new DateTime(2026, 12, 4))?.Single().C == 1760 && DailyStore.ParseTpex(tpJson, new DateTime(2026, 11, 29)) == null,
        "解析櫃買日行情（查詢日不符視為休市）");

    // 時點：月營收 11 日起、季報法定期限
    Check(Backtester.RevenueAsOf(20261110) == 202609 && Backtester.RevenueAsOf(20261111) == 202610 && Backtester.RevenueAsOf(20260105) == 202511,
        "月營收公布時點（10 日前只能用上上月）");
    Check(Backtester.EpsDeadline(2026, 3) == 20261114 && Backtester.EpsDeadline(2025, 4) == 20260331 && Backtester.EpsDeadline(2026, 1) == 20260515, "季報公布期限");

    // 回測模擬：停利、停損（跳空）、到期、冷卻、資金上限、手續費
    double[] Path_(params double[] x) => x;
    var dd = new Dictionary<string, DailySeries>
    {
        ["1111"] = Mk("1111", Path_(100, 100, 107, 107, 107, 107, 107)),
        ["2222"] = Mk("2222", Path_(50, 50, 48, 48, 48, 48, 48)),
        ["3333"] = Mk("3333", Path_(10, 10, 10, 10, 10, 10, 10)),
    };
    dd["1111"].High[2] = 108; dd["1111"].Open[2] = 101;   // D2 盤中觸及 +7%
    dd["2222"].Open[2] = 48;                                // D2 跳空跌破 -3%
    var days7 = dd["1111"].Dates.ToList();
    List<(int, List<BtSignal>)> Sig(params (int day, string code)[] x) =>
        days7.Select((d, i) => (d, x.Where(y => y.day == i).Select(y => new BtSignal(y.code, y.code)).ToList())).ToList();
    var btr = new Backtester(new Dictionary<string, List<MonthlyRevenue>>(), new Dictionary<string, Dictionary<(int Y, int Q), EpsPoint>>(), dd);
    var bp = new BacktestSettings { StopLossPct = 3, TakeProfitPct = 7, ExitBelowMa20 = false, MaxHoldDays = 3, CooldownDays = 1, Capital = 1_000_000, PositionPct = 20, MaxPositions = 5, FeeDiscount = 1 };
    var res1 = btr.Simulate(Sig((0, "1111"), (0, "2222"), (0, "3333"), (2, "1111")), bp, "0050");
    var t1 = res1.Trades.First(t => t.Code == "1111"); var t2 = res1.Trades.First(t => t.Code == "2222"); var t3 = res1.Trades.First(t => t.Code == "3333");
    Check(t1.Reason == "停利" && t1.ExitPrice == 107 && t1.ReturnPct > 6.3 && t1.ReturnPct < 6.45, "停利 +7%（扣手續費、證交稅後約 +6.4%）", $"{t1.Reason} {t1.ExitPrice} {t1.ReturnPct:0.00}%");
    Check(t2.Reason == "停損" && t2.ExitPrice == 48, "跳空跌破停損以開盤價出場", $"{t2.Reason} {t2.ExitPrice}");
    Check(t3.Reason == "持有到期" && t3.HoldDays == 3 && t3.ExitDate == days7[4], "最長持有天數到期出場", $"{t3.Reason} {t3.HoldDays}");
    Check(res1.Trades.Count(t => t.Code == "1111") == 1, "出場後冷卻天數內不再買同一檔");
    Check(res1.Warnings.Any(w => w.Contains("0050")) && res1.Equity.Count == 7 && Math.Abs(res1.Equity[0] - 1_000_000) < 1e-6, "資金曲線與無大盤資料提示");
    var res2 = btr.Simulate(Sig((0, "1111"), (0, "2222"), (0, "3333")), new BacktestSettings { MaxPositions = 2, ExitBelowMa20 = false, StopLossPct = 3, TakeProfitPct = 7, MaxHoldDays = 3 }, "0050");
    Check(!res2.Trades.Any(t => t.Code == "3333"), "最多同時持有檔數");
    var res3 = btr.Simulate(Sig((0, "1111")), new BacktestSettings { BuyNextOpen = false, ExitBelowMa20 = false, StopLossPct = 3, TakeProfitPct = 7 }, "0050");
    Check(res3.Trades.Single().EntryDate == days7[0] && res3.Trades.Single().EntryPrice == 100, "當天收盤買進");
    var grid = btr.RunGrid(Sig((0, "1111"), (0, "2222")), bp, new() { 2, 3 }, new() { 5, 7 });
    Check(grid.Count == 4 && grid.First(g => g.Stop == 3 && g.Take == 5).Full.Trades.First(t => t.Code == "1111").ExitPrice == 105, "參數比較（停利 5% 在 105 出場）");
    Check(Backtester.ParseList("2, 3，5、x") is var pl && pl.SequenceEqual(new double[] { 2, 3, 5 }), "清單輸入解析");

    // 跌破 20 日線：只在「前一天在線上、今天跌破」時出場；買進時就在線下的不算
    var maA = Enumerable.Repeat(100.0, 25).Concat(new[] { 100.0, 101, 99, 99, 99 }).ToArray();
    var maB = Enumerable.Repeat(100.0, 24).Concat(new[] { 90.0, 90, 89, 88, 87, 87 }).ToArray();
    var ddMa = new Dictionary<string, DailySeries> { ["A"] = Mk("A", maA), ["B"] = Mk("B", maB) };
    var btMa = new Backtester(new Dictionary<string, List<MonthlyRevenue>>(), new Dictionary<string, Dictionary<(int Y, int Q), EpsPoint>>(), ddMa);
    var maDays = ddMa["A"].Dates.ToList();
    var maSig = maDays.Select((d, i) => (d, i == 24 ? new List<BtSignal> { new("A", "A"), new("B", "B") } : new List<BtSignal>())).ToList();
    var maRes = btMa.Simulate(maSig, new BacktestSettings { StopLossPct = 3, TakeProfitPct = 7, ExitBelowMa20 = true, MaxHoldDays = 0 }, "0050");
    var ta = maRes.Trades.First(t => t.Code == "A"); var tb = maRes.Trades.First(t => t.Code == "B");
    Check(ta.Reason == "跌破20日線" && ta.ExitDate == maDays[27] && tb.Reason != "跌破20日線",
        "跌破 20 日線只算「由上往下跌破」，買進時已在線下不會當天賣出", $"A:{ta.Reason}@{ta.ExitDate % 10000} B:{tb.Reason}");
    Check(maRes.Trades.All(t => t.HoldDays >= 1 || t.Reason == "停損" || t.Reason == "停利"), "進場當天不因均線出場");

    // 技術訊號排序：三條件最強，沒訊號的排最後
    var sm = new List<StockMetrics>
    {
        new() { Code = "1", Tech = new TechSignal { VolSurge = true } },
        new() { Code = "2", Tech = new TechSignal { MacdFlip = true, BollOpen = true, Ma20Up = true } },
        new() { Code = "3", Tech = new TechSignal() },
        new() { Code = "4" },
    };
    var sorted2 = Sorter.Sort(sm, "TechText", true).Select(x => x.Code).ToList();
    Check(sorted2[0] == "2" && sorted2[^1] == "4", "技術訊號依強度排序", string.Join(",", sorted2));

    // 資料存放位置
    var dfSrc = Path.Combine(Path.GetTempPath(), "tw_df_src_" + Guid.NewGuid().ToString("N"));
    var dfDst = Path.Combine(Path.GetTempPath(), "tw_df_dst_" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(Path.Combine(dfSrc, "daily"));
    File.WriteAllText(Path.Combine(dfSrc, "rev_202610.json"), "[1]");
    File.WriteAllText(Path.Combine(dfSrc, "daily", "T_20261204.gz"), "x");
    var oldTime = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
    File.SetLastWriteTimeUtc(Path.Combine(dfSrc, "rev_202610.json"), oldTime);
    int copiedN = DataFolder.CopyAll(dfSrc, dfDst);
    Check(copiedN == 2 && File.Exists(Path.Combine(dfDst, "daily", "T_20261204.gz")) && File.GetLastWriteTimeUtc(Path.Combine(dfDst, "rev_202610.json")) == oldTime,
        "複製資料到新位置（含子資料夾、保留檔案時間）", $"{copiedN} 個");
    Check(DataFolder.CopyAll(dfSrc, dfDst) == 0, "再次複製時跳過已存在的檔案");
    Check(DataFolder.Overlaps(dfSrc, Path.Combine(dfSrc, "sub")) && !DataFolder.Overlaps(dfSrc, dfDst), "不能複製到自己裡面");
    Check(DataFolder.IsWritable(dfDst, out _) && DataFolder.Size(dfSrc) == 4, "檢查資料夾可寫入、計算大小");
    DataService.CustomCacheDir = dfDst;
    Check(new DataService().CacheDir == dfDst && new DailyStore().Dir == Path.Combine(dfDst, "daily"), "自訂資料位置生效（營收/EPS/日線都放到新位置）");
    DataService.CustomCacheDir = null;
    Check(new DataService().CacheDir == DataService.StandardCacheDir, "恢復預設位置");
    var stDir = new AppSettings { DataDir = dfDst };
    var stPath = Path.Combine(dfDst, "settings_test.json");
    stDir.Save(stPath);
    Check(AppSettings.Load(stPath).DataDir == dfDst, "資料位置存進設定檔");

    // 時點正確：Q3 財報 11/14 才公布，11/13 篩選看不到 Q3
    var ptRev = new Dictionary<string, List<MonthlyRevenue>>
    {
        ["5555"] = Enumerable.Range(0, 30).Select(i => { var m = new DateTime(2024, 6, 1).AddMonths(i); return new MonthlyRevenue { Code = "5555", Name = "戊", Market = "上市", Year = m.Year, Month = m.Month, Revenue = 100, YoY = 10 }; }).ToList(),
    };
    var ptEps = new Dictionary<string, Dictionary<(int Y, int Q), EpsPoint>>
    {
        ["5555"] = new() { [(2025, 1)] = new(1, 100), [(2025, 2)] = new(2, 200), [(2025, 3)] = new(3, 300), [(2025, 4)] = new(4, 400),
                           [(2026, 1)] = new(1, 100), [(2026, 2)] = new(2, 200), [(2026, 3)] = new(5, 500) },
    };
    var ptDaily = new Dictionary<string, DailySeries> { ["5555"] = Mk("5555", Enumerable.Repeat(50.0, 30).ToArray(), null, 20261103) };
    var ptb = new Backtester(ptRev, ptEps, ptDaily);
    var ptDays = ptDaily["5555"].Dates.Where(d => d >= 20261112 && d <= 20261117).ToList();
    var ptSig = ptb.BuildSignals(new ScreenCriteria { UseYoY = false, UseStreak = false, UseQEpsYoY = true, QEpsYoYMin = 50 }, ptDays, "YoY", new());
    Check(ptSig.Where(x => x.Date < 20261114).All(x => x.Signals.Count == 0) && ptSig.Where(x => x.Date >= 20261114).All(x => x.Signals.Count == 1),
        "回測不偷看未來：Q3 財報 11/14 後才用", string.Join(" ", ptSig.Select(x => $"{x.Date % 10000}:{x.Signals.Count}")));
    Check(CriteriaText.Describe(new ScreenCriteria { UseYoY = true, YoYMin = 20, UseTech3 = true, UseStreak = false }).SequenceEqual(new[] { "營收年增率 ≥ 20%", "技術面：MACD 翻正＋布林開口＋站上 20 日線" }), "條件文字說明");
}

if (!offlineOnly)
{
    Console.WriteLine("\n== 2. 真實資料下載與解析 ==");
    // 使用與程式相同的快取資料夾，CI 之後的介面測試可直接沿用；--fresh 會先清空
    var ds0 = new DataService();
    if (args.Contains("--fresh")) { Directory.Delete(ds0.CacheDir, true); }
    var ds = new DataService() { Log = s => Console.WriteLine($"    log[{DateTime.Now:HH:mm:ss}]: " + s) };
    var ct = CancellationToken.None;

    // 相容模式 TLS（BouncyCastle）直接測試
    try
    {
        var r = await BcHttps.SendAsync("https://mopsov.twse.com.tw/nas/t21/sii/t21sc03_115_9_0.html", null, "Mozilla/5.0", TimeSpan.FromSeconds(90), ct);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var rows = MopsParser.ParseRevenue(Encoding.GetEncoding(950).GetString(r.Body), 2026, 9, "上市");
        Check(r.Status == 200 && rows.Count > 900, "相容模式 TLS 下載 mopsov 營收頁", $"HTTP {r.Status}，{rows.Count} 家");
        BcHttps.Response? r2 = null;
        for (int i = 0; i < 3 && r2 == null; i++)
        {
            try { r2 = await BcHttps.SendAsync("https://mopsov.twse.com.tw/mops/web/ajax_t163sb04", "encodeURIComponent=1&step=1&firstin=1&off=1&isQuery=Y&TYPEK=otc&year=115&season=02", "Mozilla/5.0", TimeSpan.FromSeconds(90), ct); }
            catch (Exception ex) { Console.WriteLine($"    重試 POST：{ex.Message}"); await Task.Delay(3000); }
        }
        r2 ??= await BcHttps.SendAsync("https://mopsov.twse.com.tw/mops/web/ajax_t163sb04", "encodeURIComponent=1&step=1&firstin=1&off=1&isQuery=Y&TYPEK=otc&year=115&season=02", "Mozilla/5.0", TimeSpan.FromSeconds(90), ct);
        var eps = MopsParser.ParseEps(Encoding.UTF8.GetString(r2.Body), 2026, 2, "上櫃");
        Check(r2.Status == 200 && eps.Count > 700, "相容模式 TLS POST 查詢 EPS", $"HTTP {r2.Status}，{eps.Count} 家");
    }
    catch (Exception ex) { Check(false, "相容模式 TLS", ex.ToString()); }

    try
    {
        NewsService.CacheDir = Path.Combine(Path.GetTempPath(), "tw_news_" + Guid.NewGuid().ToString("N"));
        var r2330 = await NewsService.GetAsync("2330", "台積電", ct);
        var n2330 = r2330.Items;
        Check(n2330.Count >= 5 && n2330.All(n => n.Link.StartsWith("http")) && n2330.Any(n => n.Title.Contains("台積")), "抓取個股新聞（台積電）", $"{n2330.Count} 則，最新：{n2330.FirstOrDefault()?.Title}（{n2330.FirstOrDefault()?.Source} {NewsService.Ago(n2330.FirstOrDefault()?.Published)}）{(r2330.Error != null ? " " + r2330.Error : "")}");
        var again = await NewsService.GetAsync("2330", "台積電", ct);
        Check(again.FetchedAt == r2330.FetchedAt && again.Items.Count == n2330.Count, "新聞 10 分鐘內讀暫存");
        Check(File.Exists(Path.Combine(NewsService.CacheDir, "news_2330.json")), "新聞暫存寫入磁碟");
        var bing = NewsService.Parse(await new System.Net.Http.HttpClient().GetStringAsync(NewsService.BingUrl("台積電 2330"), ct));
        Check(bing.Count >= 5 && bing.All(b => b.Link.StartsWith("http")), "備援來源 Bing 新聞", $"{bing.Count} 則，例：{bing.FirstOrDefault()?.Title}（{bing.FirstOrDefault()?.Source}）");
        var rKy = await NewsService.GetAsync("6669", "緯穎", ct);
        var nKy = rKy.Items;
        Check(nKy.Count >= 5 && !nKy.Any(x => x.Source.Contains("CMoney", StringComparison.OrdinalIgnoreCase)), "抓取個股新聞（緯穎，已排除 CMoney）", $"{nKy.Count} 則");
        var phs = new PriceHistoryService(Path.Combine(Path.GetTempPath(), "tw_px_test"));
        var px = await phs.GetMonthlyAsync("6669", 4, ct);
        Console.WriteLine("    6669 月收盤：" + string.Join("  ", px.Skip(Math.Max(0, px.Count - 6)).Select(p => $"{p.Year}/{p.Month}:{p.Close}")));
        Check(px.Count >= 36 && px[^1].Close > 0, "抓取個股歷史股價（月收盤）", $"{px.Count} 個月");
        var dsv = new DividendService(Path.Combine(Path.GetTempPath(), "tw_div_test"));
        var d2330 = await dsv.GetAsync("2330", ct);
        Console.WriteLine("    2330 股利：" + string.Join("  ", d2330.Select(d => $"{d.Year}:現金{d.Cash}/股票{d.Stock}")));
        Check(d2330.Count >= 5 && d2330.Any(d => d.Year == 2024 && d.Cash > 10), "抓取台積電歷年股利（2024 年度季配息加總）");
        var d6669 = await dsv.GetAsync("6669", ct);
        Console.WriteLine("    6669 股利：" + string.Join("  ", d6669.Select(d => $"{d.Year}:現金{d.Cash}/股票{d.Stock}")));
        Check(d6669.Count >= 3, "抓取緯穎歷年股利");
    }
    catch (Exception ex) { Check(false, "抓取個股新聞", ex.Message); }

    var latest = await ds.FindLatestRevenueMonthAsync(ct);
    Check(latest != null, "找到最新營收月份", latest == null ? "" : $"{latest.Value.Year}/{latest.Value.Month}");
    if (latest != null)
    {
        var (ly, lm) = latest.Value;
        var rev = (await ds.GetRevenueMonthAsync(ly, lm, false, ct))!;
        int sii = rev.Count(r => r.Market == "上市"), otc = rev.Count(r => r.Market == "上櫃");
        Check(sii > 900 && otc > 700, "月營收家數", $"上市 {sii} / 上櫃 {otc}");
        var tsmc = rev.FirstOrDefault(r => r.Code == "2330");
        Check(tsmc != null && tsmc.Revenue > 100_000_000 && tsmc.Industry.Contains("半導體"), "台積電營收與產業",
            tsmc == null ? "" : $"{tsmc.Name} {tsmc.Revenue:N0} 千元 YoY {tsmc.YoY}% 產業 {tsmc.Industry}");
        int bad = rev.Count(r => r.YoY != null && r.LastYearRevenue > 0 && Math.Abs(Screener.Pct(r.Revenue, r.LastYearRevenue!.Value)!.Value - r.YoY.Value) > 0.1m);
        Check(bad < rev.Count / 100, "年增率欄位與自行計算一致", $"不一致 {bad} 家");
        Check(rev.Count(r => string.IsNullOrEmpty(r.Industry)) < rev.Count / 50, "產業別解析");
        Check(rev.Any(r => r.Name.Contains("KY")), "包含 KY 公司（國外公司頁面）");

        var sw = Stopwatch.StartNew();
        var data = await ds.LoadAllAsync(26, 9, false, true, new Progress<ProgressInfo>(p => Console.WriteLine($"    {p.Done}/{p.Total} {p.Message}")), ct);
        Console.WriteLine($"    mopsov 使用相容模式 TLS：{DataService.UsingFallbackTls("mopsov.twse.com.tw")}");
        Console.WriteLine($"    首次下載耗時 {sw.Elapsed.TotalSeconds:0} 秒；警告：{string.Join("；", data.Warnings)}");
        Check(data.AvailableMonths().Count >= 25, "下載 26 個月營收", $"{data.AvailableMonths().Count} 個月");
        var epsQ = data.Eps.Select(e => e.Year * 10 + e.Quarter).Distinct().OrderByDescending(x => x).ToList();
        Check(epsQ.Count >= 4, "下載多季 EPS", string.Join(",", epsQ));
        var e2330 = data.Eps.Where(e => e.Code == "2330").OrderByDescending(e => e.Year * 10 + e.Quarter).FirstOrDefault();
        Check(e2330 != null && e2330.CumEps > 0, "台積電 EPS", e2330 == null ? "" : $"{e2330.Year}Q{e2330.Quarter} 累計 {e2330.CumEps}");
        Check(data.Eps.Any(e => e.Code == "2881"), "金融業(富邦金)EPS 解析");
        foreach (var q in epsQ.Take(3))
            Console.WriteLine($"    EPS {q / 10}Q{q % 10}: {data.Eps.Count(e => e.Year * 10 + e.Quarter == q)} 家");
        Check(data.Prices.Count > 1500, "股價/本益比", $"{data.Prices.Count} 檔");
        if (data.Prices.TryGetValue("2330", out var p2330))
            Console.WriteLine($"    2330 收盤 {p2330.Close} 本益比 {p2330.PE} 殖利率 {p2330.Yield} 淨值比 {p2330.PB}");
        Check(data.Prices.Values.Count(p => p.PE != null) > 1000, "本益比筆數", $"{data.Prices.Values.Count(p => p.PE != null)}");

        sw.Restart();
        LoadedData? interim = null;
        var data2 = await ds.LoadAllAsync(26, 9, false, true, null, ct, d => interim = d);
        Check(interim != null && interim.Revenues.Count == data.Revenues.Count && interim.Eps.Count > 15000, "營收完成時先提供可篩選資料（含已快取 EPS）",
            $"營收 {interim?.Revenues.Count} 筆、EPS {interim?.Eps.Count} 筆");
        var cachedOnly = ds.LoadCachedOnly(26, 9);
        Check(cachedOnly != null && cachedOnly.AvailableMonths().Count == 26 && cachedOnly.Eps.Count == data.Eps.Count && cachedOnly.Prices.Count > 1500,
            "開啟時只讀本機快取", $"{cachedOnly?.AvailableMonths().Count} 個月、EPS {cachedOnly?.Eps.Count} 筆");
        Check(new DataService(Path.Combine(Path.GetTempPath(), "tw_empty_" + Guid.NewGuid().ToString("N"))).LoadCachedOnly(26, 9) == null, "沒有快取時回傳空");
        Check(sw.Elapsed.TotalSeconds < 30 && data2.Revenues.Count == data.Revenues.Count, "第二次從快取讀取", $"{sw.Elapsed.TotalSeconds:0.0} 秒");

        Console.WriteLine("\n== 3. 真實資料篩選 ==");
        var all = Screener.Compute(data.RevenueByCode(), data.EpsByCode(), data.LatestRevenueMonth, data.Prices);
        Check(all.Count > 1600, "計算全部股票指標", $"{all.Count} 檔");
        var t = all.FirstOrDefault(x => x.Code == "2330");
        if (t != null)
            Console.WriteLine($"    2330: 年增 {t.YoY}% 月增 {t.MoM}% 連續年增 {t.YoYPositiveStreak} 月 創{t.HighMonths}月新高 單季EPS {t.QEps}({t.EpsQuarterLabel}) 年增 {t.QEpsYoY}% 近四季EPS {t.Eps4Q} PE {t.PE} PEG {t.PEG}");
        Check(t != null && t.QEps > 0 && t.Eps4Q > 0, "台積電單季/近四季 EPS 已計算");
        Check(data.Eps.Count(e => e.CumNetIncome != null) > data.Eps.Count * 9 / 10, "EPS 資料含歸屬母公司淨利", $"{data.Eps.Count(e => e.CumNetIncome != null)}/{data.Eps.Count}");
        var w = all.FirstOrDefault(x => x.Code == "6669");
        if (w != null) Console.WriteLine($"    6669: 單季EPS {w.QEps}({w.EpsQuarterLabel}) 股本變動 {w.ShareChange}% 單季淨利年增 {w.QEpsYoY}% 近四季EPS {w.Eps4Q} 年增 {w.Eps4QYoY}%");
        Check(w != null && w.QEps > 0, "6669 緯穎單季 EPS 不再出現負值");
        int bigNeg = all.Count(x => x.QEps < 0 && x.QNetIncome > 0);
        Check(bigNeg < 5, "單季 EPS 與單季淨利正負一致", $"不一致 {bigNeg} 家");
        Console.WriteLine($"    股本變動 ≥ 10% 的公司：{all.Count(x => x.ShareChange >= 10)} 家，例：{string.Join("、", all.Where(x => x.ShareChange >= 10).OrderByDescending(x => x.ShareChange).Take(5).Select(x => $"{x.Code}{x.Name}({x.ShareChange}%)"))}");
        var ae = all.FirstOrDefault(x => x.Code == "2330")?.AnnualEps ?? new();
        Console.WriteLine("    2330 年度EPS：" + string.Join("  ", ae.Select(a => $"{a.Year}:{a.Value}")));
        Check(ae.Count >= 6, "年度 EPS 至少 6 年", $"{ae.Count} 年");
        Check(all.Count(x => x.Eps4Q != null) > 1200, "近四季 EPS 可計算的家數", $"{all.Count(x => x.Eps4Q != null)}");
        Check(all.Count(x => x.Eps4QYoY != null || x.Eps4QYoYTurn) > 1200, "近四季 EPS 年增可計算的家數", $"{all.Count(x => x.Eps4QYoY != null || x.Eps4QYoYTurn)}");
        Check(all.Count(x => x.PEG != null) > 300, "PEG 可計算的家數", $"{all.Count(x => x.PEG != null)}");
        Check(all.Count(x => x.HighMonths >= 24) > 30, "創 24 個月新高家數", $"{all.Count(x => x.HighMonths >= 24)}");
        var capped = all.Where(m => Screener.Match(m, new ScreenCriteria { UseYoY = true, YoYMin = 20, UseYoYMax = true, YoYMax = 500, UseStreak = false })).ToList();
        Check(capped.Count > 0 && capped.All(m => m.YoY <= 500 && m.YoY >= 20), "年增率上限排除極端值", $"{capped.Count} 檔");

        foreach (var preset in AppSettings.BuiltInPresets().Where(p => !p.Criteria.UseTech3))
        {
            var res = Sorter.Sort(all.Where(m => Screener.Match(m, preset.Criteria)), "YoY", true);
            Console.WriteLine($"  ▶ {preset.Name}：{res.Count} 檔");
            foreach (var r in res.Take(5))
                Console.WriteLine($"      {r.Code} {r.Name,-6} 年增 {r.YoY,7}% 月增 {r.MoM,7}% 連增 {r.YoYPositiveStreak,2}月 新高{r.HighMonths,2}月 EPS {r.QEps}({r.EpsQuarterLabel}) 近四季 {r.Eps4Q} PE {r.PE}");
            Check(res.Count > 0 && res.Count < all.Count, $"策略有結果：{preset.Name}");
        }


        // ---- 日線、技術面、回測（真實資料）----
        Console.WriteLine("\n== 4. 日線、技術面、回測（真實資料）==");
        var swd = Stopwatch.StartNew();
        var btStart = DateTime.Today.AddDays(-120);
        var btData = await ds.LoadForBacktestAsync(btStart, new Progress<ProgressInfo>(p => { if (p.Done % 50 == 0 || p.Done == p.Total) Console.WriteLine($"    {p.Done}/{p.Total} {p.Message}"); }), ct);
        Console.WriteLine($"    回測資料準備耗時 {swd.Elapsed.TotalMinutes:0.0} 分鐘：日線 {btData.Daily.Count} 檔、回測交易日 {btData.TradingDays.Count} 天");
        var lastDay = btData.Daily.Values.Max(x => x.Dates[^1]);
        int onLast = btData.Daily.Values.Count(x => x.Dates[^1] == lastDay);
        Check(onLast > 1700, "日線：最新交易日上市櫃股票數", $"{lastDay}：{onLast} 檔");
        Check(btData.Daily.TryGetValue("2330", out var d2330) && d2330.Count >= 200 && btData.Daily.ContainsKey("8299") && btData.Daily.ContainsKey("0050"),
            "日線含上市、上櫃與 0050", $"2330 {d2330?.Count} 天");
        if (btData.Daily.TryGetValue("6669", out var w6669))
        {
            int a = w6669.IndexOf(20260901), b = w6669.IndexOf(20260902);
            if (a >= 0 && b >= 0)
            {
                double rawDrop = w6669.RawClose[b] / w6669.RawClose[a] - 1, adjDrop = w6669.Close[b] / w6669.Close[a] - 1;
                Console.WriteLine($"    6669 除權：原始 {w6669.RawClose[a]}→{w6669.RawClose[b]}（{rawDrop:P1}），還原後 {adjDrop:P1}");
                Check(rawDrop < -0.5 && Math.Abs(adjDrop) < 0.15, "6669 除權（一股變三股）還原後不再像暴跌");
            }
        }
        var techNow = Indicators.LatestSignals(btData.Daily);
        Console.WriteLine($"    最新技術訊號：三條件 {techNow.Count(x => x.Value.Tech3)} 檔、MACD 翻正 {techNow.Count(x => x.Value.MacdFlip)}、布林開口 {techNow.Count(x => x.Value.BollOpen)}、站上月線且向上 {techNow.Count(x => x.Value.Ma20Up)}、KD 低檔金叉 {techNow.Count(x => x.Value.KdGoldLow)}、量增 {techNow.Count(x => x.Value.VolSurge)}、破月線 {techNow.Count(x => x.Value.BelowMa20)}");
        Check(techNow.Count > 1700 && techNow.Count(x => x.Value.Ma20Up) > 50 && techNow.Count(x => x.Value.BelowMa20) > 50 && techNow.Count(x => x.Value.MacdFlip) > 0,
            "全市場技術訊號計算");

        var dataT = await ds.LoadAllAsync(26, 9, false, true, null, ct, null, withDaily: true);
        var allT = Screener.Compute(dataT.RevenueByCode(), dataT.EpsByCode(), dataT.LatestRevenueMonth, dataT.Prices, true, dataT.Tech);
        Check(dataT.TechDate == lastDay && allT.Count(m => m.TechText.Length > 0) > 300, "選股頁技術訊號欄", $"{allT.Count(m => m.TechText.Length > 0)} 檔有訊號");
        foreach (var preset in AppSettings.BuiltInPresets().Where(p => p.Criteria.UseTech3))
        {
            var res = allT.Where(m => Screener.Match(m, preset.Criteria)).ToList();
            Console.WriteLine($"  ▶ {preset.Name}：{res.Count} 檔 " + string.Join("、", res.Take(8).Select(r => $"{r.Code}{r.Name}")));
            Check(res.All(r => r.Tech!.Tech3), $"技術面策略只留三條件成立：{preset.Name}");
        }

        var bt = new Backtester(btData.RevenueByCode(), btData.EpsByCode(), btData.Daily);
        var btDays = btData.TradingDays.Where(d => d >= int.Parse(btStart.ToString("yyyyMMdd"))).ToList();
        foreach (var preset in AppSettings.BuiltInPresets().Where(p => p.Name.StartsWith("營收高成長") || p.Criteria.UseTech3))
        {
            swd.Restart();
            var warn = new List<string>();
            var sig = bt.BuildSignals(preset.Criteria, btDays, "YoY", warn);
            var r = bt.Simulate(sig, new BacktestSettings());
            Console.WriteLine($"  ▶ 回測「{preset.Name}」{btDays.Count} 天（{swd.Elapsed.TotalSeconds:0.0} 秒）：交易 {r.TradeCount} 筆、勝率 {r.WinRate:0.0}%、平均 {r.AvgReturnPct:0.00}%、總報酬 {r.TotalReturnPct:0.0}%、最大回撤 {r.MaxDrawdownPct:0.0}%、0050 {r.BenchmarkReturnPct:0.0}%、出場 {string.Join(",", r.ExitReasons.Select(x => x.Key + x.Value))}");
            foreach (var tr in r.Trades.Take(5)) Console.WriteLine($"      {tr.Code} {tr.Name} {tr.EntryDate}@{tr.EntryPrice:0.##} → {tr.ExitDate}@{tr.ExitPrice:0.##} {tr.ReturnPct:0.00}% {tr.Reason}");
            Check(r.Equity.Count == btDays.Count && r.Equity.All(e => e > 0 && !double.IsNaN(e)) && !double.IsNaN(r.BenchmarkReturnPct), $"回測完成且數值合理：{preset.Name}");
            Check(r.Trades.All(tr => tr.ExitDate >= tr.EntryDate && tr.EntryPrice > 0 && tr.ExitPrice > 0 && (tr.Reason != "停損" || tr.ReturnPct < 0)), $"每筆交易合理：{preset.Name}");
            if (preset.Name.StartsWith("營收高成長"))
            {
                Check(r.TradeCount > 10, "營收高成長策略有交易", $"{r.TradeCount} 筆");
                var g = bt.RunGrid(sig, new BacktestSettings(), new() { 2, 3, 5 }, new() { 5, 7, 10 });
                Console.WriteLine("    參數比較（停損/停利：全期報酬 | 前半 | 後半）：" + string.Join("  ", g.Select(x => $"{x.Stop}/{x.Take}:{x.Full.TotalReturnPct:0.0}|{x.First.TotalReturnPct:0.0}|{x.Second.TotalReturnPct:0.0}")));
                Check(g.Count == 9 && g.Select(x => x.Full.TotalReturnPct).Distinct().Count() > 1, "參數比較 9 組結果不同");
            }
        }

        // 歷史月份也能篩選
        var prevKey = data.AvailableMonths()[1];
        var hist = Screener.Compute(data.RevenueByCode(), data.EpsByCode(), prevKey, data.Prices);
        Check(hist.Count > 1600 && hist.All(h => h.DataMonth == prevKey), "可選擇歷史月份篩選", $"{prevKey}: {hist.Count} 檔");
    }
}

Console.WriteLine($"\n結果：PASS {pass}，FAIL {fail}");
return fail == 0 ? 0 : 1;
