using System;
using System.Collections.Generic;

namespace TwScreener.Core;

/// <summary>單一公司單月營收（金額單位：千元）</summary>
public class MonthlyRevenue
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Market { get; set; } = "";   // 上市 / 上櫃
    public string Industry { get; set; } = "";
    public int Year { get; set; }               // 西元年
    public int Month { get; set; }
    public decimal Revenue { get; set; }
    public decimal? PrevMonthRevenue { get; set; }
    public decimal? LastYearRevenue { get; set; }
    public decimal? MoM { get; set; }           // %
    public decimal? YoY { get; set; }           // %
    public decimal? CumRevenue { get; set; }
    public decimal? CumLastYear { get; set; }
    public decimal? CumYoY { get; set; }        // %
    public string Note { get; set; } = "";

    public int Key => Year * 100 + Month;
}

/// <summary>單一公司某季「累計」基本每股盈餘（年初至該季）</summary>
public class QuarterEps
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Market { get; set; } = "";
    public int Year { get; set; }   // 西元年
    public int Quarter { get; set; }
    public decimal CumEps { get; set; }
    /// <summary>累計「淨利（損）歸屬於母公司業主」（千元），用來排除股本變動對 EPS 的影響</summary>
    public decimal? CumNetIncome { get; set; }
}

/// <summary>某季累計 EPS 與累計歸屬母公司淨利</summary>
public readonly record struct EpsPoint(decimal Eps, decimal? NI)
{
    public static implicit operator EpsPoint(decimal eps) => new(eps, null);
}

public record YearValue(int Year, decimal Value);

/// <summary>某個盈餘所屬年度的股利（元/股）</summary>
public record DividendYear(int Year, decimal Cash, decimal Stock)
{
    public decimal Total => Cash + Stock;
}

/// <summary>明細用：單季 EPS 與單季淨利</summary>
public record QuarterPoint(int Year, int Quarter, decimal Eps, decimal? NetIncome);

/// <summary>篩選結果的一列</summary>
public class StockMetrics
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Market { get; set; } = "";
    public string Industry { get; set; } = "";
    public int DataMonth { get; set; }               // yyyyMM

    public decimal Revenue { get; set; }             // 千元
    public decimal? MoM { get; set; }
    public decimal? YoY { get; set; }
    public decimal? CumYoY { get; set; }
    public decimal? Avg3YoY { get; set; }
    public int YoYPositiveStreak { get; set; }       // 連續年增(>0)月數
    public int MoMStreak { get; set; }               // 營收連續月增月數
    public decimal? PrevYoY { get; set; }            // 上月年增率
    public int HighMonths { get; set; }              // 創幾個月新高(含當月)，例如 24 表示近 24 個月最高
    public decimal? Ttm12YoY { get; set; }           // 近12月營收年增率

    public string? EpsQuarterLabel { get; set; }     // 例如 2026Q3
    public decimal? QEps { get; set; }               // 單季 EPS
    public decimal? QEpsYoY { get; set; }            // 單季 EPS 年增率%
    public decimal? QEpsQoQ { get; set; }            // 單季 EPS 季增率%
    public decimal? Eps4Q { get; set; }              // 近四季 EPS
    public decimal? Eps4QYoY { get; set; }           // 近四季 EPS 年增率%
    public int EpsYoYStreak { get; set; }            // 單季 EPS 連續年增季數
    public int? LastFullYear { get; set; }
    public decimal? YearEps { get; set; }            // 最近完整年度 EPS
    public decimal? YearEpsGrowth { get; set; }      // 年度 EPS 成長率%

    // 股價（最新交易日）
    public decimal? Close { get; set; }
    public decimal? PE { get; set; }
    public decimal? Yield { get; set; }
    public decimal? PB { get; set; }
    public decimal? PEG { get; set; }                // 本益比 / 近四季EPS年增率
    public TechSignal? Tech { get; set; }            // 最新交易日的技術訊號（需日線資料）
    public string TechText => Tech?.Text ?? "";
    public int? TechScore => Tech?.Score;

    // 虧轉盈旗標（基期 ≤ 0 且本期 > 0，成長率無法計算）
    public bool QEpsYoYTurn { get; set; }
    public bool QEpsQoQTurn { get; set; }
    public bool Eps4QYoYTurn { get; set; }
    public bool YearEpsTurn { get; set; }

    public decimal? QNetIncome { get; set; }          // 最新單季歸屬母公司淨利（千元）
    public decimal? ShareChange { get; set; }         // 股本變動%（以淨利/EPS 推算的股數，與去年同季比）
    public bool GrowthByNetIncome { get; set; }       // 成長率是否以淨利計算
    public decimal? LatestShares { get; set; }        // 最新季別隱含股數（千股）
    public List<YearValue> AnnualEps { get; set; } = new(); // 各年度 EPS（財報第 4 季累計）

    /// <summary>依最新股數還原的單季 EPS（單季淨利 ÷ 最新股數），股本變動前後可直接比較</summary>
    public decimal? RestatedEps(QuarterPoint q) =>
        LatestShares is decimal sh && sh != 0 && q.NetIncome is decimal ni ? Math.Round(ni / sh, 2) : null;

    // 給明細視窗用
    public List<MonthlyRevenue> RevenueHistory { get; set; } = new();
    public List<QuarterPoint> QuarterEpsHistory { get; set; } = new();
}

public class ScreenCriteria
{
    public int Market { get; set; } = 0; // 0 全部 1 上市 2 上櫃
    public string IndustryKeyword { get; set; } = "";
    public string CodeOrNameKeyword { get; set; } = "";

    public bool UseYoY { get; set; } = true;       public decimal YoYMin { get; set; } = 20;
    public bool UseYoYMax { get; set; }            public decimal YoYMax { get; set; } = 500;   // 排除基期過低的極端值
    public bool UseMoM { get; set; }               public decimal MoMMin { get; set; } = 0;
    public bool UseCumYoY { get; set; }            public decimal CumYoYMin { get; set; } = 10;
    public bool UseStreak { get; set; } = true;    public int StreakMonths { get; set; } = 3; public decimal StreakYoYMin { get; set; } = 10;
    public bool UseAvg3 { get; set; }              public decimal Avg3Min { get; set; } = 15; public int AvgMonths { get; set; } = 3;
    public bool UseMoMStreak { get; set; }         public int MoMStreakMonths { get; set; } = 2;  // 營收連續 N 個月月增
    public bool UseYoYAccel { get; set; }          // 年增率較上月提高（成長加速）
    public bool UseHigh { get; set; }              public int HighMonths { get; set; } = 12;
    public bool UseTtm { get; set; }               public decimal TtmMin { get; set; } = 10;
    public bool UseRevenueMin { get; set; }        public decimal RevenueMinYi { get; set; } = 1; // 億元

    public bool UseQEps { get; set; }              public decimal QEpsMin { get; set; } = 0.5m;
    public bool UseQEpsYoY { get; set; }           public decimal QEpsYoYMin { get; set; } = 20;
    public bool UseQEpsQoQ { get; set; }           public decimal QEpsQoQMin { get; set; } = 0;
    public bool UseEps4Q { get; set; }             public decimal Eps4QMin { get; set; } = 2;
    public bool UseEps4QYoY { get; set; }          public decimal Eps4QYoYMin { get; set; } = 20;
    public bool UseEpsStreak { get; set; }         public int EpsStreakQuarters { get; set; } = 2;
    public bool UseYearEpsGrowth { get; set; }     public decimal YearEpsGrowthMin { get; set; } = 20;

    public bool UsePeMax { get; set; }             public decimal PeMax { get; set; } = 25;
    public bool UsePegMax { get; set; }            public decimal PegMax { get; set; } = 1;
    public bool UseYieldMin { get; set; }          public decimal YieldMin { get; set; } = 3;
    public bool UsePriceMax { get; set; }          public decimal PriceMax { get; set; } = 100;

    /// <summary>技術面：MACD 翻正＋布林從低檔往上開口＋站上 20 日線且 20 日線向上（三條件同時成立）</summary>
    public bool UseTech3 { get; set; }

    /// <summary>只看自選股</summary>
    public bool WatchlistOnly { get; set; }

    /// <summary>基期為負或 0、本期為正（虧轉盈）時，成長率條件視為符合</summary>
    public bool TurnaroundCountsAsGrowth { get; set; } = true;
}
