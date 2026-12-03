using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using TwScreener.Core;

namespace TwScreener.App;

/// <summary>個股新聞清單：點標題用預設瀏覽器開啟</summary>
public class NewsPanel : Panel
{
    readonly Label title = new() { Dock = DockStyle.Top, Height = (int)(32 * UiFont.Scale), TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(6, 0, 0, 0), BackColor = Color.FromArgb(235, 241, 250) };
    readonly FlowLayoutPanel list = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = Color.White, Padding = new Padding(4) };
    string code = "", name = "";
    CancellationTokenSource? cts;

    public int NewsCount { get; private set; }
    public bool Loaded { get; private set; }
    public string TitleText => title.Text;
    public bool Stale { get; private set; }

    public NewsPanel()
    {
        Dock = DockStyle.Fill;
        BorderStyle = BorderStyle.FixedSingle;
        var btn = new Button { Text = "重新整理", Dock = DockStyle.Right, Width = 80, FlatStyle = FlatStyle.Flat };
        btn.Click += async (_, _) => await LoadAsync(code, name, force: true);
        title.Controls.Add(btn);
        list.Resize += (_, _) => { foreach (Control c in list.Controls) c.MaximumSize = new Size(ItemWidth, 0); };
        Controls.Add(list);
        Controls.Add(title);
    }

    int ItemWidth => Math.Max(150, list.ClientSize.Width - 28);

    public async Task LoadAsync(string stockCode, string stockName, bool force = false)
    {
        code = stockCode; name = stockName;
        title.Font = new Font(Font, FontStyle.Bold);
        cts?.Cancel();
        cts = new CancellationTokenSource();
        var token = cts.Token;
        Loaded = false;
        title.Text = $"{code} {name} 新聞　載入中…";
        try
        {
            var r = await NewsService.GetAsync(code, name, token, force);
            if (token.IsCancellationRequested || IsDisposed) return;
            Show(r.Items);
            var age = DateTime.Now - r.FetchedAt;
            string when = age.TotalMinutes < 1 ? "剛更新" : $"{(int)age.TotalMinutes} 分鐘前更新";
            title.Text = $"{code} {name} 新聞（{r.Items.Count} 則，{when}{(r.Stale ? "，暫時無法更新" : "")}）";
            Stale = r.Stale;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested || IsDisposed) return;
            title.Text = $"{code} {name} 新聞";
            list.Controls.Clear();
            list.Controls.Add(new Label { Text = "新聞載入失敗：" + ex.Message, AutoSize = true, MaximumSize = new Size(ItemWidth, 0), ForeColor = Color.Firebrick });
            NewsCount = 0;
        }
        Loaded = true;
    }

    void Show(List<NewsItem> items)
    {
        title.Text = $"{code} {name} 新聞（{items.Count} 則）";
        list.SuspendLayout();
        list.Controls.Clear();
        int w = ItemWidth;
        if (items.Count == 0) list.Controls.Add(new Label { Text = "查無相關新聞", AutoSize = true, ForeColor = Color.Gray });
        foreach (var n in items)
        {
            var link = new LinkLabel
            {
                Text = n.Title, AutoSize = true, MaximumSize = new Size(w, 0), Margin = new Padding(2, 6, 2, 0),
                LinkBehavior = LinkBehavior.HoverUnderline, LinkColor = Color.FromArgb(20, 70, 160), Cursor = Cursors.Hand,
            };
            link.LinkClicked += (_, _) =>
            {
                try { Process.Start(new ProcessStartInfo(n.Link) { UseShellExecute = true }); link.LinkVisited = true; } catch { }
            };
            list.Controls.Add(link);
            list.Controls.Add(new Label
            {
                Text = $"{n.Source}　{NewsService.Ago(n.Published)}", AutoSize = true, MaximumSize = new Size(w, 0),
                ForeColor = Color.Gray, Font = new Font(Font.FontFamily, 8.5f * UiFont.Scale), Margin = new Padding(2, 1, 2, 4),
            });
        }
        list.ResumeLayout();
        list.AutoScrollPosition = new Point(0, 0);
        NewsCount = items.Count;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) cts?.Cancel();
        base.Dispose(disposing);
    }
}
