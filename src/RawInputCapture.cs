// 文件名：RawInputCapture.cs
// 文件功能：通过Windows Raw Input接收鼠标和键盘设备消息。
// 文件用途：在桌面宏录制期间提供独立于低级钩子的输入来源。
using System;
using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MacroPad.Core
{
    internal sealed class RawInputCapture : NativeWindow, IDisposable
    {
        private const int RawInputMessage = 0x00FF;
        private const uint InputSink = 0x0100;
        private const uint Remove = 1;
        private const uint ReadInput = 0x10000003;
        private static readonly uint HeaderSize = (uint)Marshal.SizeOf(typeof(PacketHeader));
        private static readonly uint MouseSize = (uint)Marshal.SizeOf(typeof(MousePacket));
        private static readonly uint KeyboardSize = (uint)Marshal.SizeOf(typeof(KeyboardPacket));
        private readonly Action<MacroEvent, uint> mouseReceived;
        private readonly Action<WinInput.KeyHookEvent> keyReceived;
        private readonly bool keyboard;
        private IntPtr buffer;
        private bool registered;

        [StructLayout(LayoutKind.Sequential)]
        private struct DeviceRegistration
        {
            internal ushort Page;
            internal ushort Usage;
            internal uint Flags;
            internal IntPtr Window;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PacketHeader
        {
            internal uint Type;
            internal uint Size;
            internal IntPtr Device;
            internal IntPtr InputCode;
        }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        internal struct MousePacket
        {
            [FieldOffset(0)] internal ushort Flags;
            [FieldOffset(4)] internal ushort Buttons;
            [FieldOffset(6)] internal short ButtonData;
            [FieldOffset(12)] internal int X;
            [FieldOffset(16)] internal int Y;
            [FieldOffset(20)] internal uint Extra;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct KeyboardPacket
        {
            internal ushort ScanCode;
            internal ushort Flags;
            internal ushort Reserved;
            internal ushort VirtualKey;
            internal uint Message;
            internal uint Extra;
        }

        // 创建专收设备消息的窗口，只在本次录制期间订阅所需设备。
        internal RawInputCapture(bool keyboard, Action<MacroEvent, uint> mouseReceived, Action<WinInput.KeyHookEvent> keyReceived)
        {
            this.keyboard = keyboard;
            this.mouseReceived = mouseReceived;
            this.keyReceived = keyReceived;
            CreateHandle(new CreateParams { Caption = "MacroPad Raw Input", Parent = new IntPtr(-3) });
            try
            {
                buffer = Marshal.AllocHGlobal((int)(HeaderSize + MouseSize));
                if (!Register(InputSink, Handle))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows拒绝订阅键鼠设备消息。");
                registered = true;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        // 订阅或注销通用桌面设备。注销时Windows要求目标句柄为零。
        private bool Register(uint flags, IntPtr window)
        {
            var mouse = new DeviceRegistration { Page = 1, Usage = 2, Flags = flags, Window = window };
            var keys = new DeviceRegistration { Page = 1, Usage = 6, Flags = flags, Window = window };
            DeviceRegistration[] devices = keyboard ? new[] { mouse, keys } : new[] { mouse };
            return RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf(typeof(DeviceRegistration)));
        }

        // 读取原始数据后仍执行默认窗口处理，让Windows清理消息关联的数据。
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == RawInputMessage && buffer != IntPtr.Zero)
                ReadPacket(message.LParam);
            base.WndProc(ref message);
        }

        // 按本机指针宽度定位负载，并使用消息时间和屏幕坐标对齐两类事件。
        private void ReadPacket(IntPtr input)
        {
            uint size = HeaderSize + MouseSize;
            uint received = GetRawInputData(input, ReadInput, buffer, ref size, HeaderSize);
            if (received < HeaderSize || received == uint.MaxValue)
                return;
            int type = Marshal.ReadInt32(buffer);
            IntPtr payload = IntPtr.Add(buffer, (int)HeaderSize);
            uint time = WinInput.GetMessageTime();
            if (type == 0 && received >= HeaderSize + MouseSize)
            {
                var packet = (MousePacket)Marshal.PtrToStructure(payload, typeof(MousePacket));
                uint position = GetMessagePos();
                DecodeMouse(packet, new Point(unchecked((short)position), unchecked((short)(position >> 16))), time, mouseReceived);
            }
            else if (type == 1 && keyboard && received >= HeaderSize + KeyboardSize)
                DecodeKeyboard((KeyboardPacket)Marshal.PtrToStructure(payload, typeof(KeyboardPacket)), time, keyReceived);
        }

        // 先保存同一设备包的移动，再转换按钮和滚轮。坐标来自屏幕消息而非设备相对位移。
        internal static void DecodeMouse(MousePacket packet, Point position, uint time, Action<MacroEvent, uint> receive)
        {
            if (packet.Extra == WinInput.SimulatedInputTag)
                return;
            if (packet.X != 0 || packet.Y != 0 || (packet.Flags & 1) != 0)
                EmitMouse(EventKind.Move, 0, position, time, receive);
            for (int button = 1; packet.Buttons != 0 && button <= 5; button++)
            {
                int flag = 1 << ((button - 1) * 2);
                if ((packet.Buttons & flag) != 0)
                    EmitMouse(EventKind.MouseDown, button, position, time, receive);
                if ((packet.Buttons & (flag << 1)) != 0)
                    EmitMouse(EventKind.MouseUp, button, position, time, receive);
            }
            if ((packet.Buttons & 0x0400) != 0)
                EmitMouse(EventKind.Wheel, packet.ButtonData, position, time, receive);
            if ((packet.Buttons & 0x0800) != 0)
                EmitMouse(EventKind.HorizontalWheel, packet.ButtonData, position, time, receive);
        }

        // 将原始鼠标设备状态转成可直接加入备用录制时间线的事件。
        private static void EmitMouse(EventKind kind, int code, Point position, uint time, Action<MacroEvent, uint> receive)
        {
            receive(new MacroEvent { Kind = kind, Code = code, X = position.X, Y = position.Y }, time);
        }

        // 将原始键盘事件转换为统一输入，过滤硬件报告的溢出标记。
        internal static void DecodeKeyboard(KeyboardPacket packet, uint time, Action<WinInput.KeyHookEvent> receive)
        {
            if (packet.ScanCode == 255 || packet.VirtualKey == 0 || packet.VirtualKey >= 255)
                return;
            bool extended = (packet.Flags & 2) != 0;
            uint scan = (uint)(packet.ScanCode & 0x7F);
            receive(new WinInput.KeyHookEvent
            {
                VirtualKey = WinInput.ResolveKey(packet.VirtualKey, scan, extended), ScanCode = scan,
                Flags = (extended ? WinInput.ExtendedKey : 0) | ((packet.Flags & 1) != 0 ? WinInput.KeyReleased : 0),
                Time = time, Extra = new IntPtr((long)packet.Extra)
            });
        }

        // 结束录制时撤销订阅、销毁消息窗口并释放复用缓冲区。
        public void Dispose()
        {
            if (registered)
            {
                Register(Remove, IntPtr.Zero);
                registered = false;
            }
            if (Handle != IntPtr.Zero)
                DestroyHandle();
            if (buffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(buffer);
                buffer = IntPtr.Zero;
            }
        }

        // 注册后台键鼠消息，将设备输入送到当前进程的录制窗口。
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterRawInputDevices(DeviceRegistration[] devices, uint count, uint size);

        // 读取WM_INPUT携带的原生数据包。
        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetRawInputData(IntPtr input, uint command, IntPtr output, ref uint size, uint headerSize);

        // 获取消息排队时的鼠标屏幕坐标。
        [DllImport("user32.dll")]
        private static extern uint GetMessagePos();
    }
}
