using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace AudioPrioritySwitcher
{
    internal static class DeviceAvailabilityPolicy
    {
        public static bool IsAvailable(AudioDeviceInfo device, bool darkrimOnline)
        {
            if (device == null || !device.IsActive)
            {
                return false;
            }

            if (device.Name.StartsWith(
                    "DARKRIM SHADOW",
                    StringComparison.CurrentCultureIgnoreCase)
                && !darkrimOnline)
            {
                return false;
            }

            return true;
        }
    }

    internal sealed class WirelessStateChangedEventArgs : EventArgs
    {
        public bool IsOnline { get; private set; }
        public string Reason { get; private set; }

        public WirelessStateChangedEventArgs(bool isOnline, string reason)
        {
            IsOnline = isOnline;
            Reason = reason;
        }
    }

    internal sealed class DarkrimWirelessMonitor : NativeWindow, IDisposable
    {
        private const int WM_INPUT = 0x00FF;
        private const uint RID_INPUT = 0x10000003;
        private const uint RIDI_DEVICENAME = 0x20000007;
        private const uint RIM_TYPEHID = 2;
        private const uint RIDEV_INPUTSINK = 0x00000100;
        private static readonly IntPtr HwndMessage = new IntPtr(-3);

        private bool _started;
        private bool _isOnline;
        private string _lastReason;

        public event EventHandler<WirelessStateChangedEventArgs> StateChanged;

        public bool IsOnline
        {
            get { return _isOnline; }
        }

        public string LastReason
        {
            get { return _lastReason; }
        }

        public DarkrimWirelessMonitor()
        {
            _isOnline = LoadPersistedState();
            _lastReason = "启动状态";
        }

        public void Start()
        {
            if (_started)
            {
                return;
            }

            CreateHandle(new CreateParams
            {
                Caption = "AudioPrioritySwitcher.DarkrimWirelessMonitor",
                Parent = HwndMessage
            });

            var devices = new RAWINPUTDEVICE[]
            {
                new RAWINPUTDEVICE
                {
                    UsagePage = 0xFF02,
                    Usage = 0x0002,
                    Flags = RIDEV_INPUTSINK,
                    Target = Handle
                }
            };

            if (!RegisterRawInputDevices(
                devices,
                (uint)devices.Length,
                (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICE))))
            {
                int error = Marshal.GetLastWin32Error();
                Logger.Error(
                    "注册 DARKRIM 无线状态监听失败，错误码：" + error,
                    null);
                DestroyHandle();
                return;
            }

            _started = true;
            Logger.Info("DARKRIM 无线状态监听已启动。初始状态："
                + (_isOnline ? "在线" : "关闭"));
        }

        public void Dispose()
        {
            if (_started)
            {
                DestroyHandle();
                _started = false;
            }
        }

        public static bool TryDecodeReport(
            byte[] data,
            out bool isOnline,
            out string reason)
        {
            isOnline = false;
            reason = null;

            if (data == null || data.Length < 65 || data[0] != 0x00)
            {
                return false;
            }

            // The first packet uses a compact "JL" vendor event.
            if (data[1] == 0x4A && data[2] == 0x4C)
            {
                if (data[6] == 0x04)
                {
                    isOnline = false;
                    reason = "JL event 04";
                    return true;
                }
                if (data[6] == 0x06)
                {
                    isOnline = true;
                    reason = "JL event 06";
                    return true;
                }
            }

            // The status packet contains 00 for online and 01 for powered off.
            if (data[1] == 0xFE
                && data[3] == 0x11
                && data[8] == 0x03
                && data[9] == 0x00
                && data[10] == 0x04
                && data[11] == 0x01)
            {
                if (data[12] == 0x01)
                {
                    isOnline = false;
                    reason = "status 01";
                    return true;
                }
                if (data[12] == 0x00)
                {
                    isOnline = true;
                    reason = "status 00";
                    return true;
                }
            }

            return false;
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == WM_INPUT)
            {
                ReadRawInput(message.LParam);
            }
            base.WndProc(ref message);
        }

        private void ReadRawInput(IntPtr rawInputHandle)
        {
            try
            {
                uint size = 0;
                uint headerSize = (uint)Marshal.SizeOf(typeof(RAWINPUTHEADER));
                GetRawInputData(rawInputHandle, RID_INPUT, IntPtr.Zero, ref size, headerSize);
                if (size == 0)
                {
                    return;
                }

                IntPtr buffer = Marshal.AllocHGlobal((int)size);
                try
                {
                    uint read = GetRawInputData(
                        rawInputHandle,
                        RID_INPUT,
                        buffer,
                        ref size,
                        headerSize);
                    if (read == uint.MaxValue || read == 0)
                    {
                        return;
                    }

                    var header = (RAWINPUTHEADER)Marshal.PtrToStructure(
                        buffer,
                        typeof(RAWINPUTHEADER));
                    if (header.Type != RIM_TYPEHID)
                    {
                        return;
                    }

                    string devicePath = GetDevicePath(header.Device);
                    if (string.IsNullOrEmpty(devicePath)
                        || devicePath.IndexOf(
                            "vid_3654&pid_6901&mi_03",
                            StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        return;
                    }

                    IntPtr hidPointer = new IntPtr(
                        buffer.ToInt64() + Marshal.SizeOf(typeof(RAWINPUTHEADER)));
                    var hid = (RAWHID)Marshal.PtrToStructure(
                        hidPointer,
                        typeof(RAWHID));
                    int dataLength = checked((int)(hid.SizeHid * hid.Count));
                    if (dataLength <= 0)
                    {
                        return;
                    }

                    byte[] data = new byte[dataLength];
                    Marshal.Copy(
                        new IntPtr(hidPointer.ToInt64() + Marshal.SizeOf(typeof(RAWHID))),
                        data,
                        0,
                        dataLength);

                    bool isOnline;
                    string reason;
                    if (!TryDecodeReport(data, out isOnline, out reason))
                    {
                        return;
                    }

                    ApplyState(isOnline, reason);
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            catch (Exception ex)
            {
                Logger.Error("处理 DARKRIM 无线状态报文失败", ex);
            }
        }

        private void ApplyState(bool isOnline, string reason)
        {
            _lastReason = reason;
            PersistState(isOnline);

            if (_isOnline == isOnline)
            {
                return;
            }

            _isOnline = isOnline;
            Logger.Info(string.Format(
                "DARKRIM 无线状态变更：{0}（{1}）",
                isOnline ? "在线" : "关闭",
                reason));

            EventHandler<WirelessStateChangedEventArgs> handler = StateChanged;
            if (handler != null)
            {
                handler(this, new WirelessStateChangedEventArgs(isOnline, reason));
            }
        }

        private static string StatePath
        {
            get { return Path.Combine(Logger.DataDirectory, "darkrim-link-state.txt"); }
        }

        private static bool LoadPersistedState()
        {
            try
            {
                if (File.Exists(StatePath))
                {
                    string value = File.ReadAllText(StatePath, Encoding.UTF8).Trim();
                    return !string.Equals(value, "offline", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch
            {
            }
            return true;
        }

        private static void PersistState(bool isOnline)
        {
            try
            {
                File.WriteAllText(
                    StatePath,
                    isOnline ? "online" : "offline",
                    new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Logger.Error("保存 DARKRIM 无线状态失败", ex);
            }
        }

        private static string GetDevicePath(IntPtr device)
        {
            uint charCount = 0;
            GetRawInputDeviceInfo(device, RIDI_DEVICENAME, IntPtr.Zero, ref charCount);
            if (charCount == 0)
            {
                return null;
            }

            IntPtr buffer = Marshal.AllocHGlobal((int)charCount * 2);
            try
            {
                uint result = GetRawInputDeviceInfo(
                    device,
                    RIDI_DEVICENAME,
                    buffer,
                    ref charCount);
                return result == uint.MaxValue
                    ? null
                    : Marshal.PtrToStringUni(buffer);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICE
        {
            public ushort UsagePage;
            public ushort Usage;
            public uint Flags;
            public IntPtr Target;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTHEADER
        {
            public uint Type;
            public uint Size;
            public IntPtr Device;
            public IntPtr WParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWHID
        {
            public uint SizeHid;
            public uint Count;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterRawInputDevices(
            RAWINPUTDEVICE[] devices,
            uint deviceCount,
            uint structureSize);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetRawInputData(
            IntPtr rawInput,
            uint command,
            IntPtr data,
            ref uint size,
            uint headerSize);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetRawInputDeviceInfo(
            IntPtr device,
            uint command,
            IntPtr data,
            ref uint size);
    }
}
