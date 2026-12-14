using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace TwScreener.Core;

/// <summary>資料夾工具：檢查可寫入、計算大小、複製資料到新位置</summary>
public static class DataFolder
{
    /// <summary>資料夾是否存在（或可建立）且可以寫入；失敗時 error 說明原因</summary>
    public static bool IsWritable(string path, out string error)
    {
        error = "";
        try
        {
            Directory.CreateDirectory(path);
            var test = Path.Combine(path, $".write_test_{Guid.NewGuid():N}");
            File.WriteAllText(test, "ok");
            File.Delete(test);
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    public static long Size(string path)
    {
        try { return Directory.Exists(path) ? new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0; }
        catch { return 0; }
    }

    public static string Normalize(string p) => Path.GetFullPath(p).TrimEnd('\\', '/');

    /// <summary>兩個資料夾是否相同或一個在另一個裡面（不能這樣複製）</summary>
    public static bool Overlaps(string a, string b)
    {
        var x = Normalize(a) + Path.DirectorySeparatorChar;
        var y = Normalize(b) + Path.DirectorySeparatorChar;
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return x.StartsWith(y, cmp) || y.StartsWith(x, cmp);
    }

    /// <summary>把 src 裡所有檔案複製到 dst（保留子資料夾；已存在且較新的不覆蓋）。回傳複製的檔案數。</summary>
    public static int CopyAll(string src, string dst, IProgress<ProgressInfo>? progress = null, CancellationToken ct = default)
    {
        if (!Directory.Exists(src)) return 0;
        if (Overlaps(src, dst)) throw new InvalidOperationException("新位置不能跟目前的資料夾相同或在它裡面。");
        var files = Directory.GetFiles(src, "*", SearchOption.AllDirectories);
        int done = 0, copied = 0;
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            var rel = Path.GetRelativePath(src, f);
            var target = Path.Combine(dst, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (!File.Exists(target) || File.GetLastWriteTimeUtc(target) < File.GetLastWriteTimeUtc(f))
            {
                File.Copy(f, target, true);
                File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(f)); // 保留時間，快取是否過期才判斷得對
                copied++;
            }
            progress?.Report(new ProgressInfo(++done, files.Length, rel));
        }
        return copied;
    }
}
