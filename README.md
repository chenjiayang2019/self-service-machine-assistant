# 自助机助手 —— 终端 + 控制中心

[![CI](https://github.com/chenjiayang2019/self-service-machine-assistant/actions/workflows/ci.yml/badge.svg)](https://github.com/chenjiayang2019/self-service-machine-assistant/actions/workflows/ci.yml)
[![License](https://img.shields.io/badge/license-Mulan%20PSL%20v2-green.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-6.0-512BD4.svg)](https://dotnet.microsoft.com/)
[![Nuxt](https://img.shields.io/badge/Nuxt-3-00DC82.svg)](https://nuxt.com/)

> **简介**
> 自助机助手是无人值守场景的「终端 + 控制中心」方案。终端（.NET 6）负责摄像头采集、视频流与开机全屏 kiosk，并插件化扩展前端与系统能力；控制中心（Nuxt 3）集中管理设备台账、升级、配置下发与操作/运行日志。两端采用「终端拉取 + 任务下发」，内网或 NAT 后亦可纳管；配置按「设备覆盖 > 全局默认 > 本地配置」合并，不改写终端本地文件。

## 目录

- [项目说明](#项目说明)
- [运行环境](#运行环境)
- [开发与校验](#开发与校验)
- [打包部署](#打包部署)
- [代码接口](#代码接口)
- [配置说明](#配置说明)
- [后台管理系统（admin）](#后台管理系统admin)
- [常见问题](#常见问题)

---

## 项目说明

### 两端能力

| 端 | 负责什么 |
| --- | --- |
| **终端（ThisDLL）** | 摄像头采集与 MJPEG 流、人脸 / 运动 / 二维码检测、开机全屏 kiosk、托盘常驻与开机自启；多后端摄像头插件（dshow / WinRT / 模拟）；内置前端服务（替代 nginx，默认 `:8083`）；系统命令执行；配置拉取与状态上报；运行日志按需上传 |
| **控制中心（admin）** | 页面：概览 / 设备台账 / 程序管理 / 前端管理 / 系统管理 / 终端配置 / 操作日志 / 运行日志。集中下发配置、发布升级包、下发前端配置与系统命令、按需采集终端日志并审计所有写操作 |

> 两端通信一律「**终端主动拉取 + 任务下发**」：终端只需能访问控制中心，不需要被控制中心反向连接，因此内网 / NAT 后的终端同样可纳管。

### 摄像头与视频处理能力

自助机助手的终端侧集成多种计算机视觉能力，提供实时视频流处理、智能检测分析和设备管理。

#### 主要特性

| 功能模块 | 描述 |
|---------|------|
| **视频流处理** | 实时摄像头捕获、MJPEG 流推送、多种图像处理效果 |
| **人脸检测与识别** | 基于 CascadeClassifier 的人脸检测，支持 FaceRecognizerSF 人脸识别 |
| **运动检测** | 帧差法运动检测，支持阈值调节和区域标注 |
| **二维码检测** | 实时二维码检测与内容解析 |
| **全屏访问** | 开机自动全屏打开指定网页，支持 WebView2 |

#### 应用场景

- 🏢 **企业考勤系统** - 人脸识别打卡、访客管理
- 🏠 **智能家居监控** - 运动检测、异常告警
- 🖥️ **自助机/ kiosk 模式** - 开机自动全屏访问指定网页，适用于自助终端

### 设计理念

- **模块化架构** - CV 功能模块独立封装，可按需启用
- **RESTful API** - 标准化 HTTP 接口，便于系统集成
- **WebSocket 实时推送** - 检测结果实时下发，低延迟通信
- **配置热更新** - 流配置参数实时生效，无需重启

### 技术架构

```
┌─────────────────────────────────────────────────────────────┐
│                      Presentation Layer                      │
│  ┌─────────────┐  ┌─────────────┐  ┌─────────────────────┐  │
│  │  WinForms   │  │  Web UI     │  │  System Tray Icon   │  │
│  └─────────────┘  └─────────────┘  └─────────────────────┘  │
├─────────────────────────────────────────────────────────────┤
│                       Service Layer                          │
│  ┌─────────────┐  ┌─────────────┐  ┌─────────────────────┐  │
│  │ HttpServer  │  │WebSocketSvr │  │   DeviceManager     │  │
│  └─────────────┘  └─────────────┘  └─────────────────────┘  │
├─────────────────────────────────────────────────────────────┤
│                     Infrastructure Layer                     │
│  ┌───────────────────────────────────────────────────────┐  │
│  │              CV Module Manager                         │  │
│  │  ┌─────────┐ ┌─────────┐                              │  │
│  │  │  Face   │ │ Motion  │                              │  │
│  │  │Recognize│ │Analysis │                              │  │
│  │  └─────────┘ └─────────┘                              │  │
│  └───────────────────────────────────────────────────────┘  │
├─────────────────────────────────────────────────────────────┤
│                       Core Layer                             │
│  ┌─────────────┐  ┌─────────────┐  ┌─────────────────────┐  │
│  │   Logger    │  │   Models    │  │     Settings        │  │
│  └─────────────┘  └─────────────┘  └─────────────────────┘  │
└─────────────────────────────────────────────────────────────┘
```

---

## 运行环境

### 硬件配置要求

| 配置项 | 最低要求 | 推荐配置 |
|--------|---------|---------|
| CPU | 双核 2.0GHz | 四核 3.0GHz+ |
| 内存 | 4GB | 8GB+ |
| 存储 | 500MB 可用空间 | 2GB+ (含模型文件) |
| 显卡 | 集成显卡 | 独立显卡 (CUDA 加速) |
| 摄像头 | USB 2.0 | USB 3.0 / 工业相机 |

### 操作系统兼容性

| 操作系统 | 版本 | 支持状态 |
|---------|------|---------|
| Windows 10 | 1809+ | ✅ 完全支持 |
| Windows 11 | 所有版本 | ✅ 完全支持 |
| Windows Server | 2019+ | ✅ 完全支持 |
| Windows 7/8 | - | ❌ 不支持 |

### 软件依赖

#### 运行时依赖

| 依赖项 | 版本 | 说明 |
|--------|------|------|
| .NET Runtime | 6.0.x | 应用程序运行时 |
| Visual C++ Redistributable | 2015-2022 | OpenCV 原生库依赖 |

#### WebView2 运行时

全屏浏览器控件（WebView2）依赖 **Microsoft Edge WebView2 Runtime**。程序启动时会按以下优先级解析运行时：

1. **随包内置固定版本** —— 若应用程序目录下存在 `WebView2Runtime\` 文件夹（含 `msedgewebview2.exe` 等），优先使用该目录，无需机器预装任何运行时；
2. **系统 Evergreen 运行时** —— 否则回退到系统已安装的 WebView2 Evergreen 运行时。

> ⚠️ **离线自助机建议**：锁定环境的工控机/自助终端可能未预装 WebView2 Evergreen 运行时，且无法联网安装。这类机器请将官方「固定版本（Fixed Version）」运行时解压后放入发布目录的 `WebView2Runtime\` 子目录，随包发布即可彻底消除对系统运行时的依赖。
>
> 下载地址：[Microsoft WebView2 固定版本运行时](https://developer.microsoft.com/zh-cn/microsoft-edge/webview2/#download-section)（选择 Fixed Version，解压后目录名改为 `WebView2Runtime` 放入应用根目录）。

用户数据目录（UserDataFolder）默认落在应用根目录下的 `WebView2UserData\`，并在初始化失败时自动回退到按进程 PID 隔离的 `WebView2UserData-<pid>\`，避免多实例或残留锁文件导致初始化失败。

#### NuGet 包依赖

| 包名 | 版本 | 用途 |
|------|------|------|
| OpenCvSharp4 | 4.9.0.20240103 | 图像处理核心库 |
| OpenCvSharp4.runtime.win | 4.9.0.20240103 | Windows 原生运行时 |
| System.Management | 6.0.0 | WMI 设备查询 |
| WebSocketSharp | 1.0.3-rc11 | WebSocket 服务器 |
| Microsoft.Web.WebView2 | 1.0.2210.55 | 全屏浏览器控件 |

### 环境变量配置

应用程序无需配置环境变量，但可设置以下可选变量：

```powershell
# 设置日志级别 (可选)
$env:THISDLL_LOG_LEVEL = "Debug"

# 设置配置文件路径 (可选)
$env:THISDLL_CONFIG_PATH = "D:\config\settings.xml"
```

---

## 开发与校验

提交前跑一次校验，把「能编译」和「源码没被 .gitignore 吞掉」这两件事钉死：

```bash
bash scripts/verify.sh            # 全量：源码审计 + 凭据审计 + 终端构建 + 控制中心构建（约 35s）
bash scripts/verify.sh --fast     # 仅审计（约 1s）
bash scripts/verify.sh --no-admin # 跳过控制中心构建
```

Windows 下也可直接双击或执行 `scripts\verify.cmd`（需要 Git for Windows 提供的 bash）。

**安装推送前钩子**（每个克隆一次）：

```bash
bash scripts/install-hooks.sh     # 生成 .git/hooks/pre-push，推送前自动跑 --fast
```

钩子检查的两类问题都真实发生过，光靠人眼看不出来：

| 检查项 | 拦什么 |
| --- | --- |
| 源码覆盖 | `.gitignore` 的目录规则在 Windows 下大小写不敏感（`core.ignorecase=true`），裸写 `logs/` 会连 `src/Infrastructure/Logs/` 一起忽略，源码静默不入库 |
| 凭据与数据 | `admin/data/` 下的 SQLite 库与 `admin-token`、各类私钥文件被误 `git add` |
| 静默异常棘轮 | `catch { }` 只许降不许升（基线 60）。网络 / IO / 插件探测 / 任务执行等控制路径必须留痕，否则无人值守终端上会「功能悄悄失效」 |
| 终端构建 + 单元测试 | 编译错误；以及 schema 契约、下发覆盖等核心不变量（`tests/ThisDLL.Tests`，xunit） |

单元测试首次需要还原：

```bash
dotnet restore tests/ThisDLL.Tests/ThisDLL.Tests.csproj
dotnet test    tests/ThisDLL.Tests/ThisDLL.Tests.csproj -c Release
```

> 网络访问 nuget.org 不畅时，加 `--source https://repo.huaweicloud.com/repository/nuget/v3/index.json` 走镜像还原。

### 数据库 schema 变更

控制中心的 SQLite schema **只通过 `admin/server/utils/migrations.ts` 变更**，不要再往 `store.ts` 里加临时 `ALTER`：

```ts
// 往数组末尾追加一条，不要改历史项
{ version: 3, name: 'add-xxx-column', sql: `ALTER TABLE yyy ADD COLUMN xxx TEXT` }
```

启动时按 `PRAGMA user_version` 递增执行，**每条一个事务**，失败回滚并抛出（不再用 `catch` 吞掉「加列失败」）。
若某个迁移在「版本化之前」已被 ad-hoc 执行过（例如老代码手工加过的列），给它加 `isAlreadyApplied` 守卫，
避免 `duplicate column`。

迁移本身有回归脚本（无需额外依赖）：

```bash
node --experimental-strip-types --experimental-sqlite admin/scripts/test-migrations.mjs
```

它覆盖四种形态：全新库、老库缺列、老库已有列、重复启动幂等，以及「迁移不丢数据」。

**接入 CI**：任何 CI 加一行 `bash scripts/verify.sh` 即可（需 .NET SDK + Node；缺 `admin/node_modules` 时脚本会自动降级为警告而不是失败）。合并前要求该步骤为绿。

---

## 打包部署

### 开发环境打包

#### 前置条件

1. 安装 [.NET 6 SDK](https://dotnet.microsoft.com/download/dotnet/6.0)
2. 安装 Visual Studio 2022 或 VS Code

#### 构建命令

```powershell
# 进入项目目录
cd <仓库根目录>

# 还原 NuGet 包
dotnet restore ThisDLL.csproj

# Debug 构建
dotnet build ThisDLL.csproj -c Debug

# Release 构建
dotnet build ThisDLL.csproj -c Release
```

#### 一键构建运行

```powershell
# 使用提供的批处理脚本
.\build_run.bat
```

该脚本会自动完成：
1. 清理构建缓存
2. 还原依赖包
3. 编译项目
4. 复制配置文件
5. 若根目录存在 `WebView2Runtime\`，将其一并复制到 `publish\`（离线机器运行时随包发布）
6. 启动应用程序

### 生产环境打包

#### 发布单文件版本

```powershell
# 发布为自包含单文件
dotnet publish -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:PublishTrimmed=false `
    -o ./publish
```

#### 发布框架依赖版本

```powershell
# 发布为框架依赖版本 (需要安装 .NET 6 Runtime)
dotnet publish -c Release -r win-x64 --self-contained false `
    -o ./publish-framework
```

#### 发布输出结构

```
publish/
├── ThisDLL.exe              # 主程序
├── ThisDLL.dll              # 程序集
├── OpenCvSharp.dll          # OpenCV 包装库
├── OpenCvSharpExtern.dll    # OpenCV 原生库
├── opencv_videoio_ffmpeg490_64.dll  # FFmpeg 视频编解码
├── websocket-sharp.dll      # WebSocket 库
├── System.Management.dll    # WMI 管理库
├── ThisDLL.runtimeconfig.json  # 运行时配置
├── config/                  # 配置目录
│   ├── index.html          # Web 界面
│   └── decrypt-config.json # 解密配置
└── logs/                    # 日志目录 (运行时创建)
```

### 部署方式

#### 本地部署

1. 将 `publish/` 目录复制到目标位置
2. 双击 `ThisDLL.exe` 启动
3. 浏览器访问 `http://localhost:8080`

#### 服务器部署

1. **创建 Windows 服务**

```powershell
# 使用 sc 命令创建服务
sc create ThisDLL binPath= "D:\Apps\ThisDLL\ThisDLL.exe" start= auto

# 启动服务
sc start ThisDLL
```

2. **配置防火墙**

```powershell
# 开放 HTTP 端口
netsh advfirewall firewall add rule name="ThisDLL HTTP" dir=in action=allow protocol=tcp localport=8080

# 开放 WebSocket 端口
netsh advfirewall firewall add rule name="ThisDLL WebSocket" dir=in action=allow protocol=tcp localport=8081
```

#### 容器化部署 (Docker)

```dockerfile
# Dockerfile
FROM mcr.microsoft.com/dotnet/runtime:6.0-windowsservercore-ltsc2022
WORKDIR /app
COPY publish/ .
EXPOSE 8080 8081
ENTRYPOINT ["ThisDLL.exe"]
```

```powershell
# 构建镜像
docker build -t thisdll:latest .

# 运行容器
docker run -d --name thisdll-app `
    -p 8080:8080 -p 8081:8081 `
    --device /dev/video0 `
    thisdll:latest
```

### 安装包制作

使用 Inno Setup 创建安装程序：

```powershell
# 安装 Inno Setup 后执行
iscc setup.iss
```

安装包将生成在 `installer/` 目录。

---

## 代码接口

### 基础信息

- **Base URL**: `http://localhost:8080`
- **WebSocket URL**: `ws://localhost:8081`
- **认证方式**: API Key (Header: `Api-Key: default-api-key`)
- **内容类型**: `application/json`

### 统一响应格式

```json
// 成功响应
{
    "status": "success",
    "data": { ... },
    "message": "操作成功"
}

// 错误响应
{
    "status": "error",
    "message": "错误描述"
}
```

### 设备管理接口

#### 获取设备列表

```http
GET /devices
Header: Api-Key: default-api-key
```

**响应示例**:
```json
{
    "status": "success",
    "data": [
        {
            "DeviceID": "USB\\VID_30C9&PID_0010&MI_00\\6&3999BE77&0&0000",
            "Name": "USB Camera",
            "Status": "OK",
            "ConnectionType": "Camera"
        }
    ]
}
```

#### 启动设备

```http
POST /device/start
Header: Api-Key: default-api-key
Content-Type: application/json

{
    "deviceId": "USB\\VID_30C9&PID_0010&MI_00\\6&3999BE77&0&0000"
}
```

**响应示例**:
```json
{
    "status": "success",
    "deviceId": "USB\\VID_30C9&PID_0010...",
    "deviceType": "Camera",
    "streamUrl": "http://localhost:8080/stream/VVNCXFZJRF8zMEM..."
}
```

#### 停止设备

```http
POST /device/stop
Header: Api-Key: default-api-key
Content-Type: application/json

{
    "deviceId": "USB\\VID_30C9&PID_0010..."
}
```

### 视频流接口

#### 获取视频流

```http
GET /stream/{deviceIdBase64}
```

- **说明**: 返回 MJPEG 格式视频流，可直接用于 `<img>` 标签
- **deviceIdBase64**: 设备ID的 Base64 URL安全编码

**HTML 示例**:
```html
<img src="http://localhost:8080/stream/VVNCXFZJRF8zMEM..." />
```

### 流配置接口

#### 获取流配置

```http
GET /stream/options/{deviceIdBase64}
Header: Api-Key: default-api-key
```

#### 更新流配置

```http
POST /stream/options/{deviceIdBase64}
Header: Api-Key: default-api-key
Content-Type: application/json

{
    "grayscale": true,
    "faceDetection": true,
    "drawFps": true,
    "jpegQuality": 90
}
```

**配置参数说明**（完整契约以 `GET /stream/options/schema` 为准，摄像头设置页按 schema 渲染；提交未知/已移除参数会返回 400）：

| 参数 | 类型 | 默认值 | 说明 |
|------|------|--------|------|
| resolution | string | "original" | 输出分辨率（original/320x240/640x480/800x600/1280x720/1920x1080/custom）；软缩放，不改变采集侧 |
| outputWidth | int | 640 | 自定义输出宽（仅 resolution=custom，64~4096） |
| outputHeight | int | 480 | 自定义输出高（仅 resolution=custom，64~4096） |
| flip | boolean | false | 翻转 |
| flipCode | int | 1 | 翻转方向 (1水平/0垂直/-1对角) |
| rotate | boolean | false | 旋转 |
| rotateAngle | double | 90 | 旋转角度 |
| histogramEqualize | boolean | false | 直方图均衡化 |
| medianBlur | boolean | false | 中值滤波 |
| medianKernelSize | int | 5 | 中值滤波核大小 |
| bilateralFilter | boolean | false | 双边滤波 |
| bilateralD | int | 9 | 双边滤波 D |
| bilateralSigmaColor | int | 75 | 双边滤波 σColor |
| bilateralSigmaSpace | int | 75 | 双边滤波 σSpace |
| faceDetection | boolean | false | 人脸检测（依赖 `config/haarcascade_frontalface_default.xml`，缺失时开关不生效） |
| motionDetection | boolean | false | 运动检测 |
| motionThreshold | double | 25 | 运动检测阈值 |
| qrCodeDetection | boolean | false | 二维码检测 |
| overlayImageEnabled | boolean | false | 启用滤镜图片叠加（图片需先上传到图片库） |
| overlayImageName | string | "" | 图片文件名（`runtime\overlays` 内，经 `/overlay/images` 管理） |
| overlayPosition | string | "bottom-right" | 位置：九宫格（top/middle/bottom × left/center/right）或 custom |
| overlayX / overlayY | int | 0 | 自定义位置（仅 overlayPosition=custom） |
| overlayScale | double | 0.2 | 叠加宽度占帧宽比例（0.05~1） |
| overlayOpacity | double | 1.0 | 透明度（0.1~1） |
| overlayKeepAspect | boolean | true | 是否保持图片宽高比 |
| drawTimestamp | boolean | false | 显示时间戳 |
| drawFps | boolean | false | 显示FPS |
| watermark | boolean | false | 文字水印 |
| watermarkText | string | "OpenCV" | 水印文字 |
| jpegQuality | int | 75 | JPEG质量 (10-100) |

> **已移除的参数**（边缘检测/形态学/阈值/自适应阈值/滤镜效果/基础效果/特征检测/特效滤镜 等 30 个字段）提交时会返回 400 并列出 `unknownKeys`，不再静默忽略。
> **已知限制**：摄像头设置当前仅保存在内存中，终端重启或停止设备会回落默认值（需重新加载并保存配置）。
> **图片库**：`/overlay/images` 提供上传（原始字节，≤4MB，PNG/JPEG/GIF/WebP/BMP）、列表、预览与删除；文件存放于终端运行时目录 `runtime\overlays`（不入库）。
> **人脸/眼睛级联**：`config/haarcascade_frontalface_default.xml`、`config/haarcascade_eye.xml` 随仓库提供（来源 OpenCV `data/haarcascades`，Apache-2.0），构建时自动复制到输出目录。

### 检测结果接口

#### 获取单个设备检测结果

```http
GET /stream/detection/{deviceIdBase64}
Header: Api-Key: default-api-key
```

**响应示例**:
```json
{
    "status": "success",
    "data": {
        "timestamp": "2026-03-02T09:00:00",
        "faceCount": 2,
        "faces": [
            { "x": 100, "y": 150, "width": 80, "height": 100, "eyeCount": 2 }
        ],
        "motionCount": 1,
        "motions": [
            { "x": 200, "y": 300, "width": 150, "height": 200, "area": 15000 }
        ],
        "qrCodeCount": 0,
        "qrCodes": []
    }
}
```

#### 获取所有设备检测结果

```http
GET /stream/detection
Header: Api-Key: default-api-key
```

### WebSocket 实时推送

#### 连接地址

```
ws://localhost:8081/detection
```

#### 消息格式

```json
{
    "type": "detection",
    "timestamp": "2026-03-02T09:00:00",
    "data": {
        "设备ID1": { "faceCount": 2, "faces": [...], "motionCount": 0 },
        "设备ID2": { "faceCount": 0, "motionCount": 1, "motions": [...] }
    }
}
```

#### JavaScript 示例

```javascript
const ws = new WebSocket('ws://localhost:8081/detection');
ws.onopen = () => console.log('WebSocket connected');
ws.onmessage = (e) => {
    const data = JSON.parse(e.data);
    console.log('Detection result:', data);
};
ws.onerror = (e) => console.error('WebSocket error:', e);
```

### 系统信息接口

#### 获取系统信息

```http
GET /system/info?name={type}
Header: Api-Key: default-api-key
```

**可用参数**:

| 参数名 | 类型 | 描述 | 详细说明 | 示例值 |
|-------|------|------|---------|-------|
| `computerName` | string | 计算机名称 | 本地计算机的网络名称，由系统设置中的计算机名决定 | "DESKTOP-ABC123" |
| `userName` | string | 当前用户名 | 当前登录Windows系统的用户账户名称 | "Administrator" |
| `osVersion` | string | 操作系统版本 | 完整的操作系统版本标识字符串，包含平台、主版本、次版本和构建号 | "Microsoft Windows NT 10.0.19045.0" |
| `processorCount` | int | CPU核心数 | 当前计算机的处理器核心数量（逻辑处理器数量，包含超线程） | 8 |
| `systemDirectory` | string | 系统目录路径 | Windows系统目录的完整路径，通常为 system32 文件夹 | "C:\\Windows\\system32" |
| `dotnetVersion` | string | .NET运行时版本 | 当前应用程序运行的.NET运行时版本号 | "6.0.26" |
| `is64BitOperatingSystem` | bool | 是否64位操作系统 | 指示当前操作系统是否为64位架构，返回 true 或 false | true |
| `systemUptime` | string | 系统运行时间 | 系统自上次启动以来的运行时长，格式为 "天.时:分:秒" | "01.12:34:56" |
| `currentTime` | string | 当前时间 | 服务器当前的本地时间，格式为 "yyyy-MM-dd HH:mm:ss" | "2026-03-03 15:30:45" |
| `localTimeZone` | string | 本地时区 | 系统设置的时区显示名称，包含时区偏移信息 | "中国标准时间" |
| `memoryInfo` | object | 内存信息 | 包含系统总可用内存和当前堆内存使用情况的JSON对象 | `{"totalGB": 15.9, "heapGB": 2.1}` |
| `processPath` | string | 进程路径 | 当前应用程序可执行文件的完整磁盘路径 | "C:\\Apps\\ThisDLL\\ThisDLL.exe" |
| `currentProcessId` | int | 当前进程ID | 当前应用程序进程在系统中的唯一标识符（PID） | 12345 |
| `Caption` | string | 操作系统描述 | 操作系统的完整名称和版本描述，通过WMI获取 | "Microsoft Windows 10 Pro" |
| `BuildNumber` | string | 系统构建版本 | Windows系统的内部构建号，用于标识具体版本 | "19045" |
| `OSArchitecture` | string | 操作系统架构 | 操作系统的硬件架构类型，如64位或32位 | "64-bit" |
| `SerialNumber` | string | 系统序列号 | Windows操作系统的产品序列号（部分字符可能被隐藏） | "XXXXX-XXXXX-XXXXX-XXXXX" |
| `Version` | string | 系统版本 | 操作系统的版本号，格式为 "主版本.次版本.构建号" | "10.0.19045" |
| `InstallDate` | string | 系统安装日期 | 操作系统最初安装的日期时间，WMI格式时间字符串 | "20230101000000.000000+000" |
| `Manufacturer` | string | 系统制造商 | 操作系统的开发商，通常为 Microsoft Corporation | "Microsoft Corporation" |
| `BootDevice` | string | 启动设备 | 系统启动分区的设备路径标识符 | "\\Device\\HarddiskVolume1" |

**参数分类说明**：

- **基础信息**：`computerName`, `userName`, `currentTime`, `localTimeZone` - 基本的系统和用户信息
- **环境信息**：`osVersion`, `dotnetVersion`, `systemDirectory`, `is64BitOperatingSystem` - 运行环境相关
- **硬件信息**：`processorCount`, `memoryInfo` - CPU和内存配置
- **进程信息**：`processPath`, `currentProcessId` - 当前应用程序信息
- **系统状态**：`systemUptime` - 系统运行状态
- **WMI系统信息**：`Caption`, `BuildNumber`, `OSArchitecture`, `SerialNumber`, `Version`, `InstallDate`, `Manufacturer`, `BootDevice` - 通过Windows WMI接口获取的详细系统信息

**多参数查询**:
```
GET /system/info?name=userName|osVersion|processorCount|memoryInfo
```

**响应示例**:
```json
{
  "userName": "Admin",
  "osVersion": "Microsoft Windows NT 10.0.19045.0",
  "processorCount": 8,
  "memoryInfo": {
    "totalGB": 15.9,
    "heapGB": 2.1
  }
}
```

#### 获取日志

```http
GET /system/logs?count=100
Header: Api-Key: default-api-key
```

#### 获取错误日志

```http
GET /system/errors?count=100
Header: Api-Key: default-api-key
```

#### 获取运行期指标

排障用：一次性拿到 HTTP 统计、活跃设备与帧龄、进程资源，用于判断「终端是不是变慢/变卡」。

```http
GET /system/metrics
Header: Api-Key: default-api-key
```

```json
{
  "status": "success",
  "data": {
    "uptimeSec": 3600,
    "totalRequests": 1200,
    "failedRequests": 0,
    "failureRate": 0.0,
    "avgResponseTimeMs": 12.3,
    "activeRequests": 2,
    "activeDevices": ["uvc.dshow::0"],
    "frameAgeMs": { "uvc.dshow::0": 42.5 },
    "process": { "workingSetMB": 118.4, "gcHeapMB": 26.1, "threadCount": 34, "handleCount": 612 }
  }
}
```

> `frameAgeMs` 是「距最近一帧的毫秒数」，画面卡住时它会持续增大而其它指标看起来一切正常。
> `activeRequests` 是并发闸门占用量，**不含** MJPEG 长连接（长连接不参与闸门限流）。

### 错误码说明

| HTTP状态码 | 说明 |
|-----------|------|
| 200 | 请求成功 |
| 400 | 请求参数错误 |
| 401 | API Key 无效 |
| 404 | 资源不存在 |
| 500 | 服务器内部错误 |

---

## 配置说明

### 配置文件 (settings.xml)

```xml
<?xml version="1.0" encoding="utf-8"?>
<Settings>
    <!-- HTTP服务端口 -->
    <HttpPort>8080</HttpPort>
    
    <!-- 是否启用CORS -->
    <EnableCors>true</EnableCors>
    
    <!-- API密钥 -->
    <ApiKey>default-api-key</ApiKey>
    
    <!-- 是否开机自启动 -->
    <AutoStart>false</AutoStart>
    
    <!-- 是否自动打开浏览器 -->
    <AutoOpenBrowser>false</AutoOpenBrowser>
    
    <!-- 是否开机自动全屏访问 -->
    <IsKioskMode>false</IsKioskMode>
    
    <!-- 全屏访问地址 -->
    <KioskAddress></KioskAddress>
    
    <!-- 窗口尺寸 -->
    <WindowWidth>700</WindowWidth>
    <WindowHeight>579</WindowHeight>
    
    <!-- 要显示的设备类型 -->
    <DeviceTypes>
        <string>摄像头</string>
        <string>指纹识别器</string>
    </DeviceTypes>
</Settings>
```

### deviceIdBase64 编码方式

设备ID需要进行URL安全的Base64编码：

**JavaScript**:
```javascript
const deviceIdBase64 = btoa(unescape(encodeURIComponent(deviceId)))
    .replace(/\+/g, '-')
    .replace(/\//g, '_');
```

**C#**:
```csharp
var base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(deviceId))
    .Replace("+", "-")
    .Replace("/", "_");
```

---

## 后台管理系统（admin）

自助机集群的后台管理系统（Nuxt 3 + SQLite），提供设备台账、状态总览、**远程升级发布**、前端配置下发、系统命令、终端配置下发（按「设备覆盖 > 全局默认 > 本地配置」逐键合并）、**操作日志**与**运行日志采集**。

### 页面

| 页面 | 路径 | 用途 |
| --- | --- | --- |
| 概览 | `/` | 设备总数 / 在线数 / 版本分布等汇总 |
| 设备台账 | `/devices` | 设备列表与详情、在线状态、最近上报 |
| 程序管理 | `/upgrade` | 上传升级包、发布升级任务（范围 / 时间窗 / 最低版本）、执行记录 |
| 前端管理 | `/nginx` | 下发内置前端（nginx 兼容配置）与查看各终端前端状态 |
| 系统管理 | `/system` | 下发重启 / 关机等系统命令并跟踪回执 |
| 终端配置 | `/config` | 主程序与插件配置项的全局默认 / 设备覆盖，支持一键下发 |
| 操作日志 | `/oplog` | 所有写操作与鉴权失败的审计流水（含来源 IP） |
| 运行日志 | `/logs` | 按类型获取终端日志清单、在线预览或下载（>10 KB 仅可下载） |

> 升级执行、前端下发、系统命令等任务均为「终端轮询取任务 → 执行 → 回报结果」；终端的 `TaskCompletionStore` 会把完成记录落盘，避免重启后重复执行。

### 启动

```bash
cd admin
pnpm install            # 以 pnpm-lock.yaml 为准
pnpm build
node .output/server/index.mjs   # 默认 :3000
```

### 管理令牌（鉴权）

`/api/admin/*` 接口全部要求 `Authorization: Bearer <token>`：

- **首次启动自动生成**随机令牌并写入 `admin/data/admin-token`（同时打印在服务日志）；
- 也可用环境变量 `NUXT_ADMIN_TOKEN` 覆盖（容器/CI 部署）；
- 浏览器打开任意页面会跳转登录页，输入令牌即可（存 cookie，12 小时有效）；
- 终端侧接口（`/api/terminal/*`）与健康检查（`/api/health`）不鉴权，保持终端协议兼容。

### 数据文件

| 路径 | 内容 |
|------|------|
| `admin/data/admin.db` | SQLite 主库（设备、上报历史、升级任务） |
| `admin/data/admin-token` | 管理令牌（自动生成，请妥善保管） |
| `admin/data/packages/` | 已上传的升级包（.zip） |

### 发布升级

1. 升级管理页上传 zip 包（≤512 MiB，自动计算 SHA-256）；
2. 填写语义化版本号、升级范围（全部/指定终端/分组）、可选时间窗与最低可升级版本；
3. 发布后终端按检测周期拉取，**取范围内可用的最高版本**；到达时间窗（或勾选紧急强更）后应用。

---

## 前端页面活动心跳（触摸屏必接）

触摸屏自助机通常**没有键鼠**。终端仅靠 Win32 键鼠消息判断「空闲」，会把「站在屏前看页面」误判为无人，
导致前端热加载、系统重启这类**空闲门控**动作发生在用户面前。

所以前端页面需要回传用户活动（同源请求，由内置前端服务转交给主机空闲计时器）：

```js
(function () {
  var endpoint = '/kiosk/activity'
  var last = 0, timer = null
  function send() {
    timer = null
    try {
      fetch(endpoint, { method: 'POST', headers: { 'Content-Type': 'text/plain' }, body: '1', keepalive: true })
    } catch (e) { }
  }
  function ping() {
    var wait = 10000 - (Date.now() - last)   // 节流：最多 10 秒一次（空闲门控是分钟级，10s 足够）
    if (wait > 0) { if (!timer) timer = setTimeout(send, wait); return }
    last = Date.now(); send()
  }
  ;['touchstart', 'touchmove', 'pointerdown', 'click', 'keydown', 'scroll']
    .forEach(function (ev) { window.addEventListener(ev, ping, { passive: true }) })
  send()   // 页面打开即报一次
})()
```

> **不要监听 `mousemove` / `mousedown`**：kiosk 全屏页上鼠标轻微滑动就会持续发心跳，`IdleTracker` 被不断归零，
> 空闲门控（前端热加载、系统重启）将**永远不触发**——实测就这样把"真前端部署"堵了两小时。
> 只上报**明确交互**（触摸、点击、按键、滚动）。

| 约定 | 说明 |
| --- | --- |
| 路径 | `POST /kiosk/activity`（与前端**同源**，由内置前端服务拦截，不落到静态文件） |
| 鉴权 | **无需 Api-Key**；仅接受**本机回环**调用，非回环返回 403 |
| 生效范围 | 与键鼠消息共用同一个 `IdleTracker` ⇒ `plugin.nginx.idleMinutes` / `plugin.system.idleMinutes` 的门控自动生效 |
| 内容类型 | `text/plain` 简单请求，**不触发 CORS 预检** |

> 占位前端 `web-1.0.2` 已内置这段实现，可作为参考。

## 常见问题

### Q: 摄像头启动失败？

**A**: 检查以下几点：
1. 确认摄像头已正确连接
2. 检查摄像头是否被其他程序占用
3. 尝试更换 USB 端口
4. 查看日志文件获取详细错误信息

### Q: 视频流画面卡顿？

**A**: 优化建议：
1. 降低分辨率 (`resizeWidth`/`resizeHeight`)
2. 降低 JPEG 质量 (`jpegQuality`)
3. 减少启用的图像处理效果
4. 检查 CPU 占用率

### Q: WebSocket 连接失败？

**A**: 检查以下几点：
1. 确认 HTTP 服务已启动
2. WebSocket 端口 = HTTP端口 + 1
3. 检查防火墙设置
4. 确认浏览器支持 WebSocket

### Q: 全屏访问功能如何使用？

**A**: 配置步骤：
1. 打开设置窗口
2. 勾选"开机自动全屏访问"
3. 填写"全屏地址"（如 `http://192.168.1.100:8080`）
4. 保存设置
5. 重启程序即可自动全屏打开指定网页

手动打开：点击主界面的"全屏访问"按钮

### Q: 全屏访问需要安装什么？

**A**: 需要安装 WebView2 运行时：
- 下载地址：https://developer.microsoft.com/microsoft-edge/webview2/
- 选择 "Evergreen Standalone Installer" 进行安装

### Q: 如何退出全屏模式？

**A**: 全屏模式下：
- 按 `ESC` 键退出
- 或双击鼠标退出

### Q: 人脸检测不准确？

**A**: 优化建议：
1. 确保光线充足
2. 调整摄像头角度，使人脸正对镜头
3. 提高视频分辨率
4. 检查人脸是否被遮挡

### Q: 如何修改默认端口？

**A**: 编辑 `settings.xml` 文件中的 `HttpPort` 值，重启应用生效。

### Q: 日志文件在哪里？

**A**: 日志文件位于应用程序目录下的 `logs/` 文件夹中，按日期命名。

---

## 参与贡献

- 改动前请先看 [CONTRIBUTING.md](CONTRIBUTING.md)，提交前跑 `bash scripts/verify.sh --fast`
- 版本变更记录见 [CHANGELOG.md](CHANGELOG.md)
- 使用与部署类问题请到 [Discussions](https://github.com/chenjiayang2019/self-service-machine-assistant/discussions)，缺陷与新功能请用 issue 模板

## 许可证

本项目基于 [木兰宽松许可证，第 2 版（Mulan PSL v2）](LICENSE) 开源。该许可证经 OSI 认证，允许自由使用、修改与分发，商用亦无需额外授权。

## 更新日志

### v1.1.0 (2026-10-19)
- **控制中心**：新增「操作日志」（写操作与鉴权失败审计、同 IP+路径限流）、「运行日志」（任务下发 + 终端上传、按类型分页、>10 KB 仅可下载）
- **控制中心**：终端配置支持全局默认 / 设备覆盖与一键下发；配置契约改为「单一来源」（由 `configSchema.ts` 导出，构建期校验）
- **控制中心**：导航多页签 + 页面 KeepAlive（切换菜单不丢状态）；长说明改为标题「?」悬浮展示；nginx 默认模板不再由后台维护（避免与终端漂移）
- **终端**：接口统一 `X-Terminal-Key` 共享密钥（软 / 硬两段式灰度）；配置拉取失败改为有界快重试，新增 `POST /system/remote-config/refresh` 立即补拉；服务器连通性验证通过后自动触发拉取
- **终端**：nginx 插件默认端口 8082 → 8083（避开主程序 `HttpPort`/`HttpPort+1`）；状态上报默认开启
- **终端**：`RemoteTaskWorker`（轮询 / 门控 / 退避 / 上报统一）+ `PluginTaskReporter`；日志采集走只读白名单（类型 / 纯文件名 / 通配 / 目录收敛四道校验）
- **工程化**：`Settings` 映射与 `MainForm`、摄像头宿主纯逻辑抽出并补单测（48 条）；`scripts/verify.sh` 增加源码覆盖与静默异常审计

### v1.0.0 (2026-03-02)
- 初始版本发布
- 支持基础视频流处理
- 集成人脸检测、运动检测、二维码检测
- 添加 CV 模块框架
- 实现 WebSocket 实时推送
