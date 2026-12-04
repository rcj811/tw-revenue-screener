using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TwScreener.Core;

/// <summary>一檔股票的日線（已依除權息、分割還原；最新價格不變）</summary>
public class DailySeries
{
    public string Code = "";
    public int[] Dates = Array.Empty<int>();       // yyyyMMdd
    public double[] Open = Array.Empty<double>(), High = Array.Empty<double>(), Low = Array.Empty<double>(), Close = Array.Empty<double>(), Volume = Array.Empty<double>();
    public double[] RawClose = Array.Empty<double>(); // 未還原收盤（本益比、股價條件用）
    public int Count => Dates.Length;

    /// <summary>某日期在序列中的位置；該日沒有交易回傳 -1</summary>
    public int IndexOf(int date) => Array.BinarySearch(Dates, date) is int i && i >= 0 ? i : -1;

    /// <summary>某日期（含）之前最近一個交易日的位置</summary>
    public int IndexAtOrBefore(int date)
    {
        int i = Array.BinarySearch(Dates, date);
        return i >= 0 ? i : ~i - 1;
    }
}

/// <summary>
/// 全市場日線：證交所 MI_INDEX（上市）＋櫃買中心每日收盤行情（上櫃），
/// 每個交易日存成一個壓縮檔；除權息資料用來還原股價。
/// </summary>
public class DailyStore
{
    public string Dir { get; }
    public Action<string>? Log { get; set; }
    static readonly HttpClient Http = CreateClient();
    const string UA = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36";

    static HttpClient CreateClient()
    {
        var c = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(60) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(UA);
        return c;
    }

    public DailyStore(string? cacheDir = null)
    {
        Dir = Path.Combine(cacheDir ?? DataService.DefaultCacheDir, "daily");
        Directory.CreateDirectory(Dir);
    }

    // ---------------- 交易日檔案 ----------------

    public string DayFile(DateTime d, string mkt) => Path.Combine(Dir, $"{mkt}_{d:yyyyMMdd}.gz");

    /// <summary>股票（4 碼）與 ETF（00 開頭）；排除權證、債券 ETF 以外的雜項</summary>
    static readonly Regex CodeRe = new(@"^(\d{4}|00\d{2,4}[A-Z]?)$", RegexOptions.Compiled);

    public record Bar(string Code, double O, double H, double L, double C, double V);

    static double P(string s)
    {
        s = s.Replace(",", "").Trim();
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : double.NaN;
    }

    /// <summary>解析證交所 MI_INDEX；null = 該日休市</summary>
    public static List<Bar>? ParseTwse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("stat", out var st) || st.GetString() != "OK") return null;
        var list = new List<Bar>();
        if (!root.TryGetProperty("tables", out var tables)) return list;
        foreach (var t in tables.EnumerateArray())
        {
            if (!t.TryGetProperty("fields", out var f) || !t.TryGetProperty("data", out var data)) continue;
            var fields = f.EnumerateArray().Select(x => x.GetString() ?? "").ToList();
            int ic = fields.IndexOf("證券代號"), io = fields.IndexOf("開盤價"), ih = fields.IndexOf("最高價"),
                il = fields.IndexOf("最低價"), icl = fields.IndexOf("收盤價"), iv = fields.IndexOf("成交股數");
            if (ic < 0 || icl < 0) continue;
            foreach (var r in data.EnumerateArray())
            {
                var a = r.EnumerateArray().Select(x => x.GetString() ?? "").ToArray();
                var code = a[ic].Trim();
                if (!CodeRe.IsMatch(code)) continue;
                double c = P(a[icl]);
                if (double.IsNaN(c) || c <= 0) continue; // 當日無成交
                list.Add(new Bar(code, Or(P(a[io]), c), Or(P(a[ih]), c), Or(P(a[il]), c), c, Or(P(a[iv]), 0)));
            }
        }
        return list;
    }

    /// <summary>解析櫃買中心每日收盤行情；查詢日不是交易日時櫃買會回最近一日，需比對日期（null = 休市）</summary>
    public static List<Bar>? ParseTpex(string json, DateTime day)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("date", out var dt) || dt.GetString() != day.ToString("yyyyMMdd")) return null;
        var list = new List<Bar>();
        foreach (var t in root.GetProperty("tables").EnumerateArray())
        {
            if (!t.TryGetProperty("fields", out var f) || !t.TryGetProperty("data", out var data)) continue;
            var fields = f.EnumerateArray().Select(x => x.GetString() ?? "").ToList();
            int ic = fields.IndexOf("代號"), icl = fields.IndexOf("收盤"), io = fields.IndexOf("開盤"), ih = fields.IndexOf("最高"),
                il = fields.IndexOf("最低"), iv = fields.IndexOf("成交股數");
            if (ic < 0 || icl < 0) continue;
            foreach (var r in data.EnumerateArray())
            {
                var a = r.EnumerateArray().Select(x => x.GetString() ?? "").ToArray();
                var code = a[ic].Trim();
                if (!CodeRe.IsMatch(code)) continue;
                double c = P(a[icl]);
                if (double.IsNaN(c) || c <= 0) continue;
                list.Add(new Bar(code, Or(P(a[io]), c), Or(P(a[ih]), c), Or(P(a[il]), c), c, Or(P(a[iv]), 0)));
            }
        }
        return list;
    }

    static double Or(double v, double d) => double.IsNaN(v) || v <= 0 ? d : v;

    static string TwseUrl(DateTime d) => $"https://www.twse.com.tw/rwd/zh/afterTrading/MI_INDEX?date={d:yyyyMMdd}&type=ALLBUT0999&response=json";
    static string TpexUrl(DateTime d) => $"https://www.tpex.org.tw/web/stock/aftertrading/daily_close_quotes/stk_quote_result.php?l=zh-tw&d={d.Year - 1911}/{d:MM/dd}&se=EW&o=json";

    public static void WriteDay(string file, List<Bar>? bars)
    {
        var sb = new StringBuilder();
        if (bars == null) sb.Append("#holiday\n");
        else foreach (var b in bars) sb.Append(b.Code).Append(',').Append(b.O.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(b.H.ToString(CultureInfo.InvariantCulture)).Append(',').Append(b.L.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(b.C.ToString(CultureInfo.InvariantCulture)).Append(',').Append(b.V.ToString(CultureInfo.InvariantCulture)).Append('\n');
        var tmp = file + ".tmp";
        using (var fs = File.Create(tmp))
        using (var gz = new GZipStream(fs, CompressionLevel.Optimal))
        {
            var bytes = Encoding.UTF8.GetBytes(sb.ToString());
            gz.Write(bytes, 0, bytes.Length);
        }
        File.Move(tmp, file, true);
    }

    static readonly Dictionary<string, bool> HasDataCache = new();

    /// <summary>檔案是否有行情（不是休市記號）；過去的檔案不會變，結果記在記憶體</summary>
    static bool HasData(string file)
    {
        lock (HasDataCache) if (HasDataCache.TryGetValue(file, out var v)) return v;
        bool r;
        try
        {
            using var fs = File.OpenRead(file);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            var buf = new byte[8];
            int n = gz.Read(buf, 0, 8);
            r = n > 0 && !(n >= 8 && Encoding.ASCII.GetString(buf, 0, 8) == "#holiday");
        }
        catch { r = false; }
        lock (HasDataCache) HasDataCache[file] = r;
        return r;
    }

    static List<Bar>? ReadDay(string file)
    {
        using var fs = File.OpenRead(file);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        using var sr = new StreamReader(gz, Encoding.UTF8);
        var text = sr.ReadToEnd();
        if (text.StartsWith("#holiday")) return null;
        var list = new List<Bar>();
        foreach (var line in text.Split('\n'))
        {
            if (line.Length == 0) continue;
            var a = line.Split(',');
            if (a.Length < 6) continue;
            list.Add(new Bar(a[0], double.Parse(a[1], CultureInfo.InvariantCulture), double.Parse(a[2], CultureInfo.InvariantCulture),
                double.Parse(a[3], CultureInfo.InvariantCulture), double.Parse(a[4], CultureInfo.InvariantCulture), double.Parse(a[5], CultureInfo.InvariantCulture)));
        }
        return list;
    }

    /// <summary>當天收盤資料約 14:30～15:00 後才有；今天之前的日期才寫入「休市」記號</summary>
    static bool CanMarkHoliday(DateTime d) => d.Date < DateTime.Today || DateTime.Now.Hour >= 18;

    /// <summary>下載期間內缺少的交易日（週一～週五）。上市、上櫃兩個來源同時進行，各自放慢速度避免被封鎖。</summary>
    public async Task EnsureRangeAsync(DateTime from, DateTime to, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        var days = new List<DateTime>();
        for (var d = from.Date; d <= to.Date; d = d.AddDays(1))
            if (d.DayOfWeek != DayOfWeek.Saturday && d.DayOfWeek != DayOfWeek.Sunday && d <= DateTime.Today) days.Add(d);
        var needT = days.Where(d => !File.Exists(DayFile(d, "T"))).ToList();
        var needO = days.Where(d => !File.Exists(DayFile(d, "O"))).ToList();
        int total = needT.Count + needO.Count, done = 0;
        if (total == 0) return;
        Log?.Invoke($"下載日線：上市 {needT.Count} 天、上櫃 {needO.Count} 天（每天約 1～2 秒）");
        object lk = new();
        void Report(string msg) { lock (lk) { done++; progress?.Report(new ProgressInfo(done, total, msg)); } }

        async Task Run(List<DateTime> list, string mkt)
        {
            foreach (var d in list.OrderByDescending(x => x)) // 由新到舊，先有最近的資料
            {
                ct.ThrowIfCancellationRequested();
                var url = mkt == "T" ? TwseUrl(d) : TpexUrl(d);
                List<Bar>? bars = null; bool ok = false;
                for (int attempt = 0; attempt < 4 && !ok; attempt++)
                {
                    try
                    {
                        var json = await Http.GetStringAsync(url, ct);
                        bars = mkt == "T" ? ParseTwse(json) : ParseTpex(json, d);
                        ok = true;
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        Log?.Invoke($"日線下載失敗({attempt + 1}/4) {(mkt == "T" ? "上市" : "上櫃")} {d:yyyy/MM/dd}：{ex.Message}");
                        await Task.Delay(5000 * (attempt + 1), ct); // 可能被暫時限制，等久一點
                    }
                }
                if (ok && (bars != null || CanMarkHoliday(d))) WriteDay(DayFile(d, mkt), bars);
                Report($"日線 {(mkt == "T" ? "上市" : "上櫃")} {d:yyyy/MM/dd}{(ok ? bars == null ? "（休市）" : $"（{bars.Count} 檔）" : "（失敗）")}");
                await Task.Delay(1800, ct); // 證交所限制約每 5 秒 3 次
            }
        }
        await Task.WhenAll(Run(needT, "T"), Run(needO, "O"));
    }

    /// <summary>期間內已下載的交易日（兩個市場至少一邊有資料）</summary>
    public List<int> TradingDays(DateTime from, DateTime to)
    {
        var list = new List<int>();
        for (var d = from.Date; d <= to.Date; d = d.AddDays(1))
        {
            if (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            foreach (var m in new[] { "T", "O" })
            {
                var f = DayFile(d, m);
                if (File.Exists(f) && HasData(f)) { list.Add(int.Parse(d.ToString("yyyyMMdd"))); break; }
            }
        }
        return list;
    }

    // ---------------- 除權息 ----------------

    public record ExRight(int Date, string Code, double Factor);

    string ExFile(int year) => Path.Combine(Dir, $"exright_{year}.json");

    /// <summary>某年度的除權息事件（還原因子 = 除權息參考價 ÷ 除權息前收盤）</summary>
    public async Task<List<ExRight>> GetExRightsAsync(int year, CancellationToken ct)
    {
        var file = ExFile(year);
        bool past = year < DateTime.Today.Year;
        if (File.Exists(file) && (past || DateTime.Now - File.GetLastWriteTime(file) < TimeSpan.FromHours(12)))
            return JsonSerializer.Deserialize<List<ExRight>>(File.ReadAllText(file)) ?? new();
        var list = new List<ExRight>();
        var end = past ? new DateTime(year, 12, 31) : DateTime.Today;
        try
        {
            var tw = await Http.GetStringAsync($"https://www.twse.com.tw/rwd/zh/exRight/TWT49U?startDate={year}0101&endDate={end:yyyyMMdd}&response=json", ct);
            list.AddRange(ParseTwseExRights(tw));
            await Task.Delay(1500, ct);
            var tp = await Http.GetStringAsync($"https://www.tpex.org.tw/web/stock/exright/dailyquo/exDailyQ_result.php?l=zh-tw&d={year - 1911}/01/01&ed={end.Year - 1911}/{end:MM/dd}&o=json", ct);
            list.AddRange(ParseTpexExRights(tp));
            File.WriteAllText(file, JsonSerializer.Serialize(list));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Log?.Invoke($"{year} 年除權息資料下載失敗：{ex.Message}");
            if (File.Exists(file)) return JsonSerializer.Deserialize<List<ExRight>>(File.ReadAllText(file)) ?? new();
        }
        return list;
    }

    /// <summary>只讀已下載的除權息資料（不連網）</summary>
    public List<ExRight> ReadCachedExRights(int fromYear, int toYear)
    {
        var list = new List<ExRight>();
        for (int y = fromYear; y <= toYear; y++)
        {
            try { if (File.Exists(ExFile(y))) list.AddRange(JsonSerializer.Deserialize<List<ExRight>>(File.ReadAllText(ExFile(y))) ?? new()); } catch { }
        }
        return list;
    }

    static int RocDate(string s)
    {
        // 「115年09月02日」或「115/09/02」
        var m = Regex.Match(s, @"(\d{2,3})\D+(\d{1,2})\D+(\d{1,2})");
        return m.Success ? (int.Parse(m.Groups[1].Value) + 1911) * 10000 + int.Parse(m.Groups[2].Value) * 100 + int.Parse(m.Groups[3].Value) : 0;
    }

    public static List<ExRight> ParseTwseExRights(string json)
    {
        var list = new List<ExRight>();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("fields", out var f) || !root.TryGetProperty("data", out var data)) return list;
        var fields = f.EnumerateArray().Select(x => x.GetString() ?? "").ToList();
        int id = fields.IndexOf("資料日期"), ic = fields.IndexOf("股票代號"), ip = fields.IndexOf("除權息前收盤價"), ir = fields.IndexOf("除權息參考價");
        if (id < 0 || ic < 0 || ip < 0 || ir < 0) return list;
        foreach (var r in data.EnumerateArray())
        {
            var a = r.EnumerateArray().Select(x => x.GetString() ?? "").ToArray();
            double prev = P(a[ip]), refp = P(a[ir]);
            if (prev > 0 && refp > 0) list.Add(new ExRight(RocDate(a[id]), a[ic].Trim(), refp / prev));
        }
        return list;
    }

    public static List<ExRight> ParseTpexExRights(string json)
    {
        var list = new List<ExRight>();
        using var doc = JsonDocument.Parse(json);
        foreach (var t in doc.RootElement.GetProperty("tables").EnumerateArray())
        {
            if (!t.TryGetProperty("fields", out var f) || !t.TryGetProperty("data", out var data)) continue;
            var fields = f.EnumerateArray().Select(x => x.GetString() ?? "").ToList();
            int id = fields.IndexOf("除權息日期"), ic = fields.IndexOf("代號"), ip = fields.IndexOf("除權息前收盤價"), ir = fields.IndexOf("除權息參考價");
            if (id < 0 || ic < 0 || ip < 0 || ir < 0) continue;
            foreach (var r in data.EnumerateArray())
            {
                var a = r.EnumerateArray().Select(x => x.GetString() ?? "").ToArray();
                double prev = P(a[ip]), refp = P(a[ir]);
                if (prev > 0 && refp > 0) list.Add(new ExRight(RocDate(a[id]), a[ic].Trim(), refp / prev));
            }
        }
        return list;
    }

    // ---------------- 載入成序列 ----------------

    /// <summary>載入期間內所有股票日線並還原除權息（需先 EnsureRangeAsync）</summary>
    public async Task<Dictionary<string, DailySeries>> LoadAsync(DateTime from, DateTime to, CancellationToken ct)
    {
        var ex = new List<ExRight>();
        for (int y = from.Year; y <= to.Year; y++) ex.AddRange(await GetExRightsAsync(y, ct));
        return await Task.Run(() => Build(from, to, ex), ct);
    }

    public Dictionary<string, DailySeries> Build(DateTime from, DateTime to, List<ExRight> exRights)
    {
        var rows = new Dictionary<string, List<(int D, Bar B)>>();
        foreach (var date in TradingDays(from, to))
        {
            var d = DateTime.ParseExact(date.ToString(), "yyyyMMdd", CultureInfo.InvariantCulture);
            foreach (var m in new[] { "T", "O" })
            {
                var f = DayFile(d, m);
                if (!File.Exists(f)) continue;
                var bars = ReadDay(f);
                if (bars == null) continue;
                foreach (var b in bars)
                {
                    if (!rows.TryGetValue(b.Code, out var l)) rows[b.Code] = l = new();
                    l.Add((date, b));
                }
            }
        }
        var exByCode = exRights.Where(e => e.Factor > 0.02 && e.Factor < 50 && Math.Abs(e.Factor - 1) > 1e-6)
            .GroupBy(e => e.Code).ToDictionary(g => g.Key, g => g.GroupBy(e => e.Date).Select(x => x.First()).OrderBy(e => e.Date).ToList());
        var result = new Dictionary<string, DailySeries>();
        foreach (var (code, l) in rows)
        {
            l.Sort((a, b) => a.D.CompareTo(b.D));
            int n = l.Count;
            var s = new DailySeries
            {
                Code = code, Dates = new int[n], Open = new double[n], High = new double[n], Low = new double[n],
                Close = new double[n], Volume = new double[n], RawClose = new double[n]
            };
            // 往回還原：除權息日之前的價格乘上因子（成交量除以因子），最新價格不變
            exByCode.TryGetValue(code, out var evs);
            int lastDate = l[n - 1].D;
            var ev = evs?.Where(e => e.Date <= lastDate).ToList() ?? new List<ExRight>();
            int ei = ev.Count - 1;
            double factor = 1;
            for (int i = n - 1; i >= 0; i--)
            {
                var (d, b) = l[i];
                // 除權息日（含停牌期間的事件）在 d 之後 → d 是除權息前的價格，要乘上因子
                while (ei >= 0 && ev[ei].Date > d) { factor *= ev[ei].Factor; ei--; }
                s.Dates[i] = d; s.RawClose[i] = b.C;
                s.Open[i] = b.O * factor; s.High[i] = b.H * factor; s.Low[i] = b.L * factor; s.Close[i] = b.C * factor;
                s.Volume[i] = b.V / factor;
            }
            result[code] = s;
        }
        return result;
    }
}
