# AppImageManage

基于 **.NET 11 NativeAOT + Avalonia 12** 的 AppImage 桌面管理工具：集成到应用菜单、安全读取元数据、管理多来源更新（HTTP/SOCKS 代理、并发下载）、批量安装与卸载。

> 协议：**MITNC-1.0（MIT + No Claude License）**，全文见根目录 `LICENSE`，SPDX：`LicenseRef-MITNC-1.0`。协议模板：<https://github.com/the-shop/mitnc>。

---

## 功能概览

- **集成 AppImage**：把 AppImage 移动到默认目录（`~/AppImages`），生成 `.desktop` 入口和图标，`chmod 755` 并写入 `DESKTOPINTEGRATION=1`
- **安全元数据提取**：按 `dwarfsck/dwarfsextract` → `7zz`/`7z` → `unsquashfs`（纯托管 ELF 计算 SquashFS offset）→ `appimage-extract` 顺序尝试；默认禁止执行 `appimage-extract`，仅提取图标、`.desktop`、`.DirIcon`
- **多更新源**：Static URL（含 zsync）、GitHub、GitLab、Codeberg、Forgejo、FTP；支持读取 AppImage 内嵌 `.upd_info`
- **代理**：设置页可配置跟随系统 / 不使用 / 自定义代理（`http://`、`https://`、`socks4://`、`socks5://`）；更新队列可在每次更新前临时选择代理；FTP 更新源支持 HTTP CONNECT / SOCKS5 隧道
- **并发下载**：并发数 1–8 可配置（默认 3），并发下载 + 串行安装；每个任务显示百分比、字节进度、实时速度与状态；支持取消全部、重试失败项
- **界面**：已安装列表、搜索筛选、详情页、更新中心、批量安装页、设置页；单个 AppImage 使用精简预览窗口；同名冲突弹窗；运行中应用更新前明确提示
- **CLI**：与桌面端共用核心逻辑，支持表格与 `--json`（`schema_version: 1`）输出

---

## 目录与文件约定

| 项目 | 路径 |
| --- | --- |
| 默认 AppImage 目录 | `~/AppImages`（可在设置页修改，支持 `~`） |
| 图标目录 | `<默认目录>/.icons/<desktop 前缀>[.png/.svg/无扩展名]` |
| 桌面入口 | `~/.local/share/applications/<前缀>.desktop`（遵循 `XDG_DATA_HOME`） |
| 应用配置 | `~/.config/appimagemanage.conf`（`XDG_CONFIG_HOME`） |
| 设置 | `~/.config/appimagemanage.json` |
| 日志 | `~/.local/state/appimagemanage/appimagemanage.log`（超过 5000 行清空） |
| 回收站 | `~/.local/share/Trash/{files,info}` |
| 临时目录 | `$TMPDIR/appimagemanage-<runid>/{appimages,downloads}`，退出清理 |

### `appimagemanage.conf`

```ini
[DEFAULT]
fetch-updates-in-background = no

[app.<md5(绝对文件路径)>]
default_exec_arguments = --flag value
name = MyApp
file_path = /home/user/AppImages/MyApp.appimage
website = https://example.com

[app.<md5(绝对文件路径)>.update_manager]
manager = GithubUpdater
repo = owner/repo
repo_filename = MyApp-*.AppImage
allow_prereleases = True
```

更新源类型：`StaticFileUpdater`、`GithubUpdater`、`GitlabUpdater`、`CodebergUpdater`、`FTPUpdater`、`ForgejoUpdater`。

配置字段：

| 管理器 | 字段 |
| --- | --- |
| `StaticFileUpdater` | `url` |
| `GithubUpdater` | `repo`、`repo_filename`、`allow_prereleases` |
| `GitlabUpdater` | `repo_url`、`repo_filename` |
| `CodebergUpdater` | `repo`、`repo_filename`、`allow_prereleases` |
| `FTPUpdater` | `url`、`filename` |
| `ForgejoUpdater` | `repo_url`、`repo_filename`、`allow_prereleases` |

---

## 项目结构

```
AppImageManage/
├─ AppImageManage.slnx
├─ Directory.Build.props / Directory.Packages.props / global.json
├─ src/
│  ├─ AppImageManage.Core/            # 核心库
│  │  ├─ Config/IniConfig.cs          # INI 配置读写
│  │  ├─ Models/Models.cs
│  │  ├─ Provider/AppImageProvider.cs # 安装、元数据、提取链、桌面入口、回收站
│  │  ├─ Security/ElfUtil.cs          # ELF/AppImage 解析与 offset 计算
│  │  ├─ Update/                      # 6 种更新管理器 + 代理 + FTP 客户端
│  │  └─ Services/                    # 路径、设置、日志、CLI、批量更新
│  └─ AppImageManage.App/             # Avalonia 12 桌面界面（NativeAOT，linux-x64）
│     ├─ ViewModels/
│     ├─ Views/
│     └─ Services/
├─ tests/
│  ├─ AppImageManage.Core.Tests/      # 核心与端到端测试（隔离 HOME）
│  └─ testfiles/demo.AppImage         # 测试用示例 AppImage
└─ packaging/                         # desktop 文件与发布脚本
```

技术栈：

- .NET 11.0，`PublishAot=true`，Avalonia 12.2.2 + FluentTheme
- Compiled Bindings、CommunityToolkit.Mvvm 源生成、`System.Text.Json` 源生成
- 发布产物：`publish/AppImageManage` + `libSkiaSharp.so` + `libHarfBuzzSharp.so`

---

## 安全与更新机制

- 元数据提取顺序：`dwarfsck/dwarfsextract` → `7zz`（兼容 `7z`）→ `unsquashfs` → `appimage-extract`
- `block-unsafe-extractor = true` 时禁止执行 AppImage 自带 `appimage-extract`
- 仅提取 `*.png`、`*.svg`、`*.desktop`、`.DirIcon`，图标优先 SVG，支持无扩展名图标
- 更新可用性判断：
  - GitHub：`releases/latest` 或预发布列表；`sha256` digest 或文件大小；内嵌 zsync `SHA-1`
  - GitLab：`/api/v4/projects/<encoded>/releases`，文件长度比较
  - Codeberg：过滤草稿/预发布，按大小判断
  - Forgejo：`releases/latest` 或列表，按大小判断
  - Static：HEAD 失败回退 GET；内嵌 zsync 解析 `URL:` 头与 `SHA-1`
  - FTP：匿名 FTP（EPSV/PASV、LIST 通配递归、SIZE、RETR 流式下载）
- 内嵌更新信息读取：`readelf --string-dump=.upd_info --wide` 解析 `gh-releases-zsync|...` 与 `zsync|...`
- 更新替换沿用原 AppImage 文件名与桌面文件名，保留应用配置；运行中的应用默认阻止更新

---

## 界面说明

- 侧边栏：已安装应用 / 更新中心 / 设置
- 已安装列表：图标、名称、描述、版本与大小、可更新徽章、搜索筛选
- 详情页：版本/大小/类型/架构、更新源选择与动态表单、更新进度与取消、卸载确认、启动参数/环境变量/网站编辑、刷新元数据
- 更新中心：
  - 开始前可选择本次更新代理模式与下载并发数
  - 总体进度、成功/失败/取消计数、总速度与总字节
  - 每个任务独立状态与进度
  - 支持取消全部与重试失败项
  - 待更新应用正在运行时明确弹窗列出，关闭后可重试
- 打开方式：顶部按钮或 `Ctrl+O` 打开文件、命令行传入 AppImage 路径/`file://`、单个文件精简预览、多文件批量安装与信任确认、同名冲突选择
- 后台任务：更新检查和下载/安装批次由应用级协调器管理，切换页面（设置、已安装、更新中心、详情）不会丢失检查状态或中断下载；批次使用设置与代理快照，运行期间修改设置只影响后续任务；运行中再次点击“更新全部”会提示并跳转到当前任务；关闭窗口时若有进行中的任务会弹窗确认
- 安装前运行检测：更新下载完成后、安装前会再次检测目标应用是否正在运行；若运行中会弹窗提示，可选择“取消更新”“我已手动关闭，继续”或“由本应用关闭并继续”（先发送 SIGTERM 正常关闭，超时后强制结束）

---

## CLI

```text
AppImageManage [OPTION...]

--integrate <file> [-y] [--replace|--keep-both] [--update-url <url>]
--update <file> [-y] [--force] [--proxy <url>|--no-proxy]
--update --all [-y] [--force]
--remove <file> [--delete] [-y]
--remove-all [-y]
--list-installed [--json]
--list-updates [--json]
--list-update-managers
--set-update-source <file> --manager <Name> key=value ... [--unset]
--fetch-updates
```

全局参数：`--proxy <url>`（`http://`、`https://`、`socks4://`、`socks5://` 或 `none`）、`--no-proxy`、`--help`。

---

## 构建、发布与测试

环境：.NET SDK 11.0.100，Linux x64；元数据提取需要 `7z`/`7zz` 或 `unsquashfs`/`dwarfs` 之一。

```bash
# 构建
dotnet build AppImageManage.slnx

# 调试运行
dotnet run --project src/AppImageManage.App -- --list-installed
dotnet run --project src/AppImageManage.App

# NativeAOT 发布
./packaging/build.sh
# 等价于：
dotnet publish src/AppImageManage.App/AppImageManage.App.csproj -c Release -r linux-x64 -o publish

# 运行
./publish/AppImageManage
./publish/AppImageManage /path/to/Some.AppImage

# 测试（隔离 HOME）
dotnet run --project tests/AppImageManage.Core.Tests/AppImageManage.Core.Tests.csproj
```

测试覆盖：INI/桌面入口/通配符/代理校验/ELF offset/URL 解析/终端参数解析/端到端安装与卸载（使用 `tests/testfiles/demo.AppImage`）。

桌面入口模板：`packaging/appimagemanage.desktop`（`Exec=AppImageManage %U`，`MimeType=application/vnd.appimage`）。

> `publish/AppImageManage` 已是内置原生库的单文件可执行程序：`libSkiaSharp.so` 与 `libHarfBuzzSharp.so` 以嵌入资源打包，首次启动时释放到缓存目录并通过 `LD_LIBRARY_PATH` 重新执行自身，因此不需要在可执行文件旁边附带任何 `.so` 文件（如目录中仍存在旧的 `.so`，程序会优先直接使用它们）。

---

## Flatpak 打包

应用 ID：`io.github.ramoverflow.AppImageManage`  
运行时：`org.freedesktop.Platform//26.08`

```bash
# 构建单文件 .flatpak 捆绑包（输出到 publish/AppImageManage-0.1-beta-x86_64.flatpak）
./packaging/build-flatpak.sh

# 安装并运行
flatpak install --user --reinstall publish/AppImageManage-0.1-beta-x86_64.flatpak
flatpak run io.github.ramoverflow.AppImageManage
```

Flatpak 包内容：

- `/app/bin/AppImageManage`：单文件 NativeAOT 可执行程序（内置 SkiaSharp / HarfBuzzSharp）
- `/app/bin/7zz`、`/app/bin/dwarfsextract`、`/app/bin/dwarfsck`：内置安全元数据提取工具
- 桌面入口、图标、AppStream 元数据、协议与 7-Zip 许可文件

Flatpak 沙箱权限：`--filesystem=host`、`--filesystem=/tmp`、`--share=network`、`--socket=wayland`、`--socket=x11`、`--device=dri`、`--talk-name=org.freedesktop.Flatpak`。  
在 Flatpak 中桌面入口、图标与回收站写入宿主 `~/.local/share`，配置、日志与缓存保存在沙箱数据目录中。
