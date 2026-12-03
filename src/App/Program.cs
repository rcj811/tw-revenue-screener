using System;
using System.Linq;
using System.Windows.Forms;

namespace TwScreener.App;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        TwScreener.Core.NewsService.CacheDir = System.IO.Path.Combine(TwScreener.Core.DataService.DefaultCacheDir, "news");
        bool smoke = args.Contains("--smoketest");
        var form = new MainForm(smoke);
        Application.Run(form);
        return form.ExitCode;
    }
}
