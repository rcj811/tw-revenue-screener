using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using TwScreener.Core;

namespace TwScreener.App;

/// <summary>個股明細：月營收走勢（長條）+ 年增率（折線）、單季 EPS</summary>
public class DetailForm : Form
{
    public event Action<string, bool>? WatchChanged;
    public int RevenueRows { get; }
    public int EpsRows { get; }
    public bool RestatedChart { get; }
    public NewsPanel News { get; } = new();

    public DetailForm(StockMetrics s, bool inWatch)
    {
        Text = $"{s.Code} {s.Name}　{s.Market}／{s.Industry}";
        Font = new Font(UiFont.Family, UiFont.Size);
        Width = 1500; Height = 950;
        StartPosition = FormStartPosition.CenterParent;
        WindowState = FormWindowState.Maximized;

        var summary = new Label
        {
            Dock = DockStyle.Top, Height = (int)(52 * UiFont.Scale), Padding = new Padding(8, 6, 8, 0),
            Text = $"{s.DataMonth / 100}/{s.DataMonth % 100:00} 營收 {s.Revenue / 100000m:N2} 億　年增 {F(s.YoY)}%　月增 {F(s.MoM)}%　累計年增 {F(s.CumYoY)}%　連續年增 {s.YoYPositiveStreak} 個月　創 {s.HighMonths} 個月新高\n" +
                   $"單季EPS {F(s.QEps)}（{s.EpsQuarterLabel}）{(s.ShareChange is decimal sc && Math.Abs(sc) >= 3 ? $"股本變動 {sc:+0.#;-0.#}%　" : "")}年增 {(s.QEpsYoYTurn ? "轉盈" : F(s.QEpsYoY) + "%")}　近四季EPS {F(s.Eps4Q)}　年增 {(s.Eps4QYoYTurn ? "轉盈" : F(s.Eps4QYoY) + "%")}　收盤 {F(s.Close)}　本益比 {F(s.PE)}　PEG {F(s.PEG)}　殖利率 {F(s.Yield)}%"
        };
        var chkWatch = new CheckBox { Text = "★ 自選股", Checked = inWatch, AutoSize = true, Dock = DockStyle.Right };
        chkWatch.CheckedChanged += (_, _) => WatchChanged?.Invoke(s.Code, chkWatch.Checked);
        summary.Controls.Add(chkWatch);

        var hist = s.RevenueHistory.Skip(Math.Max(0, s.RevenueHistory.Count - 36)).ToList();
        var revChart = new BarLineChart
        {
            Dock = DockStyle.Fill, Title = "月營收（億元，長條）與年增率（%，折線）",
            Labels = hist.Select(r => r.Month == 1 ? $"{r.Year % 100}/1" : r.Month.ToString()).ToList(),
            Bars = hist.Select(r => (double)(r.Revenue / 100000m)).ToList(),
            Line = hist.Select(r => Screener.YoYOf(r) is decimal y ? (double?)y : null).ToList(),
        };
        var eh = s.QuarterEpsHistory.Skip(Math.Max(0, s.QuarterEpsHistory.Count - 12)).ToList();
        // 股本有變動時，圖表改用「依最新股數還原」的 EPS，前後季才能比較
        bool restate = s.ShareChange is decimal chg && Math.Abs(chg) >= 3 && eh.All(e => s.RestatedEps(e) != null);
        var epsChart = new BarLineChart
        {
            Dock = DockStyle.Fill, Title = restate ? $"單季 EPS（元，依最新股數還原；股本變動 {s.ShareChange:+0.#;-0.#}%）" : "單季 EPS（元）",
            Labels = eh.Select(e => $"{e.Year % 100}Q{e.Quarter}").ToList(),
            Bars = eh.Select(e => (double)(restate ? s.RestatedEps(e)!.Value : e.Eps)).ToList(),
        };
        RestatedChart = restate;

        // 營收明細表
        var revGrid = MakeGrid();
        revGrid.Columns.Add("ym", "年月"); revGrid.Columns.Add("rev", "營收(百萬)"); revGrid.Columns.Add("mom", "月增%");
        revGrid.Columns.Add("yoy", "年增%"); revGrid.Columns.Add("cum", "累計年增%"); revGrid.Columns.Add("note", "備註");
        foreach (var r in s.RevenueHistory.AsEnumerable().Reverse())
            revGrid.Rows.Add($"{r.Year}/{r.Month:00}", (r.Revenue / 1000m).ToString("N1"), F(r.MoM), F(Screener.YoYOf(r)), F(r.CumYoY), r.Note == "-" ? "" : r.Note);
        RevenueRows = revGrid.Rows.Count;

        var epsGrid = MakeGrid();
        epsGrid.Columns.Add("q", "季別"); epsGrid.Columns.Add("eps", "單季EPS"); epsGrid.Columns.Add("adj", "還原EPS"); epsGrid.Columns.Add("ni", "淨利(百萬)");
        epsGrid.Columns.Add("yoy", s.GrowthByNetIncome ? "淨利年增%" : "EPS年增%"); epsGrid.Columns.Add("qoq", s.GrowthByNetIncome ? "淨利季增%" : "EPS季增%");
        var basis = s.QuarterEpsHistory.ToDictionary(e => e.Year * 4 + e.Quarter - 1,
            e => s.GrowthByNetIncome && e.NetIncome is decimal ni ? ni : e.Eps);
        foreach (var e in s.QuarterEpsHistory.AsEnumerable().Reverse())
        {
            int k = e.Year * 4 + e.Quarter - 1;
            decimal cur = basis[k];
            string G(int pk) => basis.TryGetValue(pk, out var p) ? (p > 0 ? F(Math.Round((cur - p) / p * 100, 2)) : (cur > 0 ? "轉盈" : "")) : "";
            epsGrid.Rows.Add($"{e.Year}Q{e.Quarter}", e.Eps.ToString("0.00"), s.RestatedEps(e)?.ToString("0.00") ?? "", e.NetIncome is decimal n ? (n / 1000m).ToString("N0") : "", G(k - 4), G(k - 1));
        }
        EpsRows = epsGrid.Rows.Count;

        // 年度 EPS 與股利（盈餘所屬年度）
        divChart = new GroupedBarChart
        {
            Dock = DockStyle.Fill, Title = "年度 EPS 與股利（元／股，依盈餘所屬年度）",
            SeriesNames = new() { "EPS", "現金股利", "股票股利" },
            SeriesColors = new() { Color.FromArgb(91, 142, 204), Color.FromArgb(232, 150, 60), Color.FromArgb(120, 180, 110) },
        };
        divGrid = MakeGrid();
        divGrid.Columns.Add("y", "年度"); divGrid.Columns.Add("eps", "EPS"); divGrid.Columns.Add("cash", "現金股利");
        divGrid.Columns.Add("stock", "股票股利"); divGrid.Columns.Add("tot", "合計"); divGrid.Columns.Add("payout", "現金配發率%");
        stock = s;
        FillDividends(null, "股利資料載入中…");

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 36));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 32));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 32));
        layout.Controls.Add(revChart, 0, 0);
        layout.Controls.Add(revGrid, 1, 0);
        layout.Controls.Add(epsChart, 0, 1);
        layout.Controls.Add(epsGrid, 1, 1);
        layout.Controls.Add(divChart, 0, 2);
        layout.Controls.Add(divGrid, 1, 2);

        // 右側：個股新聞
        var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel2 };
        split.Panel1.Controls.Add(layout);
        split.Panel2.Controls.Add(News);
        Controls.Add(split);
        Controls.Add(summary);
        Load += (_, _) => { try { split.SplitterDistance = Math.Max(500, split.Width - 420); } catch { } };
        Shown += async (_, _) =>
        {
            var news = News.LoadAsync(s.Code, s.Name);
            await LoadDividendsAsync();
            await news;
        };
    }

    readonly StockMetrics stock;
    readonly GroupedBarChart divChart;
    readonly DataGridView divGrid;
    public bool DividendsLoaded { get; private set; }
    public int DividendYears { get; private set; }

    async System.Threading.Tasks.Task LoadDividendsAsync()
    {
        try
        {
            var divs = await new DividendService(DataService.DefaultCacheDir).GetAsync(stock.Code, System.Threading.CancellationToken.None);
            if (IsDisposed) return;
            FillDividends(divs, null);
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            FillDividends(null, "股利資料載入失敗：" + ex.Message);
        }
        DividendsLoaded = true;
    }

    /// <summary>合併年度 EPS 與股利，畫並排柱狀圖（最近 7 個年度）</summary>
    void FillDividends(List<DividendYear>? divs, string? message)
    {
        var epsByYear = stock.AnnualEps.ToDictionary(e => e.Year, e => e.Value);
        var divByYear = (divs ?? new()).ToDictionary(d => d.Year);
        var years = epsByYear.Keys.Concat(divByYear.Keys).Distinct().OrderBy(y => y).ToList();
        years = years.Skip(Math.Max(0, years.Count - 7)).ToList();
        divChart.Labels = years.Select(y => y.ToString()).ToList();
        double? none = divs == null ? null : 0.0;
        divChart.Values = years.Select(y => new List<double?>
        {
            epsByYear.TryGetValue(y, out var e) ? (double?)(double)e : null,
            divByYear.TryGetValue(y, out var d) ? (double?)(double)d.Cash : none,
            divByYear.TryGetValue(y, out var d2) ? (double?)(double)d2.Stock : none,
        }).ToList();
        divChart.Message = message;
        divChart.Invalidate();

        divGrid.Rows.Clear();
        foreach (var y in years.AsEnumerable().Reverse())
        {
            epsByYear.TryGetValue(y, out var e);
            bool hasE = epsByYear.ContainsKey(y);
            divByYear.TryGetValue(y, out var d);
            divGrid.Rows.Add(y.ToString(), hasE ? e.ToString("0.00") : "",
                d == null ? "" : d.Cash.ToString("0.####"), d == null ? "" : d.Stock.ToString("0.####"), d == null ? "" : d.Total.ToString("0.####"),
                d != null && hasE && e > 0 ? (d.Cash / e * 100).ToString("0.0") : "");
        }
        DividendYears = divByYear.Count;
    }

    static string F(decimal? d) => d?.ToString("0.##") ?? "-";

    static DataGridView MakeGrid()
    {
        var g = new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.AllCells, BackgroundColor = SystemColors.Window,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        };
        g.CellFormatting += (_, e) =>
        {
            if (e.ColumnIndex < 2 || e.Value is not string sv || g.Columns[e.ColumnIndex].HeaderText.Contains("百萬") || g.Columns[e.ColumnIndex].HeaderText is "單季EPS" or "還原EPS" or "EPS" or "現金股利" or "股票股利" or "合計" or "現金配發率%") return;
            if (sv == "轉盈") e.CellStyle!.ForeColor = Color.Firebrick;
            else if (decimal.TryParse(sv, out var v)) e.CellStyle!.ForeColor = v > 0 ? Color.Firebrick : v < 0 ? Color.ForestGreen : Color.Black;
        };
        return g;
    }
}

/// <summary>多組並排柱狀圖（每個年度 N 根柱子）</summary>
public class GroupedBarChart : Control
{
    public string Title { get; set; } = "";
    public string? Message { get; set; }
    public List<string> Labels { get; set; } = new();
    public List<string> SeriesNames { get; set; } = new();
    public List<Color> SeriesColors { get; set; } = new();
    public List<List<double?>> Values { get; set; } = new(); // [組][序列]

    public GroupedBarChart() { DoubleBuffered = true; ResizeRedraw = true; BackColor = Color.White; }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        using var titleFont = new Font(Font.FontFamily, 10f * UiFont.Scale, FontStyle.Bold);
        using var small = new Font(Font.FontFamily, 8f * UiFont.Scale);
        g.DrawString(Title, titleFont, Brushes.Black, 8, 4);
        // 圖例：放在標題右邊；寬度不夠時改放到標題下一行
        var titleSz = g.MeasureString(Title, titleFont);
        float legendW = SeriesNames.Sum(n => g.MeasureString(n, small).Width + 22);
        bool secondLine = 8 + titleSz.Width + 16 + legendW > Width - 10;
        float ly = secondLine ? 6 + titleSz.Height : 6;
        float lx = Width - 10;
        for (int i = SeriesNames.Count - 1; i >= 0; i--)
        {
            var sz = g.MeasureString(SeriesNames[i], small);
            lx -= sz.Width + 22;
            using var b = new SolidBrush(i < SeriesColors.Count ? SeriesColors[i] : Color.Gray);
            float box = 12 * UiFont.Scale;
            g.FillRectangle(b, lx, ly + (sz.Height - box) / 2, box, box);
            g.DrawString(SeriesNames[i], small, Brushes.Black, lx + box + 2, ly);
        }
        float top = (secondLine ? ly + g.MeasureString("字", small).Height : titleSz.Height + 6) + 8;
        if (!string.IsNullOrEmpty(Message)) g.DrawString(Message, Font, Brushes.Gray, 10, top);
        if (Labels.Count == 0 || Values.Count == 0) { if (string.IsNullOrEmpty(Message)) g.DrawString("無資料", Font, Brushes.Gray, 10, top); return; }

        var area = new RectangleF(50 * UiFont.Scale, top, Width - 50 * UiFont.Scale - 20, Height - top - 28 * UiFont.Scale);
        if (area.Width < 50 || area.Height < 40) return;
        var all = Values.SelectMany(v => v).Where(v => v != null).Select(v => v!.Value).ToList();
        double max = Math.Max(0, all.Count == 0 ? 1 : all.Max()), min = Math.Min(0, all.Count == 0 ? 0 : all.Min());
        if (max == min) max = min + 1;
        max *= 1.12; // 留空間放數值
        float Y(double v) => (float)(area.Bottom - (v - min) / (max - min) * area.Height);

        using var gridPen = new Pen(Color.Gainsboro);
        for (int i = 0; i <= 4; i++)
        {
            double v = min + (max - min) * i / 4;
            g.DrawLine(gridPen, area.Left, Y(v), area.Right, Y(v));
            var s = v.ToString(Math.Abs(max) >= 100 ? "N0" : "0.#");
            var sz = g.MeasureString(s, small);
            g.DrawString(s, small, Brushes.DimGray, area.Left - sz.Width - 2, Y(v) - sz.Height / 2);
        }
        int groups = Labels.Count, series = Math.Max(1, SeriesNames.Count);
        float slot = area.Width / groups;
        float bw = Math.Max(3, slot * 0.8f / series);
        float y0 = Y(0);
        for (int gi = 0; gi < groups && gi < Values.Count; gi++)
        {
            float gx = area.Left + slot * gi + (slot - bw * series) / 2;
            for (int si = 0; si < series && si < Values[gi].Count; si++)
            {
                var v = Values[gi][si];
                if (v == null) continue;
                float x = gx + bw * si, y = Y(v.Value);
                using var b = new SolidBrush(si < SeriesColors.Count ? SeriesColors[si] : Color.Gray);
                g.FillRectangle(b, x, Math.Min(y, y0), bw - 1, Math.Max(1, Math.Abs(y0 - y)));
                if (v.Value != 0)
                {
                    var vs = v.Value.ToString(Math.Abs(v.Value) >= 100 ? "N0" : "0.##");
                    var sz = g.MeasureString(vs, small);
                    g.DrawString(vs, small, Brushes.Black, x + bw / 2 - sz.Width / 2, Math.Min(y, y0) - sz.Height);
                }
            }
            var lab = Labels[gi];
            var lsz = g.MeasureString(lab, small);
            g.DrawString(lab, small, Brushes.DimGray, area.Left + slot * gi + slot / 2 - lsz.Width / 2, area.Bottom + 3);
        }
        g.DrawRectangle(Pens.Silver, area.X, area.Y, area.Width, area.Height);
    }
}

/// <summary>簡單的長條＋折線圖（不依賴外部套件）</summary>
public class BarLineChart : Control
{
    public string Title { get; set; } = "";
    public List<string> Labels { get; set; } = new();
    public List<double> Bars { get; set; } = new();
    public List<double?> Line { get; set; } = new();

    public BarLineChart() { DoubleBuffered = true; ResizeRedraw = true; BackColor = Color.White; }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        using var titleFont = new Font(Font.FontFamily, 10f * UiFont.Scale, FontStyle.Bold);
        g.DrawString(Title, titleFont, Brushes.Black, 8, 4);
        if (Bars.Count == 0) { g.DrawString("無資料", Font, Brushes.Gray, 10, 30); return; }

        var area = new RectangleF(60, 30, Width - 120, Height - 60);
        if (area.Width < 50 || area.Height < 50) return;

        double bMax = Math.Max(0, Bars.Max()), bMin = Math.Min(0, Bars.Min());
        if (bMax == bMin) bMax = bMin + 1;
        float Yb(double v) => (float)(area.Bottom - (v - bMin) / (bMax - bMin) * area.Height);

        using var gridPen = new Pen(Color.Gainsboro);
        using var small = new Font(Font.FontFamily, 8f * UiFont.Scale);
        for (int i = 0; i <= 4; i++)
        {
            double v = bMin + (bMax - bMin) * i / 4;
            float y = Yb(v);
            g.DrawLine(gridPen, area.Left, y, area.Right, y);
            var s = Fmt(v);
            var sz = g.MeasureString(s, small);
            g.DrawString(s, small, Brushes.SteelBlue, area.Left - sz.Width - 2, y - sz.Height / 2);
        }

        float slot = area.Width / Bars.Count;
        float bw = Math.Max(2, slot * 0.65f);
        float y0 = Yb(0);
        for (int i = 0; i < Bars.Count; i++)
        {
            float x = area.Left + slot * i + (slot - bw) / 2;
            float y = Yb(Bars[i]);
            var color = Bars[i] >= 0 ? Color.FromArgb(120, 160, 210) : Color.FromArgb(120, 190, 140);
            using var br = new SolidBrush(color);
            g.FillRectangle(br, x, Math.Min(y, y0), bw, Math.Abs(y0 - y));
            int every = Math.Max(1, (int)Math.Ceiling(Bars.Count / (area.Width / 38f)));
            if (i % every == 0 || i == Bars.Count - 1)
            {
                var lab = i < Labels.Count ? Labels[i] : "";
                var sz = g.MeasureString(lab, small);
                g.DrawString(lab, small, Brushes.DimGray, area.Left + slot * i + slot / 2 - sz.Width / 2, area.Bottom + 3);
            }
            if (Bars.Count <= 16)
            {
                var vs = Fmt(Bars[i]);
                var sz = g.MeasureString(vs, small);
                g.DrawString(vs, small, Brushes.Black, area.Left + slot * i + slot / 2 - sz.Width / 2, Math.Min(y, y0) - sz.Height);
            }
        }

        var pts = Line.Select((v, i) => (v, i)).Where(p => p.v != null).ToList();
        if (pts.Count > 1)
        {
            double lMax = pts.Max(p => p.v!.Value), lMin = pts.Min(p => p.v!.Value);
            lMax = Math.Max(lMax, 0); lMin = Math.Min(lMin, 0);
            if (lMax == lMin) lMax = lMin + 1;
            float Yl(double v) => (float)(area.Bottom - (v - lMin) / (lMax - lMin) * area.Height);
            using var zeroPen = new Pen(Color.IndianRed) { DashStyle = DashStyle.Dash };
            g.DrawLine(zeroPen, area.Left, Yl(0), area.Right, Yl(0));
            for (int i = 0; i <= 4; i++)
            {
                double v = lMin + (lMax - lMin) * i / 4;
                g.DrawString(v.ToString("0") + "%", small, Brushes.Firebrick, area.Right + 4, Yl(v) - 7);
            }
            using var pen = new Pen(Color.Firebrick, 2f);
            var arr = pts.Select(p => new PointF(area.Left + slot * p.i + slot / 2, Yl(p.v!.Value))).ToArray();
            g.DrawLines(pen, arr);
            foreach (var p in arr) g.FillEllipse(Brushes.Firebrick, p.X - 2.5f, p.Y - 2.5f, 5, 5);
        }
        g.DrawRectangle(Pens.Silver, area.X, area.Y, area.Width, area.Height);
    }

    static string Fmt(double v) => Math.Abs(v) >= 100 ? v.ToString("N0") : v.ToString("0.##");
}
