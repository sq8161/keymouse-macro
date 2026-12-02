// 文件名：Macros.cs
// 文件功能：记录、保存并回放带时间戳的键鼠事件。
// 文件用途：向界面提供录制和回放核心逻辑，统一处理暂停、循环与释放输入。
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using System.Xml.Serialization;

namespace MacroPad.Core
{
    public enum EventKind { Move, MouseDown, MouseUp, Wheel, HorizontalWheel, KeyDown, KeyUp }
    public enum MacroMode { Mouse, Keyboard, Combined }

    public sealed class MacroEvent
    {
        [XmlAttribute] public long At { get; set; }
        [XmlAttribute] public EventKind Kind { get; set; }
        [XmlAttribute] public int X { get; set; }
        [XmlAttribute] public int Y { get; set; }
        [XmlAttribute] public int Code { get; set; }
        [XmlAttribute] public int ScanCode { get; set; }
        [XmlAttribute] public bool Extended { get; set; }
        internal long RecordOrder { get; set; }

        // 按设备区分按下状态，避免键盘虚拟键码与鼠标按钮编号在联合宏中冲突。
        internal int PressIdentity()
        {
            int device = Kind == EventKind.MouseDown || Kind == EventKind.MouseUp ? int.MinValue : 0;
            return device | Code | (ScanCode << 8) | (Extended ? 0x1000000 : 0);
        }

        // 复制按下事件并转成释放，用于结束录制或打断回放时清理状态。
        internal MacroEvent Release(long at, Point position)
        {
            return new MacroEvent
            {
                At = at, Kind = Kind == EventKind.KeyDown ? EventKind.KeyUp : EventKind.MouseUp,
                Code = Code, ScanCode = ScanCode, Extended = Extended, X = position.X, Y = position.Y
            };
        }
    }

    public sealed class SavedMacro
    {
        public string Name { get; set; }
        public bool Keyboard { get; set; }
        [DefaultValue(false)] public bool Combined { get; set; }
        public List<MacroEvent> Events { get; set; }

        // 维持旧XML中的Keyboard字段，旧录制可直接归入各自页面。
        [XmlIgnore]
        public MacroMode Mode
        {
            get { return Combined ? MacroMode.Combined : Keyboard ? MacroMode.Keyboard : MacroMode.Mouse; }
            set { Keyboard = value == MacroMode.Keyboard; Combined = value == MacroMode.Combined; }
        }
    }

    public sealed class MacroStore
    {
        private static readonly XmlSerializer Serializer = new XmlSerializer(typeof(List<SavedMacro>));
        private readonly string file;
        private List<SavedMacro> entries;
        private bool loadFailed;

        // 记录库路径独立于程序目录，用户可从只读位置启动程序。
        public MacroStore(string filePath)
        {
            file = filePath;
            entries = new List<SavedMacro>();
        }

        // 读取历史数据，内容无法解析时保留原文件并阻止后续覆盖。
        public void Load()
        {
            if (!File.Exists(file))
                return;
            loadFailed = true;
            using (FileStream stream = File.OpenRead(file))
                entries = (List<SavedMacro>)Serializer.Deserialize(stream);
            loadFailed = false;
        }

        // 按录制模式返回记录列表，让各页面仅显示对应的宏。
        public SavedMacro[] Choose(MacroMode mode)
        {
            return entries.Where(entry => entry.Mode == mode).ToArray();
        }

        // 建立候选列表并保存，只有写入成功才更新内存视图。
        public void Change(SavedMacro previous, SavedMacro replacement)
        {
            if (loadFailed)
                throw new IOException("录制库读取失败，原文件已保留。" + Environment.NewLine + file);
            List<SavedMacro> next = new List<SavedMacro>(entries);
            int index = previous == null ? -1 : next.IndexOf(previous);
            if (index >= 0)
            {
                if (replacement == null)
                    next.RemoveAt(index);
                else
                    next[index] = replacement;
            }
            else if (replacement != null)
                next.Add(replacement);

            string directory = Path.GetDirectoryName(file);
            Directory.CreateDirectory(directory);
            string pending = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(pending, FileMode.CreateNew))
                {
                    Serializer.Serialize(stream, next);
                    stream.Flush(true);
                }
                if (File.Exists(file))
                    File.Replace(pending, file, null);
                else
                    File.Move(pending, file);
                entries = next;
            }
            finally
            {
                if (File.Exists(pending))
                    File.Delete(pending);
            }
        }
    }

    public sealed class InputRecorder : IDisposable, IMessageFilter
    {
        private sealed class InputTrack
        {
            internal readonly List<MacroEvent> Events = new List<MacroEvent>();
            internal readonly List<MacroEvent> Held = new List<MacroEvent>();
            internal long LastTime { get { return Events.Count == 0 ? 0 : Events[Events.Count - 1].At; } }
        }

        private readonly IntPtr owner;
        private readonly int stopKey;
        private readonly WinInput.HookCallback keyboardCallback;
        private readonly WinInput.HookCallback mouseCallback;
        private readonly InputTrack keyboardTrack = new InputTrack();
        private readonly InputTrack mouseTrack = new InputTrack();
        private readonly InputTrack rawKeyboardTrack = new InputTrack();
        private readonly InputTrack rawMouseTrack = new InputTrack();
        private readonly uint started;
        private long nextOrder;
        private bool hasFirstKey;
        private uint firstKeyTime;
        private IntPtr keyboardHook;
        private IntPtr mouseHook;
        private bool windowFilter;
        private RawInputCapture rawCapture;

        public MacroMode Mode { get; private set; }
        public int Count { get { return SelectTrack(keyboardTrack, rawKeyboardTrack).Events.Count + SelectTrack(mouseTrack, rawMouseTrack).Events.Count; } }

        // 由安装钩子的界面线程读取新增事件，避免在钩子回调中操作控件。
        public MacroEvent GetEvent(int index)
        {
            if (Mode == MacroMode.Keyboard)
                return keyboardTrack.Events[index];
            if (Mode == MacroMode.Mouse)
                return SelectTrack(mouseTrack, rawMouseTrack).Events[index];
            return MergeEvents(SelectTrack(keyboardTrack, rawKeyboardTrack), SelectTrack(mouseTrack, rawMouseTrack)).ElementAt(index);
        }

        // 键盘编辑器读取自己的消息。桌面模式同时订阅两种Windows输入来源。
        public InputRecorder(MacroMode mode, IntPtr owner, int stopKey = WinInput.DefaultStopKey)
        {
            Mode = mode;
            this.owner = owner;
            this.stopKey = stopKey;
            keyboardCallback = ReadKeyboard;
            mouseCallback = ReadMouse;
            started = unchecked((uint)Environment.TickCount);
            if (mode == MacroMode.Keyboard)
            {
                Application.AddMessageFilter(this);
                windowFilter = true;
                return;
            }
            try
            {
                mouseHook = TryInstallHook(WinInput.MouseHook, mouseCallback);
                if (mode == MacroMode.Combined)
                    keyboardHook = TryInstallHook(WinInput.KeyboardHook, keyboardCallback);
                try { rawCapture = new RawInputCapture(mode == MacroMode.Combined, RecordRawMouse, RecordRawKeyboard); }
                catch (Win32Exception)
                {
                    if (mouseHook == IntPtr.Zero || (mode == MacroMode.Combined && keyboardHook == IntPtr.Zero))
                        throw;
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        // 结束录制并补齐仍在按住的输入，以便宏能安全循环。
        public List<MacroEvent> Finish()
        {
            Dispose();
            InputTrack keys = SelectTrack(keyboardTrack, rawKeyboardTrack);
            InputTrack mouse = SelectTrack(mouseTrack, rawMouseTrack);
            List<MacroEvent> events = MergeEvents(keys, mouse).ToList();
            uint current = unchecked((uint)Environment.TickCount);
            uint origin = Mode == MacroMode.Keyboard ? firstKeyTime : started;
            long at = Math.Max(Elapsed(current, origin), Math.Max(keys.LastTime, mouse.LastTime));
            Point position = Cursor.Position;
            foreach (MacroEvent entry in keys.Held.Concat(mouse.Held).OrderByDescending(entry => entry.RecordOrder))
                events.Add(entry.Release(at, position));
            keys.Held.Clear();
            mouse.Held.Clear();
            return events;
        }

        // 解除窗口消息过滤、设备订阅和低级钩子，窗口关闭时也可以安全调用。
        public void Dispose()
        {
            if (windowFilter)
            {
                Application.RemoveMessageFilter(this);
                windowFilter = false;
            }
            if (rawCapture != null)
            {
                rawCapture.Dispose();
                rawCapture = null;
            }
            if (keyboardHook != IntPtr.Zero)
            {
                WinInput.UnhookWindowsHookEx(keyboardHook);
                keyboardHook = IntPtr.Zero;
            }
            if (mouseHook != IntPtr.Zero)
            {
                WinInput.UnhookWindowsHookEx(mouseHook);
                mouseHook = IntPtr.Zero;
            }
        }

        // 钩子订阅失败时允许同设备改走独立的Raw Input路径。
        private static IntPtr TryInstallHook(int kind, WinInput.HookCallback callback)
        {
            try { return WinInput.InstallHook(kind, callback); }
            catch (Win32Exception) { return IntPtr.Zero; }
        }

        // 键盘宏直接读取送达编辑器的Windows消息，录制时避免按键触发窗口控件。
        public bool PreFilterMessage(ref Message message)
        {
            int kind = message.Msg;
            if ((kind != 0x0100 && kind != 0x0101 && kind != 0x0104 && kind != 0x0105) ||
                (message.HWnd != owner && !WinInput.IsChild(owner, message.HWnd)))
                return false;
            long details = message.LParam.ToInt64();
            uint scan = (uint)((details >> 16) & 255);
            bool extended = (details & 0x01000000) != 0;
            return CaptureKeyboard(new WinInput.KeyHookEvent
            {
                VirtualKey = WinInput.ResolveKey((uint)message.WParam.ToInt64(), scan, extended), ScanCode = scan,
                Flags = (extended ? WinInput.ExtendedKey : 0) | ((kind & 1) != 0 ? WinInput.KeyReleased : 0),
                Time = WinInput.GetMessageTime(), Extra = WinInput.GetMessageExtraInfo()
            });
        }

        // 联合模式以旁路方式记录，让目标窗口继续收到按键。
        private IntPtr ReadKeyboard(int code, IntPtr message, IntPtr details)
        {
            if (code == 0)
                CaptureKeyboard((WinInput.KeyHookEvent)Marshal.PtrToStructure(details, typeof(WinInput.KeyHookEvent)));
            return WinInput.CallNextHookEx(keyboardHook, code, message, details);
        }

        // 将窗口消息和低级回调统一写入主记录。
        private bool CaptureKeyboard(WinInput.KeyHookEvent key)
        {
            return RecordKeyboard(keyboardTrack, key);
        }

        // 排除当前停止键及本程序回放，其他功能键仍可正常录制。
        private bool RecordKeyboard(InputTrack track, WinInput.KeyHookEvent key)
        {
            if (key.Extra.ToInt64() == WinInput.SimulatedInputTag || key.VirtualKey == stopKey)
                return false;
            bool released = (key.Flags & WinInput.KeyReleased) != 0;
            if (Mode == MacroMode.Combined && !released && WinInput.GetForegroundWindow() == owner)
                return false;
            if (Mode == MacroMode.Keyboard && !hasFirstKey)
            {
                if (released)
                    return false;
                firstKeyTime = key.Time;
                hasFirstKey = true;
            }
            return SaveEvent(track, new MacroEvent
            {
                Kind = released ? EventKind.KeyUp : EventKind.KeyDown,
                Code = (int)key.VirtualKey, ScanCode = (int)key.ScanCode, Extended = (key.Flags & WinInput.ExtendedKey) != 0
            }, key.Time, Mode == MacroMode.Keyboard ? firstKeyTime : started);
        }

        // 为Raw Input按键保留独立候选时间线，避免同一操作被两次计入。
        private void RecordRawKeyboard(WinInput.KeyHookEvent key)
        {
            RecordKeyboard(rawKeyboardTrack, key);
        }

        // 解码屏幕坐标、按键与滚轮，同时让真实鼠标输入继续传递到目标应用。
        private IntPtr ReadMouse(int code, IntPtr message, IntPtr details)
        {
            if (code == 0)
            {
                var mouse = (WinInput.MouseHookEvent)Marshal.PtrToStructure(details, typeof(WinInput.MouseHookEvent));
                CaptureMouse(message.ToInt32(), mouse);
            }
            return WinInput.CallNextHookEx(mouseHook, code, message, details);
        }

        // 接收低级鼠标事件，保留屏幕位置并只忽略本程序回放。
        private void CaptureMouse(int message, WinInput.MouseHookEvent mouse)
        {
            if (mouse.Extra.ToInt64() == WinInput.SimulatedInputTag)
                return;
            var entry = new MacroEvent { X = mouse.Position.X, Y = mouse.Position.Y };
            if (DecodeMouse(message, mouse.WheelOrButton, entry))
                RecordMouse(mouseTrack, entry, mouse.Time);
        }

        // 将解码后的Raw Input鼠标事件写入备用轨。
        private void RecordRawMouse(MacroEvent entry, uint time)
        {
            RecordMouse(rawMouseTrack, entry, time);
        }

        // 停止按钮等应用内点击不进入录制，已记录的拖动仍允许结束。
        private void RecordMouse(InputTrack track, MacroEvent entry, uint time)
        {
            if (entry.Kind == EventKind.MouseUp || !WinInput.IsPointOnForegroundWindow(owner, new Point(entry.X, entry.Y)))
                SaveEvent(track, entry, time, started);
        }

        // 将窗口消息转为统一事件，滚轮幅度需要按有符号短整数解析。
        internal static bool DecodeMouse(int message, uint detail, MacroEvent entry)
        {
            int high = unchecked((short)(detail >> 16));
            switch (message)
            {
                case 0x0200: entry.Kind = EventKind.Move; return true;
                case 0x020A:
                case 0x020E:
                    entry.Kind = message == 0x020A ? EventKind.Wheel : EventKind.HorizontalWheel;
                    entry.Code = high;
                    return true;
                case 0x0201:
                case 0x0202: entry.Code = 1; break;
                case 0x0204:
                case 0x0205: entry.Code = 2; break;
                case 0x0207:
                case 0x0208: entry.Code = 3; break;
                case 0x020B:
                case 0x020C:
                    if (high != 1 && high != 2)
                        return false;
                    entry.Code = high + 3;
                    break;
                default: return false;
            }
            entry.Kind = message == 0x0201 || message == 0x0204 || message == 0x0207 || message == 0x020B
                ? EventKind.MouseDown : EventKind.MouseUp;
            return true;
        }

        // 以同一Windows计时基准处理时间戳并兼容32位计时回绕。
        private static long Elapsed(uint time, uint origin)
        {
            return Math.Max(0, unchecked((int)(time - origin)));
        }

        // 每种设备只从一个来源回放。低级钩子失去后续事件时优先保留覆盖更完整的Raw Input。
        private static InputTrack SelectTrack(InputTrack direct, InputTrack raw)
        {
            return direct.Events.Count == 0 || (raw.Events.Count > direct.Events.Count && raw.LastTime > direct.LastTime) ? raw : direct;
        }

        // 通过时间和原始到达顺序合并所选键鼠记录，同毫秒的按键与点击也有稳定顺序。
        private static IEnumerable<MacroEvent> MergeEvents(InputTrack keys, InputTrack mouse)
        {
            if (keys.Events.Count == 0)
                return mouse.Events;
            if (mouse.Events.Count == 0)
                return keys.Events;
            return keys.Events.Concat(mouse.Events).OrderBy(entry => entry.At).ThenBy(entry => entry.RecordOrder);
        }

        // 过滤录制前已按住的输入，保留自动重复及跨设备的实际接收顺序。
        private bool SaveEvent(InputTrack track, MacroEvent entry, uint time, uint origin)
        {
            if (entry.Kind == EventKind.MouseUp || entry.Kind == EventKind.KeyUp)
            {
                int index = track.Held.FindIndex(press => press.PressIdentity() == entry.PressIdentity());
                if (index < 0)
                    return false;
                track.Held.RemoveAt(index);
            }
            else if (entry.Kind == EventKind.MouseDown || entry.Kind == EventKind.KeyDown)
            {
                if (!track.Held.Any(press => press.PressIdentity() == entry.PressIdentity()))
                    track.Held.Add(entry);
            }
            entry.At = Math.Max(Elapsed(time, origin), track.LastTime);
            entry.RecordOrder = nextOrder++;
            track.Events.Add(entry);
            return true;
        }
    }

    public static class MacroPlayer
    {
        // 按相邻点击的实际时间安排节拍，系统暂停后也不会把积压的点击集中发送。
        public static void Click(int button, int count, int interval, int countdown, CancellationToken cancellation)
        {
            Stopwatch clock = Stopwatch.StartNew();
            long nextClick = countdown;
            for (int index = 0; index < count; index++)
            {
                WaitUntil(clock, nextClick, cancellation);
                WinInput.Click(button);
                nextClick = clock.ElapsedMilliseconds + interval;
            }
        }

        // 按录制时刻回放每轮，轮间等待从上一轮最后一条事件开始计算。
        public static void Play(SavedMacro macro, int count, int interval, int countdown, CancellationToken cancellation)
        {
            Stopwatch clock = Stopwatch.StartNew();
            Rectangle desktop = SystemInformation.VirtualScreen;
            long start = countdown;
            for (int index = 0; index < count; index++)
            {
                PlayOnce(macro.Events, desktop, clock, start, cancellation);
                start = clock.ElapsedMilliseconds + interval;
            }
        }

        // 跟踪每轮已发送的按键，结束或取消时以逆序释放，防止修饰键或鼠标卡住。
        private static void PlayOnce(List<MacroEvent> events, Rectangle desktop, Stopwatch clock, long start, CancellationToken cancellation)
        {
            var held = new List<MacroEvent>();
            try
            {
                foreach (MacroEvent entry in events)
                {
                    WaitUntil(clock, start + entry.At, cancellation);
                    WinInput.Send(entry, desktop, true);
                    if (entry.Kind == EventKind.KeyDown || entry.Kind == EventKind.MouseDown)
                    {
                        if (!held.Any(previous => previous.PressIdentity() == entry.PressIdentity()))
                            held.Add(entry);
                    }
                    else if (entry.Kind == EventKind.KeyUp || entry.Kind == EventKind.MouseUp)
                        held.RemoveAll(previous => previous.PressIdentity() == entry.PressIdentity());
                }
            }
            finally
            {
                for (int index = held.Count - 1; index >= 0; index--)
                {
                    try { WinInput.Send(held[index].Release(0, Point.Empty), desktop, false); }
                    catch (System.ComponentModel.Win32Exception) { }
                }
            }
        }

        // 使用单调计时器和可取消等待，最后几毫秒短暂让出线程以减小系统节拍误差。
        internal static void WaitUntil(Stopwatch clock, long target, CancellationToken cancellation)
        {
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                long remaining = target - clock.ElapsedMilliseconds;
                if (remaining <= 0)
                    return;
                if (remaining > 16)
                    cancellation.WaitHandle.WaitOne((int)Math.Min(remaining - 15, int.MaxValue));
                else
                    Thread.Yield();
            }
        }
    }
}
