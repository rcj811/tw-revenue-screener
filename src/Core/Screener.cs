using System;
using System.Collections.Generic;
using System.Linq;

namespace TwScreener.Core;

public static class Screener
{
    static int PrevKey(int key) { int y = key / 100, m = key % 100; return m == 1 ? (y - 1) * 100 + 12 : key - 1; }

    public static decimal? Pct(decimal cur, decimal prev) =>
        prev > 0 ? Math.Round((cur - prev) / prev * 100m, 2) : null;

    /// <summary>計算所有股票在 targetKey(yyyyMM) 的各項指標</summary>
    public static List<StockMetrics> Compute(
        IReadOnlyDictionary<string, List<MonthlyRevenue>> revByCode,
        IReadOnlyDictionary<string, Dictionary<(int Y, int Q), EpsPoint>> cumEpsByCode,
        int targetKey,
        IReadOnlyDictionary<string, PriceInfo>? prices = null,
        bool growthByNetIncome = true,
        IReadOnlyDictionary<string, TechSignal>? tech = null)
    {
        var list = new List<StockMetrics>();
        foreach (var (code, rawSeries) in revByCode)
        {
            var series = rawSeries.OrderBy(r => r.Key).ToList();
            int idx = series.FindIndex(r => r.Key == targetKey);
            if (idx < 0) continue;
            var cur = series[idx];
            var m = new StockMetrics
            {
                Code = code, Name = cur.Name, Market = cur.Market, Industry = cur.Industry,
                DataMonth = targetKey, Revenue = cur.Revenue,
                MoM = cur.MoM ?? (cur.PrevMonthRevenue is decimal p ? Pct(cur.Revenue, p) : null),
                YoY = YoYOf(cur), CumYoY = cur.CumYoY,
                RevenueHistory = series.Take(idx + 1).ToList(),
            };

            m.YoYPositiveStreak = YoYStreak(m.RevenueHistory, 0m);
            m.MoMStreak = MoMStreak(m.RevenueHistory);
            if (idx > 0 && series[idx - 1].Key == PrevKey(targetKey)) m.PrevYoY = YoYOf(series[idx - 1]);

            // 近 3 月平均年增率（需連續 3 個月都有資料）
            m.Avg3YoY = AvgYoY(m.RevenueHistory, 3);

            // 創幾個月新高
            int high = 1; int k = idx - 1; int expect = PrevKey(targetKey);
            while (k >= 0 && series[k].Key == expect && series[k].Revenue < cur.Revenue)
            { high++; k--; expect = PrevKey(expect); }
            m.HighMonths = high;

            // 近 12 月營收年增率：用各月的「去年同月營收」欄位
            var last12 = LastConsecutive(m.RevenueHistory, 12);
            if (last12 != null && last12.All(r => r.LastYearRevenue is decimal v && v > 0))
                m.Ttm12YoY = Pct(last12.Sum(r => r.Revenue), last12.Sum(r => r.LastYearRevenue!.Value));

            if (cumEpsByCode.TryGetValue(code, out var cum)) FillEps(m, cum, growthByNetIncome);
            if (tech != null && tech.TryGetValue(code, out var ts)) m.Tech = ts;
            if (prices != null && prices.TryGetValue(code, out var pi))
            {
                m.Close = pi.Close; m.PE = pi.PE; m.Yield = pi.Yield; m.PB = pi.PB;
                if (m.PE == null && m.Close != null && m.Eps4Q > 0) m.PE = Math.Round(m.Close.Value / m.Eps4Q.Value, 2);
                if (m.PE > 0 && m.Eps4QYoY > 0) m.PEG = Math.Round(m.PE.Value / m.Eps4QYoY.Value, 2);
            }
            list.Add(m);
        }
        return list;
    }

    public static decimal? YoYOf(MonthlyRevenue r) =>
        r.YoY ?? (r.LastYearRevenue is decimal v ? Pct(r.Revenue, v) : null);

    static List<MonthlyRevenue>? LastConsecutive(List<MonthlyRevenue> hist, int n)
    {
        if (hist.Count < n) return null;
        var tail = hist.Skip(hist.Count - n).ToList();
        for (int i = 1; i < tail.Count; i++)
            if (PrevKey(tail[i].Key) != tail[i - 1].Key) return null;
        return tail;
    }

    /// <summary>近 n 個月平均年增率（需連續月份）</summary>
    public static decimal? AvgYoY(List<MonthlyRevenue> hist, int n)
    {
        var tail = LastConsecutive(hist, n);
        if (tail == null || tail.Any(r => YoYOf(r) == null)) return null;
        return Math.Round(tail.Average(r => YoYOf(r)!.Value), 2);
    }

    /// <summary>營收連續月增（本月 &gt; 上月）的月數</summary>
    public static int MoMStreak(List<MonthlyRevenue> hist)
    {
        int n = 0;
        for (int i = hist.Count - 1; i >= 1; i--)
        {
            if (PrevKey(hist[i].Key) != hist[i - 1].Key) break;
            if (hist[i].Revenue > hist[i - 1].Revenue) n++; else break;
        }
        return n;
    }

    /// <summary>由最新月往回數，連續「年增率 ≥ threshold」的月數（threshold=0 時為 &gt; 0）</summary>
    public static int YoYStreak(List<MonthlyRevenue> hist, decimal threshold)
    {
        int n = 0;
        for (int i = hist.Count - 1; i >= 0; i--)
        {
            if (i < hist.Count - 1 && PrevKey(hist[i + 1].Key) != hist[i].Key) break;
            var y = YoYOf(hist[i]);
            bool ok = y != null && (threshold == 0 ? y > 0 : y >= threshold);
            if (!ok) break;
            n++;
        }
        return n;
    }

    /// <summary>成長率；基期 ≤ 0 時回傳 null，並以 turn 表示是否虧轉盈/改善至正</summary>
    static decimal? Growth(decimal cur, decimal prev, out bool turn)
    {
        turn = false;
        if (prev > 0) return Math.Round((cur - prev) / prev * 100m, 2);
        turn = cur > 0;
        return null;
    }

    static int QIndex(int y, int q) => y * 4 + (q - 1);

    /// <summary>
    /// 由累計 EPS/淨利推算單季數字。
    /// 公司若在年度中辦理盈餘轉增資、股票股利、分割或減資，財報會以新股數追溯調整「當期累計 EPS」，
    /// 但前一季的累計 EPS 仍是舊股數，直接相減會失真（例如出現大幅負值）。
    /// 因此有淨利資料時：單季 EPS = 單季淨利 ÷ 本季隱含股數（累計淨利 ÷ 累計 EPS）。
    /// 成長率預設以淨利計算，不受股本變動影響。
    /// </summary>
    static void FillEps(StockMetrics m, Dictionary<(int Y, int Q), EpsPoint> cum, bool byNI)
    {
        // 隱含股數（千股）：累計淨利(千元) ÷ 累計 EPS；EPS 太小或正負不一致時不可靠
        decimal? Shares(int y, int q)
        {
            if (!cum.TryGetValue((y, q), out var p) || p.NI is not decimal ni) return null;
            if (Math.Abs(p.Eps) < 0.05m || ni == 0 || Math.Sign(ni) != Math.Sign(p.Eps)) return null;
            return ni / p.Eps;
        }

        var singleEps = new SortedDictionary<int, decimal>();
        var singleNI = new SortedDictionary<int, decimal>();
        foreach (var ((y, q), v) in cum)
        {
            decimal? ni = null;
            if (q == 1) ni = v.NI;
            else if (cum.TryGetValue((y, q - 1), out var prev) && v.NI is decimal a && prev.NI is decimal b) ni = a - b;
            if (ni is decimal n) singleNI[QIndex(y, q)] = n;

            if (q == 1) singleEps[QIndex(y, 1)] = v.Eps;
            else if (ni is decimal n2 && Shares(y, q) is decimal sh) singleEps[QIndex(y, q)] = Math.Round(n2 / sh, 2);
            else if (cum.TryGetValue((y, q - 1), out var prev2)) singleEps[QIndex(y, q)] = v.Eps - prev2.Eps;
        }
        m.QuarterEpsHistory = singleEps.Select(kv => new QuarterPoint(kv.Key / 4, kv.Key % 4 + 1, kv.Value,
            singleNI.TryGetValue(kv.Key, out var n) ? n : null)).ToList();
        m.GrowthByNetIncome = byNI;

        // 成長率用的數列：淨利（預設）或 EPS；該公司完全沒有淨利資料時改用 EPS
        bool useNI = byNI && singleNI.Count > 0;
        var g = useNI ? singleNI : singleEps;

        if (singleEps.Count > 0)
        {
            int last = singleEps.Keys.Max();
            decimal qe = singleEps[last];
            m.EpsQuarterLabel = $"{last / 4}Q{last % 4 + 1}";
            m.QEps = qe;
            if (singleNI.TryGetValue(last, out var lastNi)) m.QNetIncome = lastNi;

            if (g.TryGetValue(last, out var cur))
            {
                if (g.TryGetValue(last - 4, out var ly)) { m.QEpsYoY = Growth(cur, ly, out var t); m.QEpsYoYTurn = t; }
                if (g.TryGetValue(last - 1, out var lq)) { m.QEpsQoQ = Growth(cur, lq, out var t); m.QEpsQoQTurn = t; }
            }

            if (Enumerable.Range(0, 4).All(i => singleEps.ContainsKey(last - i)))
            {
                // 近四季 EPS：有淨利與股數時用「近四季淨利 ÷ 最新股數」，避免不同股數基礎相加
                var sh = Shares(last / 4, last % 4 + 1);
                if (sh != null && Enumerable.Range(0, 4).All(i => singleNI.ContainsKey(last - i)))
                    m.Eps4Q = Math.Round(Enumerable.Range(0, 4).Sum(i => singleNI[last - i]) / sh.Value, 2);
                else
                    m.Eps4Q = Enumerable.Range(0, 4).Sum(i => singleEps[last - i]);
            }
            if (Enumerable.Range(0, 8).All(i => g.ContainsKey(last - i)))
            {
                var cur4 = Enumerable.Range(0, 4).Sum(i => g[last - i]);
                var prev4 = Enumerable.Range(4, 4).Sum(i => g[last - i]);
                m.Eps4QYoY = Growth(cur4, prev4, out var t); m.Eps4QYoYTurn = t;
            }

            int streak = 0;
            for (int qi = last; g.ContainsKey(qi) && g.ContainsKey(qi - 4); qi--)
            {
                if (g[qi] > g[qi - 4]) streak++; else break;
            }
            m.EpsYoYStreak = streak;

            // 股本變動：本季隱含股數 vs 去年同季
            var shNow = Shares(last / 4, last % 4 + 1);
            m.LatestShares = shNow;
            var shLy = Shares(last / 4 - 1, last % 4 + 1);
            if (shNow != null && shLy != null) m.ShareChange = Math.Round((shNow.Value / shLy.Value - 1) * 100, 1);
        }

        var fullYears = cum.Keys.Where(k => k.Q == 4).Select(k => k.Y).OrderByDescending(y => y).ToList();
        m.AnnualEps = fullYears.OrderBy(y => y).Select(y => new YearValue(y, cum[(y, 4)].Eps)).ToList();
        if (fullYears.Count > 0)
        {
            int fy = fullYears[0];
            m.LastFullYear = fy; m.YearEps = cum[(fy, 4)].Eps;
            if (cum.TryGetValue((fy - 1, 4), out var py))
            {
                if (useNI && cum[(fy, 4)].NI is decimal a && py.NI is decimal b) { m.YearEpsGrowth = Growth(a, b, out var t); m.YearEpsTurn = t; }
                else { m.YearEpsGrowth = Growth(m.YearEps.Value, py.Eps, out var t); m.YearEpsTurn = t; }
            }
        }
    }

    static bool GrowthOk(decimal? pct, bool turn, decimal min, bool turnOk) =>
        pct != null ? pct >= min : (turn && turnOk);

    public static bool Match(StockMetrics m, ScreenCriteria c, ICollection<string>? watchlist = null)
    {
        if (c.WatchlistOnly && (watchlist == null || !watchlist.Contains(m.Code))) return false;
        if (c.Market == 1 && m.Market != "上市") return false;
        if (c.Market == 2 && m.Market != "上櫃") return false;
        if (!string.IsNullOrWhiteSpace(c.IndustryKeyword))
        {
            var kws = c.IndustryKeyword.Split(new[] { ',', '，', ' ', '、' }, StringSplitOptions.RemoveEmptyEntries);
            if (!kws.Any(k => m.Industry.Contains(k))) return false;
        }
        if (!string.IsNullOrWhiteSpace(c.CodeOrNameKeyword))
        {
            var kw = c.CodeOrNameKeyword.Trim();
            if (!m.Code.Contains(kw) && !m.Name.Contains(kw)) return false;
        }
        if (c.UseYoY && !(m.YoY >= c.YoYMin)) return false;
        if (c.UseYoYMax && !(m.YoY <= c.YoYMax)) return false;
        if (c.UseMoM && !(m.MoM >= c.MoMMin)) return false;
        if (c.UseCumYoY && !(m.CumYoY >= c.CumYoYMin)) return false;
        if (c.UseStreak && YoYStreak(m.RevenueHistory, c.StreakYoYMin) < c.StreakMonths) return false;
        if (c.UseAvg3 && !(AvgYoY(m.RevenueHistory, Math.Max(1, c.AvgMonths)) >= c.Avg3Min)) return false;
        if (c.UseMoMStreak && m.MoMStreak < c.MoMStreakMonths) return false;
        if (c.UseYoYAccel && !(m.YoY != null && m.PrevYoY != null && m.YoY > m.PrevYoY)) return false;
        if (c.UseHigh && m.HighMonths < c.HighMonths) return false;
        if (c.UseTtm && !(m.Ttm12YoY >= c.TtmMin)) return false;
        if (c.UseRevenueMin && m.Revenue < c.RevenueMinYi * 100000m) return false; // 億 → 千元

        bool t = c.TurnaroundCountsAsGrowth;
        if (c.UseQEps && !(m.QEps >= c.QEpsMin)) return false;
        if (c.UseQEpsYoY && !GrowthOk(m.QEpsYoY, m.QEpsYoYTurn, c.QEpsYoYMin, t)) return false;
        if (c.UseQEpsQoQ && !GrowthOk(m.QEpsQoQ, m.QEpsQoQTurn, c.QEpsQoQMin, t)) return false;
        if (c.UseEps4Q && !(m.Eps4Q >= c.Eps4QMin)) return false;
        if (c.UseEps4QYoY && !GrowthOk(m.Eps4QYoY, m.Eps4QYoYTurn, c.Eps4QYoYMin, t)) return false;
        if (c.UseEpsStreak && m.EpsYoYStreak < c.EpsStreakQuarters) return false;
        if (c.UseYearEpsGrowth && !GrowthOk(m.YearEpsGrowth, m.YearEpsTurn, c.YearEpsGrowthMin, t)) return false;
        if (c.UsePeMax && !(m.PE > 0 && m.PE <= c.PeMax)) return false;
        if (c.UsePegMax && !(m.PEG > 0 && m.PEG <= c.PegMax)) return false;
        if (c.UseYieldMin && !(m.Yield >= c.YieldMin)) return false;
        if (c.UsePriceMax && !(m.Close > 0 && m.Close <= c.PriceMax)) return false;
        if (c.UseTech3 && !(m.Tech?.Tech3 ?? false)) return false;
        return true;
    }
}
