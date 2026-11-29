# MyASUS Gemini AI Pro Standalone Benefit Tool (`GeminiBenefitTool`)

> **免虚拟机 · 免 ACPI/驱动仿真 · 免 216 MB MSIX 重打包签名 · 25 分钟磁盘级 Token 缓存防 `HTTP 429` 锁死**
>
> A lightweight (~3.65 MB portable) Windows desktop utility for ASUS device owners to check hidden **`Gemini_AI_Pro`** promotion eligibility and complete official benefit redemption without installing the full 216 MB MyASUS MSIX bundle or running a hardware-emulated VM.

![UI Preview](docs/ui_preview.png)

---

## 核心特性 (Key Features)

1. **极致轻量，脱离 MSIX 容器独立运行（~3.65 MB Portable）**
   - 通过 `Mono.Cecil` 预处理器（[`AsusApiStandalonePatcher`](src/AsusApiStandalonePatcher/Program.cs)）对官方通信组件 `AsusAPI.dll` 与 `AsusSSO.dll` 完成非侵入式去 UWP 容器化适配（重定向 `LocalFolder`、内存化 `LocalSettings`、纯托管重写 `URLGetter` 消除非 MSIX 进程调用 WinRT `ResourceManager.Current` 导致的 `KERNELBASE.dll 0x00000004` 闪退、补齐 64 位 `SystemId`）。
   - 全模块通过 `.NET Framework 4.8 PEVerify.exe /IL /MD` 零错误校验，解压即用，无需导入自签名根证书或开启旁路安装。
2. **代码级直连国际服，免改宿主机系统时区与区域**
   - 启动时通过注入的 `RegionCode.StandaloneSetRegion("ja")`（支持一键切换 `Japan` / `USA` / `Taiwan` / `Hong Kong`）直接路由至国际服网关，宿主机保持中文系统与北京时间即可正常工作。
3. **免登录 0.5 秒直查隐藏 `Gemini_AI_Pro` 资格（零 `HTTP 429` 风险）**
   - 活动列表接口（`CommonValidate` -> `/api/Redemption/Event/ActivityList`）在协议层无需登录账号、不消耗 `MemberToken` 配额。
   - 每次查询或切换设备序列号（`SN`）时，强制优先通过 `GetProductInfoBySNApi` 自动同步该序列号在官方产品库中的准确标准机型（`Model`）与登记元数据，彻底杜绝多设备切换时机型输入框残留导致的 `Result = 25` 错配。
4. **Windows DPAPI 磁盘级 25 分钟 `MemberToken` 持久化缓存 + 单次 `429` 快退**
   - 内嵌官方 `WebView2` 登录页完成一次登录后，会话票据与换取到的 `MemberToken` 均使用 `ProtectedData.Protect`（绑定当前 Windows 用户）加密落盘至 `data/` 目录。
   - 在 `MemberToken` 25 分钟有效期内，跨重启或连续为名下第 2 台合法设备兑换时 **0 次请求 `/api/Member/Token`**；若遇网关公共池 `HTTP 429` 限流，1 秒内立即单次快退提示，绝不后台循环重试刷新网关滑动惩罚窗口。

---

## 目录结构 (Repository Structure)

```text
myasus-gemini-tool/
├── src/
│   ├── AsusApiStandalonePatcher/      # 基于 Mono.Cecil 0.11.6 的去 UWP 容器化预处理器 (net10.0/net8.0)
│   │   ├── AsusApiStandalonePatcher.csproj
│   │   └── Program.cs
│   └── GeminiBenefitTool/             # 独立绿色 WPF 桌面客户端 (.NET Framework 4.8, x64)
│       ├── GeminiBenefitTool.csproj
│       ├── App.xaml / App.xaml.cs     # 含 --selftest 无头协议自检与全局异常防护
│       ├── LocalSecureStore.cs        # Windows DPAPI 加密会话与 MemberToken 磁盘缓存层
│       ├── SsoLoginWindow.xaml(.cs)   # 官方 WebView2 登录回调拦截与资料同步
│       └── MainWindow.xaml(.cs)       # 三步式主界面与防 429 单次快退兑换流水线
├── docs/
│   └── ui_preview.png                 # 桌面客户端运行实拍图
├── Build-StandaloneLibs.ps1           # 一键预处理并执行 PEVerify /IL /MD 静态校验脚本
├── Publish-ToGitHub.ps1               # 一键创建 GitHub 仓库、推送源码并发布 Release 脚本
└── LICENSE                            # MIT License
```

---

## 快速开始 (Quick Start)

### 方式一：直接下载绿色便携包（推荐）
1. 从本仓库 **Releases** 页面下载 `GeminiBenefitTool_Portable_x64.zip`（约 `3.65 MB`）并解压到任意目录。
2. 双击运行 `GeminiBenefitTool.exe`：
   - **第一步**：输入本人合法持有的设备序列号（`SN`），点击 **「① 免登录秒查隐藏权益」**，工具将自动识别标准机型并显示 `Gemini_AI_Pro` 状态（`RedeemState=1` 为可领取）。
   - **第二步**：点击 **「② 官方网页登录」**，在弹窗内登录华硕官方账号（登录态自动通过 DPAPI 加密保存）。
   - **第三步**：输入机身底壳标签上的 4 位校验码（`CN`），点击 **「③ 提交兑换并提取链接」**，成功后直接复制或一键在浏览器打开 `https://one.google.com/offer/...` 激活链接。

### 方式二：从源码一键自举编译（支持任意无 MyASUS 裸机 `git clone` 直接构建）
**前置条件**：Windows 10/11 (x64)、[.NET 8.0+ SDK](https://dotnet.microsoft.com/download) 与 .NET Framework 4.8 Developer Pack。
> 构建脚本内置 **3 级全自动依赖自举**：优先从本机已安装的微软商店版 MyASUS 提取原始通信 DLL；若在未安装 MyASUS 的全新电脑上克隆仓库，脚本会自动从本仓库 GitHub Release 拉取基础运行库完成预处理、编译、自检与打包，**零硬编码路径、零手工拷文件**。

```powershell
git clone https://github.com/orval66666-source/myasus-gemini-benefit-tool.git
cd myasus-gemini-benefit-tool

# 一键执行：依赖自举 -> Mono.Cecil 去容器化预处理 -> (可选) PEVerify 校验 -> 编译 WPF 客户端 -> --selftest 自检 -> 打包 dist/
powershell -NoProfile -ExecutionPolicy Bypass -File .\Build-StandaloneLibs.ps1
```

---

## 合规与隐私声明 (Disclaimer)

- 本项目仅作为客户端架构互操作性研究与合法设备持有者的桌面辅助工具，**不包含任何密钥硬编码、批量枚举或自动轮询逻辑**。
- 所有本地会话缓存（`data/*.dat`）均由 Windows DPAPI 在用户本机加密存储，且已被 `.gitignore` 严格排除，绝不会上传至任何第三方服务器。
