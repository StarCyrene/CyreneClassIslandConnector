# 昔连 · CyreneClassIslandConnector（CCIC）

> 让 ClassIsland 与 Cyrene 系列程序互相听见。
> 星海昔涟 出品 · <https://star.cyrene.hk>

昔连是一个 ClassIsland 插件。它把 ClassIsland 的**课程表**与**提醒**能力借给：

- **昔时 CyTime** —— 作业开始 / 结束由 ClassIsland 播报；
- **昔涟の随机点名器 CyrenesNameRoller** —— 抽取结果播报、按课程自动切换外语名、记录所属课程。

它同时也是一段协议：URI、WebSocket、gRPC 三条通道，只监听本机回环地址。

---

## 能力

| 能力 | 说明 |
|---|---|
| `getTodayLessons` | 返回当日课表（科目、教师、起止时间、是否当前/已过） |
| `getCurrent` | 当前课程状态；课间与其它状态返回 `none` |
| `notify` | 请求 ClassIsland 播放提醒（标题/正文时长、语音、强调、置顶、等待播放完成；长正文自动滚动） |
| `broadcast` | 触发 ClassIsland 的「广播信号」行动 |
| `getStatus` | 通道、连接、课程、通知的综合状态 |
| 事件 | `lessonStateChanged`、`notificationFinished` |

协议细节：[`docs/协议规范.md`](docs/协议规范.md)

---

## 三条通道

| 通道 | 地址 | 面向 | 备注 |
|---|---|---|---|
| WebSocket | `ws://127.0.0.1:13093/ccic` | 桌面端 + PWA | 主通道，零依赖实现 |
| gRPC | `127.0.0.1:24093` | 桌面端 | Grpc.Core 原生 HTTP/2 |
| URI | `classisland://plugins/ccic/*` | 桌面端 | 心跳、命令投递、拉起进程 |

端口被占用时自动 `+1`，最多 10 次。客户端按同一序列探测。
实际端口写入 `%LocalAppData%\CyreneClassIslandConnector\endpoint.json`。

---

## 构建

需要 .NET 8 SDK（本项目用 SDK 10 编译 net8.0 目标，已验证可用）。

```bash
cd src/CyreneClassIslandConnector
dotnet build -c Release
```

产物：

- `bin/Release/net8.0/` —— 插件目录内容
- `cipx/CyreneClassIslandConnector.cipx` —— 可直接安装的插件包

安装：ClassIsland → 设置 → 插件 → 从本地安装 `.cipx`。

> 插件包约 8.7 MB，其中约 12 MB 是 gRPC 原生库（压缩后约 8 MB）。若不需要 gRPC，可在插件设置里关闭通道，包体积仍会保留。

## 协议自测

```bash
cd tests/CCIC.SmokeTest
dotnet run
```

覆盖 WebSocket 握手、帧编解码（含 >125 字节长帧）、请求应答、服务端广播。

---

## 使用

1. 安装插件并重启 ClassIsland；
2. 打开 **设置 → 昔连**，确认 WebSocket / gRPC / URI 状态；
3. 在主界面添加 **昔连** 组件（Dock 栏可看到连接数与当前课程）；
4. 在「设置 → 提醒」里把「昔连」拖到优先级靠前的位置，让外部提醒优先播放；
5. 在昔时 / 点名器的设置里打开「昔连联动」。

---

## 目录

```
CyreneClassIslandConnector/
├── docs/协议规范.md                  # 三通道协议、方法、事件、错误码
├── src/CyreneClassIslandConnector/
│   ├── Plugin.cs                     # 入口与依赖注册
│   ├── Models/                       # 设置与端点模型
│   ├── Services/
│   │   ├── CCICRuntime.cs            # 生命周期、通道编排、状态
│   │   ├── CCICRouter.cs             # 方法分发
│   │   ├── CCICLessonQueryService.cs # 课表快照
│   │   ├── CCICNotificationService.cs# 提醒播放与串行避让
│   │   ├── CCICBroadcastService.cs   # 广播信号
│   │   ├── CCICSettingsService.cs    # 设置持久化
│   │   ├── Transport/WebSocketServer.cs
│   │   └── GrpcHost*.cs
│   ├── Controls/                     # Dock 组件与设置页
│   └── Proto/ccic.proto
└── tests/CCIC.SmokeTest/             # 协议冒烟测试
```

---

## 设计取舍

- **不用 `HttpListener` 起 WebSocket**：Windows 上它依赖 http.sys 的 URL 保留，普通用户绑定会 `AccessDenied`。改用 `TcpListener` 自己完成握手，免提权、只监听回环。
- **不用 `Grpc.AspNetCore`**：ClassIsland 宿主的 `runtimeconfig.json` 没有声明 ASP.NET Core 共享框架，插件加载时会失败。改用 Grpc.Core（原生 HTTP/2）。
- **强调的实现**：插件无法直接设置内部优先级，因此「强调」= 主题色遮罩 + 置顶 + 提醒效果，并在设置页提示把昔连拖到提醒优先级顶部。
- **广播的实现**：`SignalTriggerSettings` 定义在主程序，插件通过反射构造；失败时返回 `delivered: false` 由客户端降级。

---

## 许可

与 ClassIsland 生态保持一致，见仓库根目录许可说明。
