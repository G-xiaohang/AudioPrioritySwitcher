using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Xml.Serialization;
using Microsoft.Win32;
using Timer = System.Windows.Forms.Timer;

namespace AudioPrioritySwitcher
{
    internal static class Program
    {
        private const string MutexName = "Local\\AudioPrioritySwitcher.SingleInstance";

        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length > 0 && string.Equals(args[0], "--diagnose", StringComparison.OrdinalIgnoreCase))
            {
                return RunDiagnostics(args);
            }
            if (args.Length > 1 && string.Equals(args[0], "--set-default", StringComparison.OrdinalIgnoreCase))
            {
                return RunSetDefault(args);
            }
            if (args.Length > 1 && string.Equals(args[0], "--install-defaults", StringComparison.OrdinalIgnoreCase))
            {
                return RunInstallDefaults(args);
            }
            if (args.Length > 1 && string.Equals(args[0], "--screenshot", StringComparison.OrdinalIgnoreCase))
            {
                return RunScreenshot(args[1]);
            }
            if (args.Length > 0 && string.Equals(args[0], "--test-darkrim", StringComparison.OrdinalIgnoreCase))
            {
                return RunDarkrimDecoderTest();
            }

            bool createdNew;
            using (var mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    MessageBox.Show(
                        "音频输出优先级切换已在运行。\r\n请从任务栏右下角的托盘图标打开设置。",
                        "音频输出优先级",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                    return 0;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                try
                {
                    using (var context = new TrayApplicationContext())
                    {
                        Application.Run(context);
                    }
                }
                catch (Exception ex)
                {
                    Logger.Error("程序未处理异常", ex);
                    MessageBox.Show(
                        "程序遇到错误，已写入日志。\r\n\r\n" + ex.Message,
                        "音频输出优先级",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                }
            }

            return 0;
        }

        private static int RunDiagnostics(string[] args)
        {
            var report = new StringBuilder();
            report.AppendLine("Audio Priority Switcher diagnostics");
            report.AppendLine("Time: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            report.AppendLine("OS: " + Environment.OSVersion);
            report.AppendLine("App: " + Application.ExecutablePath);
            report.AppendLine();

            try
            {
                var audio = new AudioService();
                report.Append(audio.CreateDiagnosticReport());

                if (args.Length > 1 && string.Equals(args[1], "--test-current", StringComparison.OrdinalIgnoreCase))
                {
                    string current = audio.GetDefaultEndpointId(ERole.Console);
                    string error = null;
                    bool success = !string.IsNullOrEmpty(current)
                        && audio.SetDefaultForAllRoles(current, out error);
                    report.AppendLine();
                    report.AppendLine("Self-test setting current device as default: " + (success ? "PASS" : "FAIL"));
                    if (!success)
                    {
                        report.AppendLine("Error: " + error);
                    }
                }
            }
            catch (Exception ex)
            {
                report.AppendLine("Diagnostics error: " + ex);
            }

            string outputPath = null;
            if (args.Length > 1 && !string.Equals(args[1], "--test-current", StringComparison.OrdinalIgnoreCase))
            {
                outputPath = args[1];
            }
            else if (args.Length > 2)
            {
                outputPath = args[2];
            }

            if (!string.IsNullOrEmpty(outputPath))
            {
                try
                {
                    File.WriteAllText(outputPath, report.ToString(), new UTF8Encoding(true));
                }
                catch
                {
                }
            }

            WriteConsole(report.ToString());
            return 0;
        }

        private static int RunSetDefault(string[] args)
        {
            string endpointId = args[1];
            string error = null;
            bool success;

            try
            {
                var audio = new AudioService();
                success = audio.SetDefaultForAllRoles(endpointId, out error);
            }
            catch (Exception ex)
            {
                success = false;
                error = ex.ToString();
            }

            string report = success
                ? "PASS " + endpointId + Environment.NewLine
                : "FAIL " + endpointId + Environment.NewLine + error + Environment.NewLine;

            if (args.Length > 2)
            {
                try
                {
                    File.WriteAllText(args[2], report, new UTF8Encoding(true));
                }
                catch
                {
                }
            }

            WriteConsole(report);
            return success ? 0 : 1;
        }

        private static int RunInstallDefaults(string[] args)
        {
            var report = new StringBuilder();
            try
            {
                var audio = new AudioService();
                List<AudioDeviceInfo> devices = audio.GetRenderEndpoints();
                var byId = new Dictionary<string, AudioDeviceInfo>(StringComparer.OrdinalIgnoreCase);
                foreach (AudioDeviceInfo device in devices)
                {
                    byId[device.Id] = device;
                }

                var config = new AppConfig
                {
                    Enabled = true,
                    StartWithWindows = true
                };

                for (int i = 1; i < args.Length; i++)
                {
                    AudioDeviceInfo device;
                    if (!byId.TryGetValue(args[i], out device))
                    {
                        report.AppendLine("NOT_FOUND " + args[i]);
                        continue;
                    }

                    config.Priorities.Add(new PriorityDevice(device.Id, device.Name));
                    report.AppendLine("ADDED " + device.Name + " | " + device.Id);
                }

                if (config.Priorities.Count == 0)
                {
                    report.AppendLine("FAIL no valid devices");
                    WriteConsole(report.ToString());
                    return 1;
                }

                ConfigStore.Save(config);
                try
                {
                    ConfigStore.SetStartup(true);
                }
                catch (Exception startupException)
                {
                    report.AppendLine("WARNING startup entry was not updated: " + startupException.Message);
                }
                report.AppendLine("SAVED " + ConfigStore.ConfigPath);
                report.AppendLine("PASS");
                WriteConsole(report.ToString());
                return 0;
            }
            catch (Exception ex)
            {
                report.AppendLine("FAIL");
                report.AppendLine(ex.ToString());
                WriteConsole(report.ToString());
                return 1;
            }
        }

        private static void WriteConsole(string text)
        {
            try
            {
                Console.OutputEncoding = Encoding.UTF8;
                Console.Write(text);
            }
            catch
            {
            }
        }

        private static int RunScreenshot(string path)
        {
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (var form = new SettingsForm(new AudioService(), ConfigStore.Load()))
                {
                    form.Show();
                    for (int i = 0; i < 8; i++)
                    {
                        Application.DoEvents();
                        Thread.Sleep(40);
                    }

                    using (var bitmap = new Bitmap(form.Width, form.Height))
                    {
                        form.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
                        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                    }
                    form.Close();
                }
                return 0;
            }
            catch
            {
                return 1;
            }
        }

        private static int RunDarkrimDecoderTest()
        {
            var cases = new[]
            {
                new
                {
                    Name = "off-JL",
                    Data = MakeHidReport(0x00, 0x4A, 0x4C, 0x00, 0x00, 0x00, 0x04,
                        0x03, 0x01, 0x02, 0x01, 0xED),
                    Expected = false
                },
                new
                {
                    Name = "off-status",
                    Data = MakeHidReport(0x00, 0xFE, 0x00, 0x11, 0x00, 0x03, 0x00,
                        0x00, 0x03, 0x00, 0x04, 0x01, 0x01, 0x98, 0xDA),
                    Expected = false
                },
                new
                {
                    Name = "on-JL",
                    Data = MakeHidReport(0x00, 0x4A, 0x4C, 0x00, 0x00, 0x00, 0x06,
                        0x03, 0x02, 0x02, 0x01, 0x03, 0x01, 0xED),
                    Expected = true
                },
                new
                {
                    Name = "on-status",
                    Data = MakeHidReport(0x00, 0xFE, 0x00, 0x11, 0x00, 0x03, 0x00,
                        0x00, 0x03, 0x00, 0x04, 0x01, 0x00, 0x88, 0xFB),
                    Expected = true
                }
            };

            foreach (var testCase in cases)
            {
                bool actual;
                string reason;
                bool decoded = DarkrimWirelessMonitor.TryDecodeReport(
                    testCase.Data,
                    out actual,
                    out reason);
                if (!decoded || actual != testCase.Expected)
                {
                    WriteConsole("FAIL " + testCase.Name + " actual=" + actual + " reason=" + reason);
                    return 1;
                }
            }

            var darkrim = new AudioDeviceInfo
            {
                Name = "DARKRIM SHADOW · 扬声器",
                State = DeviceState.Active
            };
            var ag274 = new AudioDeviceInfo
            {
                Name = "AMD High Definition Audio Device · AG274US4R6B",
                State = DeviceState.Active
            };

            if (DeviceAvailabilityPolicy.IsAvailable(darkrim, false)
                || !DeviceAvailabilityPolicy.IsAvailable(darkrim, true)
                || !DeviceAvailabilityPolicy.IsAvailable(ag274, false))
            {
                WriteConsole("FAIL offline priority policy");
                return 1;
            }

            WriteConsole("PASS DARKRIM HID decoder and offline policy");
            return 0;
        }

        private static byte[] MakeHidReport(params byte[] prefix)
        {
            byte[] report = new byte[65];
            Array.Copy(prefix, report, prefix.Length);
            return report;
        }
    }

    internal static class Logger
    {
        private static readonly object SyncRoot = new object();
        private static string _dataDirectory;

        public static string DataDirectory
        {
            get
            {
                lock (SyncRoot)
                {
                    if (!string.IsNullOrEmpty(_dataDirectory))
                    {
                        return _dataDirectory;
                    }

                    string portableDirectory = Path.Combine(
                        Path.GetDirectoryName(Application.ExecutablePath),
                        "AudioPrioritySwitcher.data");
                    if (Directory.Exists(portableDirectory))
                    {
                        _dataDirectory = portableDirectory;
                        return _dataDirectory;
                    }

                    string localDirectory = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "AudioPrioritySwitcher");

                    try
                    {
                        Directory.CreateDirectory(localDirectory);
                        _dataDirectory = localDirectory;
                    }
                    catch
                    {
                        Directory.CreateDirectory(portableDirectory);
                        _dataDirectory = portableDirectory;
                    }

                    return _dataDirectory;
                }
            }
        }

        public static string LogPath
        {
            get { return Path.Combine(DataDirectory, "switch.log"); }
        }

        public static void Info(string message)
        {
            Write("INFO", message);
        }

        public static void Error(string message, Exception exception)
        {
            string detail = message;
            if (exception != null)
            {
                detail += Environment.NewLine + exception;
            }
            Write("ERROR", detail);
        }

        public static void OpenLog()
        {
            try
            {
                if (!File.Exists(LogPath))
                {
                    File.WriteAllText(LogPath, "尚无日志记录。" + Environment.NewLine, new UTF8Encoding(true));
                }
                Process.Start("notepad.exe", "\"" + LogPath + "\"");
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "无法打开日志：" + ex.Message,
                    "音频输出优先级",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }

        private static void Write(string level, string message)
        {
            try
            {
                lock (SyncRoot)
                {
                    string line = string.Format(
                        "[{0:yyyy-MM-dd HH:mm:ss}] [{1}] {2}{3}",
                        DateTime.Now,
                        level,
                        message,
                        Environment.NewLine);
                    File.AppendAllText(LogPath, line, new UTF8Encoding(true));
                }
            }
            catch
            {
            }
        }
    }

    [XmlRoot("AudioPrioritySwitcher")]
    public sealed class AppConfig
    {
        [XmlArray("Priorities")]
        [XmlArrayItem("Device")]
        public List<PriorityDevice> Priorities { get; set; }

        [XmlElement]
        public bool Enabled { get; set; }

        [XmlElement]
        public bool StartWithWindows { get; set; }

        public AppConfig()
        {
            Priorities = new List<PriorityDevice>();
            Enabled = true;
            StartWithWindows = true;
        }

        public AppConfig Clone()
        {
            var clone = new AppConfig
            {
                Enabled = Enabled,
                StartWithWindows = StartWithWindows,
                Priorities = new List<PriorityDevice>()
            };

            foreach (PriorityDevice device in Priorities)
            {
                clone.Priorities.Add(new PriorityDevice(device.Id, device.Name));
            }

            return clone;
        }
    }

    public sealed class PriorityDevice
    {
        [XmlAttribute]
        public string Id { get; set; }

        [XmlAttribute]
        public string Name { get; set; }

        public PriorityDevice()
        {
        }

        public PriorityDevice(string id, string name)
        {
            Id = id;
            Name = name;
        }
    }

    internal static class ConfigStore
    {
        private const string RunValueName = "AudioPrioritySwitcher";

        public static string ConfigPath
        {
            get { return Path.Combine(Logger.DataDirectory, "config.xml"); }
        }

        public static AppConfig Load()
        {
            try
            {
                if (!File.Exists(ConfigPath))
                {
                    return new AppConfig();
                }

                var serializer = new XmlSerializer(typeof(AppConfig));
                using (var stream = File.OpenRead(ConfigPath))
                {
                    var config = (AppConfig)serializer.Deserialize(stream);
                    if (config == null)
                    {
                        return new AppConfig();
                    }
                    if (config.Priorities == null)
                    {
                        config.Priorities = new List<PriorityDevice>();
                    }
                    return config;
                }
            }
            catch (Exception ex)
            {
                Logger.Error("读取配置失败，将使用空配置", ex);
                return new AppConfig();
            }
        }

        public static void Save(AppConfig config)
        {
            var serializer = new XmlSerializer(typeof(AppConfig));
            string tempPath = ConfigPath + ".tmp";

            using (var stream = File.Create(tempPath))
            {
                serializer.Serialize(stream, config);
            }

            if (File.Exists(ConfigPath))
            {
                if (File.Exists(ConfigPath + ".bak"))
                {
                    File.Delete(ConfigPath + ".bak");
                }
                File.Replace(tempPath, ConfigPath, ConfigPath + ".bak", true);
            }
            else
            {
                File.Move(tempPath, ConfigPath);
            }
        }

        public static bool IsStartupEnabled()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run",
                false))
            {
                return key != null && key.GetValue(RunValueName) != null;
            }
        }

        public static void SetStartup(bool enabled)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run",
                true))
            {
                if (key == null)
                {
                    throw new InvalidOperationException("无法打开当前用户的启动项设置。");
                }

                if (enabled)
                {
                    key.SetValue(
                        RunValueName,
                        "\"" + Application.ExecutablePath + "\" --startup",
                        RegistryValueKind.String);
                }
                else
                {
                    key.DeleteValue(RunValueName, false);
                }
            }
        }
    }

    internal sealed class AudioDeviceInfo
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public DeviceState State { get; set; }
        public bool IsCurrentDefault { get; set; }
        public bool IsCurrentCommunicationDefault { get; set; }

        public bool IsActive
        {
            get { return State == DeviceState.Active; }
        }

        public string StateText
        {
            get
            {
                switch (State)
                {
                    case DeviceState.Active:
                        return "可用";
                    case DeviceState.Disabled:
                        return "已禁用";
                    case DeviceState.NotPresent:
                        return "未连接";
                    case DeviceState.Unplugged:
                        return "已拔出";
                    default:
                        return State.ToString();
                }
            }
        }
    }

    internal sealed class AudioService
    {
        private const string RenderRoot =
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render";

        public List<AudioDeviceInfo> GetRenderEndpoints()
        {
            var result = new List<AudioDeviceInfo>();
            string defaultPlaybackId = GetDefaultEndpointId(ERole.Console);
            string defaultCommunicationId = GetDefaultEndpointId(ERole.Communications);

            object enumeratorObject = null;
            IMMDeviceEnumerator enumerator = null;
            IMMDeviceCollection collection = null;

            try
            {
                enumeratorObject = new MMDeviceEnumeratorComObject();
                enumerator = (IMMDeviceEnumerator)enumeratorObject;

                int count;
                int hr = enumerator.EnumAudioEndpoints(
                    EDataFlow.Render,
                    DeviceState.Active | DeviceState.Disabled | DeviceState.NotPresent | DeviceState.Unplugged,
                    out collection);
                CheckHr(hr, "枚举音频输出设备");

                hr = collection.GetCount(out count);
                CheckHr(hr, "读取音频输出设备数量");

                for (int i = 0; i < count; i++)
                {
                    IMMDevice device = null;
                    try
                    {
                        hr = collection.Item(i, out device);
                        if (hr < 0 || device == null)
                        {
                            continue;
                        }

                        string id;
                        DeviceState state;
                        hr = device.GetId(out id);
                        if (hr < 0 || string.IsNullOrEmpty(id))
                        {
                            continue;
                        }

                        hr = device.GetState(out state);
                        if (hr < 0)
                        {
                            continue;
                        }

                        result.Add(new AudioDeviceInfo
                        {
                            Id = id,
                            Name = GetEndpointDisplayName(id),
                            State = state,
                            IsCurrentDefault = string.Equals(id, defaultPlaybackId, StringComparison.OrdinalIgnoreCase),
                            IsCurrentCommunicationDefault = string.Equals(
                                id,
                                defaultCommunicationId,
                                StringComparison.OrdinalIgnoreCase)
                        });
                    }
                    finally
                    {
                        ReleaseComObject(device);
                    }
                }
            }
            finally
            {
                ReleaseComObject(collection);
                ReleaseComObject(enumerator);
                ReleaseComObject(enumeratorObject);
            }

            result.Sort(delegate(AudioDeviceInfo left, AudioDeviceInfo right)
            {
                int stateCompare = (left.IsActive ? 0 : 1).CompareTo(right.IsActive ? 0 : 1);
                if (stateCompare != 0)
                {
                    return stateCompare;
                }
                return string.Compare(left.Name, right.Name, StringComparison.CurrentCultureIgnoreCase);
            });

            return result;
        }

        public string GetDefaultEndpointId(ERole role)
        {
            object enumeratorObject = null;
            IMMDeviceEnumerator enumerator = null;
            IMMDevice device = null;

            try
            {
                enumeratorObject = new MMDeviceEnumeratorComObject();
                enumerator = (IMMDeviceEnumerator)enumeratorObject;
                int hr = enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, role, out device);
                if (hr < 0 || device == null)
                {
                    return null;
                }

                string id;
                hr = device.GetId(out id);
                return hr < 0 ? null : id;
            }
            catch
            {
                return null;
            }
            finally
            {
                ReleaseComObject(device);
                ReleaseComObject(enumerator);
                ReleaseComObject(enumeratorObject);
            }
        }

        public bool SetDefaultForAllRoles(string endpointId, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(endpointId))
            {
                error = "设备 ID 为空。";
                return false;
            }

            object policyObject = null;
            var failures = new List<string>();

            try
            {
                policyObject = new PolicyConfigClient();
                var policy = (IPolicyConfig)policyObject;

                TrySetRole(policy, endpointId, ERole.Console, failures);
                TrySetRole(policy, endpointId, ERole.Multimedia, failures);
                TrySetRole(policy, endpointId, ERole.Communications, failures);

                if (failures.Count > 0)
                {
                    error = string.Join("；", failures.ToArray());
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                ReleaseComObject(policyObject);
            }
        }

        public string CreateDiagnosticReport()
        {
            var report = new StringBuilder();
            try
            {
                string playback = GetDefaultEndpointId(ERole.Console);
                string communication = GetDefaultEndpointId(ERole.Communications);
                report.AppendLine("Playback default ID: " + (playback ?? "(none)"));
                report.AppendLine("Communication default ID: " + (communication ?? "(none)"));
                report.AppendLine();
                report.AppendLine("Render endpoints:");

                List<AudioDeviceInfo> devices = GetRenderEndpoints();
                foreach (AudioDeviceInfo device in devices)
                {
                    report.AppendFormat(
                        "{0,-12} {1}{2}\r\n    {3}\r\n",
                        device.StateText,
                        device.Name,
                        device.IsCurrentDefault ? " [default]" : string.Empty,
                        device.Id);
                }
            }
            catch (Exception ex)
            {
                report.AppendLine("Enumeration error: " + ex);
            }
            return report.ToString();
        }

        private static void TrySetRole(
            IPolicyConfig policy,
            string endpointId,
            ERole role,
            List<string> failures)
        {
            int hr = policy.SetDefaultEndpoint(endpointId, role);
            if (hr < 0)
            {
                failures.Add(string.Format(
                    "{0} 失败：0x{1:X8}",
                    role,
                    hr));
            }
        }

        private static string GetEndpointDisplayName(string endpointId)
        {
            string endpointGuid = ExtractEndpointGuid(endpointId);
            if (string.IsNullOrEmpty(endpointGuid))
            {
                return endpointId;
            }

            string deviceDescription = null;
            string friendlyName = null;

            try
            {
                using (RegistryKey properties = Registry.LocalMachine.OpenSubKey(
                    RenderRoot + "\\" + endpointGuid + "\\Properties",
                    false))
                {
                    if (properties != null)
                    {
                        deviceDescription = properties.GetValue(
                            "{a45c254e-df1c-4efd-8020-67d146a850e0},2") as string;
                        friendlyName = properties.GetValue(
                            "{b3f8fa53-0004-438e-9003-51a46e139bfc},6") as string;
                    }
                }
            }
            catch
            {
            }

            string name;
            if (!string.IsNullOrWhiteSpace(friendlyName)
                && !string.IsNullOrWhiteSpace(deviceDescription)
                && !string.Equals(friendlyName, deviceDescription, StringComparison.CurrentCultureIgnoreCase))
            {
                name = friendlyName + " · " + deviceDescription;
            }
            else if (!string.IsNullOrWhiteSpace(friendlyName))
            {
                name = friendlyName;
            }
            else if (!string.IsNullOrWhiteSpace(deviceDescription))
            {
                name = deviceDescription;
            }
            else
            {
                name = endpointId;
            }

            return name;
        }

        private static string ExtractEndpointGuid(string endpointId)
        {
            if (string.IsNullOrEmpty(endpointId))
            {
                return null;
            }

            int openingBrace = endpointId.LastIndexOf('{');
            int closingBrace = endpointId.LastIndexOf('}');
            if (openingBrace < 0 || closingBrace <= openingBrace)
            {
                return null;
            }

            return endpointId.Substring(openingBrace, closingBrace - openingBrace + 1);
        }

        private static void CheckHr(int hr, string action)
        {
            if (hr < 0)
            {
                throw new COMException(action + "失败。", hr);
            }
        }

        private static void ReleaseComObject(object value)
        {
            if (value != null && Marshal.IsComObject(value))
            {
                try
                {
                    Marshal.ReleaseComObject(value);
                }
                catch
                {
                }
            }
        }
    }

    internal sealed class TrayApplicationContext : ApplicationContext
    {
        private readonly AudioService _audio;
        private readonly Timer _pollTimer;
        private readonly Timer _firstRunTimer;
        private readonly NotifyIcon _notifyIcon;
        private readonly ToolStripMenuItem _statusItem;
        private readonly ToolStripMenuItem _enabledItem;
        private readonly ToolStripMenuItem _wirelessStateItem;
        private readonly DarkrimWirelessMonitor _wirelessMonitor;

        private AppConfig _config;
        private bool _syncing;
        private bool _settingsOpen;
        private bool _exiting;
        private string _lastAttemptedDeviceId;
        private DateTime _lastAttemptUtc;
        private string _lastLoggedStatus;

        public TrayApplicationContext()
        {
            _config = ConfigStore.Load();
            _audio = new AudioService();

            if (_config.StartWithWindows)
            {
                try
                {
                    ConfigStore.SetStartup(true);
                }
                catch (Exception ex)
                {
                    Logger.Error("更新开机启动项失败", ex);
                }
            }

            var menu = new ContextMenuStrip();
            _statusItem = new ToolStripMenuItem("正在读取音频设备...");
            _statusItem.Enabled = false;
            _wirelessStateItem = new ToolStripMenuItem("DARKRIM 无线状态：正在检测");
            _wirelessStateItem.Enabled = false;

            _enabledItem = new ToolStripMenuItem("启用自动切换");
            _enabledItem.CheckOnClick = true;
            _enabledItem.Checked = _config.Enabled;
            _enabledItem.CheckedChanged += ToggleEnabled;

            var settingsItem = new ToolStripMenuItem("设置优先级...");
            settingsItem.Click += delegate { ShowSettings(); };

            var syncItem = new ToolStripMenuItem("立即按优先级切换");
            syncItem.Click += delegate { SyncNow(true); };

            var logItem = new ToolStripMenuItem("打开日志");
            logItem.Click += delegate { Logger.OpenLog(); };

            var exitItem = new ToolStripMenuItem("退出");
            exitItem.Click += delegate { ExitApplication(); };

            menu.Items.Add(_statusItem);
            menu.Items.Add(_wirelessStateItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_enabledItem);
            menu.Items.Add(settingsItem);
            menu.Items.Add(syncItem);
            menu.Items.Add(logItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exitItem);

            _notifyIcon = new NotifyIcon
            {
                Icon = SystemIcons.Application,
                Text = "音频输出优先级",
                ContextMenuStrip = menu,
                Visible = true
            };
            _notifyIcon.DoubleClick += delegate { ShowSettings(); };

            _wirelessMonitor = new DarkrimWirelessMonitor();
            _wirelessMonitor.StateChanged += WirelessStateChanged;
            _wirelessMonitor.Start();
            UpdateWirelessStateItem();

            _pollTimer = new Timer();
            _pollTimer.Interval = 1000;
            _pollTimer.Tick += delegate { SyncNow(false); };
            _pollTimer.Start();

            Logger.Info("程序启动。");

            if (_config.Priorities.Count == 0)
            {
                _firstRunTimer = new Timer();
                _firstRunTimer.Interval = 150;
                _firstRunTimer.Tick += delegate
                {
                    _firstRunTimer.Stop();
                    ShowSettings();
                };
                _firstRunTimer.Start();
            }
            else
            {
                SyncNow(true);
            }
        }

        private void WirelessStateChanged(
            object sender,
            WirelessStateChangedEventArgs e)
        {
            UpdateWirelessStateItem();
            SyncNow(true);
        }

        private void UpdateWirelessStateItem()
        {
            _wirelessStateItem.Text = _wirelessMonitor.IsOnline
                ? "DARKRIM 无线状态：已连接"
                : "DARKRIM 无线状态：已关闭";
        }

        private bool IsCandidateAvailable(AudioDeviceInfo device)
        {
            return DeviceAvailabilityPolicy.IsAvailable(
                device,
                _wirelessMonitor.IsOnline);
        }

        private void ToggleEnabled(object sender, EventArgs e)
        {
            _config.Enabled = _enabledItem.Checked;
            TrySaveConfig();
            if (_config.Enabled)
            {
                SyncNow(true);
            }
            else
            {
                SetStatus("自动切换已暂停");
            }
        }

        private void ShowSettings()
        {
            if (_settingsOpen || _exiting)
            {
                return;
            }

            _settingsOpen = true;
            try
            {
                using (var form = new SettingsForm(_audio, _config.Clone()))
                {
                    DialogResult result = form.ShowDialog();
                    if (result == DialogResult.OK && form.SavedConfig != null)
                    {
                        _config = form.SavedConfig;
                        TrySaveConfig();

                        try
                        {
                            ConfigStore.SetStartup(_config.StartWithWindows);
                        }
                        catch (Exception ex)
                        {
                            Logger.Error("保存开机启动设置失败", ex);
                            MessageBox.Show(
                                "优先级已保存，但开机启动设置失败：\r\n" + ex.Message,
                                "音频输出优先级",
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Warning);
                        }

                        _enabledItem.Checked = _config.Enabled;
                        Logger.Info("优先级设置已更新。");
                        SyncNow(true);
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Error("打开设置窗口失败", ex);
                MessageBox.Show(
                    "打开设置窗口失败：\r\n" + ex.Message,
                    "音频输出优先级",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
            finally
            {
                _settingsOpen = false;
            }
        }

        private void SyncNow(bool force)
        {
            if (_syncing || _exiting)
            {
                return;
            }

            if (!_config.Enabled)
            {
                SetStatus("自动切换已暂停");
                return;
            }

            if (_config.Priorities.Count == 0)
            {
                SetStatus("尚未配置输出设备");
                return;
            }

            _syncing = true;
            try
            {
                List<AudioDeviceInfo> devices = _audio.GetRenderEndpoints();
                var byId = new Dictionary<string, AudioDeviceInfo>(StringComparer.OrdinalIgnoreCase);
                foreach (AudioDeviceInfo device in devices)
                {
                    byId[device.Id] = device;
                }

                AudioDeviceInfo chosen = null;
                string chosenConfigId = null;

                foreach (PriorityDevice priority in _config.Priorities)
                {
                    if (priority == null || string.IsNullOrEmpty(priority.Id))
                    {
                        continue;
                    }

                    AudioDeviceInfo candidate;
                    if (byId.TryGetValue(priority.Id, out candidate)
                        && candidate != null
                        && IsCandidateAvailable(candidate))
                    {
                        chosen = candidate;
                        chosenConfigId = priority.Id;
                        break;
                    }

                    candidate = FindUniqueNameMatch(devices, priority.Name);
                    if (IsCandidateAvailable(candidate))
                    {
                        chosen = candidate;
                        chosenConfigId = priority.Id;
                        break;
                    }
                }

                if (chosen == null)
                {
                    SetStatus("没有可用的已配置输出设备");
                    return;
                }

                string currentPlayback = _audio.GetDefaultEndpointId(ERole.Console);
                string currentCommunication = _audio.GetDefaultEndpointId(ERole.Communications);
                bool alreadyCurrent =
                    string.Equals(currentPlayback, chosen.Id, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(currentCommunication, chosen.Id, StringComparison.OrdinalIgnoreCase);

                if (!alreadyCurrent)
                {
                    bool retryAllowed = force
                        || !string.Equals(_lastAttemptedDeviceId, chosen.Id, StringComparison.OrdinalIgnoreCase)
                        || (DateTime.UtcNow - _lastAttemptUtc).TotalSeconds >= 5;

                    if (retryAllowed)
                    {
                        _lastAttemptedDeviceId = chosen.Id;
                        _lastAttemptUtc = DateTime.UtcNow;

                        string error;
                        bool success = _audio.SetDefaultForAllRoles(chosen.Id, out error);
                        if (success)
                        {
                            Logger.Info("已切换默认输出到：" + chosen.Name + " [" + chosenConfigId + "]");
                        }
                        else
                        {
                            Logger.Error(
                                "切换默认输出失败：" + chosen.Name + "；" + error,
                                null);
                            SetStatus("切换失败：" + chosen.Name);
                            return;
                        }
                    }
                }

                string status = "当前优先设备：" + Shorten(chosen.Name, 38);
                SetStatus(status);
            }
            catch (Exception ex)
            {
                Logger.Error("同步输出设备失败", ex);
                SetStatus("读取音频设备失败");
            }
            finally
            {
                _syncing = false;
            }
        }

        private static AudioDeviceInfo FindUniqueNameMatch(
            List<AudioDeviceInfo> devices,
            string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return null;
            }

            AudioDeviceInfo match = null;
            foreach (AudioDeviceInfo device in devices)
            {
                if (string.Equals(device.Name, name, StringComparison.CurrentCultureIgnoreCase))
                {
                    if (match != null)
                    {
                        return null;
                    }
                    match = device;
                }
            }
            return match;
        }

        private void SetStatus(string status)
        {
            _statusItem.Text = Shorten(status, 70);
            _notifyIcon.Text = Shorten("音频输出优先级 · " + status, 63);

            if (!string.Equals(status, _lastLoggedStatus, StringComparison.Ordinal))
            {
                _lastLoggedStatus = status;
                Logger.Info("状态：" + status);
            }
        }

        private void TrySaveConfig()
        {
            try
            {
                ConfigStore.Save(_config);
            }
            catch (Exception ex)
            {
                Logger.Error("保存配置失败", ex);
                MessageBox.Show(
                    "保存配置失败：\r\n" + ex.Message,
                    "音频输出优先级",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }

        private void ExitApplication()
        {
            _exiting = true;
            _pollTimer.Stop();
            _wirelessMonitor.Dispose();
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            Logger.Info("程序退出。");
            ExitThread();
        }

        private static string Shorten(string text, int maxLength)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= maxLength)
            {
                return text ?? string.Empty;
            }
            return text.Substring(0, Math.Max(0, maxLength - 1)) + "…";
        }
    }

    internal sealed class SettingsForm : Form
    {
        private readonly AudioService _audio;
        private readonly AppConfig _workingConfig;
        private readonly ListBox _priorityList;
        private readonly ListBox _availableList;
        private readonly TextBox _filterBox;
        private readonly CheckBox _enabledBox;
        private readonly CheckBox _startupBox;
        private readonly List<DeviceChoice> _priorityItems = new List<DeviceChoice>();
        private readonly List<DeviceChoice> _availableItems = new List<DeviceChoice>();

        public AppConfig SavedConfig { get; private set; }

        public SettingsForm(AudioService audio, AppConfig config)
        {
            _audio = audio;
            _workingConfig = config;

            Text = "音频输出优先级";
            ClientSize = new Size(780, 570);
            MinimumSize = new Size(796, 609);
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            AutoScaleMode = AutoScaleMode.Dpi;

            var intro = new Label
            {
                Location = new Point(16, 14),
                Size = new Size(748, 46),
                Text = "按从上到下的顺序，使用当前可用的最高优先级输出设备。\r\n"
                    + "设备连接或断开后会在一秒内自动切换。"
            };

            var priorityGroup = new GroupBox
            {
                Text = "输出优先级",
                Location = new Point(16, 64),
                Size = new Size(360, 400)
            };

            _priorityList = new ListBox
            {
                Location = new Point(14, 28),
                Size = new Size(332, 316),
                HorizontalScrollbar = true,
                IntegralHeight = false
            };
            _priorityList.DoubleClick += delegate { RemoveSelectedPriority(); };

            var upButton = new Button
            {
                Text = "上移",
                Location = new Point(14, 358),
                Size = new Size(82, 30)
            };
            upButton.Click += delegate { MovePriority(-1); };

            var downButton = new Button
            {
                Text = "下移",
                Location = new Point(104, 358),
                Size = new Size(82, 30)
            };
            downButton.Click += delegate { MovePriority(1); };

            var removeButton = new Button
            {
                Text = "移除",
                Location = new Point(212, 358),
                Size = new Size(134, 30)
            };
            removeButton.Click += delegate { RemoveSelectedPriority(); };

            priorityGroup.Controls.Add(_priorityList);
            priorityGroup.Controls.Add(upButton);
            priorityGroup.Controls.Add(downButton);
            priorityGroup.Controls.Add(removeButton);

            var availableGroup = new GroupBox
            {
                Text = "其他输出设备",
                Location = new Point(392, 64),
                Size = new Size(372, 400)
            };

            var filterLabel = new Label
            {
                Text = "筛选：",
                Location = new Point(14, 27),
                Size = new Size(46, 24),
                TextAlign = ContentAlignment.MiddleLeft
            };

            _filterBox = new TextBox
            {
                Location = new Point(62, 25),
                Size = new Size(208, 25)
            };
            _filterBox.TextChanged += delegate { PopulateAvailableList(); };

            var refreshButton = new Button
            {
                Text = "刷新",
                Location = new Point(278, 24),
                Size = new Size(80, 28)
            };
            refreshButton.Click += delegate { ReloadEndpoints(); };

            _availableList = new ListBox
            {
                Location = new Point(14, 62),
                Size = new Size(344, 282),
                HorizontalScrollbar = true,
                IntegralHeight = false
            };
            _availableList.DoubleClick += delegate { AddSelectedAvailable(); };

            var addButton = new Button
            {
                Text = "添加到优先级",
                Location = new Point(14, 358),
                Size = new Size(344, 30)
            };
            addButton.Click += delegate { AddSelectedAvailable(); };

            availableGroup.Controls.Add(filterLabel);
            availableGroup.Controls.Add(_filterBox);
            availableGroup.Controls.Add(refreshButton);
            availableGroup.Controls.Add(_availableList);
            availableGroup.Controls.Add(addButton);

            _enabledBox = new CheckBox
            {
                Text = "启用自动切换",
                Location = new Point(20, 474),
                Size = new Size(150, 28),
                Checked = _workingConfig.Enabled
            };

            _startupBox = new CheckBox
            {
                Text = "登录 Windows 时自动启动",
                Location = new Point(204, 474),
                Size = new Size(300, 28),
                Checked = _workingConfig.StartWithWindows
            };

            var saveButton = new Button
            {
                Text = "保存并应用",
                Location = new Point(540, 518),
                Size = new Size(110, 34)
            };
            saveButton.Click += SaveAndClose;

            var cancelButton = new Button
            {
                Text = "取消",
                Location = new Point(662, 518),
                Size = new Size(100, 34),
                DialogResult = DialogResult.Cancel
            };

            Controls.Add(intro);
            Controls.Add(priorityGroup);
            Controls.Add(availableGroup);
            Controls.Add(_enabledBox);
            Controls.Add(_startupBox);
            Controls.Add(saveButton);
            Controls.Add(cancelButton);
            CancelButton = cancelButton;
            AcceptButton = saveButton;

            ReloadEndpoints();
        }

        private void ReloadEndpoints()
        {
            string selectedPriorityId = GetSelectedId(_priorityList);
            string selectedAvailableId = GetSelectedId(_availableList);

            try
            {
                List<AudioDeviceInfo> devices = _audio.GetRenderEndpoints();
                var byId = new Dictionary<string, AudioDeviceInfo>(StringComparer.OrdinalIgnoreCase);
                foreach (AudioDeviceInfo device in devices)
                {
                    byId[device.Id] = device;
                }

                if (_priorityItems.Count == 0 && _workingConfig.Priorities.Count > 0)
                {
                    foreach (PriorityDevice saved in _workingConfig.Priorities)
                    {
                        AudioDeviceInfo device;
                        byId.TryGetValue(saved.Id, out device);
                        var choice = new DeviceChoice(
                            saved.Id,
                            device != null ? UniqueDisplayName(device, devices) : saved.Name);
                        ApplyState(choice, device, devices);
                        _priorityItems.Add(choice);
                    }
                }
                else if (_priorityItems.Count == 0)
                {
                    AudioDeviceInfo current = FindCurrentDefault(devices);
                    if (current != null)
                    {
                        var choice = new DeviceChoice(
                            current.Id,
                            UniqueDisplayName(current, devices));
                        ApplyState(choice, current, devices);
                        _priorityItems.Add(choice);
                    }
                }

                foreach (DeviceChoice choice in _priorityItems)
                {
                    AudioDeviceInfo device;
                    byId.TryGetValue(choice.Id, out device);
                    if (device != null && choice.Name.IndexOf(" · #", StringComparison.Ordinal) < 0)
                    {
                        choice.Name = UniqueDisplayName(device, devices);
                    }
                    ApplyState(choice, device, devices);
                }

                _availableItems.Clear();
                foreach (AudioDeviceInfo device in devices)
                {
                    if (ContainsId(_priorityItems, device.Id))
                    {
                        continue;
                    }

                    var choice = new DeviceChoice(
                        device.Id,
                        UniqueDisplayName(device, devices));
                    ApplyState(choice, device, devices);
                    _availableItems.Add(choice);
                }

                PopulatePriorityList(selectedPriorityId);
                PopulateAvailableList(selectedAvailableId);
            }
            catch (Exception ex)
            {
                Logger.Error("刷新设备列表失败", ex);
                MessageBox.Show(
                    "读取音频输出设备失败：\r\n" + ex.Message,
                    "音频输出优先级",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }

        private static AudioDeviceInfo FindCurrentDefault(List<AudioDeviceInfo> devices)
        {
            foreach (AudioDeviceInfo device in devices)
            {
                if (device.IsCurrentDefault && device.IsActive)
                {
                    return device;
                }
            }

            foreach (AudioDeviceInfo device in devices)
            {
                if (device.IsActive)
                {
                    return device;
                }
            }

            return null;
        }

        private static string UniqueDisplayName(
            AudioDeviceInfo device,
            List<AudioDeviceInfo> allDevices)
        {
            int matches = 0;
            foreach (AudioDeviceInfo other in allDevices)
            {
                if (string.Equals(other.Name, device.Name, StringComparison.CurrentCultureIgnoreCase))
                {
                    matches++;
                }
            }

            if (matches <= 1)
            {
                return device.Name;
            }

            string endpointId = device.Id ?? string.Empty;
            int start = endpointId.LastIndexOf('{');
            string shortId = start >= 0 && endpointId.Length >= start + 10
                ? endpointId.Substring(start + 1, 8)
                : endpointId;
            return device.Name + " · #" + shortId;
        }

        private static void ApplyState(
            DeviceChoice choice,
            AudioDeviceInfo device,
            List<AudioDeviceInfo> devices)
        {
            if (device == null)
            {
                choice.StateText = "未找到";
                choice.IsCurrentDefault = false;
                return;
            }

            choice.StateText = device.StateText;
            choice.IsCurrentDefault = device.IsCurrentDefault;
        }

        private void PopulatePriorityList(string selectedId)
        {
            _priorityList.BeginUpdate();
            try
            {
                _priorityList.Items.Clear();
                foreach (DeviceChoice item in _priorityItems)
                {
                    _priorityList.Items.Add(item);
                }
                SelectById(_priorityList, selectedId);
            }
            finally
            {
                _priorityList.EndUpdate();
            }
        }

        private void PopulateAvailableList()
        {
            PopulateAvailableList(GetSelectedId(_availableList));
        }

        private void PopulateAvailableList(string selectedId)
        {
            string filter = _filterBox.Text.Trim();
            var filtered = new List<DeviceChoice>();
            foreach (DeviceChoice item in _availableItems)
            {
                if (filter.Length == 0
                    || item.Name.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) >= 0
                    || item.StateText.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) >= 0)
                {
                    filtered.Add(item);
                }
            }

            filtered.Sort(delegate(DeviceChoice left, DeviceChoice right)
            {
                int leftActive = string.Equals(left.StateText, "可用", StringComparison.Ordinal) ? 0 : 1;
                int rightActive = string.Equals(right.StateText, "可用", StringComparison.Ordinal) ? 0 : 1;
                int compare = leftActive.CompareTo(rightActive);
                return compare != 0
                    ? compare
                    : string.Compare(left.Name, right.Name, StringComparison.CurrentCultureIgnoreCase);
            });

            _availableList.BeginUpdate();
            try
            {
                _availableList.Items.Clear();
                foreach (DeviceChoice item in filtered)
                {
                    _availableList.Items.Add(item);
                }
                SelectById(_availableList, selectedId);
            }
            finally
            {
                _availableList.EndUpdate();
            }
        }

        private void AddSelectedAvailable()
        {
            var choice = _availableList.SelectedItem as DeviceChoice;
            if (choice == null)
            {
                return;
            }

            _availableItems.RemoveAll(delegate(DeviceChoice item)
            {
                return string.Equals(item.Id, choice.Id, StringComparison.OrdinalIgnoreCase);
            });
            _priorityItems.Add(choice);
            PopulatePriorityList(choice.Id);
            PopulateAvailableList();
        }

        private void RemoveSelectedPriority()
        {
            var choice = _priorityList.SelectedItem as DeviceChoice;
            if (choice == null)
            {
                return;
            }

            _priorityItems.RemoveAll(delegate(DeviceChoice item)
            {
                return string.Equals(item.Id, choice.Id, StringComparison.OrdinalIgnoreCase);
            });
            _availableItems.Add(choice);
            PopulatePriorityList(null);
            PopulateAvailableList(choice.Id);
        }

        private void MovePriority(int offset)
        {
            int index = _priorityList.SelectedIndex;
            int newIndex = index + offset;
            if (index < 0 || newIndex < 0 || newIndex >= _priorityItems.Count)
            {
                return;
            }

            DeviceChoice item = _priorityItems[index];
            _priorityItems.RemoveAt(index);
            _priorityItems.Insert(newIndex, item);
            PopulatePriorityList(item.Id);
        }

        private void SaveAndClose(object sender, EventArgs e)
        {
            if (_priorityItems.Count == 0)
            {
                MessageBox.Show(
                    "请至少添加一个输出设备。",
                    "音频输出优先级",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            var saved = new AppConfig
            {
                Enabled = _enabledBox.Checked,
                StartWithWindows = _startupBox.Checked
            };

            foreach (DeviceChoice item in _priorityItems)
            {
                saved.Priorities.Add(new PriorityDevice(item.Id, item.Name));
            }

            SavedConfig = saved;
            DialogResult = DialogResult.OK;
            Close();
        }

        private static bool ContainsId(List<DeviceChoice> items, string id)
        {
            foreach (DeviceChoice item in items)
            {
                if (string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static string GetSelectedId(ListBox listBox)
        {
            var choice = listBox.SelectedItem as DeviceChoice;
            return choice == null ? null : choice.Id;
        }

        private static void SelectById(ListBox listBox, string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return;
            }

            for (int i = 0; i < listBox.Items.Count; i++)
            {
                var choice = listBox.Items[i] as DeviceChoice;
                if (choice != null
                    && string.Equals(choice.Id, id, StringComparison.OrdinalIgnoreCase))
                {
                    listBox.SelectedIndex = i;
                    return;
                }
            }
        }

        private sealed class DeviceChoice
        {
            public string Id { get; private set; }
            public string Name { get; set; }
            public string StateText { get; set; }
            public bool IsCurrentDefault { get; set; }

            public DeviceChoice(string id, string name)
            {
                Id = id;
                Name = name;
                StateText = "未知";
            }

            public override string ToString()
            {
                string marker = IsCurrentDefault ? "，当前默认" : string.Empty;
                return Name + "  [" + StateText + marker + "]";
            }
        }
    }

    [Flags]
    internal enum DeviceState
    {
        Active = 0x00000001,
        Disabled = 0x00000002,
        NotPresent = 0x00000004,
        Unplugged = 0x00000008
    }

    internal enum EDataFlow
    {
        Render = 0,
        Capture = 1,
        All = 2
    }

    internal enum ERole
    {
        Console = 0,
        Multimedia = 1,
        Communications = 2
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct PROPERTYKEY
    {
        public Guid FormatId;
        public int PropertyId;
    }

    [StructLayout(LayoutKind.Explicit)]
    internal struct PROPVARIANT
    {
        [FieldOffset(0)]
        public ushort VarType;

        [FieldOffset(8)]
        public IntPtr PointerValue;
    }

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    internal sealed class MMDeviceEnumeratorComObject
    {
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(
            EDataFlow dataFlow,
            DeviceState stateMask,
            out IMMDeviceCollection devices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(
            EDataFlow dataFlow,
            ERole role,
            out IMMDevice endpoint);

        [PreserveSig]
        int GetDevice(
            [MarshalAs(UnmanagedType.LPWStr)] string id,
            out IMMDevice device);
    }

    [ComImport]
    [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceCollection
    {
        [PreserveSig]
        int GetCount(out int count);

        [PreserveSig]
        int Item(int index, out IMMDevice device);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig]
        int Activate(
            ref Guid interfaceId,
            uint classContext,
            IntPtr activationParameters,
            out IntPtr interfacePointer);

        [PreserveSig]
        int OpenPropertyStore(uint accessMode, out IntPtr properties);

        [PreserveSig]
        int GetId(
            [MarshalAs(UnmanagedType.LPWStr)] out string id);

        [PreserveSig]
        int GetState(out DeviceState state);
    }

    [ComImport]
    [Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
    internal sealed class PolicyConfigClient
    {
    }

    [ComImport]
    [Guid("F8679F50-850A-41CF-9C72-430F290290C8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPolicyConfig
    {
        [PreserveSig]
        int GetMixFormat(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceName,
            out IntPtr format);

        [PreserveSig]
        int GetDeviceFormat(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceName,
            [MarshalAs(UnmanagedType.Bool)] bool isDefault,
            out IntPtr format);

        [PreserveSig]
        int ResetDeviceFormat(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceName);

        [PreserveSig]
        int SetDeviceFormat(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceName,
            IntPtr endpointFormat,
            IntPtr mixFormat);

        [PreserveSig]
        int GetProcessingPeriod(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceName,
            [MarshalAs(UnmanagedType.Bool)] bool isDefault,
            out long defaultPeriod,
            out long minimumPeriod);

        [PreserveSig]
        int SetProcessingPeriod(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceName,
            IntPtr period);

        [PreserveSig]
        int GetShareMode(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceName,
            out IntPtr mode);

        [PreserveSig]
        int SetShareMode(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceName,
            IntPtr mode);

        [PreserveSig]
        int GetPropertyValue(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceName,
            ref PROPERTYKEY key,
            out PROPVARIANT value);

        [PreserveSig]
        int SetPropertyValue(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceName,
            ref PROPERTYKEY key,
            ref PROPVARIANT value);

        [PreserveSig]
        int SetDefaultEndpoint(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceName,
            ERole role);

        [PreserveSig]
        int SetEndpointVisibility(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceName,
            [MarshalAs(UnmanagedType.Bool)] bool visible);
    }
}
