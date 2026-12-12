# 哔哩助理（独立维护版本）

本项目是 [Richasy/Bili.Copilot](https://github.com/Richasy/Bili.Copilot) 的独立维护版本。

- 与原项目相互独立：不向原项目提交改动，也不代表原项目
- 功能取舍与版本节奏由本仓库自行维护
- 原项目的设计、实现与文档版权归原作者所有

## 安装

前往 [Releases](https://github.com/MangMax/Bili.Copilot/releases) 下载最新的 `BiliCopilot_*.zip`，**完整解压**后双击 `Install.cmd`。

首次安装会请求管理员权限导入随包证书；应用本身按当前用户安装，不需要开启开发者模式，也不需要修改系统的 PowerShell 执行策略。

旧版本的压缩包中没有 `Install.cmd`，请在该文件夹打开 PowerShell 后执行 `powershell -ExecutionPolicy Bypass -File .\Install.ps1`。

## 从源码构建

```shell
git clone --recurse-submodules https://github.com/MangMax/Bili.Copilot.git
```

[bili-kernel](https://github.com/MangMax/bili-kernel) 和 [BBDownT](https://github.com/MangMax/BBDownT) 分别位于 Git 子模块 `externals/bili-kernel` 和 `externals/bbdownt`，通过 `ProjectReference` 直接引用。

弹幕渲染器（Danmaku.Core/Legacy/Share）已收编为 `src/Libs` 下的仓库内源码项目引用，不再依赖冻结二进制包。请安装 `global.json` 指定的 .NET SDK。

构建前需准备播放与混流依赖：

| 文件 | 目录 | 说明 |
| --- | --- | --- |
| `libmpv-2.dll` | `src\Desktop\BiliCopilot.UI\Assets\libmpv\x64`（或 `arm64`） | [mpv-winbuild](https://github.com/zhongfly/mpv-winbuild) 的 dev 构建，x64 取 `x86_x64`，arm64 取 `aarch64` |
| `ffmpeg.exe` | `src\Desktop\BiliCopilot.UI\Assets\ffmpeg\x64` | 同上仓库的 ffmpeg x64 构建 |

### 包身份

| 配置 | 包名 | 清单文件 |
| --- | --- | --- |
| Debug（开发调试） | `Mang.BiliCopilot.Dev` | `Package.Dev.appxmanifest` |
| Release（正式发布） | `Mang.BiliCopilot` | `Package.appxmanifest` |

两者包身份不同，可与原项目发布的包同时安装、互不覆盖。

## 测试与文档

- [单元测试工作流](.github/workflows/run-unit-tests.yml)列出了各项目的测试命令。[搜索恢复测试](tests/BiliCopilot.UI.Tests/SEARCH-RECOVERY-INVESTIGATION.md)需要单独编译。
- 在仓库根目录运行 `npm ci`，然后用 `npm run docs:dev` 预览文档或用 `npm run docs:build` 构建静态站点。

## 许可

[GPL-3.0](LICENSE)，与原项目一致。

## 致谢

- 上游项目：[Richasy/Bili.Copilot](https://github.com/Richasy/Bili.Copilot)
- [Windows App SDK](https://github.com/microsoft/windowsappsdk)
- [WinUI](https://github.com/microsoft/microsoft-ui-xaml)
- [BBDownT](https://github.com/LOVAHE/BBDownT)
- [哔哩哔哩-API 收集整理](https://github.com/SocialSisterYi/bilibili-API-collect)
- [BiliPai](https://github.com/jay3-yy/BiliPai)
- [AllLive](https://github.com/xiaoyaocz/AllLive)
- [jubo-live](https://github.com/xinshengxia/jubo-live)
