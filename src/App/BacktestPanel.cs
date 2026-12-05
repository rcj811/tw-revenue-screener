using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using TwScreener.Core;

namespace TwScreener.App;

/// <summary>回測分頁：左邊設定，右邊總結、資金曲線、交易明細／每月報酬／參數比較</summary>
public class BacktestPanel : UserControl
{
    readonly AppSettings settings;
    readonly Func<ScreenCriteria> currentCriteria;
    readonly Func<ICollection<string>> watchlist;
    readonly Action<string> status;
    public Action<string>? OpenDetail { get; set; }

    readonly DataService ds = new();
    BacktestData? data;
    DateTime dataLoadedAt;
    CancellationTokenSource? cts;

    // 設定
    readonly ComboBox cboSource = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 330 };
    readonly Label lblCrit = new() { AutoSize = true, MaximumSize = new Size(340, 0), ForeColor = Color.FromArgb(40, 60, 110), Margin = new Padding(6, 2, 3, 6) };
    readonly ComboBox cboYears = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
    readonly ComboBox cboBuy = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170 };
    readonly NumericUpDown numStop = Num(0, 50, 1), numTake = Num(0, 200, 1), numHold = Num(0, 250, 0), numCool = Num(0, 60, 0),
        numCapital = Num(10_000, 1_000_000_000, 0), numPct = Num(1, 100, 0), numMaxPos = Num(1, 50, 0), numFee = Num(0.1m, 1, 2);
    readonly CheckBox chkMa20 = new() { Text = "跌破 20 日線出場（前一天在線上、當天收盤跌破）", AutoSize = true };
    readonly TextBox txtStops = new() { Width = 120 }, txtTakes = new() { Width = 120 };
    readonly Button btnRun = new() { Text = "開始回測", AutoSize = true };
    readonly Button btnGrid = new() { Text = "參數比較", AutoSize = true };
    readonly Button btnStop = new() { Text = "停止", AutoSize = true, Enabled = false };

    // 結果
    readonly Label lblProgress = new() { Dock = DockStyle.Top, Height = 24, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(6, 0, 0, 0) };
    readonly ProgressBar progress = new() { Dock = DockStyle.Top, Height = 6, Visible = false };
    readonly FlowLayoutPanel cards = new() { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
    readonly Label lblNotes = new() { Dock = DockStyle.Top, AutoSize = true, ForeColor = Color.DimGray, Padding = new Padding(8, 0, 8, 4) };
    readonly ComboChart equityChart = new() { Dock = DockStyle.Fill, Title = "資金曲線（萬元）：策略 vs 0050 買進持有", ShowBarValues = false };
    readonly TabControl resultTabs = new() { Dock = DockStyle.Fill };
    readonly DataGridView gridTrades = MakeGrid(), gridMonthly = MakeGrid(), gridParams = MakeGrid();

    public BacktestResult? LastResult { get; private set; }
    public List<ParamRow>? LastGrid { get; private set; }

    static NumericUpDown Num(decimal min, decimal max, int dec) =>
        new() { Minimum = min, Maximum = max, DecimalPlaces = dec, Width = 90, Increment = dec > 0 ? 0.5m : 1, ThousandsSeparator = max > 100000 };

    public BacktestPanel(AppSettings settings, Func<ScreenCriteria> currentCriteria, Func<ICollection<string>> watchlist, Action<string> status)
    {
        this.settings = settings; this.currentCriteria = currentCriteria; this.watchlist = watchlist; this.status = status;
        BuildUi();
        LoadSettings();
    }

    // ================= 介面 =================

    void BuildUi()
    {
        var left = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(6) };
        Control H(string t) => new Label { Text = t, AutoSize = true, Font = new Font(UiFont.Family, UiFont.Size, FontStyle.Bold), ForeColor = Color.DarkBlue, Margin = new Padding(0, 10, 0, 3) };
        Control Row(params Control[] cs)
        {
            var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            foreach (var c in cs) { if (c is Label) c.Margin = new Padding(3, 7, 0, 0); p.Controls.Add(c); }
            return p;
        }
        Label L(string t) => new() { Text = t, AutoSize = true };

        cboYears.Items.AddRange(new object[] { "1 年", "2 年", "3 年" });
        cboBuy.Items.AddRange(new object[] { "訊號隔天開盤價買進", "訊號當天收盤價買進" });

        left.Controls.Add(H("■ 選股條件"));
        left.Controls.Add(cboSource);
        left.Controls.Add(lblCrit);
        left.Controls.Add(H("■ 回測期間與買進"));
        left.Controls.Add(Row(L("期間：過去"), cboYears));
        left.Controls.Add(Row(L("買進："), cboBuy));
        left.Controls.Add(H("■ 出場規則（先到先出場）"));
        left.Controls.Add(Row(L("停損"), numStop, L("%（0 = 不設）")));
        left.Controls.Add(Row(L("停利"), numTake, L("%（0 = 不設）")));
        left.Controls.Add(chkMa20);
        left.Controls.Add(Row(L("最長持有"), numHold, L("個交易日（0 = 不限）")));
        left.Controls.Add(Row(L("出場後"), numCool, L("天內不再買同一檔")));
        left.Controls.Add(H("■ 資金控管"));
        left.Controls.Add(Row(L("本金"), numCapital, L("元")));
        left.Controls.Add(Row(L("每次投入"), numPct, L("% 的總資金")));
        left.Controls.Add(Row(L("最多同時持有"), numMaxPos, L("檔")));
        left.Controls.Add(Row(L("手續費"), numFee, L("折（另扣證交稅 0.3%）")));
        btnRun.Font = new Font(UiFont.Family, UiFont.Size, FontStyle.Bold);
        left.Controls.Add(Row(btnRun, btnStop));
        left.Controls.Add(H("■ 參數比較（找出較好的停損／停利）"));
        left.Controls.Add(Row(L("停損清單"), txtStops, L("%")));
        left.Controls.Add(Row(L("停利清單"), txtTakes, L("%")));
        left.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(340, 0), ForeColor = Color.DimGray, Margin = new Padding(3, 2, 3, 3),
            Text = "每組停損×停利各跑一次，並把期間分成前半段、後半段。前半段表現好、後半段也好的參數比較可信；只在前半段好的，可能是過度最佳化。"
        });
        left.Controls.Add(btnGrid);
        left.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(340, 0), ForeColor = Color.DimGray, Margin = new Padding(3, 14, 3, 3),
            Text = "說明：\n‧ 每天只用當時已公布的資料（月營收 11 日起、季報依法定期限），不偷看未來。\n‧ 股價已還原除權息，報酬含股利。\n‧ 同一天訊號超過可買檔數時，依選股頁的排序欄位優先。\n‧ 只回測目前仍上市櫃的股票，結果可能稍微偏樂觀。\n‧ 第一次回測要下載日線（2 年約 30～40 分鐘），之後只補新的交易日。"
        });

        // 右側
        var right = new Panel { Dock = DockStyle.Fill };
        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
        split.Panel1.Controls.Add(equityChart);
        resultTabs.TabPages.Add(Page("交易明細", gridTrades));
        resultTabs.TabPages.Add(Page("每月報酬", gridMonthly));
        resultTabs.TabPages.Add(Page("參數比較", gridParams));
        split.Panel2.Controls.Add(resultTabs);
        right.Controls.Add(split);
        right.Controls.Add(lblNotes);
        right.Controls.Add(cards);
        right.Controls.Add(progress);
        right.Controls.Add(lblProgress);
        Load += (_, _) => { try { split.SplitterDistance = Math.Max(150, split.Height * 45 / 100); } catch { } };

        var main = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };
        main.Panel1.Controls.Add(left);
        main.Panel2.Controls.Add(right);
        Controls.Add(main);
        Load += (_, _) => { try { main.SplitterDistance = (int)(380 * UiFont.Scale); } catch { } };

        lblProgress.Text = "設定好條件後按「開始回測」。";
        cboSource.SelectedIndexChanged += (_, _) => ShowCriteria();
        btnRun.Click += async (_, _) => await RunAsync(grid: false);
        btnGrid.Click += async (_, _) => await RunAsync(grid: true);
        btnStop.Click += (_, _) => cts?.Cancel();
        gridTrades.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && gridTrades.Rows[e.RowIndex].Cells["代號"].Value is string code) OpenDetail?.Invoke(code);
        };
        gridTrades.CellFormatting += (_, e) => ColorPct(gridTrades, e, "報酬%", "損益");
        gridMonthly.CellFormatting += (_, e) => { if (e.ColumnIndex > 0) ColorPct(gridMonthly, e, null, null, all: true); };
        gridParams.CellFormatting += (_, e) => ColorPct(gridParams, e, null, null, all: true, onlyReturnCols: true);
    }

    static TabPage Page(string title, Control c) { var p = new TabPage(title); p.Controls.Add(c); return p; }

    static DataGridView MakeGrid()
    {
        var g = new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect, BackgroundColor = SystemColors.Window,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.AllCells,
        };
        g.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(248, 248, 248);
        return g;
    }

    static void ColorPct(DataGridView g, DataGridViewCellFormattingEventArgs e, string? c1, string? c2, bool all = false, bool onlyReturnCols = false)
    {
        if (e.ColumnIndex < 0 || e.RowIndex < 0) return;
        var name = g.Columns[e.ColumnIndex].Name;
        if (!all && name != c1 && name != c2) return;
        if (onlyReturnCols && !name.Contains("報酬")) return;
        if (e.Value is double v && !double.IsNaN(v))
            e.CellStyle!.ForeColor = v > 0 ? Color.Firebrick : v < 0 ? Color.ForestGreen : Color.Black;
    }

    // ================= 設定 =================

    void LoadSettings()
    {
        var b = settings.Backtest;
        RefreshSources();
        cboYears.SelectedIndex = Math.Clamp(b.Years, 1, 3) - 1;
        cboBuy.SelectedIndex = b.BuyNextOpen ? 0 : 1;
        numStop.Value = Clamp(numStop, b.StopLossPct); numTake.Value = Clamp(numTake, b.TakeProfitPct);
        chkMa20.Checked = b.ExitBelowMa20;
        numHold.Value = Clamp(numHold, b.MaxHoldDays); numCool.Value = Clamp(numCool, b.CooldownDays);
        numCapital.Value = Clamp(numCapital, b.Capital); numPct.Value = Clamp(numPct, b.PositionPct);
        numMaxPos.Value = Clamp(numMaxPos, b.MaxPositions); numFee.Value = Clamp(numFee, b.FeeDiscount);
        txtStops.Text = b.StopList; txtTakes.Text = b.TakeList;
    }

    static decimal Clamp(NumericUpDown n, decimal v) => Math.Clamp(v, n.Minimum, n.Maximum);

    BacktestSettings ReadSettings()
    {
        var b = settings.Backtest;
        b.Years = cboYears.SelectedIndex + 1;
        b.BuyNextOpen = cboBuy.SelectedIndex == 0;
        b.StopLossPct = numStop.Value; b.TakeProfitPct = numTake.Value; b.ExitBelowMa20 = chkMa20.Checked;
        b.MaxHoldDays = (int)numHold.Value; b.CooldownDays = (int)numCool.Value;
        b.Capital = numCapital.Value; b.PositionPct = numPct.Value; b.MaxPositions = (int)numMaxPos.Value; b.FeeDiscount = numFee.Value;
        b.StopList = txtStops.Text; b.TakeList = txtTakes.Text;
        b.SortKey = settings.SortColumn;
        try { settings.Save(); } catch { }
        return b;
    }

    public void RefreshSources()
    {
        int sel = Math.Max(0, cboSource.SelectedIndex);
        cboSource.Items.Clear();
        cboSource.Items.Add("目前選股頁的條件");
        foreach (var p in settings.Presets) cboSource.Items.Add("策略：" + p.Name);
        cboSource.SelectedIndex = Math.Min(sel, cboSource.Items.Count - 1);
    }

    /// <summary>從選股頁按「回測這組條件」</summary>
    public void UseCurrentCriteria()
    {
        RefreshSources();
        cboSource.SelectedIndex = 0;
        ShowCriteria();
    }

    public void SelectPreset(string name)
    {
        RefreshSources();
        int i = settings.Presets.FindIndex(p => p.Name == name);
        if (i >= 0) cboSource.SelectedIndex = i + 1;
    }

    ScreenCriteria SelectedCriteria()
    {
        var c = cboSource.SelectedIndex <= 0 ? currentCriteria() : settings.Presets[cboSource.SelectedIndex - 1].Criteria;
        return JsonSerializer.Deserialize<ScreenCriteria>(JsonSerializer.Serialize(c))!;
    }

    void ShowCriteria() => lblCrit.Text = "‧ " + string.Join("\n‧ ", CriteriaText.Describe(SelectedCriteria()));

    // ================= 執行 =================

    /// <param name="startOverride">測試用：指定回測起日（不依年數）</param>
    public async Task RunAsync(bool grid, DateTime? startOverride = null)
    {
        if (cts != null) return;
        cts = new CancellationTokenSource();
        var ct = cts.Token;
        btnRun.Enabled = btnGrid.Enabled = false; btnStop.Enabled = true; progress.Visible = true;
        var p = ReadSettings();
        int years = p.Years;
        var startDate = startOverride ?? DateTime.Today.AddYears(-years);
        var crit = SelectedCriteria();
        ShowCriteria();
        var sw = Stopwatch.StartNew();
        try
        {
            ds.Log = s => BeginInvoke(new Action(() => lblProgress.Text = s));
            var prog = new Progress<ProgressInfo>(x =>
            {
                progress.Maximum = Math.Max(1, x.Total); progress.Value = Math.Min(x.Done, progress.Maximum);
                lblProgress.Text = $"準備資料 {x.Done}/{x.Total}：{x.Message}";
            });
            if (data == null || data.Start > startDate || DateTime.Now - dataLoadedAt > TimeSpan.FromHours(6))
            {
                lblProgress.Text = "準備回測資料（第一次會下載日線，請稍候；可以先切回選股頁）…";
                data = await Task.Run(() => ds.LoadForBacktestAsync(startDate, prog, ct), ct);
                dataLoadedAt = DateTime.Now;
            }
            var start = int.Parse(startDate.ToString("yyyyMMdd"));
            var days = data.TradingDays.Where(d => d >= start).ToList();
            if (days.Count < 20) throw new Exception("交易日資料不足，請確認網路後再試。");

            var bt = new Backtester(data.RevenueByCode(), data.EpsByCode(), data.Daily, settings.GrowthByNetIncome, watchlist());
            bt.Progress = (d, t) => { if (d % 10 == 0 || d == t) BeginInvoke(new Action(() => { progress.Maximum = t; progress.Value = d; lblProgress.Text = $"計算每日訊號 {d}/{t}"; })); };
            var warnings = new List<string>();
            var signals = await Task.Run(() => bt.BuildSignals(crit, days, p.SortKey, warnings), ct);
            ct.ThrowIfCancellationRequested();

            if (!grid)
            {
                lblProgress.Text = "模擬交易中…";
                var r = await Task.Run(() => bt.Simulate(signals, p), ct);
                r.Warnings.InsertRange(0, warnings);
                ShowResult(r, p, years);
                resultTabs.SelectedIndex = 0;
            }
            else
            {
                var stops = Backtester.ParseList(p.StopList);
                var takes = Backtester.ParseList(p.TakeList);
                if (stops.Count == 0 || takes.Count == 0) throw new Exception("請輸入停損、停利清單，例如 2,3,5");
                lblProgress.Text = $"參數比較：{stops.Count}×{takes.Count} 組…";
                var rows = await Task.Run(() => bt.RunGrid(signals, p, stops, takes), ct);
                ShowGrid(rows);
                var best = rows.OrderByDescending(x => x.Full.TotalReturnPct).First();
                ShowResult(best.Full, p, years, $"（參數比較中全期報酬最高：停損 {best.Stop}%、停利 {best.Take}%）");
                resultTabs.SelectedIndex = 2;
            }
            lblProgress.Text = $"完成，耗時 {sw.Elapsed.TotalSeconds:0} 秒。期間 {Backtester.ToDate(days[0]):yyyy/MM/dd}～{Backtester.ToDate(days[^1]):yyyy/MM/dd}，{days.Count} 個交易日。";
            status("回測完成");
        }
        catch (OperationCanceledException) { lblProgress.Text = "已停止。"; }
        catch (Exception ex) { lblProgress.Text = "回測失敗：" + ex.Message; }
        finally
        {
            cts?.Dispose(); cts = null;
            btnRun.Enabled = btnGrid.Enabled = true; btnStop.Enabled = false; progress.Visible = false;
        }
    }

    // ================= 顯示結果 =================

    Label Card(string title, string value, Color? color = null)
    {
        return new Label
        {
            AutoSize = true, Padding = new Padding(10, 6, 10, 6), Margin = new Padding(4), BackColor = Color.FromArgb(245, 247, 252),
            BorderStyle = BorderStyle.FixedSingle, Font = new Font(UiFont.Family, UiFont.Size * 1.05f),
            ForeColor = color ?? Color.Black, Text = title + "\n" + value,
        };
    }

    static string Pct(double v) => double.IsNaN(v) ? "-" : (v > 0 ? "+" : "") + v.ToString("0.0") + "%";
    static Color Up(double v) => v > 0 ? Color.Firebrick : v < 0 ? Color.ForestGreen : Color.Black;

    void ShowResult(BacktestResult r, BacktestSettings p, int years, string extra = "")
    {
        LastResult = r;
        cards.SuspendLayout();
        cards.Controls.Clear();
        cards.Controls.Add(Card("交易次數", $"{r.TradeCount} 筆"));
        cards.Controls.Add(Card("勝率", $"{r.WinRate:0.0}%", r.WinRate >= 50 ? Color.Firebrick : Color.ForestGreen));
        cards.Controls.Add(Card("平均獲利 / 虧損", $"{Pct(r.AvgWinPct)} / {Pct(r.AvgLossPct)}"));
        cards.Controls.Add(Card("賺賠比", double.IsInfinity(r.ProfitFactor) ? "∞" : r.ProfitFactor.ToString("0.00")));
        cards.Controls.Add(Card("總報酬", Pct(r.TotalReturnPct), Up(r.TotalReturnPct)));
        cards.Controls.Add(Card("年化報酬", Pct(r.AnnualReturnPct), Up(r.AnnualReturnPct)));
        cards.Controls.Add(Card("最大回撤", $"-{r.MaxDrawdownPct:0.0}%", r.MaxDrawdownPct > 15 ? Color.ForestGreen : Color.Black));
        cards.Controls.Add(Card("同期 0050", Pct(r.BenchmarkReturnPct), Up(r.BenchmarkReturnPct)));
        cards.Controls.Add(Card("平均持有", $"{r.AvgHoldDays:0.0} 天"));
        cards.ResumeLayout();
        var reasons = string.Join("、", r.ExitReasons.OrderByDescending(x => x.Value).Select(x => $"{x.Key} {x.Value}"));
        lblNotes.Text = $"出場原因：{(reasons.Length > 0 ? reasons : "無")}　｜　有訊號的交易日 {r.SignalDays} 天、訊號共 {r.TotalSignals} 次 {extra}" +
                        (r.Warnings.Count > 0 ? "\n⚠ " + string.Join("　", r.Warnings) : "") +
                        (r.MaxDrawdownPct > 15 ? "\n⚠ 最大回撤超過 15%" : "");

        // 資金曲線（萬元）
        int step = Math.Max(1, r.Dates.Count / 400);
        var idx = Enumerable.Range(0, r.Dates.Count).Where(i => i % step == 0 || i == r.Dates.Count - 1).ToList();
        equityChart.SparseLabels = true;
        equityChart.Labels = idx.Select((i, k) => k == 0 || r.Dates[i] / 100 != r.Dates[idx[k - 1]] / 100 ? $"{r.Dates[i] / 10000 % 100}/{r.Dates[i] / 100 % 100}" : "").ToList();
        equityChart.HoverLabels = idx.Select(i => $"{r.Dates[i] / 10000}/{r.Dates[i] / 100 % 100:00}/{r.Dates[i] % 100:00}").ToList();
        equityChart.LineSeries = new List<ChartSeries>
        {
            new() { Name = "策略資金", Color = Color.Firebrick, Unit = " 萬", Format = "0.0", Axis = 0, Values = idx.Select(i => (double?)(r.Equity[i] / 10000)).ToList() },
            new() { Name = "0050 買進持有", Color = Color.FromArgb(90, 120, 170), Unit = " 萬", Format = "0.0", Axis = 0,
                Values = idx.Select(i => i < r.Benchmark.Count && !double.IsNaN(r.Benchmark[i]) ? (double?)(r.Benchmark[i] / 10000) : null).ToList() },
        };
        equityChart.Invalidate();

        // 交易明細
        var t = new DataTable();
        t.Columns.Add("代號", typeof(string)); t.Columns.Add("名稱", typeof(string));
        t.Columns.Add("進場日", typeof(string)); t.Columns.Add("進場價", typeof(double));
        t.Columns.Add("出場日", typeof(string)); t.Columns.Add("出場價", typeof(double));
        t.Columns.Add("報酬%", typeof(double)); t.Columns.Add("損益", typeof(double));
        t.Columns.Add("持有天數", typeof(int)); t.Columns.Add("出場原因", typeof(string));
        foreach (var x in r.Trades.OrderByDescending(x => x.EntryDate))
            t.Rows.Add(x.Code, x.Name, D(x.EntryDate), Math.Round(x.EntryPrice, 2), D(x.ExitDate), Math.Round(x.ExitPrice, 2),
                Math.Round(x.ReturnPct, 2), Math.Round(x.Pnl, 0), x.HoldDays, x.Reason);
        gridTrades.DataSource = t;
        if (gridTrades.Columns["損益"] is { } pc) pc.DefaultCellStyle.Format = "N0";
        foreach (var c in new[] { "進場價", "出場價" }) if (gridTrades.Columns[c] is { } cc) cc.HeaderText = c + "(還原)";

        // 每月報酬
        var m = new DataTable();
        m.Columns.Add("年", typeof(string));
        for (int i = 1; i <= 12; i++) m.Columns.Add($"{i}月", typeof(double));
        m.Columns.Add("全年", typeof(double));
        foreach (var g in r.MonthlyReturns().GroupBy(x => x.Key / 100))
        {
            var row = m.NewRow();
            row["年"] = g.Key.ToString();
            double yr = 1;
            foreach (var (ym, ret) in g) { row[$"{ym % 100}月"] = Math.Round(ret, 2); yr *= 1 + ret / 100; }
            row["全年"] = Math.Round((yr - 1) * 100, 2);
            m.Rows.Add(row);
        }
        gridMonthly.DataSource = m;
    }

    static string D(int d) => $"{d / 10000}/{d / 100 % 100:00}/{d % 100:00}";

    void ShowGrid(List<ParamRow> rows)
    {
        LastGrid = rows;
        var t = new DataTable();
        t.Columns.Add("停損%", typeof(double)); t.Columns.Add("停利%", typeof(double));
        t.Columns.Add("交易數", typeof(int)); t.Columns.Add("勝率%", typeof(double)); t.Columns.Add("全期報酬%", typeof(double));
        t.Columns.Add("最大回撤%", typeof(double)); t.Columns.Add("賺賠比", typeof(double));
        t.Columns.Add("前半段勝率%", typeof(double)); t.Columns.Add("前半段報酬%", typeof(double));
        t.Columns.Add("後半段勝率%", typeof(double)); t.Columns.Add("後半段報酬%", typeof(double));
        foreach (var x in rows.OrderByDescending(x => x.Full.TotalReturnPct))
            t.Rows.Add(x.Stop, x.Take, x.Full.TradeCount, Math.Round(x.Full.WinRate, 1), Math.Round(x.Full.TotalReturnPct, 1),
                Math.Round(x.Full.MaxDrawdownPct, 1), double.IsInfinity(x.Full.ProfitFactor) ? 99 : Math.Round(x.Full.ProfitFactor, 2),
                Math.Round(x.First.WinRate, 1), Math.Round(x.First.TotalReturnPct, 1), Math.Round(x.Second.WinRate, 1), Math.Round(x.Second.TotalReturnPct, 1));
        gridParams.DataSource = t;
    }
}
