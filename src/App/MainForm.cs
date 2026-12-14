using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using TwScreener.Core;

namespace TwScreener.App;

public class MainForm : Form
{
    readonly bool smoke;
    public int ExitCode { get; private set; }

    readonly AppSettings settings = AppSettings.Load();
    ScreenCriteria crit;
    readonly DataService ds = new();
    LoadedData? data;
    Dictionary<string, List<MonthlyRevenue>> revByCode = new();
    Dictionary<string, Dictionary<(int Y, int Q), EpsPoint>> epsByCode = new();
    List<StockMetrics> allMetrics = new();
    List<StockMetrics> shown = new();
    HashSet<string> watch;
    CancellationTokenSource? cts;
    bool loadingUi;

    // 控制項
    readonly Button btnUpdate = new() { Text = "更新資料", AutoSize = true };
    readonly CheckBox chkForce = new() { Text = "強制重新下載", AutoSize = true };
    readonly NumericUpDown numHistory = new() { Minimum = 13, Maximum = 72, Width = 50 };
    readonly CheckBox chkPrice = new() { Text = "含股價/本益比", AutoSize = true };
    readonly ComboBox cboMonth = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
    readonly ComboBox cboPreset = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
    readonly Button btnApplyPreset = new() { Text = "套用策略", AutoSize = true };
    readonly Button btnSavePreset = new() { Text = "另存策略", AutoSize = true };
    readonly Button btnDelPreset = new() { Text = "刪除策略", AutoSize = true };
    readonly Button btnReset = new() { Text = "清除條件", AutoSize = true };
    readonly ComboBox cboSort = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
    readonly CheckBox chkDesc = new() { Text = "由大到小", AutoSize = true, Checked = true };
    readonly NumericUpDown numTop = new() { Minimum = 0, Maximum = 5000, Width = 60 };
    readonly Button btnExport = new() { Text = "匯出 CSV", AutoSize = true };
    readonly Button btnHelp = new() { Text = "說明", AutoSize = true };
    readonly Button btnBacktestThis = new() { Text = "回測這組條件 ▶", AutoSize = true };
    readonly Button btnDataDir = new() { Text = "資料位置…", AutoSize = true };
    readonly TabControl tabs = new() { Dock = DockStyle.Fill };
    readonly TabPage tabScreen = new() { Text = "　選股　" };
    readonly TabPage tabBacktest = new() { Text = "　回測　" };
    BacktestPanel backtest = null!;
    readonly NumericUpDown numFont = new() { Minimum = 8, Maximum = 20, DecimalPlaces = 1, Increment = 0.5m, Width = 55 };
    readonly CheckBox chkTop10 = new() { Text = "前10名上色", AutoSize = true };
    readonly DataGridView grid = new();
    readonly ToolStripStatusLabel lblStatus = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    readonly ToolStripProgressBar progress = new() { Width = 200, Visible = false };
    readonly ToolStripStatusLabel lblCount = new();
    readonly TextBox txtLog = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };
    readonly FlowLayoutPanel critPanel = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(4) };

    readonly Label lblTech = new()
    {
        AutoSize = true, MaximumSize = new Size(400, 0), ForeColor = Color.DimGray, Margin = new Padding(22, 0, 3, 3),
        Text = "MACD 柱狀體由負翻正且 2 根不縮回；布林從壓縮低檔往上開口；收盤站上 20 日線且 20 日線向上。日線資料下載後才有技術訊號。"
    };
    readonly List<Action> loaders = new();
    readonly List<Action> savers = new();

    public MainForm(bool smokeTest)
    {
        smoke = smokeTest;
        crit = Clone(settings.Current);
        watch = new HashSet<string>(settings.Watchlist);
        Text = "台股營收成長選股 v1.0";
        UiFont.Size = Math.Clamp(settings.FontSize, 8f, 20f);
        Font = new Font(UiFont.Family, UiFont.Size);
        boldFont = new Font(UiFont.Family, UiFont.Size, FontStyle.Bold);
        Width = 1500; Height = 900;
        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            // Ctrl + / Ctrl - 調整字體
            if (e.Control && (e.KeyCode == Keys.Oemplus || e.KeyCode == Keys.Add)) { numFont.Value = Math.Min(numFont.Maximum, numFont.Value + 0.5m); e.Handled = true; }
            if (e.Control && (e.KeyCode == Keys.OemMinus || e.KeyCode == Keys.Subtract)) { numFont.Value = Math.Max(numFont.Minimum, numFont.Value - 0.5m); e.Handled = true; }
        };
        WindowState = FormWindowState.Maximized;
        StartPosition = FormStartPosition.CenterScreen;
        BuildUi();
        rowHeight = (int)Math.Ceiling(Font.GetHeight() * 1.6);
        grid.RowTemplate.Height = rowHeight;
        if (Math.Abs(UiFont.Size - 9.5f) > 0.01f) { float sc = UiFont.Size / 9.5f; foreach (DataGridViewColumn c in grid.Columns) if (c.Tag is int w0) c.Width = (int)(w0 * sc); }
        LoadCriteriaToUi();
        Shown += async (_, _) => { if (smoke) await RunSmokeTest(); else await StartupAsync(); };
        FormClosing += (_, _) => { cts?.Cancel(); SaveSettings(); };
    }

    // ================= UI 建立 =================

    void BuildUi()
    {
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4), WrapContents = true };
        Control L(string t) => new Label { Text = t, AutoSize = true, Padding = new Padding(0, 7, 0, 0) };
        Control Sep() => new Label { Text = "｜", AutoSize = true, Padding = new Padding(0, 7, 0, 0), ForeColor = Color.Gray };
        numHistory.Value = Math.Clamp(settings.HistoryMonths, 13, 72);
        chkPrice.Checked = settings.DownloadPrices;
        top.Controls.AddRange(new Control[] {
            btnUpdate, chkForce, L("歷史月數"), numHistory, chkPrice, Sep(),
            L("篩選月份"), cboMonth, Sep(),
            L("策略"), cboPreset, btnApplyPreset, btnSavePreset, btnDelPreset, btnReset, Sep(),
            L("排序"), cboSort, chkDesc, chkTop10, L("前"), numTop, L("名(0=全部)"), Sep(), L("字體"), numFont, Sep(), btnExport, btnBacktestThis, btnDataDir, btnHelp });

        var status = new StatusStrip();
        status.Items.AddRange(new ToolStripItem[] { lblStatus, progress, lblCount });

        // 左：條件；右：結果 + 紀錄
        var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };
        var leftBox = new GroupBox { Text = "篩選條件（勾選即生效，結果即時更新）", Dock = DockStyle.Fill };
        leftBox.Controls.Add(critPanel);
        split.Panel1.Controls.Add(leftBox);

        var rightSplit = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
        SetupGrid();
        rightSplit.Panel1.Controls.Add(grid);
        var logBox = new GroupBox { Text = "下載紀錄", Dock = DockStyle.Fill };
        logBox.Controls.Add(txtLog);
        rightSplit.Panel2.Controls.Add(logBox);
        split.Panel2.Controls.Add(rightSplit);

        tabScreen.Controls.Add(split);
        tabScreen.Controls.Add(top);
        backtest = new BacktestPanel(settings, () => crit, () => watch, s => SetStatus(s)) { Dock = DockStyle.Fill };
        backtest.OpenDetail = code =>
        {
            var m = allMetrics.FirstOrDefault(x => x.Code == code);
            if (m != null) OpenDetail(m); else MessageBox.Show(this, $"{code} 不在目前的資料中（可能已下市或沒有月營收資料）。");
        };
        tabBacktest.Controls.Add(backtest);
        tabs.TabPages.Add(tabScreen);
        tabs.TabPages.Add(tabBacktest);
        Controls.Add(tabs);
        Controls.Add(status);
        Load += (_, _) =>
        {
            try { split.SplitterDistance = 430; rightSplit.SplitterDistance = Math.Max(200, rightSplit.Height - 130); } catch { }
        };

        BuildCriteriaPanel();
        RefreshPresetCombo();

        foreach (var c in CsvExporter.Columns) cboSort.Items.Add(new SortItem(c.Key, c.Header));
        cboSort.SelectedIndex = Math.Max(0, CsvExporter.Columns.FindIndex(c => c.Key == settings.SortColumn));
        chkDesc.Checked = settings.SortDescending;

        btnUpdate.Click += async (_, _) => await UpdateDataAsync();
        cboMonth.SelectedIndexChanged += (_, _) => { if (!loadingUi) RecomputeMetrics(); };
        cboMonth.SelectionChangeCommitted += (_, _) => userPickedMonth = true;
        btnApplyPreset.Click += (_, _) => ApplyPreset();
        cboPreset.SelectionChangeCommitted += (_, _) => ApplyPreset();
        btnSavePreset.Click += (_, _) => SavePreset();
        btnDelPreset.Click += (_, _) => DeletePreset();
        btnReset.Click += (_, _) => { crit = new ScreenCriteria { UseYoY = false, UseStreak = false }; LoadCriteriaToUi(); ApplyFilter(); };
        cboSort.SelectedIndexChanged += (_, _) => ApplyFilter();
        chkDesc.CheckedChanged += (_, _) => ApplyFilter();
        numTop.ValueChanged += (_, _) => ApplyFilter();
        btnExport.Click += (_, _) => ExportCsv();
        btnDataDir.Click += (_, _) =>
        {
            SaveSettings();
            using var f = new DataFolderForm(settings);
            f.ShowDialog(this);
        };
        btnBacktestThis.Click += (_, _) => { foreach (var sv in savers) sv(); backtest.UseCurrentCriteria(); tabs.SelectedTab = tabBacktest; };
        btnHelp.Click += (_, _) => ShowHelp();
        numFont.Value = (decimal)UiFont.Size;
        numFont.ValueChanged += (_, _) => ApplyFontSize((float)numFont.Value);
        chkTop10.Checked = settings.HighlightTop10;
        chkTop10.CheckedChanged += (_, _) => { settings.HighlightTop10 = chkTop10.Checked; ApplyFilter(); };
    }

    record SortItem(string Key, string Header) { public override string ToString() => Header; }

    // ---- 條件面板 ----

    record NumSpec(string Prefix, string Suffix, decimal Min, decimal Max, int Decimals, Func<decimal> Get, Action<decimal> Set);

    static NumSpec N(string pre, string suf, decimal min, decimal max, int dec, Func<decimal> get, Action<decimal> set) => new(pre, suf, min, max, dec, get, set);

    void Header(string text)
    {
        critPanel.Controls.Add(new Label { Text = text, AutoSize = true, Font = new Font(Font, FontStyle.Bold), ForeColor = Color.DarkBlue, Margin = new Padding(0, 10, 0, 2) });
    }

    void Row(string label, Func<bool> getUse, Action<bool> setUse, params NumSpec[] nums)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        var chk = new CheckBox { Text = label, AutoSize = true, Margin = new Padding(3, 5, 0, 0) };
        row.Controls.Add(chk);
        loaders.Add(() => chk.Checked = getUse());
        savers.Add(() => setUse(chk.Checked));
        chk.CheckedChanged += (_, _) => OnCriteriaChanged();
        foreach (var n in nums)
        {
            if (n.Prefix.Length > 0) row.Controls.Add(new Label { Text = n.Prefix, AutoSize = true, Margin = new Padding(0, 7, 0, 0) });
            var num = new NumericUpDown { Minimum = n.Min, Maximum = n.Max, DecimalPlaces = n.Decimals, Width = 62, Increment = n.Decimals > 0 ? 0.1m : 1 };
            row.Controls.Add(num);
            if (n.Suffix.Length > 0) row.Controls.Add(new Label { Text = n.Suffix, AutoSize = true, Margin = new Padding(0, 7, 0, 0) });
            loaders.Add(() => num.Value = Math.Clamp(n.Get(), n.Min, n.Max));
            savers.Add(() => n.Set(num.Value));
            num.ValueChanged += (_, _) => { if (!loadingUi && !chk.Checked) { loadingUi = true; chk.Checked = true; loadingUi = false; } OnCriteriaChanged(); };
        }
        critPanel.Controls.Add(row);
    }

    void BuildCriteriaPanel()
    {
        Header("■ 基本");
        var basic = new TableLayoutPanel { ColumnCount = 2, AutoSize = true };
        var cboMarket = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
        cboMarket.Items.AddRange(new object[] { "全部", "上市", "上櫃" });
        var txtInd = new TextBox { Width = 230, PlaceholderText = "例如：半導體,電子零組件" };
        var txtKw = new TextBox { Width = 230, PlaceholderText = "代號或名稱" };
        var chkWatch = new CheckBox { Text = "只看自選股", AutoSize = true };
        var chkTurn = new CheckBox { Text = "虧轉盈視為符合 EPS 成長條件", AutoSize = true };
        basic.Controls.Add(new Label { Text = "市場", AutoSize = true, Margin = new Padding(3, 7, 3, 0) }, 0, 0); basic.Controls.Add(cboMarket, 1, 0);
        basic.Controls.Add(new Label { Text = "產業", AutoSize = true, Margin = new Padding(3, 7, 3, 0) }, 0, 1); basic.Controls.Add(txtInd, 1, 1);
        basic.Controls.Add(new Label { Text = "搜尋", AutoSize = true, Margin = new Padding(3, 7, 3, 0) }, 0, 2); basic.Controls.Add(txtKw, 1, 2);
        basic.Controls.Add(chkWatch, 1, 3);
        critPanel.Controls.Add(basic);
        loaders.Add(() => { cboMarket.SelectedIndex = Math.Clamp(crit.Market, 0, 2); txtInd.Text = crit.IndustryKeyword; txtKw.Text = crit.CodeOrNameKeyword; chkWatch.Checked = crit.WatchlistOnly; chkTurn.Checked = crit.TurnaroundCountsAsGrowth; });
        savers.Add(() => { crit.Market = Math.Max(0, cboMarket.SelectedIndex); crit.IndustryKeyword = txtInd.Text; crit.CodeOrNameKeyword = txtKw.Text; crit.WatchlistOnly = chkWatch.Checked; crit.TurnaroundCountsAsGrowth = chkTurn.Checked; });
        cboMarket.SelectedIndexChanged += (_, _) => OnCriteriaChanged();
        txtInd.TextChanged += (_, _) => OnCriteriaChanged();
        txtKw.TextChanged += (_, _) => OnCriteriaChanged();
        chkWatch.CheckedChanged += (_, _) => OnCriteriaChanged();
        chkTurn.CheckedChanged += (_, _) => OnCriteriaChanged();

        Header("■ 月營收");
        Row("當月營收年增率 ≥", () => crit.UseYoY, v => crit.UseYoY = v, N("", "%", -100, 10000, 1, () => crit.YoYMin, v => crit.YoYMin = v));
        Row("當月營收年增率 ≤", () => crit.UseYoYMax, v => crit.UseYoYMax = v, N("", "%（排除基期過低）", -100, 1000000, 0, () => crit.YoYMax, v => crit.YoYMax = v));
        Row("當月營收月增率 ≥", () => crit.UseMoM, v => crit.UseMoM = v, N("", "%", -100, 10000, 1, () => crit.MoMMin, v => crit.MoMMin = v));
        Row("累計營收年增率 ≥", () => crit.UseCumYoY, v => crit.UseCumYoY = v, N("", "%", -100, 10000, 1, () => crit.CumYoYMin, v => crit.CumYoYMin = v));
        Row("連續", () => crit.UseStreak, v => crit.UseStreak = v,
            N("", "個月", 1, 60, 0, () => crit.StreakMonths, v => crit.StreakMonths = (int)v),
            N("年增率 ≥", "%", -100, 10000, 1, () => crit.StreakYoYMin, v => crit.StreakYoYMin = v));
        Row("近", () => crit.UseAvg3, v => crit.UseAvg3 = v,
            N("", "個月", 1, 24, 0, () => crit.AvgMonths, v => crit.AvgMonths = (int)v),
            N("平均年增率 ≥", "%", -100, 10000, 1, () => crit.Avg3Min, v => crit.Avg3Min = v));
        Row("營收創", () => crit.UseHigh, v => crit.UseHigh = v, N("", "個月新高", 2, 72, 0, () => crit.HighMonths, v => crit.HighMonths = (int)v));
        Row("營收連續", () => crit.UseMoMStreak, v => crit.UseMoMStreak = v, N("", "個月月增", 1, 24, 0, () => crit.MoMStreakMonths, v => crit.MoMStreakMonths = (int)v));
        Row("年增率比上月提高（成長加速）", () => crit.UseYoYAccel, v => crit.UseYoYAccel = v);
        Row("近12月營收年增率 ≥", () => crit.UseTtm, v => crit.UseTtm = v, N("", "%", -100, 10000, 1, () => crit.TtmMin, v => crit.TtmMin = v));
        Row("當月營收 ≥", () => crit.UseRevenueMin, v => crit.UseRevenueMin = v, N("", "億元", 0, 100000, 1, () => crit.RevenueMinYi, v => crit.RevenueMinYi = v));

        Header("■ EPS（每股盈餘）");
        Row("最新單季 EPS ≥", () => crit.UseQEps, v => crit.UseQEps = v, N("", "元", -100, 1000, 2, () => crit.QEpsMin, v => crit.QEpsMin = v));
        Row("單季 EPS 年增率 ≥", () => crit.UseQEpsYoY, v => crit.UseQEpsYoY = v, N("", "%", -1000, 100000, 1, () => crit.QEpsYoYMin, v => crit.QEpsYoYMin = v));
        Row("單季 EPS 季增率 ≥", () => crit.UseQEpsQoQ, v => crit.UseQEpsQoQ = v, N("", "%", -1000, 100000, 1, () => crit.QEpsQoQMin, v => crit.QEpsQoQMin = v));
        Row("近四季 EPS ≥", () => crit.UseEps4Q, v => crit.UseEps4Q = v, N("", "元", -100, 1000, 2, () => crit.Eps4QMin, v => crit.Eps4QMin = v));
        Row("近四季 EPS 年增率 ≥", () => crit.UseEps4QYoY, v => crit.UseEps4QYoY = v, N("", "%", -1000, 100000, 1, () => crit.Eps4QYoYMin, v => crit.Eps4QYoYMin = v));
        Row("單季 EPS 連續", () => crit.UseEpsStreak, v => crit.UseEpsStreak = v, N("", "季年增", 1, 20, 0, () => crit.EpsStreakQuarters, v => crit.EpsStreakQuarters = (int)v));
        Row("年度 EPS 成長率 ≥", () => crit.UseYearEpsGrowth, v => crit.UseYearEpsGrowth = v, N("", "%", -1000, 100000, 1, () => crit.YearEpsGrowthMin, v => crit.YearEpsGrowthMin = v));
        critPanel.Controls.Add(chkTurn);
        var chkNI = new CheckBox { Text = "EPS 成長率以稅後淨利計算（排除增資、股票股利、減資造成的失真）", AutoSize = true, MaximumSize = new Size(400, 0), Checked = settings.GrowthByNetIncome };
        chkNI.CheckedChanged += (_, _) => { settings.GrowthByNetIncome = chkNI.Checked; SaveSettings(); RecomputeMetrics(); };
        critPanel.Controls.Add(chkNI);

        Header("■ 技術面（日線）");
        Row("MACD 翻正＋布林開口＋站上 20 日線（三條件同時成立）", () => crit.UseTech3, v => crit.UseTech3 = v);
        critPanel.Controls.Add(lblTech);

        Header("■ 股價／評價（需勾選「含股價/本益比」）");
        Row("本益比 ≤", () => crit.UsePeMax, v => crit.UsePeMax = v, N("", "倍", 0, 1000, 1, () => crit.PeMax, v => crit.PeMax = v));
        Row("PEG ≤", () => crit.UsePegMax, v => crit.UsePegMax = v, N("", "", 0, 100, 2, () => crit.PegMax, v => crit.PegMax = v));
        Row("殖利率 ≥", () => crit.UseYieldMin, v => crit.UseYieldMin = v, N("", "%", 0, 100, 1, () => crit.YieldMin, v => crit.YieldMin = v));
        Row("股價 ≤", () => crit.UsePriceMax, v => crit.UsePriceMax = v, N("", "元", 0, 100000, 1, () => crit.PriceMax, v => crit.PriceMax = v));

        critPanel.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(400, 0), ForeColor = Color.DimGray, Margin = new Padding(3, 12, 3, 3),
            Text = "說明：營收資料每月 10 日前公布；EPS 為單季（由累計值推算）。PEG = 本益比 ÷ 近四季 EPS 年增率。資料來源：公開資訊觀測站、證交所、櫃買中心。僅供研究參考。"
        });
    }

    void LoadCriteriaToUi()
    {
        loadingUi = true;
        foreach (var l in loaders) l();
        loadingUi = false;
    }

    void OnCriteriaChanged()
    {
        if (loadingUi) return;
        foreach (var s in savers) s();
        ApplyFilter();
    }

    // ---- 結果表格 ----

    void SetupGrid()
    {
        grid.Dock = DockStyle.Fill;
        grid.ReadOnly = true;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToResizeRows = false;
        grid.RowHeadersVisible = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
        grid.BackgroundColor = SystemColors.Window;
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(204, 228, 247);
        grid.DefaultCellStyle.SelectionForeColor = Color.Black;
        grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(248, 248, 248);
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        typeof(DataGridView).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.SetValue(grid, true);

        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "★", HeaderText = "★", Width = 28, SortMode = DataGridViewColumnSortMode.NotSortable });
        var rankCol = new DataGridViewTextBoxColumn { Name = "Rank", HeaderText = "#", Width = 38, SortMode = DataGridViewColumnSortMode.NotSortable, ToolTipText = "依目前排序欄位的名次" };
        rankCol.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        rankCol.DefaultCellStyle.ForeColor = Color.DimGray;
        grid.Columns.Add(rankCol);
        foreach (var c in CsvExporter.Columns)
        {
            var col = new DataGridViewTextBoxColumn { Name = c.Key, HeaderText = c.Header, SortMode = DataGridViewColumnSortMode.Programmatic };
            col.ToolTipText = c.Key switch
            {
                "QEps" => "單季 EPS：單季歸屬母公司淨利 ÷ 本季股數（已排除年度中股本變動造成的失真）",
                "QEpsYoY" or "QEpsQoQ" or "Eps4QYoY" or "YearEpsGrowth" => "預設以歸屬母公司淨利計算成長率，不受增資、股票股利、減資影響（左側可切換）",
                "Eps4Q" => "近四季淨利 ÷ 最新股數",
                "ShareChange" => "本季股數與去年同季相比的變動（盈餘轉增資、現金增資、分割為正；減資為負）",
                _ => ""
            };
            bool text = c.Key is "Code" or "Name" or "TechText" or "Market" or "Industry" or "EpsQuarterLabel" or "DataMonth" or "YearEps";
            col.DefaultCellStyle.Alignment = text ? DataGridViewContentAlignment.MiddleLeft : DataGridViewContentAlignment.MiddleRight;
            col.Width = c.Key switch { "TechText" => 150, "Name" => 80, "Industry" => 100, "Code" => 55, "Market" => 45, _ => 78 };
            grid.Columns.Add(col);
        }
        // 左右捲動時固定 ★、代號、名稱
        grid.Columns["★"]!.Frozen = true;
        grid.Columns["Rank"]!.Frozen = true;
        foreach (DataGridViewColumn c in grid.Columns) c.Tag = c.Width; // 原始寬度，字體縮放時依比例調整
        grid.Columns["Code"]!.Frozen = true;
        grid.Columns["Name"]!.Frozen = true;
        grid.Columns["Name"]!.DividerWidth = 2;
        grid.ColumnHeaderMouseClick += (_, e) =>
        {
            var key = grid.Columns[e.ColumnIndex].Name;
            int idx = CsvExporter.Columns.FindIndex(c => c.Key == key);
            if (idx < 0) return;
            if (cboSort.SelectedIndex == idx) chkDesc.Checked = !chkDesc.Checked;
            else { cboSort.SelectedIndex = idx; }
        };
        grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) OpenDetail(grid.Rows[e.RowIndex].Tag as StockMetrics); };
        grid.CellFormatting += GridCellFormatting;
        grid.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter && grid.CurrentRow != null) { OpenDetail(grid.CurrentRow.Tag as StockMetrics); e.Handled = true; } };

        var menu = new ContextMenuStrip();
        menu.Items.Add("查看明細（營收/EPS 走勢）", null, (_, _) => OpenDetail(Selected()));
        menu.Items.Add("加入自選股", null, (_, _) => ToggleWatch(true));
        menu.Items.Add("移出自選股", null, (_, _) => ToggleWatch(false));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("開啟 Goodinfo 網頁", null, (_, _) => OpenUrl(s => $"https://goodinfo.tw/tw/StockDetail.asp?STOCK_ID={s.Code}"));
        menu.Items.Add("開啟 Yahoo 股市網頁", null, (_, _) => OpenUrl(s => $"https://tw.stock.yahoo.com/quote/{s.Code}"));
        menu.Items.Add("複製代號", null, (_, _) =>
        {
            var codes = grid.SelectedRows.Cast<DataGridViewRow>().Select(r => (r.Tag as StockMetrics)?.Code).Where(c => c != null);
            var txt = string.Join(Environment.NewLine, codes);
            if (txt.Length > 0) Clipboard.SetText(txt);
        });
        grid.ContextMenuStrip = menu;
        grid.CellMouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Right && e.RowIndex >= 0 && !grid.Rows[e.RowIndex].Selected)
            { grid.ClearSelection(); grid.Rows[e.RowIndex].Selected = true; grid.CurrentCell = grid.Rows[e.RowIndex].Cells[1]; }
        };
    }

    static readonly HashSet<string> ColoredCols = new() { "ShareChange", "MoM", "YoY", "CumYoY", "Avg3YoY", "Ttm12YoY", "QEpsYoY", "QEpsQoQ", "Eps4QYoY", "YearEpsGrowth" };

    void GridCellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.ColumnIndex < 0 || e.RowIndex < 0) return;
        var name = grid.Columns[e.ColumnIndex].Name;
        if (name == "TechText" && e.Value is string ts && ts.Length > 0)
        {
            if (ts.Contains("✓三條件")) { e.CellStyle!.ForeColor = Color.Firebrick; e.CellStyle.Font = boldFont; }
            else if (ts.Contains("破月線")) e.CellStyle!.ForeColor = Color.ForestGreen;
            return;
        }
        if (!ColoredCols.Contains(name)) return;
        var s = e.Value as string;
        if (string.IsNullOrEmpty(s)) return;
        if (s == "轉盈") { e.CellStyle!.ForeColor = Color.Firebrick; return; }
        if (decimal.TryParse(s, out var v))
            e.CellStyle!.ForeColor = v > 0 ? Color.Firebrick : v < 0 ? Color.ForestGreen : Color.Black; // 台股：紅漲綠跌
    }

    StockMetrics? Selected() =>
        grid.CurrentRow?.Tag as StockMetrics
        ?? (grid.SelectedRows.Count > 0 ? grid.SelectedRows[0].Tag as StockMetrics : null)
        ?? (grid.Rows.Count > 0 ? grid.Rows[0].Tag as StockMetrics : null);

    void ToggleWatch(bool add)
    {
        foreach (DataGridViewRow r in grid.SelectedRows)
            if (r.Tag is StockMetrics s) { if (add) watch.Add(s.Code); else watch.Remove(s.Code); }
        SaveSettings();
        ApplyFilter();
    }

    void OpenUrl(Func<StockMetrics, string> url)
    {
        var s = Selected();
        if (s == null) return;
        try { Process.Start(new ProcessStartInfo(url(s)) { UseShellExecute = true }); } catch { }
    }

    void OpenDetail(StockMetrics? s)
    {
        if (s == null) return;
        var f = new DetailForm(s, watch.Contains(s.Code));
        f.WatchChanged += (code, on) => { if (on) watch.Add(code); else watch.Remove(code); SaveSettings(); ApplyFilter(); };
        f.Show(this);
    }

    // ================= 資料 =================

    async Task UpdateDataAsync(int? monthsOverride = null, int? quartersOverride = null)
    {
        if (cts != null) { cts.Cancel(); return; }
        cts = new CancellationTokenSource();
        btnUpdate.Text = "停止下載";
        progress.Visible = true; progress.Value = 0;
        ds.Log = s => { try { BeginInvoke(new Action(() => Log(s))); } catch { } };
        try
        {
            int months = monthsOverride ?? (int)numHistory.Value;
            int quarters = quartersOverride ?? Math.Max(9, (months + 2) / 3);
            SetStatus("下載資料中…（第一次需要幾分鐘，之後只會更新新資料）");
            Log($"開始更新：營收 {months} 個月、EPS 約 {quarters} 季");
            var sw = Stopwatch.StartNew();
            var prog = new Progress<ProgressInfo>(p =>
            {
                progress.Maximum = Math.Max(1, p.Total);
                progress.Value = Math.Min(p.Done, progress.Maximum);
                SetStatus($"下載中 {p.Done}/{p.Total}：{p.Message}");
            });
            bool force = chkForce.Checked, price = chkPrice.Checked;
            var token = cts.Token;
            Action<LoadedData> onRev = interim => BeginInvoke(new Action(() =>
            {
                SetData(interim);
                Log("營收已下載完成，可以先開始篩選；EPS 仍在下載中，完成後會自動補上");
            }));
            var result = await Task.Run(() => ds.LoadAllAsync(months, quarters, force, price, prog, token, onRev, withDaily: true));
            chkForce.Checked = false;
            foreach (var w in result.Warnings) Log("⚠ " + w);
            SetData(result);
            Log($"完成：{result.Revenues.Count:N0} 筆營收、{result.Eps.Count:N0} 筆 EPS、{result.Prices.Count:N0} 檔股價，耗時 {sw.Elapsed.TotalSeconds:0} 秒。資料存放：{ds.CacheDir}");
            SetStatus($"資料更新完成。最新營收月份 {result.LatestRevenueMonth / 100}/{result.LatestRevenueMonth % 100:00}");
        }
        catch (OperationCanceledException) { SetStatus("已停止下載"); Log("使用者停止下載"); }
        catch (Exception ex)
        {
            SetStatus("下載失敗：" + ex.Message);
            Log("錯誤：" + ex);
            if (smoke) throw;
            MessageBox.Show(this, "資料下載失敗：\n" + ex.Message + "\n\n請確認網路連線後再按「更新資料」。", "錯誤", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            cts?.Dispose(); cts = null;
            btnUpdate.Text = "更新資料";
            progress.Visible = false;
        }
    }

    /// <summary>套用一份資料到畫面（保留目前選的月份）</summary>
    void SetData(LoadedData d)
    {
        data = d;
        revByCode = d.RevenueByCode();
        epsByCode = d.EpsByCode();
        var mlist = d.AvailableMonths();
        var prevSel = cboMonth.SelectedItem as MonthItem;
        // 預設選「資料齊全」的最新月份（月初只有少數公司公布的月份不當預設）
        var counts = mlist.ToDictionary(k => k, k => d.Revenues.Count(r => r.Key == k));
        int maxCount = counts.Count == 0 ? 0 : counts.Values.Max();
        loadingUi = true;
        cboMonth.BeginUpdate();
        cboMonth.Items.Clear();
        foreach (var k in mlist) cboMonth.Items.Add(new MonthItem(k, counts[k] < maxCount * 0.8 ? counts[k] : 0));
        cboMonth.EndUpdate();
        int defaultIdx = Math.Max(0, mlist.FindIndex(k => counts[k] >= maxCount * 0.8));
        int sel = prevSel == null || !userPickedMonth ? defaultIdx : Math.Max(0, mlist.IndexOf(prevSel.Key));
        if (cboMonth.Items.Count > 0) cboMonth.SelectedIndex = sel;
        loadingUi = false;
        RecomputeMetrics();
    }

    /// <summary>開啟時先顯示本機快取，再到網路更新</summary>
    async Task StartupAsync()
    {
        try
        {
            var cached = await Task.Run(() => ds.LoadCachedOnly((int)numHistory.Value, Math.Max(9, ((int)numHistory.Value + 2) / 3)));
            if (cached != null)
            {
                SetData(cached);
                Log($"已載入本機資料（{cached.AvailableMonths().Count} 個月營收，位置：{ds.CacheDir}），背景檢查是否有新資料…");
            }
        }
        catch (Exception ex) { Log("讀取本機資料失敗：" + ex.Message); }
        await UpdateDataAsync();
    }

    record MonthItem(int Key, int PartialCount = 0)
    {
        public override string ToString() => $"{Key / 100}/{Key % 100:00}" + (PartialCount > 0 ? $"（僅 {PartialCount} 家）" : "");
    }
    bool userPickedMonth;

    void RecomputeMetrics()
    {
        if (data == null || cboMonth.SelectedItem is not MonthItem mi) return;
        allMetrics = Screener.Compute(revByCode, epsByCode, mi.Key, data.Prices, settings.GrowthByNetIncome, data.Tech);
        if (data.TechDate > 0)
            lblTech.Text = $"技術訊號日期：{data.TechDate / 10000}/{data.TechDate / 100 % 100:00}/{data.TechDate % 100:00}（{data.Tech.Count(t => t.Value.Tech3)} 檔三條件成立）。MACD 柱狀體由負翻正且 2 根不縮回；布林從壓縮低檔往上開口；收盤站上 20 日線且 20 日線向上。";
        ApplyFilter();
    }

    void ApplyFilter()
    {
        if (data == null) return;
        var matched = allMetrics.Where(m => Screener.Match(m, crit, watch));
        var key = (cboSort.SelectedItem as SortItem)?.Key ?? "YoY";
        var list = Sorter.Sort(matched, key, chkDesc.Checked);
        int total = list.Count;
        if (numTop.Value > 0) list = list.Take((int)numTop.Value).ToList();
        shown = list;
        FillGrid(key);
        lblCount.Text = $"符合 {total} 檔 / 共 {allMetrics.Count} 檔" + (numTop.Value > 0 && total > list.Count ? $"（顯示前 {list.Count}）" : "");
        int loadedMonths = data.AvailableMonths().Count(k => k <= ((cboMonth.SelectedItem as MonthItem)?.Key ?? int.MaxValue));
        int needMonths = Math.Max(crit.UseHigh ? crit.HighMonths : 0, Math.Max(crit.UseStreak ? crit.StreakMonths : 0, crit.UseAvg3 ? crit.AvgMonths : 0));
        if (needMonths > loadedMonths)
            SetStatus($"⚠ 條件需要 {needMonths} 個月資料，目前只有 {loadedMonths} 個月，請加大「歷史月數」後按「更新資料」");
    }

    /// <summary>前 10 名底色：1 金、2 銀、3 銅，4~10 淡黃</summary>
    static readonly Color[] TopColors =
    {
        Color.FromArgb(255, 213, 79), Color.FromArgb(207, 216, 220), Color.FromArgb(240, 190, 140),
        Color.FromArgb(255, 243, 205), Color.FromArgb(255, 243, 205), Color.FromArgb(255, 243, 205), Color.FromArgb(255, 243, 205),
        Color.FromArgb(255, 243, 205), Color.FromArgb(255, 243, 205), Color.FromArgb(255, 243, 205),
    };
    public int TopColoredRows { get; private set; }
    int rowHeight = 24;
    Font boldFont = new(UiFont.Family, UiFont.Size, FontStyle.Bold);

    /// <summary>調整整個程式的字體大小（含表格列高、欄寬、條件面板粗體標題）</summary>
    void ApplyFontSize(float size)
    {
        UiFont.Size = size;
        settings.FontSize = size;
        SuspendLayout();
        Font = new Font(UiFont.Family, size);
        boldFont = new Font(UiFont.Family, size, FontStyle.Bold);
        foreach (Control c in critPanel.Controls)
            if (c is Label l && l.Font.Bold) l.Font = new Font(UiFont.Family, size, FontStyle.Bold);
        float scale = size / 9.5f;
        foreach (DataGridViewColumn c in grid.Columns)
            if (c.Tag is int w0) c.Width = (int)(w0 * scale);
        rowHeight = (int)Math.Ceiling(Font.GetHeight() * 1.6);
        grid.RowTemplate.Height = rowHeight;
        ResumeLayout();
        ApplyFilter();
        SaveSettings();
    }

    void FillGrid(string sortKey)
    {
        grid.SuspendLayout();
        grid.Rows.Clear();
        var cols = CsvExporter.Columns;
        var rows = new List<DataGridViewRow>(shown.Count);
        foreach (var m in shown)
        {
            var r = new DataGridViewRow();
            r.CreateCells(grid);
            r.Cells[0].Value = watch.Contains(m.Code) ? "★" : "";
            r.Cells[1].Value = rows.Count + 1;
            for (int i = 0; i < cols.Count; i++) r.Cells[i + 2].Value = cols[i].Format(m);
            r.Tag = m;
            r.Height = rowHeight;
            rows.Add(r);
        }
        // 依目前排序欄位的前 10 名上色（空值不算名次）
        TopColoredRows = 0;
        if (chkTop10.Checked)
        {
            var prop = typeof(StockMetrics).GetProperty(sortKey == "TechText" ? "TechScore" : sortKey);
            int sortCol = grid.Columns[sortKey]?.Index ?? -1;
            for (int i = 0; i < rows.Count && i < TopColors.Length; i++)
            {
                if (prop != null && (prop.GetValue(shown[i]) is null or "")) break;
                rows[i].DefaultCellStyle.BackColor = TopColors[i];
                if (sortCol >= 0) rows[i].Cells[sortCol].Style.Font = boldFont;
                TopColoredRows++;
            }
        }
        grid.Rows.AddRange(rows.ToArray());
        grid.ClearSelection(); // 不預設選取第一列，避免選取色蓋掉第 1 名的金色
        // 選取前 10 名時用較深的同色系，仍看得出名次顏色
        for (int i = 0; i < TopColoredRows; i++)
            grid.Rows[i].DefaultCellStyle.SelectionBackColor = ControlPaint.Dark(TopColors[i], 0.08f);
        foreach (DataGridViewColumn c in grid.Columns)
            c.HeaderCell.SortGlyphDirection = c.Name == sortKey ? (chkDesc.Checked ? SortOrder.Descending : SortOrder.Ascending) : SortOrder.None;
        grid.ResumeLayout();
    }

    // ================= 策略 =================

    void RefreshPresetCombo(string? select = null)
    {
        backtest?.RefreshSources();
        cboPreset.Items.Clear();
        foreach (var p in settings.Presets) cboPreset.Items.Add(p.Name);
        if (select != null) cboPreset.SelectedItem = select;
    }

    void ApplyPreset()
    {
        if (cboPreset.SelectedIndex < 0) return;
        crit = Clone(settings.Presets[cboPreset.SelectedIndex].Criteria);
        LoadCriteriaToUi();
        ApplyFilter();
        SetStatus("已套用策略：" + cboPreset.SelectedItem);
    }

    void SavePreset()
    {
        var name = Prompt("輸入策略名稱：", cboPreset.SelectedItem as string ?? "我的策略");
        if (string.IsNullOrWhiteSpace(name)) return;
        var exist = settings.Presets.FindIndex(p => p.Name == name);
        var preset = new Preset { Name = name, Criteria = Clone(crit) };
        if (exist >= 0) settings.Presets[exist] = preset; else settings.Presets.Add(preset);
        SaveSettings();
        RefreshPresetCombo(name);
    }

    void DeletePreset()
    {
        if (cboPreset.SelectedIndex < 0) return;
        var name = settings.Presets[cboPreset.SelectedIndex].Name;
        if (MessageBox.Show(this, $"刪除策略「{name}」？", "確認", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        settings.Presets.RemoveAt(cboPreset.SelectedIndex);
        if (settings.Presets.Count == 0) settings.Presets = AppSettings.BuiltInPresets();
        SaveSettings();
        RefreshPresetCombo();
    }

    string? Prompt(string text, string def)
    {
        using var f = new Form { Text = "另存策略", Width = 420, Height = 150, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false, Font = Font };
        var lbl = new Label { Text = text, Left = 10, Top = 12, AutoSize = true };
        var tb = new TextBox { Text = def, Left = 10, Top = 36, Width = 380 };
        var ok = new Button { Text = "確定", DialogResult = DialogResult.OK, Left = 230, Top = 70, Width = 75 };
        var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Left = 315, Top = 70, Width = 75 };
        f.Controls.AddRange(new Control[] { lbl, tb, ok, cancel });
        f.AcceptButton = ok; f.CancelButton = cancel;
        return f.ShowDialog(this) == DialogResult.OK ? tb.Text.Trim() : null;
    }

    // ================= 其他 =================

    void ExportCsv()
    {
        if (shown.Count == 0) { MessageBox.Show(this, "沒有可匯出的結果。"); return; }
        using var dlg = new SaveFileDialog { Filter = "CSV 檔 (*.csv)|*.csv", FileName = $"選股結果_{DateTime.Now:yyyyMMdd_HHmm}.csv" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        CsvExporter.Export(dlg.FileName, shown);
        SetStatus("已匯出：" + dlg.FileName);
    }

    void ShowHelp()
    {
        MessageBox.Show(this,
            "使用方式：\n" +
            "1. 按「更新資料」下載月營收、季 EPS、股價（第一次需幾分鐘，之後從本機快取讀取）。\n" +
            "2. 左側勾選條件、調整數值，右側結果即時更新。\n" +
            "3. 點欄位標題可排序（再點一次反向），或用上方「排序」與「前 N 名」。\n" +
            "4. 「篩選月份」可選過去月份，回頭看當時符合條件的股票。\n" +
            "5. 雙擊股票看營收/EPS 走勢圖；右鍵可加入自選股、開啟 Goodinfo。\n" +
            "6. 條件組合可「另存策略」，下次直接套用。\n" +
            "7. 排序後前 10 名會上色（1 金、2 銀、3 銅、4~10 淡黃），「#」欄為名次。\n" +
            "8. 「字體」可調整大小，也可按 Ctrl + / Ctrl -。\n" +
            "9. 「資料位置…」可指定資料存放的資料夾（D 槽、外接硬碟、隨身碟…）。\n\n" +
            "名詞：\n" +
            "‧年增率 = 與去年同月比較；月增率 = 與上月比較\n" +
            "‧創 N 個月新高 = 當月營收是近 N 個月最高\n" +
            "‧單季 EPS 由財報累計數推算；近四季 EPS = 最近 4 季加總\n" +
            "‧PEG = 本益比 ÷ 近四季 EPS 年增率（<1 代表成長相對便宜）\n\n" +
            "資料來源：公開資訊觀測站、臺灣證券交易所、櫃買中心 OpenAPI。僅供研究參考，不構成投資建議。",
            "說明", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    void SaveSettings()
    {
        try
        {
            foreach (var s in savers) s();
            settings.Current = Clone(crit);
            settings.Watchlist = watch.OrderBy(x => x).ToList();
            settings.HistoryMonths = (int)numHistory.Value;
            settings.DownloadPrices = chkPrice.Checked;
            settings.SortColumn = (cboSort.SelectedItem as SortItem)?.Key ?? "YoY";
            settings.SortDescending = chkDesc.Checked;
            settings.FontSize = UiFont.Size;
            settings.HighlightTop10 = chkTop10.Checked;
            settings.Save();
        }
        catch (Exception ex) { Log("設定存檔失敗：" + ex.Message); }
    }

    static ScreenCriteria Clone(ScreenCriteria c) =>
        JsonSerializer.Deserialize<ScreenCriteria>(JsonSerializer.Serialize(c)) ?? new ScreenCriteria();

    void SetStatus(string s) => lblStatus.Text = s;

    void Log(string s)
    {
        txtLog.AppendText($"[{DateTime.Now:HH:mm:ss}] {s}{Environment.NewLine}");
        if (smoke) smokeLog.AppendLine("  log: " + s);
    }

    // ================= 自動測試（CI 用）=================

    readonly StringBuilder smokeLog = new();

    async Task RunSmokeTest()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TwRevenueScreener");
        Directory.CreateDirectory(dir);
        var shotDir = Path.Combine(dir, "screenshots");
        Directory.CreateDirectory(shotDir);
        int fails = 0;
        void Check(bool ok, string name) { smokeLog.AppendLine($"[{(ok ? "PASS" : "FAIL")}] {name}"); if (!ok) fails++; }
        void Shot(Control c, string name)
        {
            try
            {
                using var bmp = new Bitmap(c.Width, c.Height);
                c.DrawToBitmap(bmp, new Rectangle(0, 0, c.Width, c.Height));
                bmp.Save(Path.Combine(shotDir, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            catch (Exception ex) { smokeLog.AppendLine("screenshot failed: " + ex.Message); }
        }
        try
        {
            // 先模擬開啟時讀本機快取
            var cachedData = ds.LoadCachedOnly(26, 9);
            Check(cachedData != null, "開啟時讀取本機快取");
            if (cachedData != null) { SetData(cachedData); Check(grid.Rows.Count > 0 && cboMonth.Items.Count >= 25, $"快取資料立即顯示（{grid.Rows.Count} 檔）"); }
            await UpdateDataAsync(26, 9);
            Check(data != null && cboMonth.Items.Count >= 13, $"下載資料並列出月份（{cboMonth.Items.Count} 個月）");
            Check(allMetrics.Count > 1600, $"計算指標 {allMetrics.Count} 檔");

            for (int i = 0; i < settings.Presets.Count; i++)
            {
                cboPreset.SelectedIndex = i;
                ApplyPreset();
                Application.DoEvents();
                // 技術面三條件同時成立的股票本來就很少，某天 0 檔是正常的
                Check(grid.Rows.Count > 0 || settings.Presets[i].Criteria.UseTech3, $"策略「{settings.Presets[i].Name}」顯示 {grid.Rows.Count} 檔");
                if (i == 0) Shot(this, "01_main_preset1");
            }

            // 點欄位排序
            cboPreset.SelectedIndex = 0; ApplyPreset();
            cboSort.SelectedIndex = CsvExporter.Columns.FindIndex(c => c.Key == "QEps");
            chkDesc.Checked = true;
            var vals = grid.Rows.Cast<DataGridViewRow>().Select(r => (r.Tag as StockMetrics)!.QEps).Where(v => v != null).ToList();
            Check(vals.Count > 1 && vals.Zip(vals.Skip(1)).All(p => p.First >= p.Second), "依單季 EPS 由大到小排序");
            chkDesc.Checked = false;
            var y = grid.Rows.Cast<DataGridViewRow>().Select(r => (r.Tag as StockMetrics)!.QEps).Where(v => v != null).ToList();
            Check(y.Zip(y.Skip(1)).All(p => p.First <= p.Second), "反向排序");

            // 前 10 名上色、名次欄
            Check(TopColoredRows == Math.Min(10, grid.Rows.Cast<DataGridViewRow>().Count(r => (r.Tag as StockMetrics)!.QEps != null))
                  && grid.Rows[0].DefaultCellStyle.BackColor == TopColors[0] && grid.Rows[1].DefaultCellStyle.BackColor == TopColors[1]
                  && (grid.Rows.Count <= 10 || grid.Rows[10].DefaultCellStyle.BackColor.IsEmpty)
                  && Equals(grid.Rows[0].Cells["Rank"].Value, 1), $"排序後前 10 名上色（{TopColoredRows} 列）");
            Check(grid.SelectedRows.Count == 0, "排序後不預設選取，第 1 名金色可見");
            Shot(this, "06_top10");
            chkTop10.Checked = false;
            Check(TopColoredRows == 0 && grid.Rows[0].DefaultCellStyle.BackColor.IsEmpty, "關閉前 10 名上色");
            chkTop10.Checked = true;

            // 字體調整
            int h0 = grid.Rows[0].Height, w0 = grid.Columns["Name"]!.Width;
            numFont.Value = 13;
            Check(Math.Abs(Font.Size - 13f) < 0.01 && grid.Rows[0].Height > h0 && grid.Columns["Name"]!.Width > w0 && settings.FontSize == 13f,
                $"字體放大到 13（列高 {h0}→{grid.Rows[0].Height}、欄寬 {w0}→{grid.Columns["Name"]!.Width}）");
            Shot(this, "07_font13");
            var dfBig = new DetailForm(shown[0], false);
            Check(Math.Abs(dfBig.Font.Size - 13f) < 0.01, "明細視窗跟著放大字體");
            dfBig.Dispose();
            numFont.Value = 9.5m;
            Check(Math.Abs(Font.Size - 9.5f) < 0.01 && grid.Rows[0].Height == h0, "字體還原");

            numTop.Value = 10;
            Check(grid.Rows.Count <= 10, "只顯示前 10 名");
            numTop.Value = 0;

            // 調整條件即時更新
            crit = new ScreenCriteria { UseYoY = true, YoYMin = 50, UseStreak = false };
            LoadCriteriaToUi(); ApplyFilter();
            int n50 = grid.Rows.Count;
            crit.YoYMin = 10; LoadCriteriaToUi(); ApplyFilter();
            Check(grid.Rows.Count > n50, $"年增率門檻 50%→10% 結果增加（{n50}→{grid.Rows.Count}）");

            // 歷史月份
            cboMonth.SelectedIndex = 1;
            Check(allMetrics.All(m => m.DataMonth == ((MonthItem)cboMonth.SelectedItem!).Key), "切換到上個月份重新計算");
            cboMonth.SelectedIndex = 0;

            // 自選股
            var first = shown.First();
            watch.Add(first.Code);
            crit.WatchlistOnly = true; LoadCriteriaToUi(); ApplyFilter();
            Check(grid.Rows.Count == 1, "只看自選股");
            watch.Remove(first.Code); crit.WatchlistOnly = false; LoadCriteriaToUi(); ApplyFilter();

            Check(WindowState == FormWindowState.Maximized, "啟動時最大化");

            // 預設月份不選資料不齊的月份
            var full = data!.AvailableMonths().First(k => data.Revenues.Count(r => r.Key == k) > 1500);
            Check(((MonthItem)cboMonth.SelectedItem!).Key == full || userPickedMonth, $"預設月份為資料齊全的最新月份（{full}）");

            // 股本變動股票的還原 EPS 圖
            var w = allMetrics.FirstOrDefault(m => m.Code == "6669");
            if (w != null)
            {
                var dw = new DetailForm(w, false);
                dw.Show(this); Application.DoEvents();
                for (int i = 0; i < 60 && !dw.News.Loaded; i++) { await Task.Delay(500); Application.DoEvents(); }
                Shot(dw, "05_detail_6669");
                Check(dw.RestatedChart, "6669 明細 EPS 圖依最新股數還原");
                Check(dw.News.NewsCount >= 5 && dw.News.TitleText.Contains("6669"), $"明細視窗右側顯示個股新聞（{dw.News.NewsCount} 則）");
                for (int i = 0; i < 60 && !(dw.DividendsLoaded && dw.PriceLoaded); i++) { await Task.Delay(500); Application.DoEvents(); }
                Check(dw.PricePoints >= 24, $"營收圖加上股價（{dw.PricePoints} 個月）");
                int last = dw.RevenueChart.Labels.Count - 1;
                dw.RevenueChart.SetHover(last);
                var hl = dw.RevenueChart.HoverLines(last);
                Check(hl.Count == 4 && hl[1].StartsWith("月營收") && hl[2].StartsWith("營收年增率") && hl[3].StartsWith("股價") && !hl[3].EndsWith("-"),
                    "滑鼠移到月份顯示營收/年增率/股價：" + string.Join(" | ", hl));
                dw.DividendChart.SetHover(dw.DividendChart.Labels.Count - 1);
                var dl = dw.DividendChart.HoverLines(dw.DividendChart.Labels.Count - 1);
                Check(dl.Count == 4 && dl[2].StartsWith("現金股利"), "滑鼠移到年度顯示 EPS/股利：" + string.Join(" | ", dl));
                Check(dw.WindowState == FormWindowState.Maximized, "明細視窗最大化");
                Check(dw.DividendsLoaded && dw.DividendYears >= 3 && w.AnnualEps.Count >= 5, $"明細視窗年度 EPS（{w.AnnualEps.Count} 年）與股利（{dw.DividendYears} 年）");
                await Task.Delay(300);
                Shot(dw, "05_detail_6669");
                dw.Close();
            }

            // 明細視窗
            var tsmc = allMetrics.FirstOrDefault(m => m.Code == "2330") ?? allMetrics.First();
            var df = new DetailForm(tsmc, false);
            df.Show(this);
            Application.DoEvents();
            await Task.Delay(500);
            Shot(df, "02_detail_" + tsmc.Code);
            Check(df.RevenueRows > 12 && df.EpsRows >= 4, $"明細視窗：營收 {df.RevenueRows} 月、EPS {df.EpsRows} 季");
            df.Close();

            // 技術面勾選、訊號欄
            Check(data!.TechDate > 0 && allMetrics.Count(m => m.TechText.Length > 0) > 300, $"結果表技術訊號欄（{allMetrics.Count(m => m.TechText.Length > 0)} 檔有訊號）");
            crit = new ScreenCriteria { UseYoY = false, UseStreak = false, UseTech3 = true };
            LoadCriteriaToUi(); ApplyFilter();
            Check(shown.All(m => m.Tech?.Tech3 == true), $"勾選技術面三條件（{shown.Count} 檔）");
            crit = new ScreenCriteria { UseYoY = false, UseStreak = false }; LoadCriteriaToUi(); ApplyFilter();
            cboSort.SelectedIndex = CsvExporter.Columns.FindIndex(c => c.Key == "TechText");
            chkDesc.Checked = true;
            Check(shown.Count > 0 && shown[0].TechText.Length > 0 && (shown[0].Tech!.Tech3 || !allMetrics.Any(m => m.Tech?.Tech3 == true)),
                $"技術訊號欄排序：最強的在最前（第一名：{shown.FirstOrDefault()?.Code} {shown.FirstOrDefault()?.TechText}）");
            Shot(this, "08_tech_column");

            // 回測分頁
            cboPreset.SelectedIndex = 0; ApplyPreset();
            btnBacktestThis.PerformClick();
            Check(tabs.SelectedTab == tabBacktest, "「回測這組條件」切到回測分頁");
            await backtest.RunAsync(grid: false, startOverride: DateTime.Today.AddDays(-120));
            var br = backtest.LastResult;
            Check(br != null && br.Equity.Count > 50 && br.TradeCount > 0, $"回測結果：{br?.TradeCount} 筆、勝率 {br?.WinRate:0.0}%、總報酬 {br?.TotalReturnPct:0.0}%、0050 {br?.BenchmarkReturnPct:0.0}%");
            Application.DoEvents();
            Shot(this, "09_backtest");
            await backtest.RunAsync(grid: true, startOverride: DateTime.Today.AddDays(-120));
            Check(backtest.LastGrid?.Count == 9, $"參數比較 {backtest.LastGrid?.Count} 組");
            Application.DoEvents();
            Shot(this, "10_backtest_grid");
            tabs.SelectedTab = tabScreen;

            // 資料位置設定視窗
            var dfTarget = Path.Combine(Path.GetTempPath(), "tw_smoke_data_" + Guid.NewGuid().ToString("N"));
            using (var dff = new DataFolderForm(settings))
            {
                dff.Show(this); Application.DoEvents();
                Shot(dff, "11_data_folder");
                dff.SelectForTest(dfTarget, copy: true);
                bool okApply = await dff.ApplyAsync(restart: false);
                Check(okApply && dff.RestartRequested && settings.DataDir == dfTarget && File.Exists(Path.Combine(dfTarget, "daily", Directory.GetFiles(Path.Combine(ds.CacheDir, "daily")).Select(Path.GetFileName).First()!)),
                    $"指定資料位置並複製現有資料（{DataFolder.Size(dfTarget) / 1024 / 1024} MB）");
                dff.Close();
            }
            settings.DataDir = ""; settings.Save();

            // 匯出
            var csv = Path.Combine(dir, "smoke.csv");
            CsvExporter.Export(csv, shown);
            Check(File.ReadAllLines(csv).Length == shown.Count + 1, "匯出 CSV");

            cboPreset.SelectedIndex = 3; ApplyPreset();
            Shot(this, "03_main_preset4");
        }
        catch (Exception ex) { Check(false, "例外：" + ex); }
        smokeLog.AppendLine($"FAILS={fails}");
        File.WriteAllText(Path.Combine(dir, "smoketest.log"), smokeLog.ToString(), Encoding.UTF8);
        ExitCode = fails == 0 ? 0 : 1;
        Close();
    }
}
