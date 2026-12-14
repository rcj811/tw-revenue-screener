using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using TwScreener.Core;

namespace TwScreener.App;

/// <summary>設定資料（營收、EPS、日線、新聞、股利…）存放的資料夾</summary>
public class DataFolderForm : Form
{
    readonly AppSettings settings;
    readonly TextBox txtPath = new() { Width = 520, ReadOnly = true };
    readonly Label lblCurrent = new() { AutoSize = true, MaximumSize = new Size(640, 0) };
    readonly CheckBox chkCopy = new() { Text = "把目前已下載的資料複製到新位置（不用重新下載）", AutoSize = true, Checked = true };
    readonly ProgressBar bar = new() { Width = 640, Height = 10, Visible = false };
    readonly Label lblMsg = new() { AutoSize = true, MaximumSize = new Size(640, 0), ForeColor = Color.DimGray };
    readonly Button btnOk = new() { Text = "確定並重新啟動", AutoSize = true };
    string selected;

    /// <summary>按下確定後要求重新啟動（給測試檢查用）</summary>
    public bool RestartRequested { get; private set; }

    public DataFolderForm(AppSettings settings)
    {
        this.settings = settings;
        Text = "資料存放位置";
        Font = new Font(UiFont.Family, UiFont.Size);
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        Padding = new Padding(12);

        var current = DataService.DefaultCacheDir;
        selected = current;
        lblCurrent.Text = $"目前位置：{current}\n已使用：{DataFolder.Size(current) / 1024.0 / 1024.0:0.0} MB（月營收、EPS、日線、新聞、股利、股價…）";
        txtPath.Text = current;

        var btnBrowse = new Button { Text = "選擇資料夾…", AutoSize = true };
        var btnPortable = new Button { Text = "放在程式旁邊（隨身碟可攜帶）", AutoSize = true };
        var btnDefault = new Button { Text = "恢復預設位置", AutoSize = true };
        var btnOpen = new Button { Text = "開啟目前資料夾", AutoSize = true };
        var btnCancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };

        btnBrowse.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = "選擇資料要存放的資料夾", UseDescriptionForTitle = true, SelectedPath = selected, ShowNewFolderButton = true };
            if (dlg.ShowDialog(this) == DialogResult.OK) SetSelected(Path.Combine(dlg.SelectedPath, "TwRevenueScreenerData"));
        };
        btnPortable.Click += (_, _) => SetSelected(Path.Combine(AppContext.BaseDirectory, "data"));
        btnDefault.Click += (_, _) => SetSelected(DataService.StandardCacheDir);
        btnOpen.Click += (_, _) => { try { Process.Start(new ProcessStartInfo(current) { UseShellExecute = true }); } catch { } };
        btnOk.Click += async (_, _) => await ApplyAsync();

        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        layout.Controls.Add(lblCurrent);
        layout.Controls.Add(new Label { Text = "新位置：", AutoSize = true, Margin = new Padding(3, 12, 3, 3) });
        layout.Controls.Add(txtPath);
        var row1 = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        row1.Controls.AddRange(new Control[] { btnBrowse, btnPortable, btnDefault, btnOpen });
        layout.Controls.Add(row1);
        layout.Controls.Add(chkCopy);
        layout.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(640, 0), ForeColor = Color.DimGray, Margin = new Padding(3, 6, 3, 6),
            Text = "說明：\n‧ 可以放到 D 槽、外接硬碟、隨身碟或公司共用資料夾。選資料夾後，程式會在裡面建立「TwRevenueScreenerData」。\n" +
                   "‧ 放在程式旁邊：把整個程式資料夾複製到隨身碟，換電腦也能直接用。\n" +
                   "‧ 原本位置的資料不會刪除，確認沒問題後可以自己刪掉。\n" +
                   "‧ 只有程式設定（策略、自選股、字體）仍放在原本的使用者資料夾。"
        });
        layout.Controls.Add(bar);
        layout.Controls.Add(lblMsg);
        var row2 = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right };
        row2.Controls.AddRange(new Control[] { btnOk, btnCancel });
        layout.Controls.Add(row2);
        Controls.Add(layout);
        CancelButton = btnCancel;
    }

    void SetSelected(string path)
    {
        selected = path;
        txtPath.Text = path;
        lblMsg.ForeColor = Color.DimGray;
        lblMsg.Text = "";
    }

    /// <summary>檢查、（可選）複製資料、儲存設定並重新啟動</summary>
    public async Task<bool> ApplyAsync(bool restart = true)
    {
        var current = DataService.DefaultCacheDir;
        if (DataFolder.Normalize(selected).Equals(DataFolder.Normalize(current), StringComparison.OrdinalIgnoreCase))
        {
            lblMsg.ForeColor = Color.DimGray; lblMsg.Text = "位置沒有改變。";
            return false;
        }
        if (!DataFolder.IsWritable(selected, out var err))
        {
            lblMsg.ForeColor = Color.Firebrick; lblMsg.Text = "這個資料夾無法寫入：" + err;
            return false;
        }
        if (chkCopy.Checked && DataFolder.Overlaps(current, selected))
        {
            lblMsg.ForeColor = Color.Firebrick; lblMsg.Text = "新位置不能跟目前的資料夾相同、或在它裡面（反過來也不行）。";
            return false;
        }
        btnOk.Enabled = false;
        try
        {
            if (chkCopy.Checked)
            {
                bar.Visible = true;
                var prog = new Progress<ProgressInfo>(p => { bar.Maximum = Math.Max(1, p.Total); bar.Value = Math.Min(p.Done, bar.Maximum); lblMsg.Text = $"複製中 {p.Done}/{p.Total}"; });
                var target = selected;
                int n = await Task.Run(() => DataFolder.CopyAll(current, target, prog));
                lblMsg.Text = $"已複製 {n} 個檔案。";
            }
            bool isDefault = DataFolder.Normalize(selected).Equals(DataFolder.Normalize(DataService.StandardCacheDir), StringComparison.OrdinalIgnoreCase);
            settings.DataDir = isDefault ? "" : selected;
            settings.Save();
            RestartRequested = true;
            if (restart)
            {
                MessageBox.Show(this, $"資料位置已改為：\n{selected}\n\n程式會重新啟動以套用新位置。", "資料位置", MessageBoxButtons.OK, MessageBoxIcon.Information);
                Application.Restart();
            }
            return true;
        }
        catch (Exception ex)
        {
            lblMsg.ForeColor = Color.Firebrick; lblMsg.Text = "失敗：" + ex.Message;
            return false;
        }
        finally { btnOk.Enabled = true; bar.Visible = false; }
    }

    /// <summary>測試用：直接指定新位置</summary>
    public void SelectForTest(string path, bool copy) { SetSelected(path); chkCopy.Checked = copy; }
}
