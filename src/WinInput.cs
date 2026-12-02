// 文件名：WinInput.cs
// 文件功能：封装Windows输入钩子、全局停止键和模拟输入。
// 文件用途：供录制器、回放器和窗口共用，集中处理系统坐标和输入结构。
using System;
using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;

namespace MacroPad.Core
{
    public static class WinInput
    {
        public const int StopMessage = 0x812C;
        public const int DefaultStopKey = 0x77;
        private const int HotKeyMessage = 0x0312;
        private const uint NoRepeat = 0x4000;
        internal const int KeyboardHook = 13;
        internal const int MouseHook = 14;
        internal const uint ExtendedKey = 1;
        internal const uint KeyInjected = 0x10;
        internal const uint KeyReleased = 0x80;
        internal const uint SimulatedInputTag = 0x4D414352;
        internal delegate IntPtr HookCallback(int code, IntPtr message, IntPtr details);

        [StructLayout(LayoutKind.Sequential)]
        internal struct MouseHookEvent
        {
            internal Point Position;
            internal uint WheelOrButton;
            internal uint Flags;
            internal uint Time;
            internal IntPtr Extra;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct KeyHookEvent
        {
            internal uint VirtualKey;
            internal uint ScanCode;
            internal uint Flags;
            internal uint Time;
            internal IntPtr Extra;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeMouse
        {
            internal int X;
            internal int Y;
            internal uint WheelOrButton;
            internal uint Flags;
            internal uint Time;
            internal IntPtr Extra;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeKeyboard
        {
            internal ushort VirtualKey;
            internal ushort ScanCode;
            internal uint Flags;
            internal uint Time;
            internal IntPtr Extra;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct NativePayload
        {
            [FieldOffset(0)] internal NativeMouse Mouse;
            [FieldOffset(0)] internal NativeKeyboard Keyboard;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeInput
        {
            internal uint Type;
            internal NativePayload Payload;
        }

        private static readonly int InputSize = Marshal.SizeOf(typeof(NativeInput));

        // 恢复主窗口后排除点击停止按钮的交互，只在主窗口确实处于前台时检查命中位置。
        internal static bool IsPointOnForegroundWindow(IntPtr window, Point point)
        {
            return GetForegroundWindow() == window && GetAncestor(WindowFromPoint(point), 2) == window;
        }

        // 安装由窗口线程处理的低级钩子，两种录制都使用当前程序的模块句柄。
        internal static IntPtr InstallHook(int type, HookCallback callback)
        {
            IntPtr hook = SetWindowsHookEx(type, callback, GetModuleHandle(null), 0);
            if (hook == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows无法启动输入录制。");
            return hook;
        }

        public sealed class StopListener : IDisposable
        {
            private static int nextIdentifier;
            private readonly IntPtr window;
            private readonly int stopKey;
            private readonly HookCallback callback;
            private IntPtr hook;
            private int registeredModifiers;
            private bool posted;
            private bool stopKeyWasDown;
            public int Identifier { get; private set; }

            // 注册设定的停止键。回放包含同一键时保留物理监听以区分回放与真实输入。
            public StopListener(IntPtr window, int stopKey, bool replayIncludesStopKey)
            {
                this.window = window;
                this.stopKey = stopKey;
                Identifier = 0x1000 + (Interlocked.Increment(ref nextIdentifier) & 0x0FFF) * 8;
                callback = ReadStop;
                if (!replayIncludesStopKey)
                {
                    stopKeyWasDown = GetAsyncKeyState(stopKey) < 0;
                    // 回放可能正按着Ctrl、Shift或Alt。各组独立注册，避免一组被占用就失去全部停止路径。
                    for (int modifiers = 0; modifiers < 8; modifiers++)
                        if (RegisterHotKey(window, Identifier + modifiers, (uint)modifiers | NoRepeat, (uint)stopKey))
                            registeredModifiers |= 1 << modifiers;
                }
                try { hook = InstallHook(KeyboardHook, callback); }
                catch (Win32Exception)
                {
                    // 主窗口保留停止按钮。即使系统热键和钩子都不可用，用户仍可结束操作。
                }
            }

            // 两种停止通知共用窗口处理逻辑。标识符让上一次操作排队中的消息失效。
            public bool IsStopMessage(int message, int identifier)
            {
                int modifiers = identifier - Identifier;
                return (message == StopMessage && modifiers == 0) ||
                    (message == HotKeyMessage && modifiers >= 0 && modifiers < 8 && (registeredModifiers & (1 << modifiers)) != 0);
            }

            // 查询停止键的当前状态，操作开始前已按住时需要松开重按。
            public bool CheckStopKey()
            {
                return ObserveStopKey(GetAsyncKeyState(stopKey) < 0);
            }

            // 只识别按下沿，避免按住功能键时反复提交停止请求。
            private bool ObserveStopKey(bool down)
            {
                bool justPressed = down && !stopKeyWasDown;
                stopKeyWasDown = down;
                return justPressed;
            }

            // 钩子成功通知时拦截停止键，系统热键负责钩子未收到的事件。
            private IntPtr ReadStop(int code, IntPtr message, IntPtr details)
            {
                if (code == 0 && Marshal.ReadInt32(details) == stopKey)
                {
                    uint flags = unchecked((uint)Marshal.ReadInt32(details, 8));
                    if ((flags & KeyInjected) == 0)
                    {
                        if (!posted && (flags & KeyReleased) == 0)
                            posted = PostMessage(window, StopMessage, new IntPtr(Identifier), IntPtr.Zero);
                        if (posted)
                            return new IntPtr(1);
                    }
                }
                return CallNextHookEx(hook, code, message, details);
            }

            // 任务结束后撤销本次成功的注册及物理键监听，允许再次开始任务。
            public void Dispose()
            {
                if (hook != IntPtr.Zero)
                {
                    UnhookWindowsHookEx(hook);
                    hook = IntPtr.Zero;
                }
                for (int modifiers = 0; modifiers < 8; modifiers++)
                    if ((registeredModifiers & (1 << modifiers)) != 0)
                        UnregisterHotKey(window, Identifier + modifiers);
                registeredModifiers = 0;
            }
        }

        // 生成鼠标按下或释放事件，附带侧键编号以复用同一条回放路径。
        internal static NativeMouseCommand MouseButtonCommand(int button, bool release)
        {
            switch (button)
            {
                case 1: return new NativeMouseCommand(release ? 0x04u : 0x02u, 0);
                case 2: return new NativeMouseCommand(release ? 0x10u : 0x08u, 0);
                case 3: return new NativeMouseCommand(release ? 0x40u : 0x20u, 0);
                case 4: return new NativeMouseCommand(release ? 0x100u : 0x80u, 1);
                case 5: return new NativeMouseCommand(release ? 0x100u : 0x80u, 2);
                default: throw new ArgumentOutOfRangeException("button");
            }
        }

        internal struct NativeMouseCommand
        {
            internal uint Flags;
            internal uint Value;

            // 保存可直接交给SendInput的鼠标标志和附加值。
            internal NativeMouseCommand(uint flags, uint value)
            {
                Flags = flags;
                Value = value;
            }
        }

        // 取像素中心对应的绝对坐标，兼容虚拟桌面原点为负数的显示器布局。
        internal static int Normalize(int coordinate, int origin, int size)
        {
            long offset = Math.Max(0L, Math.Min(size - 1L, (long)coordinate - origin));
            return (int)((offset * 65536L + 32768L) / size);
        }

        // 从物理屏幕坐标生成绝对移动事件，回放移动时保留事件粒度。
        private static NativeInput Move(Point position, Rectangle desktop)
        {
            return new NativeInput
            {
                Payload = new NativePayload
                {
                    Mouse = new NativeMouse
                    {
                        X = Normalize(position.X, desktop.Left, desktop.Width),
                        Y = Normalize(position.Y, desktop.Top, desktop.Height),
                        Flags = 0xE001, Extra = new IntPtr(SimulatedInputTag)
                    }
                }
            };
        }

        // 创建鼠标按键或滚轮输入，位置由同批的移动事件定位。
        private static NativeInput Mouse(NativeMouseCommand command)
        {
            return new NativeInput
            {
                Payload = new NativePayload
                {
                    Mouse = new NativeMouse { Flags = command.Flags, WheelOrButton = command.Value, Extra = new IntPtr(SimulatedInputTag) }
                }
            };
        }

        // 将选择的键映射成当前键盘布局的扫描码，单独处理小键盘Enter。
        public static MacroEvent CreateKeyboardPress(int code, bool keypadEnter)
        {
            uint mapped = keypadEnter ? 0xE01Cu : MapVirtualKey((uint)code, 4);
            return new MacroEvent { Kind = EventKind.KeyDown, Code = code, ScanCode = (int)(mapped & 255), Extended = (mapped >> 8) == 0xE0 };
        }

        // 用扫描码区分窗口消息和原始输入中的左右修饰键，其他键沿用Windows给出的虚拟键码。
        internal static uint ResolveKey(uint code, uint scan, bool extended)
        {
            if (scan == 0 || (code != 0x10 && code != 0x11 && code != 0x12))
                return code;
            uint mapped = MapVirtualKey(scan | (extended ? 0xE000u : 0u), 3);
            return mapped != 0 ? mapped : code;
        }

        // 以实际发送的扫描码识别物理键，处理虚拟键不同但映射到同一物理键的情况。
        internal static int KeyboardIdentity(MacroEvent entry)
        {
            return UseScanCode(entry) ? 0x10000 | entry.ScanCode | (entry.Extended ? 0x100 : 0) : entry.Code;
        }

        // 普通键沿用硬件扫描码，Pause和PrintScreen走Windows的虚拟键路径。
        private static bool UseScanCode(MacroEvent entry)
        {
            return entry.ScanCode > 0 && entry.ScanCode <= 255 && entry.Code != 0x13 && entry.Code != 0x2C;
        }

        // 将记录的物理键转成可回放的输入，特殊键使用Windows虚拟键码。
        private static NativeInput Keyboard(MacroEvent entry)
        {
            bool useScanCode = UseScanCode(entry);
            return new NativeInput
            {
                Type = 1,
                Payload = new NativePayload
                {
                    Keyboard = new NativeKeyboard
                    {
                        VirtualKey = (ushort)(useScanCode ? 0 : entry.Code),
                        ScanCode = (ushort)(useScanCode ? entry.ScanCode : 0),
                        Flags = (entry.Extended ? 1u : 0u) | (entry.Kind == EventKind.KeyUp ? 2u : 0u) | (useScanCode ? 8u : 0u),
                        Extra = new IntPtr(SimulatedInputTag)
                    }
                }
            };
        }

        // 模拟当前位置的一次连点，遇到部分发送时补发释放以免按键卡住。
        internal static void Click(int button)
        {
            NativeInput release = Mouse(MouseButtonCommand(button, true));
            NativeInput[] inputs = { Mouse(MouseButtonCommand(button, false)), release };
            uint sent = SendInput((uint)inputs.Length, inputs, InputSize);
            if (sent == 2)
                return;
            int error = Marshal.GetLastWin32Error();
            if (sent == 1)
                SendInput(1, new[] { release }, InputSize);
            throw InputError(error);
        }

        // 模拟一个录制事件，鼠标点击和滚轮先定位到事件发生的屏幕坐标。
        internal static void Send(MacroEvent entry, Rectangle desktop, bool reposition)
        {
            NativeInput[] inputs;
            switch (entry.Kind)
            {
                case EventKind.KeyDown:
                case EventKind.KeyUp:
                    inputs = new[] { Keyboard(entry) };
                    break;
                case EventKind.Move:
                    inputs = new[] { Move(new Point(entry.X, entry.Y), desktop) };
                    break;
                default:
                    NativeMouseCommand command = entry.Kind == EventKind.Wheel || entry.Kind == EventKind.HorizontalWheel
                        ? new NativeMouseCommand(entry.Kind == EventKind.Wheel ? 0x0800u : 0x1000u, unchecked((uint)entry.Code))
                        : MouseButtonCommand(entry.Code, entry.Kind == EventKind.MouseUp);
                    inputs = reposition
                        ? new[] { Move(new Point(entry.X, entry.Y), desktop), Mouse(command) }
                        : new[] { Mouse(command) };
                    break;
            }
            if (SendInput((uint)inputs.Length, inputs, InputSize) != inputs.Length)
                throw InputError(Marshal.GetLastWin32Error());
        }

        // 保留系统错误码，并提示用户检查当前目标窗口是否接受输入。
        private static Win32Exception InputError(int error)
        {
            return new Win32Exception(error, "Windows拒绝发送输入。请检查目标窗口权限、桌面状态和输入方式。");
        }

        // 安装全桌面的低级输入钩子，供录制和停止键使用。
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int type, HookCallback callback, IntPtr module, uint thread);

        // 取得应用模块句柄，供Windows识别低级钩子的安装方。
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string name);

        // 在任务结束时移除已安装的输入钩子。
        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool UnhookWindowsHookEx(IntPtr hook);

        // 将未拦截的事件交给下一个钩子或目标应用。
        [DllImport("user32.dll")]
        internal static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr details);

        // 确定键盘录制的编辑窗是否仍在前台。
        [DllImport("user32.dll")]
        internal static extern IntPtr GetForegroundWindow();

        // 判断按键消息是否发给当前编辑器内的子控件。
        [DllImport("user32.dll")]
        internal static extern bool IsChild(IntPtr parent, IntPtr window);

        // 读取正在处理的原始输入或窗口按键消息的系统时间。
        [DllImport("user32.dll")]
        internal static extern uint GetMessageTime();

        // 在普通键盘消息中识别本应用通过SendInput发送的事件。
        [DllImport("user32.dll")]
        internal static extern IntPtr GetMessageExtraInfo();

        // 查找屏幕点下可接收点击的窗口，用于排除应用自身界面。
        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(Point point);

        // 从停止按钮之类的子控件找到主窗口。
        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr window, uint flags);

        // 异步通知界面线程停止，保持系统回调短小。
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool PostMessage(IntPtr window, int message, IntPtr first, IntPtr second);

        // 注册由Windows独立投递的WM_HOTKEY，低级钩子掉线时仍可停止。
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr window, int identifier, uint modifiers, uint key);

        // 释放本轮任务占用的系统热键。
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr window, int identifier);

        // 读取按键当前是否按住，作为系统热键及钩子的备用路径。
        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int key);


        // 获取当前键盘布局中的扩展扫描码，供替换按键时使用。
        [DllImport("user32.dll", EntryPoint = "MapVirtualKeyW")]
        private static extern uint MapVirtualKey(uint code, uint mapping);

        // 批量发送同一步所需的鼠标或键盘输入，保留事件顺序。
        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint count, NativeInput[] inputs, int size);
    }
}
