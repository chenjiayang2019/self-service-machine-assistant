# 项目目录结构说明文档

## 概述

本项目采用模块化、分层架构设计，遵循软件工程最佳实践，将代码按照功能职责组织到不同的目录中，以提高代码的可维护性、可读性和可扩展性。

## 目录结构

```
ThisDLL/
├── src/                          # 源代码根目录
│   ├── Core/                     # 核心业务逻辑层
│   │   ├── Models/               # 数据模型
│   │   │   └── Models.cs         # 实体类和配置模型
│   │   ├── Services/             # 核心服务
│   │   │   ├── DeviceManager.cs  # 设备管理服务
│   │   │   ├── DllLoader.cs      # DLL动态加载服务
│   │   │   ├── Logger.cs         # 日志服务
│   │   │   └── Settings.cs      # 配置管理服务
│   │   └── Exceptions/           # 异常定义
│   │       └── DllLoadException.cs
│   ├── Infrastructure/           # 基础设施层
│   │   └── Http/
│   │       └── HttpServer.cs     # HTTP服务器
│   ├── Application/              # 应用入口层
│   │   └── Program.cs            # 程序入口点
│   ├── UI/                       # 用户界面层
│   │   ├── Forms/                # 窗体
│   │   │   ├── MainForm.cs       # 主窗体
│   │   │   └── SettingsForm.cs   # 设置窗体
│   │   └── Components/           # UI组件
│   │       └── TrayIconManager.cs # 系统托盘
│   └── GlobalUsings.cs           # 全局命名空间
├── config/                       # 配置文件目录
│   └── decrypt-config.json       # 解密器配置
├── ThisDLL.csproj               # 项目文件
└── README.md                    # 项目说明
```

## 层级说明

### 1. Core (核心层)
**职责**: 包含应用程序的核心业务逻辑和数据模型

- **Models**: 数据模型和配置类
  - `DeviceInfo`: 设备信息实体
  - `DecryptorConfig`: 解密器配置
  - `DecryptorResult`: 解密结果
  - `GlobalSettings`: 全局设置

- **Services**: 核心业务服务
  - `DeviceManager`: 设备管理（枚举、启用/禁用设备）
  - `DllLoader`: DLL动态加载和执行
  - `Logger`: 日志记录
  - `Settings`: 配置持久化

- **Exceptions**: 自定义异常
  - `DllLoadException`: DLL加载异常

### 2. Infrastructure (基础设施层)
**职责**: 提供与外部系统交互的基础设施

- **Http**: HTTP服务器实现
  - `HttpServer`: REST API服务

### 3. Application (应用层)
**职责**: 应用程序入口和启动逻辑

- `Program.cs`: 主程序入口点，负责依赖注入和服务初始化

### 4. UI (用户界面层)
**职责**: 处理用户交互界面

- **Forms**: 窗体界面
  - `MainForm`: 主窗体（设备列表、控制按钮）
  - `SettingsForm`: 设置窗体（HTTP端口、API密钥等）

- **Components**: UI组件
  - `TrayIconManager`: 系统托盘图标管理

## 命名空间映射

| 目录 | 命名空间 |
|------|----------|
| src/Core/Models | ThisDLL.Core.Models |
| src/Core/Services | ThisDLL.Core.Services |
| src/Core/Exceptions | ThisDLL.Core.Exceptions |
| src/Infrastructure/Http | ThisDLL.Infrastructure.Http |
| src/UI/Forms | ThisDLL.UI.Forms |
| src/UI/Components | ThisDLL.UI.Components |

## 依赖关系

```
Application (Program.cs)
    │
    ├── UI.Forms (MainForm)
    │       ├── Core.Services (Logger, Settings, DeviceManager)
    │       ├── Infrastructure.Http (HttpServer)
    │       └── UI.Components (TrayIconManager)
    │
    └── Core.Services
            ├── Core.Models
            └── Core.Exceptions
```

## 配置文件

### decrypt-config.json
位于 `config/` 目录，包含解密器配置：

```json
{
  "decryptors": [
    {
      "id": "device_type_a",
      "name": "Device Type A Decryptor",
      "enabled": true,
      "dllPath": "decryptors\\device_a.dll",
      "functionName": "DecryptDevice",
      "parameters": { "key": "...", "mode": "..." },
      "matchRules": [
        { "type": "hardwareId", "pattern": "USB\\ VID_..." }
      ]
    }
  ],
  "globalSettings": {
    "defaultTimeout": 30000,
    "enableLogging": true,
    "allowRemoteDll": false,
    "dllSearchPaths": [".\\decryptors"]
  }
}
```

## 构建配置

项目文件 `ThisDLL.csproj` 配置:
- 输出类型: WinExe (Windows应用程序)
- 目标框架: .NET 6.0 Windows
- 自包含: true
- 单文件发布: true

## 扩展指南

### 添加新服务
1. 在 `src/Core/Services/` 创建服务类
2. 实现业务逻辑
3. 在 `Program.cs` 中注册依赖注入
4. 在需要的类中通过构造函数注入

### 添加新窗体
1. 在 `src/UI/Forms/` 创建窗体类
2. 使用 `ThisDLL.UI.Forms` 命名空间
3. 在 `Program.cs` 中注册服务

### 添加新配置
1. 在 `config/` 目录添加JSON配置文件
2. 在项目文件中添加 `<CopyToOutputDirectory>` 项
3. 在代码中通过 `System.IO.File` 读取
