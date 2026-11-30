# Loopback2DLNA

把 Windows 上**任意播放器**（尤其网易云音乐）的声音，通过 WASAPI 环回捕获，推流到 **DLNA / UPnP / OpenHome** 网播设备（如 VeroX / RoPieee 树莓派、Sonos、山灵、AURALiC、LUMIN 等），再由网播设备经 USB 输出到 DAC 播放。

- 纯 C#，用 Windows 自带的 `csc.exe` 编译，**无需安装任何 SDK / 依赖**
- 不注入、不修改播放器、不装驱动
- 不涉及任何 DRM 绕过

## 特性

- **环回捕获**：抓取指定输出设备的声音（共享混音后），推给网播
- **SSDP 自动发现** DLNA/UPnP 渲染器，AVTransport 控制（SetAVTransportURI / Play / Stop）
- **指定捕获设备**（`--cap`）：配合 VB-Audio Cable，可实现「只推网易云、其他应用走默认设备」
- **16 / 24-bit 输出**（默认 24-bit）
- **断线自动重连**：每 10 秒检查渲染器状态，异常自动重新 Play / 重新发现
- **托盘常驻**：`LoopBackTray.exe` 为无窗口 GUI 程序，右键控制开始/停止推流，可开机自启
- **本地独占重放**：`play` 子命令也可把环回音频独占直出到本机任意设备（不做网络推流）

## 快速开始

### 编译

双击 `build.cmd`（或在 cmd/PowerShell 中运行），生成 `LoopBack.exe` 和 `LoopBackTray.exe`。

> 依赖：仅 Windows 自带的 .NET Framework 4.x `csc.exe`，无需 Visual Studio。

### 使用

1. **放行防火墙**（管理员 PowerShell 执行一次）：
   ```powershell
   netsh advfirewall firewall add rule name="LoopBack DLNA" dir=in action=allow protocol=TCP localport=8200
   ```

2. **发现设备**：
   ```powershell
   LoopBack.exe dlna list
   ```

3. **推流**（按渲染器名字或 IP）：
   ```powershell
   LoopBack.exe dlna verox --cap "CABLE Input" --bits 24
   ```

4. **托盘常驻**（无窗口）：
   ```powershell
   LoopBackTray.exe verox --cap "CABLE Input"
   ```

### 只推网易云、其他应用走默认设备

1. Windows 默认播放设备保持原样（系统提示音、浏览器等其他应用照常走它）；
2. 网易云 → 设置 → 音频/播放 → 输出设备 → 选 **`CABLE Input (VB-Audio Virtual Cable)`**；
3. 运行时用 `--cap "CABLE Input"` 捕获该设备。

这样只有网易云的声音进 DAC，其他应用和系统音不受影响。

## 命令与参数

| 命令 | 说明 |
|---|---|
| `LoopBack.exe list` | 列出本机回放设备及其混音格式 |
| `LoopBack.exe probe` | 探测默认设备环回捕获格式 |
| `LoopBack.exe play <设备> [秒]` | 环回 → 本机独占重放（不做网络推流） |
| `LoopBack.exe dlna list` | 发现局域网 DLNA/UPnP 渲染器 |
| `LoopBack.exe dlna [渲染器] [--cap 设备] [--bits 16\|24] [--seconds N]` | 环回 → DLNA 推流 |
| `LoopBackTray.exe [渲染器] [--cap 设备] [--bits 16\|24] [--noautostart]` | 托盘常驻（默认启动即推流） |

## 工作原理

```
任意播放器（网易云等）
      │ 播放到某个输出设备（默认设备，或 VB-Cable）
      ▼
WASAPI 环回捕获（共享混音，float32）
      ▼
转 16/24-bit PCM WAV
      ▼
本地 HTTP 推流服务器（声明时长，持续出流）
      ▼
DLNA/UPnP 渲染器（SSDP 发现 + AVTransport 控制）
      ▼
网播 USB → DAC → 功放
```

> 说明：环回捕获走的是 Windows 共享混音路径，会做一次重采样，因此不是严格 bit-perfect；但捕获之后到 DAC 之间不再二次重采样，听感干净稳定。若要严格 bit-perfect，需改用注入或 FLAC 直通方案（见「已知限制」）。

## 已知限制

- 捕获的是「混音后的输出」，非播放器解码前的原始 PCM；一次重采样。
- 网播端显示为一条 1 小时时长的 WAV 流（声明时长），歌名不随曲目更新。
- `LoopBack.exe` 必须与 `LoopBackTray.exe` 放在同一目录（托盘会拉起它做实际推流）。

## 许可证

[MIT](LICENSE)
