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
        revHist = hist;
        var revChart = new ComboChart
        {
            Dock = DockStyle.Fill, Title = "月營收、年增率與股價", LeftAxisUnit = "億元", ShowBarValues = false,
            Labels = hist.Select(r => r.Month == 1 ? $"{r.Year % 100}/1" : r.Month.ToString()).ToList(),
            HoverLabels = hist.Select(r => $"{r.Year}/{r.Month:00}").ToList(),
            BarSeries = { new ChartSeries { Name = "月營收（億元）", Color = Color.FromArgb(120, 160, 210), Unit = " 億", Values = hist.Select(r => (double?)(double)(r.Revenue / 100000m)).ToList() } },
            LineSeries =
            {
                new ChartSeries { Name = "營收年增率（%）", Color = Color.Firebrick, Unit = "%", Axis = 0, Values = hist.Select(r => Screener.YoYOf(r) is decimal y ? (double?)y : null).ToList() },
                new ChartSeries { Name = "股價（月底收盤）", Color = Color.FromArgb(40, 140, 90), Unit = " 元", Axis = 1, Values = hist.Select(_ => (double?)null).ToList() },
            },
        };
        this.revChart = revChart;
        var eh = s.QuarterEpsHistory.Skip(Math.Max(0, s.QuarterEpsHistory.Count - 12)).ToList();
        // 股本有變動時，圖表改用「依最新股數還原」的 EPS，前後季才能比較
        bool restate = s.ShareChange is decimal chg && Math.Abs(chg) >= 3 && eh.All(e => s.RestatedEps(e) != null);
        var epsChart = new ComboChart
        {
            Dock = DockStyle.Fill, Title = restate ? $"單季 EPS（依最新股數還原，股本變動 {s.ShareChange:+0.#;-0.#}%）" : "單季 EPS", LeftAxisUnit = "元",
            Labels = eh.Select(e => $"{e.Year % 100}Q{e.Quarter}").ToList(),
            HoverLabels = eh.Select(e => $"{e.Year} 第 {e.Quarter} 季").ToList(),
            BarSeries = { new ChartSeries { Name = restate ? "還原單季 EPS（元）" : "單季 EPS（元）", Color = Color.FromArgb(91, 142, 204), Unit = " 元",
                Values = eh.Select(e => (double?)(double)(restate ? s.RestatedEps(e)!.Value : e.Eps)).ToList() } },
            LineSeries = { new ChartSeries { Name = "單季淨利（億元）", Color = Color.FromArgb(230, 140, 40), Unit = " 億", Axis = 0,
                Values = eh.Select(e => e.NetIncome is decimal ni ? (double?)(double)(ni / 100000m) : null).ToList() } },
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
        divChart = new ComboChart
        {
            Dock = DockStyle.Fill, Title = "年度 EPS 與股利（依盈餘所屬年度）", LeftAxisUnit = "元／股",
            BarSeries =
            {
                new ChartSeries { Name = "年度 EPS", Color = Color.FromArgb(91, 142, 204), Unit = " 元" },
                new ChartSeries { Name = "現金股利", Color = Color.FromArgb(232, 150, 60), Unit = " 元" },
                new ChartSeries { Name = "股票股利", Color = Color.FromArgb(120, 180, 110), Unit = " 元" },
            },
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
            var price = LoadPricesAsync();
            await LoadDividendsAsync();
            await price;
            await news;
        };
    }

    readonly StockMetrics stock;
    readonly ComboChart divChart;
    readonly ComboChart revChart;
    readonly List<MonthlyRevenue> revHist;
    public ComboChart RevenueChart => revChart;
    public ComboChart DividendChart => divChart;
    public bool PriceLoaded { get; private set; }
    public int PricePoints { get; private set; }

    /// <summary>股價：每月月底收盤，對齊營收月份畫在營收圖上</summary>
    async System.Threading.Tasks.Task LoadPricesAsync()
    {
        try
        {
            var px = await new PriceHistoryService(DataService.DefaultCacheDir).GetMonthlyAsync(stock.Code, 4, System.Threading.CancellationToken.None);
            if (IsDisposed) return;
            var byKey = px.ToDictionary(p => p.Key);
            revChart.LineSeries[1].Values = revHist.Select(r => byKey.TryGetValue(r.Key, out var p) ? (double?)(double)p.Close : null).ToList();
            PricePoints = revChart.LineSeries[1].Values.Count(v => v != null);
            revChart.Invalidate();
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            revChart.LineSeries[1].Name = "股價（載入失敗：" + ex.Message + "）";
            revChart.Invalidate();
        }
        PriceLoaded = true;
    }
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
        divChart.HoverLabels = years.Select(y => $"{y} 年度（{y + 1} 年發放）").ToList();
        double? none = divs == null ? null : 0.0;
        divChart.BarSeries[0].Values = years.Select(y => epsByYear.TryGetValue(y, out var e) ? (double?)(double)e : null).ToList();
        divChart.BarSeries[1].Values = years.Select(y => divByYear.TryGetValue(y, out var d) ? (double?)(double)d.Cash : none).ToList();
        divChart.BarSeries[2].Values = years.Select(y => divByYear.TryGetValue(y, out var d) ? (double?)(double)d.Stock : none).ToList();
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

/// <summary>圖表的一組資料（長條或折線）</summary>
public class ChartSeries
{
    public string Name { get; set; } = "";
    public Color Color { get; set; } = Color.SteelBlue;
    public List<double?> Values { get; set; } = new();
    public string Unit { get; set; } = "";
    public string Format { get; set; } = "0.##";
    /// <summary>折線用：0 = 右側第一刻度、1 = 右側第二刻度</summary>
    public int Axis { get; set; }
    public string FormatValue(double? v) => v == null ? "-" : v.Value.ToString(Math.Abs(v.Value) >= 1000 ? "N0" : Format) + Unit;
}

/// <summary>
/// 長條＋折線組合圖（不依賴外部套件）：
/// 長條用左側刻度，可多組並排；折線最多兩條各自用右側刻度；
/// 右上角圖例說明每個顏色代表什麼；滑鼠移到某一期會顯示該期所有數值。
/// </summary>
public class ComboChart : Control
{
    public string Title { get; set; } = "";
    public string? Message { get; set; }
    public List<string> Labels { get; set; } = new();       // X 軸標籤（短）
    public List<string> HoverLabels { get; set; } = new();  // 提示框標題（完整）
    public List<ChartSeries> BarSeries { get; set; } = new();
    public List<ChartSeries> LineSeries { get; set; } = new();
    public bool ShowBarValues { get; set; } = true;
    /// <summary>X 軸只在有文字的位置畫標籤（長期間的日資料用）</summary>
    public bool SparseLabels { get; set; }
    public string LeftAxisUnit { get; set; } = "";
    public int HoverIndex { get; private set; } = -1;

    RectangleF area;
    int count;

    public ComboChart()
    {
        DoubleBuffered = true; ResizeRedraw = true; BackColor = Color.White;
        MouseMove += (_, e) => SetHover(IndexAt(e.X));
        MouseLeave += (_, _) => SetHover(-1);
    }

    int IndexAt(float x)
    {
        if (count == 0 || area.Width <= 0 || x < area.Left || x > area.Right) return -1;
        return Math.Clamp((int)((x - area.Left) / (area.Width / count)), 0, count - 1);
    }

    public void SetHover(int idx)
    {
        if (idx == HoverIndex) return;
        HoverIndex = idx;
        Invalidate();
    }

    /// <summary>提示框內容（測試也會用到）</summary>
    public List<string> HoverLines(int i)
    {
        var lines = new List<string> { i < HoverLabels.Count ? HoverLabels[i] : (i < Labels.Count ? Labels[i] : "") };
        foreach (var s in BarSeries.Concat(LineSeries))
            if (i < s.Values.Count) lines.Add($"{s.Name}：{s.FormatValue(s.Values[i])}");
        return lines;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);
        float sc = UiFont.Scale;
        using var titleFont = new Font(Font.FontFamily, 10f * sc, FontStyle.Bold);
        using var small = new Font(Font.FontFamily, 8f * sc);
        g.DrawString(Title, titleFont, Brushes.Black, 8, 4);

        // ---- 圖例 ----
        var all = BarSeries.Select(x => (x, bar: true)).Concat(LineSeries.Select(x => (x, bar: false))).ToList();
        var titleSz = g.MeasureString(Title, titleFont);
        float box = 12 * sc;
        float legendW = all.Sum(a => g.MeasureString(a.x.Name, small).Width + box + 10);
        bool secondLine = 8 + titleSz.Width + 16 + legendW > Width - 10;
        float ly = secondLine ? 6 + titleSz.Height : 6;
        float lx = Width - 10 - legendW;
        foreach (var (sr, bar) in all)
        {
            var sz = g.MeasureString(sr.Name, small);
            using var b = new SolidBrush(sr.Color);
            if (bar) g.FillRectangle(b, lx, ly + (sz.Height - box) / 2, box, box);
            else
            {
                using var p = new Pen(sr.Color, 2.5f);
                float cy = ly + sz.Height / 2;
                g.DrawLine(p, lx, cy, lx + box, cy);
                g.FillEllipse(b, lx + box / 2 - 3, cy - 3, 6, 6);
            }
            g.DrawString(sr.Name, small, Brushes.Black, lx + box + 2, ly);
            lx += sz.Width + box + 10;
        }
        float top = (secondLine ? ly + g.MeasureString("字", small).Height : titleSz.Height + 6) + 8;

        count = Labels.Count;
        if (!string.IsNullOrEmpty(Message)) g.DrawString(Message, Font, Brushes.Gray, 10, top);
        if (count == 0) { if (string.IsNullOrEmpty(Message)) g.DrawString("無資料", Font, Brushes.Gray, 10, top); return; }

        bool noBars = BarSeries.Count == 0;
        var axes = LineSeries.Select(l => l.Axis).Distinct().Count() - (noBars ? 1 : 0);
        float rightPad = 14 + Math.Max(0, axes) * 46 * sc;
        area = new RectangleF(54 * sc, top + 6, Width - 54 * sc - rightPad, Height - top - 6 - 26 * sc);
        if (area.Width < 60 || area.Height < 40) return;

        // ---- 長條刻度（左）----
        var bv = BarSeries.SelectMany(x => x.Values).Where(v => v != null).Select(v => v!.Value).ToList();
        double bMax = Math.Max(0, bv.Count == 0 ? 1 : bv.Max()), bMin = Math.Min(0, bv.Count == 0 ? 0 : bv.Min());
        if (bMax == bMin) bMax = bMin + 1;
        if (ShowBarValues) bMax += (bMax - bMin) * 0.08;
        float Yb(double v) => (float)(area.Bottom - (v - bMin) / (bMax - bMin) * area.Height);
        using var gridPen = new Pen(Color.Gainsboro);
        var leftBrush = new SolidBrush(BarSeries.Count == 1 ? Color.FromArgb(70, 110, 170) : Color.DimGray);
        for (int i = 0; i <= 4 && !noBars; i++)
        {
            double v = bMin + (bMax - bMin) * i / 4;
            g.DrawLine(gridPen, area.Left, Yb(v), area.Right, Yb(v));
            var s = v.ToString(Math.Abs(bMax) >= 100 ? "N0" : "0.##");
            var sz = g.MeasureString(s, small);
            g.DrawString(s, small, leftBrush, area.Left - sz.Width - 2, Yb(v) - sz.Height / 2);
        }
        if (LeftAxisUnit.Length > 0) g.DrawString(LeftAxisUnit, small, leftBrush, 2, area.Top - g.MeasureString("字", small).Height - 1);
        leftBrush.Dispose();

        float slot = area.Width / count;
        // 滑鼠所在的期別底色
        if (HoverIndex >= 0 && HoverIndex < count)
            using (var hb = new SolidBrush(Color.FromArgb(40, 30, 90, 200)))
                g.FillRectangle(hb, area.Left + slot * HoverIndex, area.Top, slot, area.Height);

        // ---- 長條 ----
        int ns = Math.Max(1, BarSeries.Count);
        float bw = Math.Max(2, slot * (ns == 1 ? 0.65f : 0.8f) / ns);
        float y0 = Yb(0);
        bool showVals = ShowBarValues && count * ns <= 24;
        for (int i = 0; i < count; i++)
        {
            float gx = area.Left + slot * i + (slot - bw * ns) / 2;
            for (int si = 0; si < BarSeries.Count; si++)
            {
                var sr = BarSeries[si];
                if (i >= sr.Values.Count || sr.Values[i] is not double v) continue;
                float x = gx + bw * si, y = Yb(v);
                var c = v >= 0 ? sr.Color : Color.FromArgb(120, 190, 140);
                using var br = new SolidBrush(i == HoverIndex ? ControlPaint.Dark(c, 0.1f) : c);
                g.FillRectangle(br, x, Math.Min(y, y0), bw - (ns > 1 ? 1 : 0), Math.Max(1, Math.Abs(y0 - y)));
                if (showVals && v != 0)
                {
                    var vs = v.ToString(Math.Abs(v) >= 100 ? "N0" : "0.##");
                    var sz = g.MeasureString(vs, small);
                    g.DrawString(vs, small, Brushes.Black, x + bw / 2 - sz.Width / 2, Math.Min(y, y0) - sz.Height);
                }
            }
        }
        // X 軸標籤
        int every = Math.Max(1, (int)Math.Ceiling(count / (area.Width / (40f * sc))));
        float lastLabelRight = float.MinValue;
        for (int i = 0; i < count; i++)
        {
            if (SparseLabels)
            {
                // 只畫非空白標籤（例如每月第一天），彼此太近就跳過
                if (string.IsNullOrEmpty(Labels[i])) continue;
                var w0 = g.MeasureString(Labels[i], small).Width;
                float x0 = area.Left + slot * i + slot / 2 - w0 / 2;
                if (x0 < lastLabelRight + 6) continue;
                lastLabelRight = x0 + w0;
                g.DrawString(Labels[i], small, Brushes.DimGray, x0, area.Bottom + 3);
                continue;
            }
            if (i % every != 0 && i != count - 1) continue;
            var lab = Labels[i];
            var sz = g.MeasureString(lab, small);
            g.DrawString(lab, small, Brushes.DimGray, area.Left + slot * i + slot / 2 - sz.Width / 2, area.Bottom + 3);
        }

        // ---- 折線（各自的右側刻度）----
        int axisNo = 0;
        foreach (var grp in LineSeries.GroupBy(l => l.Axis).OrderBy(x => x.Key))
        {
            var vals = grp.SelectMany(l => l.Values).Where(v => v != null).Select(v => v!.Value).ToList();
            if (vals.Count == 0) { axisNo++; continue; }
            double lMax = vals.Max(), lMin = vals.Min();
            if (grp.Any(l => l.Unit == "%")) { lMax = Math.Max(lMax, 0); lMin = Math.Min(lMin, 0); }
            double pad = (lMax - lMin) * 0.06; if (pad == 0) pad = Math.Abs(lMax) * 0.1 + 1;
            lMax += pad; lMin -= grp.Any(l => l.Unit == "%") ? 0 : pad;
            float Yl(double v) => (float)(area.Bottom - (v - lMin) / (lMax - lMin) * area.Height);
            var col = grp.First().Color;
            bool onLeft = noBars && axisNo == 0; // 沒有長條時，第一組折線的刻度畫在左邊
            float ax = area.Right + 4 + (axisNo - (noBars ? 1 : 0)) * 46 * sc;
            using var axBrush = new SolidBrush(onLeft ? Color.DimGray : col);
            for (int i = 0; i <= 4; i++)
            {
                double v = lMin + (lMax - lMin) * i / 4;
                var unit = grp.First().Unit;
                var txt = v.ToString(Math.Abs(lMax) >= 1000 ? "N0" : Math.Abs(lMax) >= 10 ? "0" : "0.#") + unit;
                if (onLeft)
                {
                    g.DrawLine(gridPen, area.Left, Yl(v), area.Right, Yl(v));
                    var tsz = g.MeasureString(txt, small);
                    g.DrawString(txt, small, axBrush, area.Left - tsz.Width - 2, Yl(v) - tsz.Height / 2);
                }
                else g.DrawString(txt, small, axBrush, ax, Yl(v) - 7 * sc);
            }
            if (grp.Any(l => l.Unit == "%"))
                using (var zp = new Pen(Color.FromArgb(150, col)) { DashStyle = DashStyle.Dash }) g.DrawLine(zp, area.Left, Yl(0), area.Right, Yl(0));
            foreach (var l in grp)
            {
                var pts = l.Values.Select((v, i) => (v, i)).Where(p => p.v != null && p.i < count)
                    .Select(p => new PointF(area.Left + slot * p.i + slot / 2, Yl(p.v!.Value))).ToArray();
                if (pts.Length > 1) using (var pen = new Pen(l.Color, 2f)) g.DrawLines(pen, pts);
                using var b = new SolidBrush(l.Color);
                if (count <= 60) foreach (var p in pts) g.FillEllipse(b, p.X - 2.5f, p.Y - 2.5f, 5, 5); // 點太多時只畫線
                if (HoverIndex >= 0 && HoverIndex < l.Values.Count && l.Values[HoverIndex] is double hv)
                {
                    var hp = new PointF(area.Left + slot * HoverIndex + slot / 2, Yl(hv));
                    g.FillEllipse(b, hp.X - 5, hp.Y - 5, 10, 10);
                    g.DrawEllipse(Pens.White, hp.X - 5, hp.Y - 5, 10, 10);
                }
            }
            axisNo++;
        }
        g.DrawRectangle(Pens.Silver, area.X, area.Y, area.Width, area.Height);

        // ---- 提示框 ----
        if (HoverIndex >= 0 && HoverIndex < count)
        {
            var lines = HoverLines(HoverIndex);
            using var bold = new Font(Font.FontFamily, 9f * sc, FontStyle.Bold);
            using var tf = new Font(Font.FontFamily, 9f * sc);
            float w = lines.Select((t, i) => g.MeasureString(t, i == 0 ? bold : tf).Width).Max() + 16;
            float lh = g.MeasureString("字", tf).Height;
            float h = lh * lines.Count + 10;
            float cx = area.Left + slot * HoverIndex + slot / 2;
            float tx = cx + 14 + w > Width ? cx - 14 - w : cx + 14;
            float ty = area.Top + 6;
            using (var bg = new SolidBrush(Color.FromArgb(240, 255, 255, 255))) g.FillRectangle(bg, tx, ty, w, h);
            g.DrawRectangle(Pens.Gray, tx, ty, w, h);
            var series = BarSeries.Concat(LineSeries).ToList();
            for (int i = 0; i < lines.Count; i++)
            {
                float yy = ty + 5 + lh * i;
                if (i > 0 && i - 1 < series.Count)
                {
                    using var sb = new SolidBrush(series[i - 1].Color);
                    g.FillRectangle(sb, tx + 5, yy + lh / 2 - 4, 8, 8);
                }
                g.DrawString(lines[i], i == 0 ? bold : tf, Brushes.Black, tx + (i == 0 ? 6 : 16), yy);
            }
        }
    }
}
