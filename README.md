# Gear Lever .NET（.NET 11 NativeAOT + Avalonia）

将 [mijorus/gearlever](https://github.com/mijorus/gearlever)（Python + GTK4/Adwaita）完整改写为 **.NET 11 + Avalonia 12** 的桌面应用，并保持与原版兼容的目录布局、安全提取机制与更新机制，同时新增代理选择、并发下载、下载显示优化和界面重做。

> 本项目采用 **MITNC-1.0（MIT + No Claude License）**，协议全文见仓库根目录 `LICENSE`，上游协议模板：<https://github.com/the-shop/mitnc>；SPDX：`LicenseRef-MITNC-1.0`。  
> 本项目重新设计了应用图标，不复用原版 GPL 图标；`tests/testfiles/demo.AppImage` 仅作为原版测试素材用于兼容性测试，遵循其上游授权。  
> 本仓库核心目标不是“另起炉灶”，而是在不破坏已有已集成应用、配置和更新源的前提下完成原生 AOT 移植。

---

## 1. 原项目分析（Python / GTK4）

| 模块 | 原版实现 | 关键行为 |
| --- | --- | --- |
| 入口与 CLI | `main.py`、`Cli.py` | GApplication + 自定义选项：`--integrate` / `--update` / `--remove` / `--remove-all` / `--list-installed` / `--list-updates` / `--list-update-managers` / `--set-update-source` / `--fetch-updates`，列表命令支持 `--json`（`schema_version: 1`） |
| AppImage 管理 | `providers/AppImageProvider.py` | 解析 `~/.local/share/applications/*.desktop`，校验 `TryExec` 指向的 AppImage 与内容类型，生成安全的桌面入口和图标，负责卸载/回收站/运行 |
| 配置 | `lib/ini_config.py`、`json_config.py` | `~/.config/gearlever.conf`，节名 `app.<md5(file_path)>` 与 `app.<md5(file_path)>.update_manager`；v2 之前为 `settings.json` / `apps.json`，首次启动自动迁移 |
| 设置 | GSettings `it.mijorus.gearlever` | 默认目录、是否移动文件、外部目录应用、终端应用命名、精简预览、安全提取开关、后台检查更新、调试日志 |
| 更新 | `models/*Updater.py` | 6 种更新源：Static URL（含 zsync）、GitHub、GitLab、Codeberg、Forgejo、FTP；支持 AppImage 内嵌 `.upd_info`（`gh-releases-zsync|...`、`zsync|...`） |
| 安全机制 | `_extract_appimage`、`set_trusted` | 元数据提取按 `dwarfsck/dwarfsextract` → `7zz` → `unsquashfs`（纯 ELF 计算 offset）→ `appimage-extract` 顺序；默认 `block-unsafe-extractor=true` 禁止执行 AppImage 自带 `appimage-extract`；安装后 `chmod 755`；桌面入口注入 `DESKTOPINTEGRATION=1` |
| 界面 | `GearleverWindow`、`AppDetails`、`MultiInstall`、`MultiUpdate` | 已安装列表、详情页、更新源表单、环境变量/启动参数/网站编辑、多文件安装、顺序逐个更新（Update all） |

原版的若干可用性/并发痛点：

- “更新全部”逐个串行下载，进度只按应用个数平均，无法看到每个文件的下载进度、速度与大小。
- 没有代理配置，下载只能走系统默认网络。
- 元数据提取依赖 `get_appimage_offset` 脚本、`file` 命令等外部工具。
- 更新源与实际安装路径按 `md5(file_path)` 绑定，配置格式变更会破坏已有安装。
- 卸载/替换时存在配置丢失或桌面入口路径混用的问题。

---

## 2. 新项目结构

```
Gearlever.net/
├─ Gearlever.Net.slnx
├─ Directory.Build.props / Directory.Packages.props / global.json
├─ src/
│  ├─ Gearlever.Core/                 # 无 UI 的核心库（可 NativeAOT/可测试）
│  │  ├─ Config/IniConfig.cs          # ConfigParser 兼容的 gearlever.conf 读写
│  │  ├─ Models/Models.cs
│  │  ├─ Provider/AppImageProvider.cs # 安装、元数据、提取链、桌面入口、回收站
│  │  ├─ Security/ElfUtil.cs          # 纯托管 ELF/AppImage 解析与 offset 计算
│  │  ├─ Update/                      # 6 种更新管理器 + HTTP/SOCKS 代理 + 自研 FTP 客户端
│  │  └─ Services/                    # 路径、设置、日志、CLI、批量更新、旧配置迁移
│  └─ Gearlever.App/                  # Avalonia 12 桌面界面（NativeAOT，linux-x64）
│     ├─ ViewModels/                  # 列表、详情、更新队列、多文件、设置
│     ├─ Views/                       # axaml 视图 + 自绘对话框
│     └─ Services/                    # 图标加载（PNG/SVG/无扩展名）、格式化
├─ tests/
│  ├─ Gearlever.Core.Tests/           # 97 项核心与端到端测试（隔离 HOME）
│  └─ testfiles/demo.AppImage
└─ packaging/                         # desktop 文件与发布脚本
```

技术栈：

- **.NET 11.0**、`PublishAot=true`、`InvariantGlobalization=false`
- **Avalonia 12.2.2** + FluentTheme（Dark 定制色板）、Compiled Bindings、CommunityToolkit.Mvvm 源生成
- 无反射 JSON（`System.Text.Json` source generation）、无反射视图定位、无动态 XAML 加载
- 发布产物：`publish/gearlever`（约 30 MB 的 NativeAOT 可执行文件）+ `libSkiaSharp.so` + `libHarfBuzzSharp.so`

---

## 3. 与现有 Gear Lever 的兼容性

### 3.1 目录与文件

| 项目 | 兼容路径 |
| --- | --- |
| 默认 AppImage 目录 | `~/AppImages`（可通过设置修改，支持 `~` 展开） |
| 图标目录 | `<默认目录>/.icons/<desktop前缀>[.png/.svg/无扩展名]` |
| 桌面入口 | `~/.local/share/applications/<前缀>.desktop`，遵循 `XDG_DATA_HOME` |
| 主配置 | `~/.config/gearlever.conf`（`XDG_CONFIG_HOME`），保留未知节与 `[DEFAULT]` |
| 设置 | 标准项与 GSettings `it.mijorus.gearlever` 双向同步（`gsettings` 可用时）；新增项保存在 `~/.config/gearlever.net.json` |
| 日志 | `~/.local/state/gearlever/gearlever.log`，超过 5000 行清空 |
| 回收站 | `~/.local/share/Trash/{files,info}`，写入 `.trashinfo` |
| 临时目录 | `/tmp/it.mijorus.gearlever-<runid>/{appimages,downloads}`，退出清理 |

### 3.2 配置格式（直接兼容原版）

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

- 首次启动若 `gearlever.conf` 不存在，会按原版逻辑从 `settings.json` / `apps.json` 迁移：读取 `fetch-updates-in-background`、`website`、各更新源的 `update_manager_config` / `update_url`。
- 更新源类型与名称保持原样：`StaticFileUpdater`、`GithubUpdater`、`GitlabUpdater`、`CodebergUpdater`、`FTPUpdater`、`ForgejoUpdater`。
- 字段名、布尔值（`True`/`False`/`yes`/`no`）和 `--set-update-source key=value` 的校验规则与原版一致。
- 迁移时保留用户自定义的更新源（相比原版刷新元数据会丢失更新配置的问题做了修复）。

### 3.3 安全机制（完全保留并增强）

1. 元数据提取顺序与原版一致：`dwarfsck/dwarfsextract` → `7zz`（兼容 `7z`）→ `unsquashfs` → `appimage-extract`。
2. `appimage-extract` **默认被禁止**（`block-unsafe-extractor = true`）。只有用户明确在设置中关闭安全选项后才会在临时目录执行 AppImage 副本。触发限制时的错误信息语义与原版一致。
3. AppImage 的 SquashFS offset 改为纯托管 ELF 解析（等价于原版 `get_appimage_offset.sh`），不再依赖 shell/od/awk。
4. 仅提取 `*.png`、`*.svg`、`*.desktop`、`.DirIcon`，并优先 SVG 图标；图标扩展名沿用 Python `os.path.splitext` 行为（`.DirIcon` 生成无扩展名图标文件，界面按文件头识别 PNG/SVG）。
5. 安装后强制 `chmod 755`（`rwxr-xr-x`），桌面入口写入 `TryExec`、`Exec`、`Icon`、`X-AppImage-Version`、`X-AppImage-Name`，并追加 `DESKTOPINTEGRATION=1`。
6. 原版“保留启动参数”的逻辑保持一致：仅当用户修改过启动参数时才在更新时保留旧参数，否则采用新版 AppImage 自带默认参数。
7. 应用运行检测使用 `ps -eo exe`；更新前默认阻止运行中的应用；`gtk-launch`/NixOS `appimage-run`/FUSE 提示行为保留。

### 3.4 更新机制

- 支持原版 6 种管理器、相同 API 端点、相同资产匹配（glob + 架构筛选）与相同可用性判断：
  - GitHub：`releases/latest` 或 prerelease 列表；`digest sha256` / 文件大小；内嵌 zsync 的 `SHA-1` 比较。
  - GitLab：`/api/v4/projects/<urlencoded>/releases`，HEAD/长度比较。
  - Codeberg：过滤草稿/预发布，按大小判断。
  - Forgejo：`/api/v1/repos/.../releases/latest` 或列表，按大小判断。
  - Static：HEAD 失败回退 GET 流；内嵌 `zsync` 解析 `URL:` 头、`SHA-1` 比较。
  - FTP：使用自研匿名 FTP 客户端（EPSV/PASV、LIST 通配递归、SIZE、RETR 流式进度），不依赖已废弃的 `FtpWebRequest`。
- 内嵌更新信息仍通过 `readelf --string-dump=.upd_info --wide` 解析 `gh-releases-zsync|...` 与 `zsync|...`。
- 替换更新使用原文件路径与桌面文件名，不产生重复条目；卸载/回收站/配置清理逻辑一致。
- 离线/API 失败时返回 `null` 表示“未知”，与原版“有配置但无法获取元数据”区分。

### 3.5 CLI 兼容

沿用原版全部参数与输出格式（表格对齐、`--json` 的 `schema_version: 1` 与字段名）：

```bash
gearlever --integrate <file> [-y] [--replace|--keep-both] [--update-url <url>]
gearlever --update <file> [-y] [--force] [--proxy <url>|--no-proxy]
gearlever --update --all [-y] [--force]
gearlever --remove <file> [--delete] [-y]
gearlever --remove-all [-y]
gearlever --list-installed [--json]
gearlever --list-updates [--json]
gearlever --list-update-managers
gearlever --set-update-source <file> --manager <Name> key=value ... [--unset]
gearlever --fetch-updates
```

新增全局选项：`--proxy <url>`（支持 `http://`、`https://`、`socks4://`、`socks5://`，或 `none`）与 `--no-proxy`。

---

## 4. 新增与优化

### 4.1 可选代理（更新下载时）

- **设置页**：代理模式 = 跟随系统/环境变量、不使用代理、自定义代理；地址支持 HTTP/HTTPS 以及 SOCKS4/SOCKS5（HTTP 客户端通过 `SocketsHttpHandler` + `WebProxy`，不需要额外依赖）。
- **更新中心（每次更新时临时选择）**：开始更新前可选择“跟随设置 / 不使用代理 / 自定义代理”，自定义地址即时校验；代理仅作用于本次更新批次，结束后自动恢复。此时代理同时用于 API 元数据请求、zsync 文件与 AppImage 下载；FTP 更新源额外支持 HTTP CONNECT / SOCKS5 隧道。
- **CLI**：`--proxy` / `--no-proxy` 可用于任意命令。
- 无效代理地址不会导致崩溃：设置页/更新队列会阻止提交并提示；底层网络工厂会回退到系统代理并记录日志。

### 4.2 并发下载与显示优化

- 下载并发数可配置（1–8，默认 3）：设置页作为默认值，更新中心开始前也能调整，并记住上次选择。
- 更新流程改为 **并发下载 + 串行安装**（安装涉及配置文件和 desktop 数据库，必须串行）：下载互不阻塞，安装阶段短暂串行。
- 每个应用独立状态：排队中 / 下载中 / 安装中 / 完成 / 失败 / 已取消。
- 显示优化：
  - 总体进度条 + 已完成数量 + 下载中/安装中/排队/失败/取消统计；
  - 总下载速度、已下载/总大小；
  - 每个任务显示百分比、字节进度、实时速度与安装阶段；
  - 支持“取消全部更新”和“重试失败项”；
  - 更新完成后自动刷新已安装列表，保留失败原因。
- 修复了原版 `cleanup()` 删除整个下载目录、在并发场景会误删其他任务临时文件的问题：现在每个管理器只清理自己的临时文件。

### 4.3 界面与打开体验

- 全新深色现代界面：左侧导航（已安装应用 / 更新中心 / 设置）、顶部操作栏、底部状态栏、圆角卡片、状态徽章。
- 已安装列表：图标（PNG/SVG/无扩展名自动识别）、名称、描述、版本与大小、可更新徽章、即时搜索筛选。
- 应用详情：更清晰的信息分层（版本/大小/类型/架构胶囊）、更新源选择与动态表单（内嵌源只读提示）、更新进度与取消、卸载确认、启动参数/环境变量/网站编辑、刷新元数据、打开所在文件夹。
- 打开 AppImage：
  - 顶部“打开 AppImage”或 `Ctrl+O` 多选打开；
  - 命令行传入一个或多个 `file://` / 路径参数直接打开；
  - 单个文件且开启“精简预览 UI”时使用紧凑无边框感窗口（仅图标、名称、按钮）；
  - 多个文件进入批量安装页，可逐个查看详情或确认来源后一次全部加入应用菜单；
  - 同名应用冲突弹窗：取消 / 保留两者 / 替换旧版本。
- 启动器/桌面入口文件见 `packaging/it.mijorus.gearlever.desktop`（`MimeType=application/vnd.appimage`）。
- 相关对话框（确认、错误、信任勾选、冲突选择）全部自绘，适配深色主题，无第三方弹窗依赖。

### 4.4 其他修复

- 安装时同步更新应用名称，避免下载更新后配置中的 `name` 被随机临时文件名覆盖。
- 刷新元数据不再丢失自定义更新源。
- 替换安装时保留原应用配置（网站等），而不是先卸载删除配置。
- 同名冲突检测兼容“保留两者”带 `(版本)` 后缀的桌面名称以及 `X-AppImage-Name`。
- “更新全部”与“发现 N 个更新”使用同一份更新可用集合；若待更新应用正在运行，不再静默显示“没有更新”，而是明确弹窗列出需要关闭的应用（部分应用可更新时其余应用照常进入更新队列），批量更新执行前也会再次检查运行状态。
- 所有 JSON 使用源生成，Avalonia 使用编译绑定，满足 NativeAOT 裁剪要求。

---

## 5. 构建、发布与测试

环境：.NET SDK 11.0.100，Linux x64，`7z`/`7zz` 或 `unsquashfs`/`dwarfs`（安全提取链会按可用工具自动回退；`readelf` 用于内嵌更新信息）。

```bash
# 还原与构建
dotnet build Gearlever.Net.slnx

# 调试运行（CLI 或 GUI）
dotnet run --project src/Gearlever.App -- --list-installed
dotnet run --project src/Gearlever.App

# NativeAOT 发布（当前仓库已生成 publish/gearlever）
./packaging/build.sh
# 等价于：
dotnet publish src/Gearlever.App/Gearlever.App.csproj -c Release -r linux-x64 -o publish

# 运行发布产物
./publish/gearlever --help
./publish/gearlever /path/to/Some.AppImage

# 核心与端到端测试（使用隔离 HOME，不会触碰真实 ~/AppImages）
dotnet run --project tests/Gearlever.Core.Tests/Gearlever.Core.Tests.csproj
```

已在本机验证：

- `dotnet build Gearlever.Net.slnx`：0 错误。
- `dotnet publish ... -r linux-x64`：NativeAOT 成功，生成 `publish/gearlever`。
- 端到端：用原版测试 `demo.AppImage` 完成集成（7z 安全提取元数据）→ 生成 `~/AppImages/helloworldappimage.appimage`、无扩展名图标、`.desktop`、`gearlever.conf` md5 节；`--list-installed --json` 输出正确；`--remove` 移入回收站并清理 desktop/图标/配置。
- 更新：本地 HTTP 服务器提供修改后的 AppImage，`--set-update-source ... StaticFileUpdater` → `--list-updates` → `--update -y` 成功替换并保持配置。
- 代理：通过本地 HTTP 代理执行 `--update <file> --proxy http://127.0.0.1:8766`，代理日志确认连通性探测与文件下载均经过代理。
- 测试项目：97 项断言全部通过（含 INI/桌面入口/通配符/代理校验/ELF offset/端到端安装卸载）。
- GUI：`publish/gearlever` 与 `publish/gearlever <AppImage>` 在当前 Wayland/X11 桌面启动无异常输出。

> 提示：Avalonia 的 XAML 中已全部替换弃用的 `Watermark` 为 `PlaceholderText`；`dotnet publish` 后需保留可执行文件同目录的 `libSkiaSharp.so` 与 `libHarfBuzzSharp.so`。
