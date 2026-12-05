using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace TwScreener.Core;

public class BacktestSettings
{
    public int Years { get; set; } = 2;                  // 回測期間（年）
    public bool BuyNextOpen { get; set; } = true;        // true: 訊號隔天開盤買；false: 訊號當天收盤買
    public decimal StopLossPct { get; set; } = 3;        // 停損 %（0 = 不用）
    public decimal TakeProfitPct { get; set; } = 7;      // 停利 %（0 = 不用）
    public bool ExitBelowMa20 { get; set; } = true;      // 收盤跌破 20 日線出場（前一天在線上、當天收盤跌破）
    public int MaxHoldDays { get; set; } = 20;           // 最長持有交易日（0 = 不限）
    public int CooldownDays { get; set; } = 1;           // 同一檔出場後幾天內不再進場
    public decimal Capital { get; set; } = 1_000_000;    // 本金
    public decimal PositionPct { get; set; } = 20;       // 每次投入資金比例 %
    public int MaxPositions { get; set; } = 5;           // 最多同時持有檔數
    public decimal FeeDiscount { get; set; } = 0.6m;     // 手續費折數（0.6 = 六折）
    public string StopList { get; set; } = "2,3,5";      // 參數比較：停損清單
    public string TakeList { get; set; } = "5,7,10";     // 參數比較：停利清單
    public string SortKey { get; set; } = "YoY";         // 同一天訊號太多時的優先順序
}

public record BtTrade(string Code, string Name, int EntryDate, double EntryPrice, int ExitDate, double ExitPrice,
    double ReturnPct, double Pnl, int HoldDays, string Reason);

public class BacktestResult
{
    public List<BtTrade> Trades { get; } = new();
    public List<int> Dates { get; } = new();
    public List<double> Equity { get; } = new();
    public List<double> Benchmark { get; } = new();          // 0050 換算成同本金的淨值
    public List<string> Warnings { get; } = new();
    public double InitialCapital { get; set; }
    public int SignalDays { get; set; }                       // 有訊號的交易日數
    public int TotalSignals { get; set; }

    public int TradeCount => Trades.Count;
    public double WinRate => Trades.Count == 0 ? 0 : Trades.Count(t => t.Pnl > 0) * 100.0 / Trades.Count;
    public double AvgWinPct => Trades.Where(t => t.Pnl > 0).Select(t => t.ReturnPct).DefaultIfEmpty(0).Average();
    public double AvgLossPct => Trades.Where(t => t.Pnl <= 0).Select(t => t.ReturnPct).DefaultIfEmpty(0).Average();
    public double AvgReturnPct => Trades.Select(t => t.ReturnPct).DefaultIfEmpty(0).Average();
    public double ProfitFactor
    {
        get
        {
            double w = Trades.Where(t => t.Pnl > 0).Sum(t => t.Pnl), l = -Trades.Where(t => t.Pnl < 0).Sum(t => t.Pnl);
            return l == 0 ? (w > 0 ? double.PositiveInfinity : 0) : w / l;
        }
    }
    public double TotalReturnPct => Equity.Count == 0 ? 0 : (Equity[^1] / InitialCapital - 1) * 100;
    public double BenchmarkReturnPct => Benchmark.Count == 0 || Benchmark[0] <= 0 ? double.NaN : (Benchmark[^1] / Benchmark[0] - 1) * 100;
    public double AnnualReturnPct
    {
        get
        {
            if (Dates.Count < 2) return 0;
            double years = (Backtester.ToDate(Dates[^1]) - Backtester.ToDate(Dates[0])).TotalDays / 365.25;
            return years <= 0 ? 0 : (Math.Pow(Equity[^1] / InitialCapital, 1 / years) - 1) * 100;
        }
    }
    public double MaxDrawdownPct
    {
        get
        {
            double peak = double.MinValue, mdd = 0;
            foreach (var e in Equity) { peak = Math.Max(peak, e); mdd = Math.Max(mdd, peak > 0 ? (peak - e) / peak * 100 : 0); }
            return mdd;
        }
    }
    public double AvgHoldDays => Trades.Select(t => (double)t.HoldDays).DefaultIfEmpty(0).Average();
    public Dictionary<string, int> ExitReasons => Trades.GroupBy(t => t.Reason).ToDictionary(g => g.Key, g => g.Count());

    /// <summary>每月報酬 %（依資金曲線，月底對上月底）</summary>
    public SortedDictionary<int, double> MonthlyReturns()
    {
        var r = new SortedDictionary<int, double>();
        double prev = InitialCapital;
        for (int i = 0; i < Dates.Count; i++)
        {
            int ym = Dates[i] / 100;
            bool lastOfMonth = i == Dates.Count - 1 || Dates[i + 1] / 100 != ym;
            if (!lastOfMonth) continue;
            r[ym] = (Equity[i] / prev - 1) * 100;
            prev = Equity[i];
        }
        return r;
    }
}

/// <summary>某一天的進場訊號（依優先順序排好）</summary>
public record BtSignal(string Code, string Name);

/// <summary>
/// 回測：每個交易日只用「當天已公布」的資料篩選（月營收 10 日公布、季報依法定期限），
/// 符合條件的股票依設定進場，依停損／停利／跌破 20 日線／最長持有天數出場，扣手續費與證交稅。
/// 股價用還原除權息後的價格（報酬含股利）。
/// </summary>
public class Backtester
{
    readonly IReadOnlyDictionary<string, List<MonthlyRevenue>> rev;
    readonly IReadOnlyDictionary<string, Dictionary<(int Y, int Q), EpsPoint>> eps;
    readonly IReadOnlyDictionary<string, DailySeries> daily;
    readonly bool growthByNI;
    readonly ICollection<string>? watchlist;
    readonly Dictionary<string, Indicators> ind = new();
    public Action<int, int>? Progress { get; set; }

    public Backtester(IReadOnlyDictionary<string, List<MonthlyRevenue>> revenueByCode,
        IReadOnlyDictionary<string, Dictionary<(int Y, int Q), EpsPoint>> epsByCode,
        IReadOnlyDictionary<string, DailySeries> dailyByCode, bool growthByNetIncome = true, ICollection<string>? watchlist = null)
    {
        rev = revenueByCode; eps = epsByCode; daily = dailyByCode; growthByNI = growthByNetIncome; this.watchlist = watchlist;
        allQuarters = eps.Values.SelectMany(v => v.Keys).Distinct().OrderBy(k => k.Y * 10 + k.Q).ToList();
    }

    readonly List<(int Y, int Q)> allQuarters;

    public static DateTime ToDate(int d) => new(d / 10000, d / 100 % 100, d % 100);

    // ---------- 時點正確的基本面 ----------

    /// <summary>該日已公布的最新月營收月份（每月 10 日前公布上月營收；11 日起視為已公布）</summary>
    public static int RevenueAsOf(int date)
    {
        var d = ToDate(date);
        var m = d.Day >= 11 ? d.AddMonths(-1) : d.AddMonths(-2);
        return m.Year * 100 + m.Month;
    }

    /// <summary>某季財報的法定公布期限：Q1 5/15、Q2 8/14、Q3 11/14、Q4（年報）次年 3/31</summary>
    public static int EpsDeadline(int y, int q) => q switch
    {
        1 => y * 10000 + 515,
        2 => y * 10000 + 814,
        3 => y * 10000 + 1114,
        _ => (y + 1) * 10000 + 331,
    };

    Dictionary<string, Dictionary<(int Y, int Q), EpsPoint>> EpsAsOf(int date) =>
        eps.ToDictionary(kv => kv.Key, kv => kv.Value.Where(p => EpsDeadline(p.Key.Y, p.Key.Q) <= date).ToDictionary(p => p.Key, p => p.Value));

    /// <summary>基本面條件（不含股價、技術面）——這些在每天另外判斷</summary>
    static ScreenCriteria FundamentalOnly(ScreenCriteria c)
    {
        var f = JsonSerializer.Deserialize<ScreenCriteria>(JsonSerializer.Serialize(c))!;
        f.UsePeMax = f.UsePegMax = f.UseYieldMin = f.UsePriceMax = f.UseTech3 = false;
        return f;
    }

    Indicators Ind(DailySeries s)
    {
        if (!ind.TryGetValue(s.Code, out var x)) ind[s.Code] = x = Indicators.Compute(s);
        return x;
    }

    /// <summary>算出期間內每個交易日的進場訊號（跟出場參數無關，可重複用在參數比較）</summary>
    public List<(int Date, List<BtSignal> Signals)> BuildSignals(ScreenCriteria crit, List<int> tradingDays, string sortKey, List<string> warnings)
    {
        var fundCrit = FundamentalOnly(crit);
        if (crit.UseYieldMin) warnings.Add("回測沒有歷史殖利率資料，「殖利率」條件在回測中不使用。");
        var cache = new Dictionary<string, List<StockMetrics>>();
        var result = new List<(int, List<BtSignal>)>();
        int done = 0;
        foreach (var date in tradingDays)
        {
            int revKey = RevenueAsOf(date);
            // 已過公布期限的季數不同，基本面狀態才會改變
            int epsKey = allQuarters.Count(k => EpsDeadline(k.Y, k.Q) <= date);
            string stateKey = revKey + "|" + epsKey;
            if (!cache.TryGetValue(stateKey, out var passed))
            {
                var metrics = Screener.Compute(rev, EpsAsOf(date), revKey, null, growthByNI);
                passed = metrics.Where(m => Screener.Match(m, fundCrit, watchlist)).ToList();
                passed = Sorter.Sort(passed, sortKey, true);
                cache[stateKey] = passed;
            }
            var sigs = new List<BtSignal>();
            foreach (var m in passed)
            {
                if (!daily.TryGetValue(m.Code, out var s)) continue;
                int i = s.IndexOf(date);
                if (i < 0) continue;
                if (!PriceOk(crit, m, s, i)) continue;
                if (crit.UseTech3)
                {
                    if (i < Indicators.MinBars) continue;
                    if (!Ind(s).Signal(s, i).Tech3) continue;
                }
                sigs.Add(new BtSignal(m.Code, m.Name));
            }
            result.Add((date, sigs));
            Progress?.Invoke(++done, tradingDays.Count);
        }
        return result;
    }

    /// <summary>股價類條件用當天收盤（未還原）計算</summary>
    static bool PriceOk(ScreenCriteria c, StockMetrics m, DailySeries s, int i)
    {
        decimal close = (decimal)s.RawClose[i];
        decimal? pe = m.Eps4Q > 0 ? close / m.Eps4Q.Value : null;
        if (c.UsePriceMax && !(close <= c.PriceMax)) return false;
        if (c.UsePeMax && !(pe > 0 && pe <= c.PeMax)) return false;
        if (c.UsePegMax && !(pe > 0 && m.Eps4QYoY > 0 && pe / m.Eps4QYoY.Value <= c.PegMax)) return false;
        return true;
    }

    // ---------- 模擬交易 ----------

    class Pos
    {
        public string Code = "", Name = "";
        public int EntryIdx;          // 進場在全體交易日中的位置
        public int EntryDate;
        public double EntryPrice, Shares, Cost, Stop, Target;
        public bool EnteredAtClose;
    }

    const double FeeRate = 0.001425, TaxRate = 0.003, MinFee = 20;

    public BacktestResult Simulate(List<(int Date, List<BtSignal> Signals)> signals, BacktestSettings p, string benchmarkCode = "0050")
    {
        var r = new BacktestResult { InitialCapital = (double)p.Capital };
        double cash = (double)p.Capital;
        var positions = new List<Pos>();
        var lastExit = new Dictionary<string, int>();
        var pending = new List<BtSignal>();
        double feeRate = FeeRate * (double)p.FeeDiscount;
        double Fee(double amount) => Math.Max(MinFee, amount * feeRate);
        daily.TryGetValue(benchmarkCode, out var bench);
        double benchStart = double.NaN;

        for (int di = 0; di < signals.Count; di++)
        {
            int date = signals[di].Date;
            double equityNow = cash + positions.Sum(x => x.Shares * LastClose(x.Code, date));

            void Buy(BtSignal sg, double price, bool atClose)
            {
                if (positions.Count >= p.MaxPositions || positions.Any(x => x.Code == sg.Code)) return;
                if (lastExit.TryGetValue(sg.Code, out var le) && di - le <= p.CooldownDays) return;
                double budget = Math.Min(equityNow * (double)p.PositionPct / 100, cash);
                double shares = Math.Floor(budget / (price * (1 + feeRate)));
                if (shares < 1) return;
                double cost = shares * price + Fee(shares * price);
                if (cost > cash) return;
                cash -= cost;
                positions.Add(new Pos
                {
                    Code = sg.Code, Name = sg.Name, EntryIdx = di, EntryDate = date, EntryPrice = price, Shares = shares, Cost = cost,
                    Stop = p.StopLossPct > 0 ? price * (1 - (double)p.StopLossPct / 100) : 0,
                    Target = p.TakeProfitPct > 0 ? price * (1 + (double)p.TakeProfitPct / 100) : double.MaxValue,
                    EnteredAtClose = atClose,
                });
            }

            // 1) 前一天的訊號：今天開盤買
            foreach (var sg in pending)
            {
                if (!daily.TryGetValue(sg.Code, out var s)) continue;
                int i = s.IndexOf(date);
                if (i < 0) continue;
                Buy(sg, s.Open[i], false);
            }
            pending.Clear();

            // 2) 檢查出場
            foreach (var x in positions.ToList())
            {
                if (!daily.TryGetValue(x.Code, out var s)) continue;
                int i = s.IndexOf(date);
                if (i < 0) continue;              // 停牌
                if (x.EnteredAtClose && x.EntryIdx == di) continue; // 收盤才買的，隔天才開始判斷
                double o = s.Open[i], h = s.High[i], l = s.Low[i], c = s.Close[i];
                bool sameDayOpenEntry = !x.EnteredAtClose && x.EntryIdx == di;
                double price = double.NaN; string reason = "";
                if (!sameDayOpenEntry && x.Stop > 0 && o <= x.Stop) { price = o; reason = "停損"; }
                else if (!sameDayOpenEntry && o >= x.Target) { price = o; reason = "停利"; }
                else if (x.Stop > 0 && l <= x.Stop) { price = x.Stop; reason = "停損"; }
                else if (h >= x.Target) { price = x.Target; reason = "停利"; }
                // 跌破 20 日線：前一天收盤還在 20 日線之上、今天收盤跌破（真正的「跌破」）；進場當天不判斷
                else if (p.ExitBelowMa20 && i >= 21 && x.EntryIdx != di && c < Ind(s).Ma20[i] && s.Close[i - 1] >= Ind(s).Ma20[i - 1])
                { price = c; reason = "跌破20日線"; }
                else if (p.MaxHoldDays > 0 && di - x.EntryIdx >= p.MaxHoldDays) { price = c; reason = "持有到期"; }
                if (double.IsNaN(price)) continue;
                double gross = x.Shares * price;
                double proceeds = gross - Fee(gross) - gross * TaxRate;
                cash += proceeds;
                double pnl = proceeds - x.Cost;
                r.Trades.Add(new BtTrade(x.Code, x.Name, x.EntryDate, x.EntryPrice, date, price, pnl / x.Cost * 100, pnl, di - x.EntryIdx, reason));
                positions.Remove(x);
                lastExit[x.Code] = di;
            }

            // 3) 今天收盤的訊號
            var sigs = signals[di].Signals;
            if (sigs.Count > 0) { r.SignalDays++; r.TotalSignals += sigs.Count; }
            if (p.BuyNextOpen) pending.AddRange(sigs.Take(p.MaxPositions * 3));
            else
            {
                equityNow = cash + positions.Sum(x => x.Shares * LastClose(x.Code, date));
                foreach (var sg in sigs)
                {
                    if (!daily.TryGetValue(sg.Code, out var s)) continue;
                    int i = s.IndexOf(date);
                    if (i >= 0) Buy(sg, s.Close[i], true);
                }
            }

            // 4) 記錄淨值
            r.Dates.Add(date);
            r.Equity.Add(cash + positions.Sum(x => x.Shares * LastClose(x.Code, date)));
            if (bench != null)
            {
                int bi = bench.IndexAtOrBefore(date);
                double bc = bi >= 0 ? bench.Close[bi] : double.NaN;
                if (double.IsNaN(benchStart) && !double.IsNaN(bc)) benchStart = bc;
                r.Benchmark.Add(double.IsNaN(benchStart) || double.IsNaN(bc) ? double.NaN : (double)p.Capital * bc / benchStart);
            }
        }

        // 期末仍持有：以最後收盤價結算（標示「期末持有」）
        if (signals.Count > 0)
        {
            int last = signals[^1].Date;
            foreach (var x in positions)
            {
                double price = LastClose(x.Code, last);
                double gross = x.Shares * price;
                double proceeds = gross - Fee(gross) - gross * TaxRate;
                r.Trades.Add(new BtTrade(x.Code, x.Name, x.EntryDate, x.EntryPrice, last, price, (proceeds - x.Cost) / x.Cost * 100, proceeds - x.Cost, signals.Count - 1 - x.EntryIdx, "期末持有"));
            }
        }
        if (bench == null) r.Warnings.Add($"找不到 {benchmarkCode} 的日線，無法和大盤比較。");
        return r;
    }

    double LastClose(string code, int date)
    {
        if (!daily.TryGetValue(code, out var s)) return 0;
        int i = s.IndexAtOrBefore(date);
        return i >= 0 ? s.Close[i] : 0;
    }

    /// <summary>參數比較：每組停損／停利各跑全期、前半段、後半段</summary>
    public List<ParamRow> RunGrid(List<(int Date, List<BtSignal> Signals)> signals, BacktestSettings baseSettings, List<double> stops, List<double> takes)
    {
        var rows = new List<ParamRow>();
        int half = signals.Count / 2;
        var first = signals.Take(half).ToList();
        var second = signals.Skip(half).ToList();
        foreach (var st in stops)
            foreach (var tk in takes)
            {
                var p = JsonSerializer.Deserialize<BacktestSettings>(JsonSerializer.Serialize(baseSettings))!;
                p.StopLossPct = (decimal)st; p.TakeProfitPct = (decimal)tk;
                rows.Add(new ParamRow(st, tk, Simulate(signals, p), Simulate(first, p), Simulate(second, p)));
            }
        return rows;
    }

    public static List<double> ParseList(string s) =>
        s.Split(new[] { ',', '，', ' ', '、', '/' }, StringSplitOptions.RemoveEmptyEntries)
         .Select(x => double.TryParse(x, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : double.NaN)
         .Where(v => !double.IsNaN(v) && v >= 0).Distinct().ToList();
}

/// <summary>參數比較的一列：同一組選股條件、不同停損／停利，分前半段與後半段</summary>
public record ParamRow(double Stop, double Take, BacktestResult Full, BacktestResult First, BacktestResult Second);

public static class CriteriaText
{
    static string N(decimal v) => v.ToString("0.##");

    /// <summary>把勾選的條件轉成一行一個的中文說明（回測頁顯示用）</summary>
    public static List<string> Describe(ScreenCriteria c)
    {
        var l = new List<string>();
        if (c.Market == 1) l.Add("上市"); else if (c.Market == 2) l.Add("上櫃");
        if (!string.IsNullOrWhiteSpace(c.IndustryKeyword)) l.Add($"產業：{c.IndustryKeyword}");
        if (!string.IsNullOrWhiteSpace(c.CodeOrNameKeyword)) l.Add($"代號/名稱：{c.CodeOrNameKeyword}");
        if (c.WatchlistOnly) l.Add("只看自選股");
        if (c.UseYoY) l.Add($"營收年增率 ≥ {N(c.YoYMin)}%");
        if (c.UseYoYMax) l.Add($"營收年增率 ≤ {N(c.YoYMax)}%");
        if (c.UseMoM) l.Add($"營收月增率 ≥ {N(c.MoMMin)}%");
        if (c.UseCumYoY) l.Add($"累計營收年增率 ≥ {N(c.CumYoYMin)}%");
        if (c.UseStreak) l.Add($"連續 {c.StreakMonths} 個月年增率 ≥ {N(c.StreakYoYMin)}%");
        if (c.UseAvg3) l.Add($"近 {c.AvgMonths} 個月平均年增率 ≥ {N(c.Avg3Min)}%");
        if (c.UseHigh) l.Add($"營收創 {c.HighMonths} 個月新高");
        if (c.UseMoMStreak) l.Add($"營收連續 {c.MoMStreakMonths} 個月月增");
        if (c.UseYoYAccel) l.Add("年增率比上月提高");
        if (c.UseTtm) l.Add($"近 12 月營收年增率 ≥ {N(c.TtmMin)}%");
        if (c.UseRevenueMin) l.Add($"當月營收 ≥ {N(c.RevenueMinYi)} 億");
        if (c.UseQEps) l.Add($"單季 EPS ≥ {N(c.QEpsMin)}");
        if (c.UseQEpsYoY) l.Add($"單季 EPS 年增率 ≥ {N(c.QEpsYoYMin)}%");
        if (c.UseQEpsQoQ) l.Add($"單季 EPS 季增率 ≥ {N(c.QEpsQoQMin)}%");
        if (c.UseEps4Q) l.Add($"近四季 EPS ≥ {N(c.Eps4QMin)}");
        if (c.UseEps4QYoY) l.Add($"近四季 EPS 年增率 ≥ {N(c.Eps4QYoYMin)}%");
        if (c.UseEpsStreak) l.Add($"單季 EPS 連續 {c.EpsStreakQuarters} 季年增");
        if (c.UseYearEpsGrowth) l.Add($"年度 EPS 成長率 ≥ {N(c.YearEpsGrowthMin)}%");
        if (c.UsePeMax) l.Add($"本益比 ≤ {N(c.PeMax)}");
        if (c.UsePegMax) l.Add($"PEG ≤ {N(c.PegMax)}");
        if (c.UseYieldMin) l.Add($"殖利率 ≥ {N(c.YieldMin)}%（回測不使用）");
        if (c.UsePriceMax) l.Add($"股價 ≤ {N(c.PriceMax)}");
        if (c.UseTech3) l.Add("技術面：MACD 翻正＋布林開口＋站上 20 日線");
        if (l.Count == 0) l.Add("（沒有勾選任何條件：全部股票都會是訊號）");
        return l;
    }
}
