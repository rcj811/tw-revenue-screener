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
        Font = new Font("Microsoft JhengHei UI", 9.5f);
        var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1600, 900);
        Width = Math.Min(1700, (int)(wa.Width * 0.94)); Height = Math.Min(950, (int)(wa.Height * 0.92));
        StartPosition = FormStartPosition.CenterParent;

        var summary = new Label
        {
            Dock = DockStyle.Top, Height = 52, Padding = new Padding(8, 6, 8, 0),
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

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 56));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
        layout.Controls.Add(revChart, 0, 0);
        layout.Controls.Add(revGrid, 1, 0);
        layout.Controls.Add(epsChart, 0, 1);
        layout.Controls.Add(epsGrid, 1, 1);

        // 右側：個股新聞
        var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel2 };
        split.Panel1.Controls.Add(layout);
        split.Panel2.Controls.Add(News);
        Controls.Add(split);
        Controls.Add(summary);
        Load += (_, _) => { try { split.SplitterDistance = Math.Max(500, split.Width - 420); } catch { } };
        Shown += async (_, _) => await News.LoadAsync(s.Code, s.Name);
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
            if (e.ColumnIndex < 2 || e.Value is not string sv || g.Columns[e.ColumnIndex].HeaderText.Contains("百萬") || g.Columns[e.ColumnIndex].HeaderText is "單季EPS" or "還原EPS") return;
            if (sv == "轉盈") e.CellStyle!.ForeColor = Color.Firebrick;
            else if (decimal.TryParse(sv, out var v)) e.CellStyle!.ForeColor = v > 0 ? Color.Firebrick : v < 0 ? Color.ForestGreen : Color.Black;
        };
        return g;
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
        using var titleFont = new Font(Font.FontFamily, 10f, FontStyle.Bold);
        g.DrawString(Title, titleFont, Brushes.Black, 8, 4);
        if (Bars.Count == 0) { g.DrawString("無資料", Font, Brushes.Gray, 10, 30); return; }

        var area = new RectangleF(60, 30, Width - 120, Height - 60);
        if (area.Width < 50 || area.Height < 50) return;

        double bMax = Math.Max(0, Bars.Max()), bMin = Math.Min(0, Bars.Min());
        if (bMax == bMin) bMax = bMin + 1;
        float Yb(double v) => (float)(area.Bottom - (v - bMin) / (bMax - bMin) * area.Height);

        using var gridPen = new Pen(Color.Gainsboro);
        using var small = new Font(Font.FontFamily, 8f);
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
