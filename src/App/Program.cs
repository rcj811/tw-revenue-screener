using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using TwScreener.Core;

namespace TwScreener.App;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        ApplyDataDir(AppSettings.Load().DataDir);
        bool smoke = args.Contains("--smoketest");
        var form = new MainForm(smoke);
        Application.Run(form);
        return form.ExitCode;
    }

    /// <summary>套用使用者指定的資料位置；資料夾不能用（例如隨身碟沒插）時改用預設位置並提醒</summary>
    public static void ApplyDataDir(string? dir)
    {
        DataService.CustomCacheDir = null;
        if (!string.IsNullOrWhiteSpace(dir))
        {
            if (DataFolder.IsWritable(dir, out var err)) DataService.CustomCacheDir = dir;
            else MessageBox.Show($"找不到或無法寫入指定的資料位置：\n{dir}\n\n（{err}）\n\n這次先使用預設位置：\n{DataService.StandardCacheDir}",
                "資料位置", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        NewsService.CacheDir = Path.Combine(DataService.DefaultCacheDir, "news");
    }
}
