// 文件名：MacroViews.cs
// 文件功能：提供鼠标轨迹、键盘序列及录制编辑界面。
// 文件用途：让用户配置循环、管理记录，并核对键盘按键次序和间隔。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using MacroPad.Core;

namespace MacroPad
{
    internal static class Ui
    {
        internal static readonly Font BodyFont = new Font("Microsoft YaHei UI", 10);
        internal static readonly Color Navy = Color.FromArgb(21, 44, 66);
        internal static readonly Color Background = Color.FromArgb(240, 245, 249);
        private static readonly Color Accent = Color.FromArgb(0, 111, 101);

        // 创建自适应文字标签，为标题和操作说明分别设置字号。
        internal static Label Label(string text, float size, bool bold = false)
        {
            return new Label
            {
                Text = text, ForeColor = Navy, AutoSize = true,
                Font = size == 10 && !bold ? BodyFont : new Font(BodyFont.FontFamily, size, bold ? FontStyle.Bold : FontStyle.Regular)
            };
        }

        // 创建操作按钮，主要操作使用实色，其余操作沿用浅色背景。
        internal static Button Button(string text, bool primary = false)
        {
            var button = new Button
            {
                Text = text, AutoSize = true, MinimumSize = new Size(94, 36), Padding = new Padding(8, 0, 8, 0),
                ForeColor = primary ? Color.White : Navy, BackColor = primary ? Accent : Background,
                FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false, Cursor = Cursors.Hand
            };
            button.FlatAppearance.BorderColor = primary ? Accent : Color.FromArgb(201, 217, 228);
            if (primary)
            {
                button.EnabledChanged += delegate
                {
                    button.BackColor = button.Enabled ? Accent : Background;
                    button.FlatAppearance.BorderColor = button.Enabled ? Accent : Color.FromArgb(201, 217, 228);
                };
            }
            return button;
        }

        // 创建有限范围的整数输入，采用分组显示以便核对较大的次数和毫秒值。
        internal static NumericUpDown Number(int minimum, int maximum, int value)
        {
            return new NumericUpDown { Minimum = minimum, Maximum = maximum, Value = value, Width = 135, ThousandsSeparator = true };
        }

        // 创建只选择现有值的下拉框，用于录制库选择和鼠标键选择。
        internal static ComboBox Choices()
        {
            return new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 135 };
        }

        // 创建从上到下布置内容的页面，较小时仍可通过滚动访问设置。
        internal static FlowLayoutPanel PageLayout()
        {
            return new FlowLayoutPanel
            {
                Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown,
                WrapContents = false, Padding = new Padding(21, 20, 21, 15)
            };
        }

        // 为同组输入或按钮提供水平排列和一致的间隔。
        internal static FlowLayoutPanel Row(params Control[] controls)
        {
            var row = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(0, 13, 0, 2) };
            foreach (Control control in controls)
            {
                control.Margin = new Padding(3, 3, 12, 3);
                row.Controls.Add(control);
            }
            return row;
        }

        // 将输入框及标签组合，读屏和键盘切换时可以识别输入用途。
        internal static FlowLayoutPanel Field(string name, Control control)
        {
            var field = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown, WrapContents = false };
            control.AccessibleName = name;
            field.Controls.Add(Label(name, 10));
            field.Controls.Add(control);
            return field;
        }
    }

    internal sealed class MacroPage
    {
        private readonly MacroMode mode;
        private readonly ComboBox selection = Ui.Choices();
        private readonly Label summary = Ui.Label("", 10);
        private readonly Label recordingHint = Ui.Label("", 10);
        private readonly Label playbackHint = Ui.Label("", 10);
        private readonly NumericUpDown loops = Ui.Number(1, 1000000, 1);
        private readonly NumericUpDown gap = Ui.Number(0, 3600000, 500);
        private readonly NumericUpDown delay = Ui.Number(0, 60, 3);
        private readonly Button edit;
        private readonly Button delete = Ui.Button("删除");
        private readonly Button play = Ui.Button("开始回放", true);
        internal TabPage Tab { get; private set; }
        private SavedMacro Selected { get { return selection.SelectedItem as SavedMacro; } }

        // 三类宏共用管理和回放设置，由主窗口提供各模式的录制入口。
        internal MacroPage(MacroMode mode, Action beginRecording, Action<SavedMacro> openEditor,
            Action<SavedMacro> remove, Action<SavedMacro, int, int, int> replay)
        {
            this.mode = mode;
            string title = mode == MacroMode.Combined ? "键鼠联合宏" : mode == MacroMode.Keyboard ? "键盘宏" : "鼠标轨迹";
            Tab = new TabPage(title) { BackColor = Color.White };
            var layout = Ui.PageLayout();
            layout.Controls.Add(Ui.Label(title, 17, true));
            layout.Controls.Add(recordingHint);

            selection.Width = 322;
            selection.DisplayMember = "Name";
            selection.AccessibleName = "已保存的录制";
            selection.SelectedIndexChanged += delegate { RefreshDetails(); };
            var record = Ui.Button(mode == MacroMode.Mouse ? "录制新轨迹" : "新建录制");
            edit = Ui.Button(mode == MacroMode.Combined ? "重命名" : "查看或修改");
            record.Click += delegate { beginRecording(); };
            edit.Click += delegate { if (Selected != null) openEditor(Selected); };
            delete.Click += delegate { if (Selected != null) remove(Selected); };
            layout.Controls.Add(Ui.Row(selection, record, edit, delete));
            layout.Controls.Add(summary);
            layout.Controls.Add(Ui.Row(Ui.Field("循环次数", loops), Ui.Field("循环间隔（毫秒）", gap), Ui.Field("启动倒计时（秒）", delay)));
            play.Click += delegate { if (Selected != null) replay(Selected, (int)loops.Value, (int)gap.Value, (int)delay.Value * 1000); };
            layout.Controls.Add(Ui.Row(play, playbackHint));
            Tab.Controls.Add(layout);
        }

        // 设置改变后更新本页录制和回放提示。
        internal void UpdateStopKey(string key)
        {
            string instructions;
            switch (mode)
            {
                case MacroMode.Combined: instructions = "开始后窗口会最小化。在目标窗口操作键盘和鼠标"; break;
                case MacroMode.Keyboard: instructions = "新建或重录后，直接在编辑窗口敲键"; break;
                default: instructions = "录制窗口会最小化。移动鼠标、点击或拖动"; break;
            }
            recordingHint.Text = instructions + "，按" + key + "结束录制。";
            playbackHint.Text = "开始后切换到目标窗口，按" + key + "随时停止";
        }

        // 用保存后的对象重建下拉项目，尽可能保留该设备的当前选择。
        internal void Refresh(SavedMacro[] items, SavedMacro selected)
        {
            SavedMacro preferred = selected != null && selected.Mode == mode ? selected : Selected;
            selection.BeginUpdate();
            try
            {
                selection.Items.Clear();
                selection.Items.AddRange(items);
                int index = Array.IndexOf(items, preferred);
                selection.SelectedIndex = index >= 0 ? index : (items.Length > 0 ? 0 : -1);
            }
            finally { selection.EndUpdate(); }
            RefreshDetails();
        }

        // 更新当前宏的事件数量和时长，并禁用没有选中项时不可用的动作。
        private void RefreshDetails()
        {
            SavedMacro entry = Selected;
            bool ready = entry != null && entry.Events != null && entry.Events.Count > 0;
            edit.Enabled = delete.Enabled = entry != null;
            play.Enabled = ready;
            summary.Text = ready ? string.Format("{0:N0}个输入事件  ·  {1:0.###}秒",
                entry.Events.Count, entry.Events[entry.Events.Count - 1].At / 1000.0) : "暂无可回放的录制";
        }
    }

    internal sealed class MacroEditor : StopWindow
    {
        private readonly bool keyboard;
        private readonly MacroMode mode;
        private readonly Action<SavedMacro> persist;
        private readonly TextBox nameBox = new TextBox { Width = 420, MaxLength = 96, AccessibleName = "录制名称" };
        private readonly Label status = Ui.Label("", 10);
        private readonly Button save = Ui.Button("保存", true);
        private readonly Button record = Ui.Button("重新录制");
        private const string KeypadEnterLabel = "小键盘Enter";
        private readonly DataGridView preview;
        private readonly DataGridViewComboBoxColumn keyColumn;
        private readonly Timer previewTimer;
        private readonly Dictionary<string, int> keyCodes = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly List<MacroEvent> livePresses = new List<MacroEvent>();
        private readonly List<MacroEvent> events;
        private KeyboardTimeline timeline;
        private int nextRecordedEvent;
        private InputRecorder recorder;
        internal SavedMacro Result { get; private set; }

        // 显示键盘预览或桌面录制摘要，新建独立键盘宏时直接进入录制。
        internal MacroEditor(MacroMode mode, string name, List<MacroEvent> events, bool startImmediately, Action<SavedMacro> persist, int stopKey)
        {
            StopKey = stopKey;
            this.mode = mode;
            keyboard = mode == MacroMode.Keyboard;
            this.persist = persist;
            this.events = events;
            Text = mode == MacroMode.Combined ? "保存键鼠联合宏" : keyboard ? "编辑键盘宏" : "保存鼠标轨迹";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            ShowInTaskbar = false;
            MaximizeBox = false;
            MinimizeBox = false;
            Font = Ui.BodyFont;
            AutoScaleMode = AutoScaleMode.Font;
            BackColor = Color.White;
            ClientSize = new Size(510, keyboard ? 411 : 192);
            nameBox.Text = name;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(19) };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(Ui.Field("录制名称", nameBox), 0, 0);
            status.Margin = new Padding(6, 9, 6, 9);
            layout.Controls.Add(status, 0, 1);
            var cancel = Ui.Button("取消");
            cancel.DialogResult = DialogResult.Cancel;
            cancel.CausesValidation = false;
            CancelButton = cancel;
            save.Click += delegate { SaveMacro(); };
            if (keyboard)
            {
                preview = new DataGridView
                {
                    Dock = DockStyle.Fill, BackgroundColor = Color.White, GridColor = Ui.Background,
                    VirtualMode = true, AutoGenerateColumns = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                    AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
                    AllowUserToOrderColumns = false, RowHeadersVisible = false, MultiSelect = false,
                    AccessibleName = "键盘序列与按键间隔"
                };
                keyColumn = new DataGridViewComboBoxColumn
                {
                    HeaderText = "按键", SortMode = DataGridViewColumnSortMode.NotSortable,
                    DisplayStyleForCurrentCellOnly = true, FlatStyle = FlatStyle.Flat
                };
                foreach (Keys key in Enum.GetValues(typeof(Keys)))
                {
                    int code = (int)key;
                    if (code > 6 && code < 255 && code != 0xE7)
                        AddKeyChoice(KeyLabel(code, false), code);
                }
                AddKeyChoice(KeypadEnterLabel, (int)Keys.Enter);
                preview.Columns.Add(keyColumn);
                preview.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "距首键（毫秒）", SortMode = DataGridViewColumnSortMode.NotSortable });
                preview.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "距上一键（毫秒）", SortMode = DataGridViewColumnSortMode.NotSortable });
                preview.CellValueNeeded += ReadPreviewCell;
                preview.CellValidating += ValidatePreviewCell;
                preview.CellValuePushed += WritePreviewCell;
                preview.CellEndEdit += delegate { UpdateEditStatus(); };
                preview.CurrentCellDirtyStateChanged += delegate
                {
                    if (preview.IsCurrentCellDirty && preview.CurrentCell is DataGridViewComboBoxCell)
                        preview.CommitEdit(DataGridViewDataErrorContexts.Commit);
                };
                layout.Controls.Add(preview, 0, 2);
                timeline = new KeyboardTimeline(events);
                previewTimer = new Timer { Interval = 60 };
                previewTimer.Tick += delegate { RefreshLivePreview(); };
                record.Click += delegate { if (recorder == null) BeginRecording(); else StopActivity(); };
                layout.Controls.Add(Ui.Row(record, save, cancel), 0, 3);
            }
            else
                layout.Controls.Add(Ui.Row(save, cancel), 0, 3);
            Controls.Add(layout);
            RefreshPreview();
            if (startImmediately)
                Shown += delegate { BeginRecording(); };
        }

        // 开始录制并冻结名称和保存操作，确保所有输入都进入同一轮记录。
        private void BeginRecording()
        {
            try
            {
                ReserveStopKey();
                recorder = new InputRecorder(MacroMode.Keyboard, Handle, StopKey);
                nameBox.Enabled = save.Enabled = false;
                preview.ReadOnly = true;
                keyColumn.DisplayStyle = DataGridViewComboBoxDisplayStyle.Nothing;
                livePresses.Clear();
                nextRecordedEvent = 0;
                preview.RowCount = 0;
                previewTimer.Start();
                record.Text = "停止录制";
                status.Text = "正在录制 · 敲击需要的按键，按" + StopKeyName + "结束";
            }
            catch (Exception error)
            {
                FreeStopKey();
                MessageBox.Show(this, error.Message, "键盘录制失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        // 结束录制并展示新序列，空录制期间保留原有内容。
        protected override void StopActivity()
        {
            if (recorder == null)
                return;
            previewTimer.Stop();
            List<MacroEvent> recorded = recorder.Finish();
            recorder = null;
            FreeStopKey();
            nameBox.Enabled = true;
            preview.ReadOnly = false;
            keyColumn.DisplayStyle = DataGridViewComboBoxDisplayStyle.DropDownButton;
            record.Text = "重新录制";
            if (recorded.Count > 0)
                timeline = new KeyboardTimeline(recorded);
            RefreshPreview();
            if (recorded.Count == 0)
                status.Text = timeline.Count == 0 ? "未录到按键，可以重新录制" : "未录到按键，已保留原序列";
        }

        // 编辑窗口失焦时停止键盘采集，防止其他应用中的按键混入序列。
        protected override void OnDeactivate(EventArgs args)
        {
            StopActivity();
            base.OnDeactivate(args);
        }

        // 收录当前键的显示名称，兼容旧录制中的特殊键码。
        private void AddKeyChoice(string label, int code)
        {
            if (keyCodes.ContainsKey(label))
                return;
            keyCodes.Add(label, code);
            keyColumn.Items.Add(label);
        }

        // 区分主键区和小键盘的Enter，其他按键沿用已有宏中的键名显示方式。
        private static string KeyLabel(int code, bool extended)
        {
            return code == (int)Keys.Enter ? (extended ? KeypadEnterLabel : "Enter") : ((Keys)code).ToString();
        }

        // 定时追加新按下事件，钩子不参与表格刷新，避免拖慢系统输入。
        private void RefreshLivePreview()
        {
            if (recorder == null)
                return;
            while (nextRecordedEvent < recorder.Count)
            {
                MacroEvent entry = recorder.GetEvent(nextRecordedEvent++);
                if (entry.Kind == EventKind.KeyDown)
                {
                    AddKeyChoice(KeyLabel(entry.Code, entry.Extended), entry.Code);
                    livePresses.Add(entry);
                }
            }
            if (livePresses.Count == preview.RowCount)
                return;
            preview.RowCount = livePresses.Count;
            if (preview.Visible && preview.IsHandleCreated)
            {
                int visibleRows = preview.DisplayedRowCount(false);
                if (visibleRows > 0 && preview.FirstDisplayedScrollingRowIndex + visibleRows < livePresses.Count)
                    preview.FirstDisplayedScrollingRowIndex = livePresses.Count - visibleRows;
            }
            status.Text = string.Format("正在录制 · 已记录{0:N0}次按键，按{1}结束", livePresses.Count, StopKeyName);
        }

        // 键盘窗口显示编辑表格，桌面录制窗口显示设备事件与总时长。
        private void RefreshPreview()
        {
            if (keyboard)
            {
                for (int row = 0; row < timeline.Count; row++)
                {
                    MacroEvent entry = timeline.GetPress(row);
                    AddKeyChoice(KeyLabel(entry.Code, entry.Extended), entry.Code);
                }
                preview.RowCount = timeline.Count;
                if (timeline.Count > 0)
                {
                    preview.Rows[0].Cells[1].ReadOnly = true;
                    preview.Rows[0].Cells[2].ReadOnly = true;
                }
                preview.Invalidate();
                UpdateEditStatus();
            }
            else
            {
                save.Enabled = events != null && events.Count > 0;
                if (!save.Enabled)
                {
                    status.Text = "暂无录制事件";
                    return;
                }
                double seconds = events[events.Count - 1].At / 1000.0;
                if (mode == MacroMode.Combined)
                {
                    int keyboardCount = events.Count(entry => entry.Kind == EventKind.KeyDown || entry.Kind == EventKind.KeyUp);
                    status.Text = string.Format("键盘事件{0:N0}个 · 鼠标事件{1:N0}个 · {2:0.###}秒", keyboardCount, events.Count - keyboardCount, seconds);
                }
                else
                    status.Text = string.Format("{0:N0}个鼠标事件 · {1:0.###}秒", events.Count, seconds);
            }
        }

        // 提醒用户单元格已可编辑，并在有完整序列时开放保存。
        private void UpdateEditStatus()
        {
            if (recorder != null)
                return;
            save.Enabled = timeline.Count > 0;
            status.Text = save.Enabled ? "双击单元格可修改按键或时间。" : "请录制至少一个按键。";
        }

        // 录制中使用实时快照，停止后使用编辑模型，二者按同一规则显示间隔。
        private void ReadPreviewCell(object sender, DataGridViewCellValueEventArgs args)
        {
            int row = args.RowIndex;
            bool recording = recorder != null;
            if (row < 0 || row >= (recording ? livePresses.Count : timeline.Count))
                return;
            MacroEvent entry = recording ? livePresses[row] : timeline.GetPress(row);
            if (args.ColumnIndex == 0)
                args.Value = KeyLabel(entry.Code, entry.Extended);
            else if (args.ColumnIndex == 1)
                args.Value = entry.At.ToString(CultureInfo.CurrentCulture);
            else if (row == 0)
                args.Value = "—";
            else
            {
                long previous = (recording ? livePresses[row - 1] : timeline.GetPress(row - 1)).At;
                args.Value = (entry.At - previous).ToString(CultureInfo.CurrentCulture);
            }
        }

        // 进入其他单元格或控件前校验时间，非法值可在原位修正或按Esc放弃。
        private void ValidatePreviewCell(object sender, DataGridViewCellValidatingEventArgs args)
        {
            if (recorder == null && args.RowIndex > 0 && args.ColumnIndex > 0)
                args.Cancel = !ValidateTime(args.RowIndex, args.ColumnIndex, args.FormattedValue);
        }

        // 统一检查网格离开单元格和保存时提交当前编辑所需的时间约束。
        private bool ValidateTime(int row, int column, object formattedValue)
        {
            long value;
            string error = long.TryParse(Convert.ToString(formattedValue, CultureInfo.CurrentCulture), out value)
                ? timeline.SetTime(row, value, column == 2, true)
                : "请输入有效的非负整数毫秒。";
            if (error != null)
                status.Text = error;
            return error == null;
        }

        // 将提交的单元格更新到时间线，再刷新关联时间列与受影响的行。
        private void WritePreviewCell(object sender, DataGridViewCellValueEventArgs args)
        {
            if (recorder != null)
                return;
            string value = Convert.ToString(args.Value, CultureInfo.CurrentCulture);
            if (args.ColumnIndex == 0)
            {
                int code;
                MacroEvent previous = timeline.GetPress(args.RowIndex);
                if (value != KeyLabel(previous.Code, previous.Extended) && keyCodes.TryGetValue(value, out code))
                    timeline.SetKey(args.RowIndex, WinInput.CreateKeyboardPress(code, value == KeypadEnterLabel));
            }
            else
            {
                long time;
                if (args.RowIndex > 0 && long.TryParse(value, out time))
                    timeline.SetTime(args.RowIndex, time, args.ColumnIndex == 2);
            }
            preview.Invalidate();
        }

        // 命名有效且落盘成功时才关闭窗口，失败后保留当前录制以便重试。
        private void SaveMacro()
        {
            if (keyboard)
            {
                var timeEditor = preview.EditingControl as DataGridViewTextBoxEditingControl;
                Point cell = preview.CurrentCellAddress;
                if (timeEditor != null && cell.Y > 0 && cell.X > 0 && !ValidateTime(cell.Y, cell.X, timeEditor.Text))
                    return;
                if (!preview.EndEdit())
                    return;
            }
            string name = nameBox.Text.Trim();
            if (name.Length == 0)
            {
                status.Text = "请输入录制名称。";
                nameBox.Focus();
                return;
            }
            try
            {
                var replacement = new SavedMacro { Name = name, Mode = mode, Events = keyboard ? timeline.BuildEvents() : events };
                persist(replacement);
                Result = replacement;
                DialogResult = DialogResult.OK;
            }
            catch (Exception error)
            {
                MessageBox.Show(this, error.Message, "保存失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        // 关闭或取消编辑时释放输入钩子与热键，丢弃未保存的操作。
        protected override void OnFormClosing(FormClosingEventArgs args)
        {
            if (recorder != null)
            {
                recorder.Dispose();
                recorder = null;
            }
            FreeStopKey();
            base.OnFormClosing(args);
        }

        // 释放实时刷新的定时器，也覆盖创建后直接释放的编辑窗口。
        protected override void Dispose(bool disposing)
        {
            if (disposing && previewTimer != null)
                previewTimer.Dispose();
            base.Dispose(disposing);
        }
    }
}
