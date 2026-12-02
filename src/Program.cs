// 文件名：Program.cs
// 文件功能：启动应用并提供主窗体、连点和宏管理界面。
// 文件用途：作为Windows桌面程序入口，管理互斥运行及窗口操作的生命周期。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using MacroPad.Core;

[assembly: System.Reflection.AssemblyProduct("键鼠宏操作")]
[assembly: System.Reflection.AssemblyTitle("键鼠宏操作")]
[assembly: System.Reflection.AssemblyDescription("鼠标连点、键鼠联合录制与宏回放")]
[assembly: System.Reflection.AssemblyVersion("1.3.3.0")]

namespace MacroPad
{
    internal static class Program
    {
        internal const string InstanceMutex = "Local\\MacroPad.KeyMouse.8FB48730";

        // 启用窗口样式并限定同一会话最多运行一个实例，避免录制库被并发覆盖。
        [STAThread]
        private static void Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--apply-update")
            {
                UpdateInstaller.Run(args);
                return;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool firstInstance;
            using (var instance = new Mutex(true, InstanceMutex, out firstInstance))
            {
                if (!firstInstance)
                {
                    MessageBox.Show("键鼠宏操作已在运行。", "键鼠宏操作", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                if (args.Length == 3 && args[0] == "--cleanup-update")
                    Task.Run(() => CleanUpdateCache(args));
                try { Application.Run(new MainWindow()); }
                finally { instance.ReleaseMutex(); }
            }
        }

        // 更新进程退出后清理临时文件，清理过程不阻塞主界面启动。
        private static void CleanUpdateCache(string[] args)
        {
            int helper;
            if (!int.TryParse(args[1], out helper) || helper <= 0)
                return;
            try
            {
                UpdateInstaller.WaitForExit(helper);
                AppUpdate.CleanStaging(args[2]);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
        }
    }

    internal abstract class StopWindow : Form
    {
        private WinInput.StopListener stopListener;
        private System.Windows.Forms.Timer stopKeyTimer;
        protected int StopKey = WinInput.DefaultStopKey;
        protected string StopKeyName { get { return ((Keys)StopKey).ToString(); } }

        // 在操作开始前启用全局键，按键由当前窗体的消息循环处理。
        protected void ReserveStopKey(bool replayIncludesStopKey = false)
        {
            stopListener = new WinInput.StopListener(Handle, StopKey, replayIncludesStopKey);
            if (!replayIncludesStopKey)
            {
                stopKeyTimer = new System.Windows.Forms.Timer { Interval = 30 };
                stopKeyTimer.Tick += delegate
                {
                    if (stopListener != null && stopListener.CheckStopKey())
                        StopActivity();
                };
                stopKeyTimer.Start();
            }
        }

        // 只释放当前窗口已经成功注册的停止键，允许重复调用。
        protected void FreeStopKey()
        {
            if (stopKeyTimer != null)
            {
                stopKeyTimer.Dispose();
                stopKeyTimer = null;
            }
            if (stopListener == null)
                return;
            stopListener.Dispose();
            stopListener = null;
        }

        // 把Windows停止键消息交由实际操作窗口处理。
        protected override void WndProc(ref Message message)
        {
            if (stopListener != null && stopListener.IsStopMessage(message.Msg, unchecked((int)message.WParam.ToInt64())))
                StopActivity();
            else
                base.WndProc(ref message);
        }

        // 由各窗口实现停止行为，录制收尾与回放取消各自维护状态。
        protected abstract void StopActivity();
    }

    internal sealed class MainWindow : StopWindow
    {
        private readonly SettingsStore settingsStore;
        private RecordingDirectory activeDirectory;
        private readonly TabControl pages = new TabControl();
        private readonly Label status = Ui.Label("就绪", 10);
        private readonly Label coordinates = Ui.Label("", 10);
        private readonly Button stopButton = Ui.Button("停止当前操作", true);
        private readonly Button settingsButton = Ui.Button("设置");
        private readonly Label clickStopHint = Ui.Label("", 10);
        private readonly ComboBox buttonChoice = Ui.Choices();
        private readonly NumericUpDown clickGap = Ui.Number(1, 3600000, 100);
        private readonly NumericUpDown clickCount = Ui.Number(1, 1000000, 100);
        private readonly NumericUpDown clickDelay = Ui.Number(0, 60, 3);
        private readonly MacroPage mousePage;
        private readonly MacroPage keyboardPage;
        private readonly MacroPage combinedPage;
        private readonly System.Windows.Forms.Timer screenTimer = new System.Windows.Forms.Timer { Interval = 120 };
        private CancellationTokenSource playing;
        private InputRecorder recording;
        private FormWindowState? previousWindowState;
        private bool closing;

        // 正常启动时用应用安装目录和旧版的Windows用户目录初始化录制库。
        internal MainWindow() : this(AppDomain.CurrentDomain.BaseDirectory,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "键鼠宏操作")) { }

        // 组装操作页面并从应用目录读取设置，通过参数传入两个根目录便于隔离验证。
        internal MainWindow(string applicationDirectory, string legacyDirectory)
        {
            settingsStore = new SettingsStore(applicationDirectory);
            Text = "键鼠宏操作";
            StartPosition = FormStartPosition.CenterScreen;
            Font = Ui.BodyFont;
            AutoScaleMode = AutoScaleMode.Font;
            BackColor = Ui.Background;
            ClientSize = new Size(827, 556);
            MinimumSize = new Size(725, 575);
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);

            var header = new Panel { Dock = DockStyle.Top, Height = 90, BackColor = Ui.Navy };
            Label title = Ui.Label("键鼠宏操作", 22, true);
            title.ForeColor = Color.White;
            title.Location = new Point(22, 11);
            Label caption = Ui.Label("录制并回放常用的鼠标与键盘操作", 10);
            caption.ForeColor = Color.FromArgb(197, 216, 231);
            caption.Location = new Point(26, 55);
            header.Controls.Add(title);
            header.Controls.Add(caption);
            settingsButton.Location = new Point(header.ClientSize.Width - 118, 26);
            settingsButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            settingsButton.Click += delegate { OpenSettings(); };
            header.Controls.Add(settingsButton);

            var footer = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 48, ColumnCount = 3, Padding = new Padding(23, 0, 23, 0) };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            status.Anchor = AnchorStyles.Left;
            coordinates.Anchor = AnchorStyles.Right;
            stopButton.Anchor = AnchorStyles.Right;
            stopButton.Visible = false;
            stopButton.Click += delegate { StopActivity(); };
            footer.Controls.Add(status, 0, 0);
            footer.Controls.Add(stopButton, 1, 0);
            footer.Controls.Add(coordinates, 2, 0);

            pages.Dock = DockStyle.Fill;
            pages.Padding = new Point(19, 8);
            pages.TabPages.Add(CreateClickPage());
            mousePage = new MacroPage(MacroMode.Mouse, () => BeginDesktopRecording(MacroMode.Mouse), Edit, Delete, Play);
            keyboardPage = new MacroPage(MacroMode.Keyboard, () => EditMacro(MacroMode.Keyboard, null, null), Edit, Delete, Play);
            combinedPage = new MacroPage(MacroMode.Combined, () => BeginDesktopRecording(MacroMode.Combined), Edit, Delete, Play);
            pages.TabPages.Add(mousePage.Tab);
            pages.TabPages.Add(keyboardPage.Tab);
            pages.TabPages.Add(combinedPage.Tab);
            var content = new Panel { Dock = DockStyle.Fill, Padding = new Padding(23, 17, 23, 0) };
            content.Controls.Add(pages);
            Controls.Add(content);
            Controls.Add(footer);
            Controls.Add(header);

            InitializeStorage(legacyDirectory);
            RefreshMacros(null);
            RefreshHotkeyHints();
            screenTimer.Tick += delegate
            {
                Point point = Cursor.Position;
                coordinates.Text = string.Format("鼠标位置（X {0}，Y {1}）", point.X, point.Y);
                if (recording != null)
                    status.Text = string.Format("录制中 · 已记录{0}个事件 · 按{1}停止", recording.Count, StopKeyName);
            };
            screenTimer.Start();
        }

        // 创建连点设置及启动按钮，点击开始时读取并提交当前参数。
        private TabPage CreateClickPage()
        {
            var page = new TabPage("鼠标连点") { BackColor = Color.White };
            FlowLayoutPanel layout = Ui.PageLayout();
            layout.Controls.Add(Ui.Label("鼠标连点", 17, true));
            layout.Controls.Add(Ui.Label("开始后将鼠标移到目标位置，每次点击使用光标当时的位置。", 10));
            buttonChoice.Items.AddRange(new object[] { "左键", "右键", "中键", "侧键1", "侧键2" });
            buttonChoice.SelectedIndex = 0;
            layout.Controls.Add(Ui.Row(Ui.Field("鼠标按键", buttonChoice), Ui.Field("点击间隔（毫秒）", clickGap),
                Ui.Field("点击次数", clickCount), Ui.Field("启动倒计时（秒）", clickDelay)));
            var start = Ui.Button("开始连点", true);
            start.Click += delegate
            {
                int button = buttonChoice.SelectedIndex + 1;
                int count = (int)clickCount.Value;
                int delay = (int)clickDelay.Value * 1000;
                int interval = (int)clickGap.Value;
                Run("连点", delay, token => MacroPlayer.Click(button, count, interval, delay, token));
            };
            layout.Controls.Add(Ui.Row(start, clickStopHint));
            page.Controls.Add(layout);
            return page;
        }

        // 最小化后采集鼠标轨迹或同时采集键鼠，目标窗口可照常接收输入。
        private void BeginDesktopRecording(MacroMode mode)
        {
            try
            {
                ReserveStopKey();
                status.Text = "录制中 · 按" + StopKeyName + "停止";
                pages.Enabled = false;
                MinimizeForActivity();
                recording = new InputRecorder(mode, Handle, StopKey);
            }
            catch (Exception error)
            {
                ResetOperation();
                ShowError("录制失败", error);
            }
        }

        // 打开选中的宏，键盘宏可编辑按键与时间，桌面宏可查看摘要和重命名。
        private void Edit(SavedMacro previous)
        {
            EditMacro(previous.Mode, previous, previous.Events);
        }

        // 交给编辑器生成候选宏，落盘成功后更新列表并保持选中。
        private void EditMacro(MacroMode mode, SavedMacro previous, List<MacroEvent> events)
        {
            string prefix = mode == MacroMode.Combined ? "键鼠联合宏" : mode == MacroMode.Keyboard ? "键盘序列" : "鼠标轨迹";
            string suggested = previous == null
                ? prefix + DateTime.Now.ToString("（MMdd HHmmss）")
                : previous.Name;
            using (var editor = new MacroEditor(mode, suggested, events, previous == null && mode == MacroMode.Keyboard,
                replacement => StorageFor(mode).Change(previous, replacement), StopKey))
            {
                if (editor.ShowDialog(this) == DialogResult.OK)
                {
                    RefreshMacros(editor.Result);
                    status.Text = "已保存“" + editor.Result.Name + "”";
                }
            }
        }

        // 确认删除用户选中的宏，并保留录制库中的其他记录。
        private void Delete(SavedMacro selected)
        {
            if (MessageBox.Show(this, "删除“" + selected.Name + "”？", Text, MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            try
            {
                StorageFor(selected.Mode).Change(selected, null);
                RefreshMacros(null);
                status.Text = "已删除“" + selected.Name + "”";
            }
            catch (Exception error) { ShowError("删除失败", error); }
        }

        // 按模式刷新下拉框，优先恢复当前或刚保存的宏。
        private void RefreshMacros(SavedMacro selected)
        {
            mousePage.Refresh(activeDirectory.Standard.Choose(MacroMode.Mouse), selected);
            keyboardPage.Refresh(activeDirectory.Standard.Choose(MacroMode.Keyboard), selected);
            combinedPage.Refresh(activeDirectory.Combined.Choose(MacroMode.Combined), selected);
        }

        // 将联合录制写入单独的文件，避免旧版将含按键的宏归入鼠标轨迹。
        private MacroStore StorageFor(MacroMode mode)
        {
            return mode == MacroMode.Combined ? activeDirectory.Combined : activeDirectory.Standard;
        }

        // 首次运行复制旧版库中的缺失文件，并写入默认设置，后续启动直接加载指定目录。
        private void InitializeStorage(string legacyDirectory)
        {
            string directory = settingsStore.DefaultDirectory;
            bool isFirstRun = !settingsStore.Exists;
            try
            {
                AppSettings settings = settingsStore.Load();
                directory = settingsStore.ResolveDirectory(settings.RecordDirectory);
                StopKey = settings.StopKey;
            }
            catch (Exception error) { Shown += delegate { ShowError("读取设置失败", error); }; }
            activeDirectory = new RecordingDirectory(directory);
            if (isFirstRun)
            {
                var copied = new List<string>();
                try
                {
                    activeDirectory.Prepare(legacyDirectory, copied);
                    settingsStore.Save(new AppSettings());
                }
                catch (Exception error)
                {
                    RecordingDirectory.UndoCopies(copied);
                    Shown += delegate { ShowError("初始化录制目录失败", error); };
                }
            }
            LoadStore(activeDirectory.Standard, "打开鼠标和键盘录制库失败");
            LoadStore(activeDirectory.Combined, "打开联合宏录制库失败");
        }

        // 显示设置对话框，处理录制和回放的入口在操作期间保持禁用。
        private void OpenSettings()
        {
            using (var dialog = new SettingsDialog(activeDirectory.PathName, settingsStore.DefaultDirectory, StopKey, ApplySettings))
                dialog.ShowDialog(this);
        }

        // 完成迁移、验证和持久化后再切换应用状态，失败时继续使用原录制库。
        private void ApplySettings(string location, int key)
        {
            if (!SettingsStore.IsSupportedKey(key))
                throw new ArgumentException("请选择可用的停止热键。");
            string directory = settingsStore.ResolveDirectory(location);
            bool changedDirectory = !RecordingDirectory.SamePath(activeDirectory.PathName, directory);
            RecordingDirectory target = changedDirectory ? new RecordingDirectory(directory) : activeDirectory;
            var copied = new List<string>();
            try
            {
                if (changedDirectory)
                {
                    target.Prepare(activeDirectory.PathName, copied);
                    target.Standard.Load();
                    target.Combined.Load();
                }
                settingsStore.Save(new AppSettings
                {
                    RecordDirectory = RecordingDirectory.SamePath(directory, settingsStore.DefaultDirectory) ? "" : directory,
                    StopKey = key
                });
            }
            catch
            {
                RecordingDirectory.UndoCopies(copied);
                throw;
            }
            activeDirectory = target;
            StopKey = key;
            if (changedDirectory)
                RefreshMacros(null);
            RefreshHotkeyHints();
            status.Text = "设置已保存";
        }

        // 用当前有效热键更新所有操作提示，避免提示和实际停止键不一致。
        private void RefreshHotkeyHints()
        {
            clickStopHint.Text = "按" + StopKeyName + "随时停止";
            mousePage.UpdateStopKey(StopKeyName);
            keyboardPage.UpdateStopKey(StopKeyName);
            combinedPage.UpdateStopKey(StopKeyName);
        }

        // 独立加载各录制库，单份文件出错时保留原文件及其他模式的可用性。
        private void LoadStore(MacroStore library, string errorTitle)
        {
            try { library.Load(); }
            catch (Exception error) { Shown += delegate { ShowError(errorTitle, error); }; }
        }

        // 将界面上的循环参数交给统一的后台运行流程。
        private void Play(SavedMacro macro, int count, int interval, int countdown)
        {
            bool replayIncludesStopKey = macro.Events.Exists(entry => entry.Kind == EventKind.KeyDown && entry.Code == StopKey);
            Run("回放", countdown, token => MacroPlayer.Play(macro, count, interval, countdown, token), replayIncludesStopKey);
        }

        // 在后台线程执行模拟输入，界面消息循环继续响应用户设定的停止键。
        private async void Run(string operation, int countdown, Action<CancellationToken> action, bool replayIncludesStopKey = false)
        {
            string outcome = operation + "已完成";
            Exception failure = null;
            try
            {
                ReserveStopKey(replayIncludesStopKey);
                playing = new CancellationTokenSource();
                CancellationToken token = playing.Token;
                string stopHint = " · 按" + StopKeyName + "停止";
                status.Text = (countdown > 0 ? "等待启动" : operation + "中") + stopHint;
                pages.Enabled = false;
                MinimizeForActivity();
                Task task = Task.Run(() => action(token), token);
                if (countdown > 0)
                {
                    await Task.WhenAny(task, Task.Delay(countdown, token));
                    if (!task.IsCompleted && !token.IsCancellationRequested)
                        status.Text = operation + "中" + stopHint;
                }
                await task;
            }
            catch (OperationCanceledException) { outcome = operation + "已停止"; }
            catch (Exception error) { outcome = operation + "失败"; failure = error; }
            finally
            {
                if (playing != null)
                {
                    playing.Dispose();
                    playing = null;
                }
                if (closing)
                    Close();
                else
                {
                    ResetOperation();
                    status.Text = outcome;
                    if (failure != null)
                        ShowError(outcome, failure);
                }
            }
        }

        // 处理停止操作，回放取消后等待后台释放按键，录制结束后打开保存窗口。
        protected override void StopActivity()
        {
            if (playing != null)
            {
                playing.Cancel();
                stopButton.Enabled = false;
                status.Text = "正在停止…";
            }
            else if (recording != null)
            {
                MacroMode mode = recording.Mode;
                List<MacroEvent> events = recording.Finish();
                recording = null;
                ResetOperation();
                status.Text = events.Count == 0 ? "录制期间未收到可保存的输入事件" : "录制已结束";
                if (events.Count > 0)
                    EditMacro(mode, null, events);
            }
        }

        // 保存原有窗口状态，操作结束后可以恢复此前的窗口大小。
        private void MinimizeForActivity()
        {
            settingsButton.Enabled = false;
            stopButton.Enabled = true;
            stopButton.Visible = true;
            previousWindowState = WindowState;
            WindowState = FormWindowState.Minimized;
        }

        // 恢复主窗口的操作能力并释放全局快捷键。
        private void ResetOperation()
        {
            FreeStopKey();
            pages.Enabled = true;
            settingsButton.Enabled = true;
            stopButton.Visible = false;
            if (previousWindowState.HasValue)
            {
                WindowState = previousWindowState.Value;
                previousWindowState = null;
                Activate();
            }
        }

        // 向用户显示失败原因，避免静默丢失录制或回放状态。
        private void ShowError(string title, Exception error)
        {
            MessageBox.Show(this, error.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        // 关闭前确保后台回放已释放按键，同时去掉仍存在的系统钩子和热键。
        protected override void OnFormClosing(FormClosingEventArgs args)
        {
            if (playing != null)
            {
                closing = true;
                playing.Cancel();
                args.Cancel = true;
            }
            else
            {
                if (recording != null)
                    recording.Dispose();
                FreeStopKey();
                screenTimer.Dispose();
            }
            base.OnFormClosing(args);
        }
    }
}
