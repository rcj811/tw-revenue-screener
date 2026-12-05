using System;
using System.Collections.Generic;
using System.Linq;

namespace TwScreener.Core;

/// <summary>某一天的技術訊號</summary>
public class TechSignal
{
    public int Date;
    public bool MacdFlip;      // MACD 柱狀體由負翻正，且翻正後 2 根柱體沒有縮回
    public bool BollOpen;      // 布林通道從壓縮（低檔）往上開口
    public bool Ma20Up;        // 收盤站上 20 日線，且 20 日線向上
    public bool KdGoldLow;     // K < 50 且 K 由下往上穿過 D
    public bool VolSurge;      // 成交量 > 前 5 日均量 1.5 倍
    public bool BelowMa20;     // 收盤跌破 20 日線
    public bool Ma20Down;      // 20 日線下彎
    public bool Tech3 => MacdFlip && BollOpen && Ma20Up;

    /// <summary>排序用的訊號強度：三條件最高，跌破月線扣分</summary>
    public int Score => (Tech3 ? 100 : 0) + (MacdFlip ? 20 : 0) + (BollOpen ? 20 : 0) + (Ma20Up ? 10 : 0) + (KdGoldLow ? 5 : 0) + (VolSurge ? 3 : 0) - (BelowMa20 ? 10 : 0);

    /// <summary>結果表「技術訊號」欄的文字</summary>
    public string Text
    {
        get
        {
            var parts = new List<string>();
            if (Tech3) parts.Add("✓三條件");
            else
            {
                if (MacdFlip) parts.Add("MACD翻正");
                if (BollOpen) parts.Add("布林開口");
            }
            if (KdGoldLow) parts.Add("KD低檔金叉");
            if (VolSurge) parts.Add("量增");
            if (BelowMa20) parts.Add("破月線");
            return string.Join(" ", parts);
        }
    }
}

/// <summary>技術指標（全部用還原後價格計算）</summary>
public class Indicators
{
    public double[] Ma20 = Array.Empty<double>(), Osc = Array.Empty<double>(), Bw = Array.Empty<double>(), Upper = Array.Empty<double>(),
        Lower = Array.Empty<double>(), K = Array.Empty<double>(), D = Array.Empty<double>(), Dif = Array.Empty<double>(), Dea = Array.Empty<double>();

    /// <summary>布林開口判斷至少需要的天數（120 天帶寬百分位＋20 日均線）</summary>
    public const int MinBars = 140;

    public static Indicators Compute(DailySeries s)
    {
        int n = s.Count;
        var r = new Indicators
        {
            Ma20 = new double[n], Osc = new double[n], Bw = new double[n], Upper = new double[n], Lower = new double[n],
            K = new double[n], D = new double[n], Dif = new double[n], Dea = new double[n]
        };
        if (n == 0) return r;
        // MACD(12,26,9)
        double e12 = s.Close[0], e26 = s.Close[0], dea = 0;
        for (int i = 0; i < n; i++)
        {
            double c = s.Close[i];
            e12 += 2.0 / 13 * (c - e12);
            e26 += 2.0 / 27 * (c - e26);
            double dif = e12 - e26;
            dea = i == 0 ? dif : dea + 2.0 / 10 * (dif - dea);
            r.Dif[i] = dif; r.Dea[i] = dea; r.Osc[i] = dif - dea;
        }
        // 20 日均線、布林(20,2)
        double sum = 0, sum2 = 0;
        for (int i = 0; i < n; i++)
        {
            sum += s.Close[i]; sum2 += s.Close[i] * s.Close[i];
            if (i >= 20) { sum -= s.Close[i - 20]; sum2 -= s.Close[i - 20] * s.Close[i - 20]; }
            int cnt = Math.Min(i + 1, 20);
            double ma = sum / cnt, sd = Math.Sqrt(Math.Max(0, sum2 / cnt - ma * ma));
            r.Ma20[i] = ma;
            r.Upper[i] = ma + 2 * sd; r.Lower[i] = ma - 2 * sd;
            r.Bw[i] = ma > 0 ? 4 * sd / ma : 0;
        }
        // KD(9,3,3)
        double k = 50, d = 50;
        for (int i = 0; i < n; i++)
        {
            int from = Math.Max(0, i - 8);
            double hh = double.MinValue, ll = double.MaxValue;
            for (int j = from; j <= i; j++) { hh = Math.Max(hh, s.High[j]); ll = Math.Min(ll, s.Low[j]); }
            double rsv = hh > ll ? (s.Close[i] - ll) / (hh - ll) * 100 : 50;
            k = k * 2 / 3 + rsv / 3;
            d = d * 2 / 3 + k / 3;
            r.K[i] = k; r.D[i] = d;
        }
        return r;
    }

    /// <summary>第 i 天的技術訊號；資料不足的項目為 false</summary>
    public TechSignal Signal(DailySeries s, int i)
    {
        var t = new TechSignal { Date = s.Dates[i] };
        if (i < 35) return t;

        // MACD 翻正：f 日由 ≤0 翻 >0，f+1、f+2 柱體不縮回，f 到 i 都維持正值；翻正後第 2～4 天有效
        for (int f = i - 4; f <= i - 2; f++)
        {
            if (f < 1) continue;
            if (Osc[f - 1] <= 0 && Osc[f] > 0 && Osc[f + 1] >= Osc[f] && Osc[f + 2] >= Osc[f + 1])
            {
                bool allPos = true;
                for (int j = f; j <= i; j++) if (Osc[j] <= 0) { allPos = false; break; }
                if (allPos) { t.MacdFlip = true; break; }
            }
        }

        // 20 日線
        double c = s.Close[i];
        if (i >= 25)
        {
            t.Ma20Up = c > Ma20[i] && Ma20[i] > Ma20[i - 5];
            t.Ma20Down = Ma20[i] < Ma20[i - 1];
        }
        t.BelowMa20 = i >= 20 && c < Ma20[i];

        // 布林開口：帶寬連續 2 天放大、上軌上揚、收盤在中軌之上，且開口前 10 天內帶寬曾在過去 120 天的最低 20%（壓縮）
        if (i >= MinBars)
        {
            if (Bw[i] > Bw[i - 1] && Bw[i - 1] > Bw[i - 2] && Upper[i] > Upper[i - 1] && c > Ma20[i])
            {
                var hist = new double[120];
                Array.Copy(Bw, i - 120, hist, 0, 120);
                Array.Sort(hist);
                double p20 = hist[23];
                double recentMin = double.MaxValue;
                for (int j = i - 10; j <= i - 2; j++) recentMin = Math.Min(recentMin, Bw[j]);
                t.BollOpen = recentMin <= p20;
            }
        }

        // KD 低檔金叉
        t.KdGoldLow = K[i - 1] <= D[i - 1] && K[i] > D[i] && K[i] < 50;

        // 量增：今日量 > 前 5 日均量 1.5 倍
        if (i >= 5)
        {
            double avg = 0;
            for (int j = i - 5; j < i; j++) avg += s.Volume[j];
            avg /= 5;
            t.VolSurge = avg > 0 && s.Volume[i] > avg * 1.5;
        }
        return t;
    }

    /// <summary>全市場最新一天的技術訊號（選股頁用）</summary>
    public static Dictionary<string, TechSignal> LatestSignals(IReadOnlyDictionary<string, DailySeries> daily)
    {
        var result = new Dictionary<string, TechSignal>();
        if (daily.Count == 0) return result;
        int latest = daily.Values.Where(s => s.Count > 0).Max(s => s.Dates[^1]);
        foreach (var (code, s) in daily)
        {
            if (s.Count == 0 || s.Dates[^1] != latest) continue; // 今天沒交易（停牌）不給訊號
            result[code] = Compute(s).Signal(s, s.Count - 1);
        }
        return result;
    }
}
