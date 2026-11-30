# MyASUS Gemini AI Pro Standalone Benefit Tool (`GeminiBenefitTool`)

> **No VM · No ACPI/Driver Emulation · No 216 MB MSIX Repackaging & Signing · 25-Minute Disk-Level Token Cache to Prevent `HTTP 429` Lockouts**
> A lightweight (~3.65 MB portable) Windows desktop utility for ASUS device owners to check hidden **`Gemini_AI_Pro`** promotion eligibility and complete official benefit redemption without installing the full 216 MB MyASUS MSIX bundle or running a hardware-emulated VM.

---

## Key Features

1. **Ultra-Lightweight, Runs Independently Outside MSIX Container (~3.65 MB Portable)**

* Uses a `Mono.Cecil` preprocessor ([`AsusApiStandalonePatcher`](https://www.google.com/search?q=src/AsusApiStandalonePatcher/Program.cs)) to non-invasively de-UWP/de-containerize official communication libraries `AsusAPI.dll` and `AsusSSO.dll` (redirects `LocalFolder`, moves `LocalSettings` to memory, rewrites `URLGetter` in pure managed code to eliminate `KERNELBASE.dll 0x00000004` crashes caused by non-MSIX processes calling WinRT `ResourceManager.Current`, and patches 64-bit `SystemId`).
* All modules pass `.NET Framework 4.8 PEVerify.exe /IL /MD` validation with zero errors—extract and run directly without importing self-signed root certificates or enabling sideloading.

2. **Code-Level Direct Connection to Global Servers, No Host Timezone or Region Changes Required**

* Routes directly to the global server gateway at startup via the injected `RegionCode.StandaloneSetRegion("ja")` (supports one-click switching between `Japan` / `USA` / `Taiwan` / `Hong Kong`), allowing the host machine to stay on a Chinese system locale and Beijing Time.

3. **0.5-Second Login-Free Check for Hidden `Gemini_AI_Pro` Eligibility (Zero `HTTP 429` Risk)**

* The activity list endpoint (`CommonValidate` -> `/api/Redemption/Event/ActivityList`) requires no account login at the protocol level and consumes zero `MemberToken` quota.
* Whenever querying or switching a device serial number (`SN`), the tool forcibly syncs the exact standard model name (`Model`) and registration metadata from the official product database via `GetProductInfoBySNApi` first, completely preventing `Result = 25` mismatches caused by stale model inputs when switching between multiple devices.

4. **Windows DPAPI Disk-Level 25-Minute `MemberToken` Persistent Cache + Single-Shot `429` Fast-Fail**

* After completing a single login via the embedded official `WebView2` login page, both session tickets and the exchanged `MemberToken` are encrypted and persisted to the `data/` directory using `ProtectedData.Protect` (bound to the current Windows user).
* Within the `MemberToken`'s 25-minute validity window, redeeming for a second eligible device under your account or across app restarts makes **0 requests to `/api/Member/Token**`. If rate-limited by the gateway's shared pool (`HTTP 429`), it immediately fast-fails within 1 second and notifies the user, never retrying in the background to avoid resetting the gateway's sliding penalty window.

---

## Repository Structure

```text
myasus-gemini-tool/
├── src/
│   ├── AsusApiStandalonePatcher/      # Mono.Cecil 0.11.6 de-UWP containerization preprocessor (net10.0/net8.0)
│   │   ├── AsusApiStandalonePatcher.csproj
│   │   └── Program.cs
│   └── GeminiBenefitTool/             # Standalone portable WPF desktop client (.NET Framework 4.8, x64)
│       ├── GeminiBenefitTool.csproj
│       ├── App.xaml / App.xaml.cs     # Includes --selftest headless protocol self-check & global exception guard
│       ├── LocalSecureStore.cs        # Windows DPAPI encrypted session & MemberToken disk cache layer
│       ├── SsoLoginWindow.xaml(.cs)   # Official WebView2 login callback interception & profile sync
│       └── MainWindow.xaml(.cs)       # 3-step main UI & anti-429 single-shot fast-fail redemption pipeline
├── docs/
│   └── ui_preview.png                 # Desktop client live screenshot
├── Build-StandaloneLibs.ps1           # One-click preprocessing & PEVerify /IL /MD static verification script
├── Publish-ToGitHub.ps1               # One-click GitHub repo creation, source push, and Release publishing script
└── LICENSE                            # MIT License

```

---

## Quick Start

### Option 1: Download the Portable Package Directly (Recommended)

1. Download `GeminiBenefitTool_Portable_x64.zip` (~`3.65 MB`) from this repository's **Releases** page and extract it to any folder.
2. Double-click `GeminiBenefitTool.exe` to launch:

* **Step 1**: Enter your legitimately owned device serial number (`SN`) and click **"① Login-Free Quick Check for Hidden Benefits"**. The tool will automatically identify the standard model and display the `Gemini_AI_Pro` status (`RedeemState=1` indicates eligible for redemption).
* **Step 2**: Click **"② Official Web Login"** and sign in with your official ASUS account in the pop-up window (login state is automatically encrypted and saved via DPAPI).
* **Step 3**: Enter the 4-digit check number (`CN`) from the sticker on the bottom chassis of your device and click **"③ Submit Redemption & Extract Link"**. Once successful, copy or open the `[https://one.google.com/offer/](https://one.google.com/offer/)...` activation link directly in your browser with one click.

### Option 2: One-Click Bootstrap Build from Source (Supports Direct `git clone` Build on Any Clean Machine Without MyASUS)

**Prerequisites**: Windows 10/11 (x64), [.NET 8.0+ SDK](https://dotnet.microsoft.com/download), and .NET Framework 4.8 Developer Pack.

> The build script includes **3-tier automatic dependency bootstrapping**: it first attempts to extract the original communication DLLs from an installed Microsoft Store version of MyASUS; if cloned onto a clean machine without MyASUS installed, the script automatically fetches the base runtime libraries from this repository's GitHub Release to complete preprocessing, compilation, self-testing, and packaging—**zero hardcoded paths, zero manual file copying**.

```powershell
git clone https://github.com/orval66666-source/myasus-gemini-benefit-tool.git
cd myasus-gemini-benefit-tool

# One-click execution: Dependency bootstrap -> Mono.Cecil de-containerization -> (Optional) PEVerify check -> Compile WPF client -> --selftest -> Package dist/
powershell -NoProfile -ExecutionPolicy Bypass -File .\Build-StandaloneLibs.ps1

```

---

## Compliance & Privacy Disclaimer

* This project is intended strictly for client architecture interoperability research and as a desktop utility for legitimate device owners. It **contains no hardcoded keys, batch enumeration, or automated polling logic**.
* All local session caches (`data/*.dat`) are encrypted locally on the user's machine via Windows DPAPI, are strictly excluded by `.gitignore`, and are never uploaded to any third-party servers.
