using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TwScreener.Core;

public record ProgressInfo(int Done, int Total, string Message);

/// <summary>負責下載公開資訊觀測站資料並快取到本機</summary>
public class DataService
{
    public string CacheDir { get; }
    public Action<string>? Log { get; set; }

    static readonly HttpClient Http = CreateClient();
    static readonly JsonSerializerOptions JsonOpt = new() { WriteIndented = false };
    const string MopsHost = "https://mopsov.twse.com.tw";

    static HttpClient CreateClient()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var h = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            MaxConnectionsPerServer = 2,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(30),
        };
        var c = new HttpClient(h) { Timeout = System.Threading.Timeout.InfiniteTimeSpan }; // 逾時改由每個請求自行控制
        c.DefaultRequestHeaders.UserAgent.ParseAdd(UA);
        return c;
    }

    public DataService(string? cacheDir = null)
    {
        CacheDir = cacheDir ?? DefaultCacheDir;
        Directory.CreateDirectory(CacheDir);
    }

    /// <summary>程式預設的資料位置（%LOCALAPPDATA%\TwRevenueScreener\cache）</summary>
    public static string StandardCacheDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TwRevenueScreener", "cache");
    /// <summary>使用者自訂的資料位置（空白 = 用預設）；程式啟動時由設定檔帶入</summary>
    public static string? CustomCacheDir { get; set; }
    public static string DefaultCacheDir => string.IsNullOrWhiteSpace(CustomCacheDir) ? StandardCacheDir : CustomCacheDir!;

    static readonly (string Folder, string Market)[] Markets = { ("sii", "上市"), ("otc", "上櫃") };

    // ---------------- 月營收 ----------------

    string RevFile(int y, int m) => Path.Combine(CacheDir, $"rev_{y}{m:00}.json");

    /// <summary>某月份全部上市櫃營收（含國內 _0 與國外/KY _1 公司）。回傳 null 表示尚未公布或下載失敗。</summary>
    public async Task<List<MonthlyRevenue>?> GetRevenueMonthAsync(int year, int month, bool forceRefresh, CancellationToken ct) =>
        (await FetchRevenueMonthAsync(year, month, forceRefresh, ct)).Data;

    /// <summary>Complete=false 表示有頁面下載失敗，資料不完整且不會寫入快取（下次會重抓）</summary>
    public async Task<(List<MonthlyRevenue>? Data, bool Complete)> FetchRevenueMonthAsync(int year, int month, bool forceRefresh, CancellationToken ct)
    {
        var file = RevFile(year, month);
        if (!forceRefresh && File.Exists(file) && !IsStale(file, year, month))
            return (Load<List<MonthlyRevenue>>(file), true);
        if (!forceRefresh && !File.Exists(file) && RecentlyMissing(file, TimeSpan.FromHours(3))) return (null, true);

        var all = new List<MonthlyRevenue>();
        bool complete = true;
        int roc = year - 1911;
        foreach (var (folder, market) in Markets)
        {
            foreach (var kind in new[] { 0, 1 })
            {
                var url = $"{MopsHost}/nas/t21/{folder}/t21sc03_{roc}_{month}_{kind}.html";
                try
                {
                    var html = await GetStringAsync(url, null, ct);
                    if (html != null) all.AddRange(MopsParser.ParseRevenue(html, year, month, market));
                }
                catch (DownloadFailedException) { complete = false; }
            }
        }
        // 主要來源失敗時，最新月份改用證交所/櫃買 OpenAPI
        if (all.Count == 0)
        {
            var api = await GetRevenueFromOpenApiAsync(year, month, ct);
            if (api.Count > 1500) { all = api; complete = true; }
        }
        var cached = File.Exists(file) ? Load<List<MonthlyRevenue>>(file) : null;
        if (all.Count == 0)
        {
            if (complete) MarkMissing(file);
            return (cached, complete || cached != null);
        }
        all = all.GroupBy(r => r.Code).Select(g => g.First()).ToList();
        if (!complete)
        {
            Log?.Invoke($"{year}/{month:00} 營收部分頁面下載失敗，暫不寫入快取");
            return cached != null && cached.Count >= all.Count ? (cached, true) : (all, false);
        }
        Save(file, all);
        return (all, true);
    }

    /// <summary>最近 2 個月的資料可能還有公司陸續申報，快取超過 6 小時就重抓</summary>
    static bool IsStale(string file, int year, int month)
    {
        var now = DateTime.Now;
        int ageMonths = (now.Year * 12 + now.Month) - (year * 12 + month);
        if (ageMonths > 2) return false;
        return DateTime.Now - File.GetLastWriteTime(file) > TimeSpan.FromHours(6);
    }

    async Task<List<MonthlyRevenue>> GetRevenueFromOpenApiAsync(int year, int month, CancellationToken ct)
    {
        var list = new List<MonthlyRevenue>();
        var srcs = new[] { ("https://openapi.twse.com.tw/v1/opendata/t187ap05_L", "上市"), ("https://www.tpex.org.tw/openapi/v1/mopsfin_t187ap05_O", "上櫃") };
        string want = $"{year - 1911}{month:00}";
        foreach (var (url, market) in srcs)
        {
            string? json;
            try { json = await GetStringAsync(url, null, ct, Encoding.UTF8); } catch (DownloadFailedException) { continue; }
            if (json == null) continue;
            try
            {
                using var doc = JsonDocument.Parse(json);
                foreach (var e in doc.RootElement.EnumerateArray())
                {
                    if (Str(e, "資料年月") != want) continue;
                    var rev = MopsParser.Num(Str(e, "營業收入-當月營收"));
                    if (rev == null) continue;
                    list.Add(new MonthlyRevenue
                    {
                        Code = Str(e, "公司代號").Trim(), Name = Str(e, "公司名稱").Trim(), Market = market,
                        Industry = Str(e, "產業別"), Year = year, Month = month, Revenue = rev.Value,
                        PrevMonthRevenue = MopsParser.Num(Str(e, "營業收入-上月營收")),
                        LastYearRevenue = MopsParser.Num(Str(e, "營業收入-去年當月營收")),
                        MoM = R2(MopsParser.Num(Str(e, "營業收入-上月比較增減(%)"))),
                        YoY = R2(MopsParser.Num(Str(e, "營業收入-去年同月增減(%)"))),
                        CumRevenue = MopsParser.Num(Str(e, "累計營業收入-當月累計營收")),
                        CumLastYear = MopsParser.Num(Str(e, "累計營業收入-去年累計營收")),
                        CumYoY = R2(MopsParser.Num(Str(e, "累計營業收入-前期比較增減(%)"))),
                        Note = Str(e, "備註"),
                    });
                }
            }
            catch (Exception ex) { Log?.Invoke($"OpenAPI 解析失敗：{ex.Message}"); }
        }
        return list;
    }

    static decimal? R2(decimal? d) => d == null ? null : Math.Round(d.Value, 2);

    static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ToString()) : "";

    /// <summary>找出最新已公布營收的月份（從本月往回找）</summary>
    public async Task<(int Year, int Month)?> FindLatestRevenueMonthAsync(CancellationToken ct)
    {
        var d = DateTime.Today.AddMonths(-1);
        for (int i = 0; i < 4; i++, d = d.AddMonths(-1))
        {
            var data = await GetRevenueMonthAsync(d.Year, d.Month, false, ct);
            if (data != null && data.Count > 1500) return (d.Year, d.Month);
        }
        return null;
    }

    // ---------------- EPS ----------------

    string EpsFile(int y, int q) => Path.Combine(CacheDir, $"eps2_{y}Q{q}.json"); // v2：加入歸屬母公司淨利

    public async Task<List<QuarterEps>?> GetEpsQuarterAsync(int year, int quarter, bool forceRefresh, CancellationToken ct) =>
        (await FetchEpsQuarterAsync(year, quarter, forceRefresh, ct)).Data;

    public async Task<(List<QuarterEps>? Data, bool Complete)> FetchEpsQuarterAsync(int year, int quarter, bool forceRefresh, CancellationToken ct)
    {
        var file = EpsFile(year, quarter);
        if (!forceRefresh && File.Exists(file) && !IsEpsStale(file, year, quarter))
            return (Load<List<QuarterEps>>(file), true);
        if (!forceRefresh && !File.Exists(file) && RecentlyMissing(file, TimeSpan.FromHours(12))) return (null, true);

        var all = new List<QuarterEps>();
        bool complete = true;
        foreach (var (folder, market) in Markets)
        {
            var form = $"encodeURIComponent=1&step=1&firstin=1&off=1&isQuery=Y&TYPEK={folder}&year={year - 1911}&season={quarter:00}";
            try
            {
                string? html = null;
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    html = await GetStringAsync($"{MopsHost}/mops/web/ajax_t163sb04", form, ct, Encoding.UTF8);
                    if (html != null && (html.Contains("頻繁") || html.Contains("Overrun") || html.Contains("過量")))
                    {
                        Log?.Invoke("公開資訊觀測站要求放慢查詢速度，等待後重試…");
                        await Task.Delay(8000 * (attempt + 1), ct);
                        html = null;
                        continue;
                    }
                    break;
                }
                if (html == null) complete = false;
                else all.AddRange(MopsParser.ParseEps(html, year, quarter, market));
            }
            catch (DownloadFailedException) { complete = false; }
            await Task.Delay(2500, ct); // 避免被公開資訊觀測站封鎖
        }
        var cached = File.Exists(file) ? Load<List<QuarterEps>>(file) : null;
        if (all.Count == 0)
        {
            if (complete) MarkMissing(file);
            return (cached, complete || cached != null);
        }
        if (!complete)
        {
            Log?.Invoke($"{year}Q{quarter} EPS 部分市場下載失敗，暫不寫入快取");
            return cached != null && cached.Count >= all.Count ? (cached, true) : (all, false);
        }
        Save(file, all);
        return (all, true);
    }

    /// <summary>最近兩季的財報可能還有公司陸續公布，快取超過 12 小時就重抓</summary>
    static bool IsEpsStale(string file, int year, int quarter)
    {
        var qEnd = new DateTime(year, quarter * 3, 1).AddMonths(1);
        if ((DateTime.Today - qEnd).TotalDays > 160) return false;
        return DateTime.Now - File.GetLastWriteTime(file) > TimeSpan.FromHours(12);
    }

    /// <summary>要下載的 EPS 期別：最近各季（至少 11 季）＋再往前幾年的第 4 季（年度 EPS 用，共約 7 個年度）</summary>
    public static List<(int Y, int Q)> EpsPeriods(int epsQuarters)
    {
        var list = CandidateQuarters(Math.Max(epsQuarters, 9) + 2);
        int oldest = list.Min(p => p.Y);
        int thisYear = DateTime.Today.Year;
        for (int y = oldest; y >= thisYear - 7; y--)
            if (!list.Contains((y, 4))) list.Add((y, 4));
        return list;
    }

    /// <summary>可能已公布的季別（由新到舊）</summary>
    public static List<(int Y, int Q)> CandidateQuarters(int count)
    {
        var list = new List<(int, int)>();
        var t = DateTime.Today;
        int y = t.Year, q = (t.Month - 1) / 3 + 1; // 本季（尚未公布），從本季開始往回列
        for (int i = 0; i < count; i++)
        {
            list.Add((y, q));
            q--; if (q == 0) { q = 4; y--; }
        }
        return list;
    }

    // ---------------- 股價 / 本益比 ----------------

    public async Task<Dictionary<string, PriceInfo>> GetPricesAsync(bool forceRefresh, CancellationToken ct)
    {
        var file = Path.Combine(CacheDir, "price_latest.json");
        if (!forceRefresh && File.Exists(file) && DateTime.Now - File.GetLastWriteTime(file) < TimeSpan.FromHours(4))
            return Load<Dictionary<string, PriceInfo>>(file) ?? new();
        var dict = new Dictionary<string, PriceInfo>();
        try
        {
            await PriceSource.FillAsync(dict, async u =>
            {
                try { return await GetStringAsync(u, null, ct, Encoding.UTF8); }
                catch (DownloadFailedException) { return null; }
            });
        }
        catch (Exception ex) { Log?.Invoke("股價下載失敗：" + ex.Message); }
        if (dict.Count > 0) Save(file, dict);
        else if (File.Exists(file)) return Load<Dictionary<string, PriceInfo>>(file) ?? new();
        return dict;
    }

    // ---------------- 整批更新 ----------------

    /// <summary>下載（或從快取讀取）指定月數的營收與 EPS</summary>
    public async Task<LoadedData> LoadAllAsync(int months, int epsQuarters, bool forceRefresh, bool withPrice,
        IProgress<ProgressInfo>? progress, CancellationToken ct, Action<LoadedData>? onRevenueReady = null, bool withDaily = false)
    {
        var data = new LoadedData();
        var latest = await FindLatestRevenueMonthAsync(ct);
        if (latest == null) throw new Exception("找不到已公布的月營收資料，請確認網路連線。");
        var (ly, lm) = latest.Value;
        data.LatestRevenueMonth = ly * 100 + lm;

        var monthsList = new List<(int Y, int M)>();
        var d = new DateTime(ly, lm, 1);
        for (int i = 0; i < months; i++, d = d.AddMonths(-1)) monthsList.Add((d.Year, d.Month));
        // 計算「近四季 EPS 年增」需 8 個單季，單季需前一季累計值，故至少往回抓 11 季
        var quarters = EpsPeriods(epsQuarters);
        int total = monthsList.Count + quarters.Count + (withPrice ? 1 : 0), done = 0;

        // 營收：同時 2 個連線；下載不完整的月份最後再重試一次
        var revByMonth = new Dictionary<(int, int), List<MonthlyRevenue>>();
        var failedMonths = new List<(int Y, int M)>();
        using var sem = new SemaphoreSlim(2);
        var tasks = monthsList.Select(async ym =>
        {
            await sem.WaitAsync(ct);
            try
            {
                var (list, complete) = await FetchRevenueMonthAsync(ym.Y, ym.M, forceRefresh, ct);
                lock (data)
                {
                    if (list != null) revByMonth[ym] = list;
                    if (!complete || list == null) failedMonths.Add(ym);
                    done++;
                    progress?.Report(new ProgressInfo(done, total, $"營收 {ym.Y}/{ym.M:00}（{list?.Count ?? 0} 家）{(complete ? "" : " ⚠不完整")}"));
                }
            }
            finally { sem.Release(); }
        }).ToList();
        await Task.WhenAll(tasks);

        // 營收已就緒：先用營收 + 本機已有的 EPS/股價讓畫面可以開始篩選
        if (onRevenueReady != null)
        {
            var interim = new LoadedData { LatestRevenueMonth = data.LatestRevenueMonth, Prices = ReadCachedPrices() };
            foreach (var l in revByMonth.Values) interim.Revenues.AddRange(l);
            interim.Eps.AddRange(ReadCachedEps(quarters));
            onRevenueReady(interim);
        }

        var epsByQ = new Dictionary<(int, int), List<QuarterEps>>();
        var failedQ = new List<(int Y, int Q)>();
        foreach (var (y, q) in quarters)
        {
            ct.ThrowIfCancellationRequested();
            var (list, complete) = await FetchEpsQuarterAsync(y, q, forceRefresh, ct);
            if (list != null) epsByQ[(y, q)] = list;
            if (!complete) failedQ.Add((y, q));
            done++;
            progress?.Report(new ProgressInfo(done, total, $"EPS {y}Q{q}（{list?.Count ?? 0} 家）{(complete ? "" : " ⚠不完整")}"));
        }

        if (failedMonths.Count + failedQ.Count > 0)
        {
            Log?.Invoke($"重試下載不完整的資料：{failedMonths.Count} 個月、{failedQ.Count} 季");
            await Task.Delay(5000, ct);
            foreach (var ym in failedMonths)
            {
                var (list, complete) = await FetchRevenueMonthAsync(ym.Y, ym.M, true, ct);
                if (list != null && (!revByMonth.TryGetValue(ym, out var old) || list.Count >= old.Count)) revByMonth[ym] = list;
                if (!complete) data.Warnings.Add($"{ym.Y}/{ym.M:00} 營收下載不完整（{list?.Count ?? 0} 家），下次更新會再補抓");
            }
            foreach (var yq in failedQ)
            {
                var (list, complete) = await FetchEpsQuarterAsync(yq.Y, yq.Q, true, ct);
                if (list != null && (!epsByQ.TryGetValue(yq, out var old) || list.Count >= old.Count)) epsByQ[yq] = list;
                if (!complete) data.Warnings.Add($"{yq.Y}Q{yq.Q} EPS 下載不完整（{list?.Count ?? 0} 家），下次更新會再補抓");
            }
        }
        foreach (var l in revByMonth.Values) data.Revenues.AddRange(l);
        foreach (var l in epsByQ.Values) data.Eps.AddRange(l);

        if (withPrice)
        {
            data.Prices = await GetPricesAsync(forceRefresh, ct);
            done++;
            progress?.Report(new ProgressInfo(done, total, $"股價／本益比（{data.Prices.Count} 檔）"));
        }

        if (withDaily)
        {
            // 技術面：最近約 160 個交易日的日線（第一次約 5～10 分鐘，之後每天只補當天）
            var store = new DailyStore(CacheDir) { Log = Log };
            var from = DateTime.Today.AddDays(-DailyCalendarDays);
            await store.EnsureRangeAsync(from, DateTime.Today, progress, ct);
            data.Daily = await store.LoadAsync(from, DateTime.Today, ct);
            data.Tech = Indicators.LatestSignals(data.Daily);
            data.TechDate = data.Tech.Count == 0 ? 0 : data.Tech.Values.Max(t => t.Date);
        }
        return data;
    }

    /// <summary>
    /// 回測需要的全部資料：回測期間＋前置 26 個月營收、期間前 3 年起的各季 EPS、期間前約 160 個交易日起的日線（含除權息）。
    /// 已下載過的都讀快取，只補缺的部分。
    /// </summary>
    public Task<BacktestData> LoadForBacktestAsync(int years, IProgress<ProgressInfo>? progress, CancellationToken ct) =>
        LoadForBacktestAsync(DateTime.Today.AddYears(-years), progress, ct);

    public async Task<BacktestData> LoadForBacktestAsync(DateTime start, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        var bt = new BacktestData();
        start = start.Date;
        bt.Start = start; bt.End = DateTime.Today;

        // 月營收：回測開始前 26 個月起
        var months = new List<(int Y, int M)>();
        for (var d = new DateTime(start.Year, start.Month, 1).AddMonths(-26); d <= DateTime.Today; d = d.AddMonths(1)) months.Add((d.Year, d.Month));
        // EPS：回測開始前 3 年起的每一季
        var quarters = new List<(int Y, int Q)>();
        for (int y = start.Year - 3; y <= DateTime.Today.Year; y++)
            for (int q = 1; q <= 4; q++)
                if (new DateTime(y, q * 3, 1) <= DateTime.Today) quarters.Add((y, q));
        int total = months.Count + quarters.Count, done = 0;
        foreach (var (y, m) in months)
        {
            ct.ThrowIfCancellationRequested();
            var (list, _) = await FetchRevenueMonthAsync(y, m, false, ct);
            if (list != null) bt.Revenues.AddRange(list);
            progress?.Report(new ProgressInfo(++done, total, $"回測資料：營收 {y}/{m:00}"));
        }
        foreach (var (y, q) in quarters)
        {
            ct.ThrowIfCancellationRequested();
            var (list, _) = await FetchEpsQuarterAsync(y, q, false, ct);
            if (list != null) bt.Eps.AddRange(list);
            progress?.Report(new ProgressInfo(++done, total, $"回測資料：EPS {y}Q{q}"));
        }

        var store = new DailyStore(CacheDir) { Log = Log };
        var dailyFrom = start.AddDays(-DailyCalendarDays);
        await store.EnsureRangeAsync(dailyFrom, DateTime.Today, progress, ct);
        bt.Daily = await store.LoadAsync(dailyFrom, DateTime.Today, ct);
        bt.TradingDays = store.TradingDays(start, DateTime.Today);
        return bt;
    }

    /// <summary>選股頁技術面用的日線天數（日曆天，約 160 個交易日）</summary>
    public const int DailyCalendarDays = 240;

    // ---------------- 只讀本機快取（不連網）----------------

    List<QuarterEps> ReadCachedEps(IEnumerable<(int Y, int Q)> quarters)
    {
        var list = new List<QuarterEps>();
        foreach (var (y, q) in quarters)
        {
            var f = EpsFile(y, q);
            if (File.Exists(f)) list.AddRange(Load<List<QuarterEps>>(f) ?? new());
        }
        return list;
    }

    Dictionary<string, PriceInfo> ReadCachedPrices()
    {
        var f = Path.Combine(CacheDir, "price_latest.json");
        return File.Exists(f) ? Load<Dictionary<string, PriceInfo>>(f) ?? new() : new();
    }

    /// <summary>開啟程式時先讀本機快取立即顯示（不連網）；沒有快取回傳 null</summary>
    public LoadedData? LoadCachedOnly(int months, int epsQuarters)
    {
        var keys = Directory.GetFiles(CacheDir, "rev_*.json")
            .Select(f => Path.GetFileNameWithoutExtension(f).Substring(4))
            .Where(k => k.Length == 6 && int.TryParse(k, out _)).Select(int.Parse)
            .OrderByDescending(k => k).Take(months).ToList();
        if (keys.Count == 0) return null;
        var data = new LoadedData { LatestRevenueMonth = keys[0], Prices = ReadCachedPrices() };
        foreach (var k in keys) data.Revenues.AddRange(Load<List<MonthlyRevenue>>(RevFile(k / 100, k % 100)) ?? new());
        data.Eps.AddRange(ReadCachedEps(EpsPeriods(epsQuarters)));
        try
        {
            var store = new DailyStore(CacheDir);
            var from = DateTime.Today.AddDays(-DailyCalendarDays);
            if (store.TradingDays(from, DateTime.Today).Count > 0)
            {
                data.Daily = store.Build(from, DateTime.Today, store.ReadCachedExRights(from.Year, DateTime.Today.Year));
                data.Tech = Indicators.LatestSignals(data.Daily);
                data.TechDate = data.Tech.Count == 0 ? 0 : data.Tech.Values.Max(t => t.Date);
            }
        }
        catch { }
        return data;
    }

    // ---------------- 工具 ----------------

    const string UA = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36";
    static readonly HashSet<string> BcHosts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>此主機是否已改用 BouncyCastle TLS（Windows 內建 TLS 交握失敗時自動切換）</summary>
    public static bool UsingFallbackTls(string host) { lock (BcHosts) return BcHosts.Contains(host); }

    static bool IsTlsFailure(Exception ex)
    {
        for (var e = ex; e != null; e = e.InnerException)
            if (e is System.Security.Authentication.AuthenticationException || e.Message.Contains("SSL") || e.Message.Contains("TLS")) return true;
        return false;
    }

    async Task<string?> GetStringAsync(string url, string? postForm, CancellationToken ct, Encoding? forceEnc = null)
    {
        var host = new Uri(url).Host;
        // 公開資訊觀測站產生 EPS 彙總表（POST）很慢，常超過 1 分鐘，給較長的逾時
        var timeout = postForm != null ? TimeSpan.FromSeconds(200) : TimeSpan.FromSeconds(90);
        for (int attempt = 0; attempt < 4; attempt++)
        {
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(timeout);
            try
            {
                byte[] bytes; string? charset; int status;
                if (UsingFallbackTls(host))
                {
                    var r = await BcHttps.SendAsync(url, postForm, UA, timeout, reqCts.Token);
                    status = r.Status; bytes = r.Body;
                    r.Headers.TryGetValue("Content-Type", out var ctype);
                    charset = ctype != null && ctype.Contains("charset=", StringComparison.OrdinalIgnoreCase) ? ctype[(ctype.IndexOf("charset=", StringComparison.OrdinalIgnoreCase) + 8)..] : null;
                }
                else
                {
                    using var req = new HttpRequestMessage(postForm == null ? HttpMethod.Get : HttpMethod.Post, url);
                    if (postForm != null)
                        req.Content = new StringContent(postForm, Encoding.ASCII, "application/x-www-form-urlencoded");
                    using var resp = await Http.SendAsync(req, reqCts.Token);
                    status = (int)resp.StatusCode;
                    bytes = await resp.Content.ReadAsByteArrayAsync(reqCts.Token);
                    charset = resp.Content.Headers.ContentType?.CharSet;
                }
                if (status == 404) return null;
                if (status < 200 || status >= 300) throw new HttpRequestException($"HTTP {status}");
                var enc = forceEnc ?? DetectEncoding(bytes, charset);
                return enc.GetString(bytes);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                if (ex is OperationCanceledException) ex = new TimeoutException($"超過 {timeout.TotalSeconds:0} 秒沒有回應");
                if (!UsingFallbackTls(host) && IsTlsFailure(ex))
                {
                    lock (BcHosts) BcHosts.Add(host);
                    Log?.Invoke($"{host} 的 Windows TLS 交握失敗，改用相容模式連線");
                    attempt--; // 不算一次失敗，立刻用相容模式重試
                    continue;
                }
                var inner = ex.InnerException == null ? "" : " → " + ex.InnerException.Message;
                Log?.Invoke($"下載失敗({attempt + 1}/4) {url}：{ex.Message}{inner}");
                await Task.Delay(3000 * (attempt + 1), ct);
            }
        }
        throw new DownloadFailedException(url);
    }

    static Encoding DetectEncoding(byte[] bytes, string? headerCharset)
    {
        var head = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 1024)).ToLowerInvariant();
        if (head.Contains("charset=big5") || head.Contains("charset='big5") || (headerCharset?.ToLowerInvariant().Contains("big5") ?? false))
            return Encoding.GetEncoding(950);
        return Encoding.UTF8;
    }

    /// <summary>尚未公布的月份/季別記錄一下，短時間內不重複查詢</summary>
    static void MarkMissing(string file) { try { File.WriteAllText(file + ".miss", DateTime.Now.ToString("O")); } catch { } }
    static bool RecentlyMissing(string file, TimeSpan ttl) =>
        File.Exists(file + ".miss") && DateTime.Now - File.GetLastWriteTime(file + ".miss") < ttl;

    static T? Load<T>(string file)
    {
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(file, Encoding.UTF8), JsonOpt); }
        catch { return default; }
    }

    static void Save<T>(string file, T obj)
    {
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(obj, JsonOpt), Encoding.UTF8);
        File.Move(tmp, file, true);
    }
}

public class BacktestData
{
    public DateTime Start, End;
    public List<MonthlyRevenue> Revenues { get; } = new();
    public List<QuarterEps> Eps { get; } = new();
    public Dictionary<string, DailySeries> Daily { get; set; } = new();
    public List<int> TradingDays { get; set; } = new();

    public Dictionary<string, List<MonthlyRevenue>> RevenueByCode() =>
        Revenues.GroupBy(r => r.Code).ToDictionary(g => g.Key, g => g.GroupBy(r => r.Key).Select(x => x.First()).OrderBy(r => r.Key).ToList());

    public Dictionary<string, Dictionary<(int Y, int Q), EpsPoint>> EpsByCode() =>
        Eps.GroupBy(e => e.Code).ToDictionary(g => g.Key, g =>
        {
            var d = new Dictionary<(int, int), EpsPoint>();
            foreach (var e in g) d[(e.Year, e.Quarter)] = new EpsPoint(e.CumEps, e.CumNetIncome);
            return d;
        });
}

public class DownloadFailedException : Exception
{
    public DownloadFailedException(string url) : base("下載失敗：" + url) { }
}

public class LoadedData
{
    public int LatestRevenueMonth { get; set; }
    public List<MonthlyRevenue> Revenues { get; } = new();
    public List<QuarterEps> Eps { get; } = new();
    public Dictionary<string, PriceInfo> Prices { get; set; } = new();
    public Dictionary<string, DailySeries> Daily { get; set; } = new();
    public Dictionary<string, TechSignal> Tech { get; set; } = new();
    public int TechDate { get; set; }
    public List<string> Warnings { get; } = new();

    public Dictionary<string, List<MonthlyRevenue>> RevenueByCode() =>
        Revenues.GroupBy(r => r.Code).ToDictionary(g => g.Key, g => g.GroupBy(r => r.Key).Select(x => x.First()).OrderBy(r => r.Key).ToList());

    public Dictionary<string, Dictionary<(int Y, int Q), EpsPoint>> EpsByCode() =>
        Eps.GroupBy(e => e.Code).ToDictionary(g => g.Key, g =>
        {
            var d = new Dictionary<(int, int), EpsPoint>();
            foreach (var e in g) d[(e.Year, e.Quarter)] = new EpsPoint(e.CumEps, e.CumNetIncome);
            return d;
        });

    /// <summary>資料中有營收的月份（新到舊）</summary>
    public List<int> AvailableMonths() => Revenues.Select(r => r.Key).Distinct().OrderByDescending(k => k).ToList();
}
