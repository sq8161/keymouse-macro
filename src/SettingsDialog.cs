// 文件名：SettingsDialog.cs
// 文件功能：提供全局设置和关于应用两个页面。
// 文件用途：选择录制目录、修改停止热键，并查看当前应用版本。
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using MacroPad.Core;

namespace MacroPad
{
    internal sealed class SettingsDialog : Form
    {
        private readonly TextBox directoryBox = new TextBox { Width = 350, AccessibleName = "录制存储位置" };
        private readonly ComboBox hotkeyBox = Ui.Choices();
        private readonly string defaultDirectory;
        private readonly Action<string, int> apply;

        // 建立带两个标签页的设置窗口，只有点击保存后才应用当前编辑值。
        internal SettingsDialog(string directory, string defaultDirectory, int stopKey, Action<string, int> apply)
        {
            this.defaultDirectory = defaultDirectory;
            this.apply = apply;
            Text = "设置";
            Font = Ui.BodyFont;
            AutoScaleMode = AutoScaleMode.Font;
            BackColor = Ui.Background;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MaximizeBox = MinimizeBox = false;
            ClientSize = new Size(548, 355);
            directoryBox.Text = directory;

            var tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(14, 6) };
            tabs.TabPages.Add(CreateGeneralPage(stopKey));
            tabs.TabPages.Add(CreateAboutPage());
            var save = Ui.Button("保存", true);
            save.Click += delegate { Save(); };
            var cancel = Ui.Button("取消");
            cancel.DialogResult = DialogResult.Cancel;
            AcceptButton = save;
            CancelButton = cancel;
            tabs.SelectedIndexChanged += delegate
            {
                save.Visible = tabs.SelectedIndex == 0;
                cancel.Text = tabs.SelectedIndex == 0 ? "取消" : "关闭";
            };
            var footer = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom, Height = 52, Padding = new Padding(0, 6, 12, 0), FlowDirection = FlowDirection.RightToLeft
            };
            footer.Controls.Add(cancel);
            footer.Controls.Add(save);
            Controls.Add(tabs);
            Controls.Add(footer);
        }

        // 组织路径选择、复制规则及可用热键，沿用程序既有控件样式。
        private TabPage CreateGeneralPage(int stopKey)
        {
            var tab = new TabPage("全局设置") { BackColor = Color.White };
            var layout = Ui.PageLayout();
            var browse = Ui.Button("浏览…");
            browse.Click += delegate { Browse(); };
            layout.Controls.Add(Ui.Field("录制存储位置", Ui.Row(directoryBox, browse)));
            var hint = Ui.Label("切换目录时，会复制目标中缺少的录制文件。目标中已有的同名文件会直接使用。", 10);
            hint.MaximumSize = new Size(460, 0);
            layout.Controls.Add(hint);

            for (int key = (int)Keys.F1; key <= (int)Keys.F24; key++)
                if (SettingsStore.IsSupportedKey(key))
                    hotkeyBox.Items.Add((Keys)key);
            hotkeyBox.SelectedItem = (Keys)stopKey;
            layout.Controls.Add(Ui.Field("停止热键", hotkeyBox));
            var reset = Ui.Button("恢复默认");
            reset.Click += delegate
            {
                directoryBox.Text = defaultDirectory;
                hotkeyBox.SelectedItem = (Keys)WinInput.DefaultStopKey;
            };
            layout.Controls.Add(Ui.Row(reset));
            tab.Controls.Add(layout);
            return tab;
        }

        // 从运行中的程序集读取版本，避免关于页与发布包版本分开维护。
        private TabPage CreateAboutPage()
        {
            var tab = new TabPage("关于应用") { BackColor = Color.White };
            var layout = Ui.PageLayout();
            Assembly appAssembly = typeof(SettingsDialog).Assembly;
            var product = (AssemblyProductAttribute)Attribute.GetCustomAttribute(appAssembly, typeof(AssemblyProductAttribute));
            layout.Controls.Add(Ui.Label(product.Product, 19, true));
            layout.Controls.Add(Ui.Label("版本 " + appAssembly.GetName().Version.ToString(3), 10));
            layout.Controls.Add(Ui.Label("录制和回放鼠标轨迹、键盘宏和键鼠联合宏，支持鼠标连点。", 10));
            var repository = new LinkLabel { Text = "GitHub 仓库", AutoSize = true, Font = Ui.BodyFont };
            repository.LinkClicked += delegate { OpenLink(AppUpdate.Repository); };
            var releases = new LinkLabel { Text = "GitHub 发布页", AutoSize = true, Font = Ui.BodyFont };
            releases.LinkClicked += delegate { OpenLink(AppUpdate.ReleasePage); };
            layout.Controls.Add(Ui.Row(repository, releases));
            var updateStatus = Ui.Label("", 10);
            updateStatus.MaximumSize = new Size(456, 0);
            var check = Ui.Button("检查更新", true);
            check.Click += delegate { CheckForUpdates(check, updateStatus, appAssembly.GetName().Version); };
            layout.Controls.Add(Ui.Row(check));
            layout.Controls.Add(updateStatus);
            tab.Controls.Add(layout);
            return tab;
        }

        // 在默认浏览器中打开应用固定的GitHub地址。
        private void OpenLink(string address)
        {
            try { Process.Start(new ProcessStartInfo(address) { UseShellExecute = true }); }
            catch (Exception error)
            {
                MessageBox.Show(this, error.Message, "无法打开链接", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        // 用户确认后才下载并安装，关闭对话框时放弃尚未开始安装的下载结果。
        private async void CheckForUpdates(Button button, Label status, Version current)
        {
            button.Enabled = false;
            status.Text = "正在检查更新…";
            string staging = null;
            try
            {
                Version latest = await AppUpdate.CheckLatestAsync();
                if (IsDisposed || Disposing) return;
                if (latest <= new Version(current.Major, current.Minor, current.Build))
                {
                    status.Text = "当前已是最新版本。";
                    return;
                }
                status.Text = "发现新版本 " + latest.ToString(3);
                if (MessageBox.Show(this, "更新到 " + latest.ToString(3) + " 并重启应用？已保存的录制和设置会保留。",
                    "发现更新", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    return;
                status.Text = "正在下载并校验更新包…";
                staging = await AppUpdate.PrepareAsync(latest);
                if (IsDisposed || Disposing) return;
                AppUpdate.BeginInstall(staging);
                staging = null;
                Application.Exit();
            }
            catch (Exception error)
            {
                if (!IsDisposed && !Disposing)
                    status.Text = "更新未完成。" + error.GetBaseException().Message;
            }
            finally
            {
                if (staging != null) AppUpdate.CleanStaging(staging);
                if (!IsDisposed && !Disposing) button.Enabled = true;
            }
        }

        // 已存在的目录可直接浏览，也可在路径输入框填写即将创建的目录。
        private void Browse()
        {
            using (var picker = new FolderBrowserDialog { Description = "选择录制存储位置", ShowNewFolderButton = true })
            {
                if (Directory.Exists(directoryBox.Text))
                    picker.SelectedPath = directoryBox.Text;
                if (picker.ShowDialog(this) == DialogResult.OK)
                    directoryBox.Text = picker.SelectedPath;
            }
        }

        // 应用或迁移失败时保留对话框内容，方便更正目录后重试。
        private void Save()
        {
            try
            {
                apply(directoryBox.Text, (int)(Keys)hotkeyBox.SelectedItem);
                DialogResult = DialogResult.OK;
            }
            catch (Exception error)
            {
                MessageBox.Show(this, error.Message, "保存设置失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
