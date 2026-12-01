# AudioPrioritySwitcher

Windows 10/11 音频输出设备优先级切换工具。程序常驻系统托盘，按配置顺序自动选择当前可用的最高优先级输出设备。

本仓库同时包含可执行文件和完整 C# 源码。

## 功能

- 通过排序列表管理音频输出优先级。
- 自动设置 Windows 默认播放、多媒体和通信设备。
- 设备连接或断开后自动重新选择输出。
- 监听 DARKRIM SHADOW 2.4G 接收器的厂商 HID 报文。
- 耳机本体关闭后，即使接收器仍显示为可用，也会自动切换到下一优先级设备。
- 支持登录 Windows 时自动启动。
- 配置、日志和无线状态保存在 exe 旁的数据目录中，无需安装。

![设置界面](docs/settings-window.png)

## 直接运行

1. 保持 `AudioPrioritySwitcher.exe`、`使用说明.txt` 和 `AudioPrioritySwitcher.data` 位于同一目录。
2. 双击 `dist\AudioPrioritySwitcher.exe`。
3. 程序会出现在任务栏右下角的托盘区域。
4. 双击托盘图标可打开优先级设置。

当前仓库附带配置的优先级为：

1. `DARKRIM SHADOW · 扬声器`
2. `AMD High Definition Audio Device · AG274US4R6B`

其他电脑使用时，请在设置窗口中重新选择本机输出设备。

## 构建

要求：

- Windows 10 或 Windows 11
- .NET Framework 4.x

双击 `build.cmd`，或在 PowerShell 中运行：

```powershell
.\build.ps1
```

默认输出：

```text
dist\AudioPrioritySwitcher.exe
```

也可以指定输出路径：

```powershell
.\build.ps1 -OutputPath .\dist\AudioPrioritySwitcher.exe
```

项目不使用 NuGet 包或第三方运行时依赖。

## 目录结构

```text
.
├─ src/
│  ├─ Program.cs
│  ├─ WirelessLinkMonitor.cs
│  └─ app.manifest
├─ dist/
│  ├─ AudioPrioritySwitcher.exe
│  ├─ AudioPrioritySwitcher.data/
│  │  └─ config.xml
│  └─ 使用说明.txt
├─ docs/
│  └─ settings-window.png
├─ build.ps1
└─ build.cmd
```

## 实现原理

### 音频设备枚举

程序通过 Windows Core Audio COM 接口枚举渲染端点：

- `IMMDeviceEnumerator`
- `IMMDeviceCollection`
- `IMMDevice`

设备显示名称从 Windows 音频端点注册表读取。

### 默认设备切换

程序调用 Windows 的 `IPolicyConfig.SetDefaultEndpoint`，依次设置：

- `eConsole`
- `eMultimedia`
- `eCommunications`

`IPolicyConfig` 是 Windows 音频策略中未公开但长期使用的 COM 接口，因此在不同 Windows 大版本升级后需要重新验证。

### 优先级选择

程序启动一个 1 秒定时器。每次检查时：

1. 按配置顺序遍历设备。
2. 跳过不在线的端点。
3. 跳过已被判定为无线关闭的 DARKRIM。
4. 选择第一个可用设备。
5. 如果它不是当前默认设备，则调用系统接口切换。

设备 ID 优先；ID 不存在时，会尝试按唯一设备名称恢复匹配。

### DARKRIM 无线状态

2.4G 接收器常驻后，Windows 仍会把 DARKRIM 音频端点显示为可用。程序通过 Raw Input 监听接收器 HID 报文：

- USB VID/PID：`VID_3654&PID_6901`
- 接口：`MI_03`
- Usage Page：`0xFF02`
- Usage：`0x0002`

已识别的 65 字节报告：

- `JL` 事件报文：命令 `0x04` 表示耳机关闭，`0x06` 表示耳机打开。
- 状态报文：第 13 个数据字节 `0x01` 表示关闭，`0x00` 表示打开。

无线状态会立即触发一次音频优先级检查，并保存到 `darkrim-link-state.txt`。

## 数据文件

`AudioPrioritySwitcher.data` 中可能包含：

- `config.xml`：优先级和工具设置。
- `darkrim-link-state.txt`：最近一次无线状态。
- `switch.log`：运行日志。

删除程序时可同时删除整个数据目录和当前用户注册表中的 `AudioPrioritySwitcher` 启动项。

## 已测试环境

- Windows 10 Pro 22H2
- DARKRIM SHADOW 2.4G 接收器
- AMD AG274US4R6B 显示音频输出
- 播放默认设备和通信默认设备同时切换

## 限制

- 部分应用会固定自己的输出设备，不跟随 Windows 默认设备变化。
- HID 解码针对当前接收器固件；厂商修改协议后需要更新规则。
- 项目当前仅支持 Windows。
