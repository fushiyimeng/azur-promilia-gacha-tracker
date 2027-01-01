# 抽卡数据管理工具

Windows x64 桌面程序，界面支持简体中文、繁體中文、日本語、한국어、English。用 WPF 展示采集和导入的抽卡数据，支持**从网络获取**（本机监听游戏通信，自动读取历史）与 **OCR 截图识别**两种采集方式。首次启动显示空白分析页，可导入 JSON 或开始采集。程序申请管理员权限，以便与以管理员身份运行的游戏窗口交互，并用于本机网络监听。

当前版本：**v1.5.1**

## 界面预览

| 抽卡分析 | 抽卡采集 · 从网络获取 |
| --- | --- |
| ![抽卡分析](docs/preview/1.png) | ![抽卡采集 · 从网络获取](docs/preview/2.png) |

## 选择版本

| 版本 | 运行方式 |
| --- | --- |
| 源码版 | 安装 .NET 10 SDK 和 x64 Python 3.13，按下面的步骤构建 |
| 轻量版 | 使用系统中的微软 .NET 10 Desktop Runtime（x64）和 Python 3.13（x64），再安装 `requirements.txt`（含网络获取依赖）。解压后打开 `GachaDesktop.exe` |
| 完整版 | 解压整个目录后双击 `Start.cmd`。它会检查并在需要时安装包内的微软 VC++ x64 运行时，再打开程序。附带目录内的 .NET Desktop Runtime、嵌入式 Python、OCR 与网络获取依赖和模型 |
| 极简版（仅网络获取） | 需系统已装 .NET 10 Desktop Runtime（x64），`Start.cmd` 会检测并提示下载；自带精简 Python 3.13 和网络依赖。不含 OCR 模型、OCR 依赖和立绘，只保留网络获取功能 |

把 ZIP 完整解压到可写的文件夹后启动。路径可以包含中文和空格，例如 `D:\游戏工具\抽卡记录`。完整版和轻量版附带 OCR 模型；极简版不含 OCR。EXE 在 Windows 显示来自未知发布者时，可先比对发布提供的 SHA-256。支持仍受 .NET 10 和 Python 3.13 支持的 Windows 11 x64，以及具备所需系统组件的受支持 Windows 10 x64 环境。Windows N 版运行 OpenCV 可能需要安装系统的 Media Feature Pack。

## 源码构建和轻量版依赖

```powershell
py -3.13 -m pip install -r requirements.txt
dotnet publish .\GachaDesktop.csproj -c Release
```

若使用 `python.exe`，用该环境的完整路径代替 `py -3.13`。程序会自动寻找装有依赖的 Python。`requirements.txt` 同时包含 OCR 依赖与网络获取依赖（pydivert、cryptography、lz4、protobuf）；极简版只需安装 `requirements-net.txt`。

## 从网络获取（v1.4 新增）

打开软件时，程序会**自动加载网络获取**（在本机启动 WinDivert 监听）。使用顺序必须是：**先打开本软件，再打开游戏并登录**。

1. 先打开本软件。状态栏会显示「网络获取已加载就绪，等待游戏启动…（请先打开游戏并登录）」。
2. 打开游戏并登录，等游戏加载完成。登录约 10 秒后，程序会通过游戏已经建立的连接自动请求 5 个 gacha_type 的抽卡历史；状态栏显示 `正在获取，进度：<卡池> - <已取>/<总数>，总进度 <百分比>%`。
3. 抓取完成后会显示「网络获取已完成：X 个卡池、Y 条记录。请点击「从网络获取」保存到账号。」（只统计有记录的卡池）。到「抽卡采集」页点第一个按钮「从网络获取」，或在「抽卡分析」页点「一键采集」，即可保存到当前 UID 账号。

「抽卡分析」页的「一键采集」= 优先尝试网络获取（最多等待 20 秒）；等待失败只显示原因，**不会自动启动 OCR**。网络获取与「OCR采集」相互独立，只有你点击「OCR采集」才会启动截图识别。

状态检测：

- 如果游戏（含启动器）在打开本软件之前就已经在运行，软件会提示「检测到游戏已在运行：网络获取无法接管已建立的连接…」。请完全退出游戏（包括游戏启动器），再打开本软件并进入游戏。
- 如果点击获取时游戏还没打开，会提示「网络获取已加载就绪，等待游戏启动…」。
- 如果软件先开、游戏后开仍然获取失败，会提示「仍未获取到网络数据。请等待游戏完全加载完成后再点击「从网络获取」；如果仍然失败，请提交问题，并改用「OCR采集」模式。」。
- 启动时默认关闭 OCR 预热（`keepOcrLoaded=false`、`preloadOcrOnStartup=false`），默认加载网络获取。
- **多区服智能识别**：网络获取会自动识别各服务器的游戏主程序（国服/国际服 `AzurPromilia.exe`、日服 `AzurPromiliaJP.exe`、台服 `AzurPromiliaTC.exe` / `AzurPromilia_TC.exe` / `AzurPromiliaGlobal.exe` 等），也会按游戏目录识别未知文件名的主程序（如 `AZUPRO_JP`、`AzurPromilia_TC_game`、`AzurPromilia_Game`），并排除启动器（`AZUPRO_JP_Gamelauncher.exe`、`launcher.exe` 等）、Mod 管理器、优化工具、反作弊和崩溃报告等辅助进程。
- **网关端口**：网络监听同时匹配国服/国际服网关 UDP `2001` 和日服网关 UDP `32001`（日服游戏日志中的 `gate1.azurpromilia.jp:32001`）。需要支持其他端口时可用环境变量 `GACHA_GATE_PORTS=2001,32001,...` 追加；普通使用无需设置。
- **空卡池与部分账号**：程序会依次请求 5 个 gacha_type；返回空记录的卡池按空池处理，不影响其他卡池。只要 5 个类型都收到响应、每个有记录的卡池都抓全，就判定网络获取完成；只保存有记录的卡池，新账号只有一两个卡池有记录时也能正常完成。
- **账号 UID**：网络获取优先从当前游戏会话日志（`PersistentDataPath/Log/MJLog_*.log`）里的真实 `roleUid` 读取账号 UID。日服 UID 的高 32 位与国服不同（例如日服账号的高位为 `81`，不能再用国服的 `(3<<32)+player_id`）；只有读不到游戏日志时才回退到旧算法。
- 即使某个区服改用了完全未知的可执行文件名，只要先打开本软件、再打开游戏并登录，程序仍会等待网络数据，抓取完成后同样可以保存；如果游戏已经在运行但未被识别，请完全退出游戏（包括启动器）后重试。

「从网络获取」仅限个人学习、研究、本人账号数据备份和统计等非商业用途，详见 [DISCLAIMER.md](DISCLAIMER.md)。

## 极简版（仅网络获取）

极简版去掉了 OCR 采集、OCR 模型/依赖和立绘，只保留网络获取与分析界面；资源只保留 5 星角色头像和 5 星灵子图标。.NET 10 Desktop Runtime 不再随包附带（Windows 默认只有 .NET Framework 4.x，并不自带 .NET 10，需要系统已安装 .NET 10 Desktop Runtime x64）；自带精简 Python 3.13 和网络依赖（pydivert、cryptography、lz4、protobuf），无需另外安装。解压后双击 `Start.cmd`：会先检查系统是否有 .NET 10 Desktop Runtime（x64），没有时弹窗并打开微软官方下载页，安装后再双击 Start.cmd 即可；直接双击 `GachaDesktop.exe` 时 .NET 也会弹出缺少运行时的提示。使用方式同「从网络获取」。

## 抽卡分析、筛选与导出

- **五星收藏**始终展示当前记录里全部五星（不随卡池筛选变化）。
- **卡池分析**标题右侧是一排独立筛选按钮：第一个是「全部卡池」，后面依次是当前数据中的 5 个卡池（如 弦定观测、羁点观测、新手观测、角色常驻、灵子常驻；名称随卡池规则和界面语言切换）。点击只改变下方「卡池分析」显示的卡池，不影响顶部统计、抽卡运气和五星收藏。
- 卡池分析柱状图沿用颜色：≤30 抽为绿色，31–60 抽为黄色，>60 抽为红色。已出五星的柱子在柱尾追加标签：
  - ≤20 抽：**超欧**（绿色）；21–30 抽：**欧**（绿色）；31–60 抽：不标字（黄色）；
  - 61 抽到「保底前 10 抽」之外：**非**（红色）；从保底前第 10 抽起（含该抽）到最后：**超非**（红色）。
  - 超非区间按各卡池 `hard_pity` 计算：90 抽保底为 80–90 抽（最后 11 抽，含 80），80 抽保底为 70–80 抽（含 70）；`已垫 N 抽` 是尚未出五星的当前垫抽，不标欧非。
- 点「导出…」时**默认格式为 PNG**，保存类型列表第一位是 PNG 图片（抽卡分析完整页面），后面依次是 Excel、CSV、纯文本、JSON；无论当前停在哪个页面（抽卡分析、抽卡采集、抽卡记录或 UI设置），PNG 导出的都是抽卡分析完整页面，不会导出当前其他页面，导出后仍留在原页面。PNG 只截取中间内容区（抽卡分析页内容），不包含左侧导航、账号选择、版本信息，也不包含卡池筛选按钮。若当前选中了某个卡池筛选，导出的卡池分析也只包含该卡池。

## UI 设置与背景

- 左侧导航的「UI设置」可以随时切换界面颜色（浅色/深色），切换后立即生效并保存到 `local-state/theme.json`，重启后保持。
- 「界面背景」可以选择本地图片（PNG/JPG/JPEG/BMP/WebP）或直接点击一张立绘作为主界面背景；立绘来自程序旁的 `resources/art/`。可以拖动「背景不透明度」调整（默认 35%），或点「恢复主题背景」回到纯主题背景。背景设置立即保存到 `local-state/background.json`，不进入更新清单和账号导出。
- 界面背景通过 `IWindowBackgroundProvider` / `WindowBackgrounds.Register()` 预留扩展接口，后续可以继续接入随机立绘、轮播等背景来源；内置 `image`（本地图片）和 `art`（立绘）两种来源。
- 背景图片以非交互底层绘制在主界面内容下方，并保留主题底色；半透明图片会与当前浅色/深色主题混合，不会透出桌面。极简版不含立绘资源，仍可使用浅色/深色主题和本地图片背景。
## UID 脱敏与本地缓存

- 设置（左下角齿轮）中的「显示完整 UID」默认关闭。关闭时，界面上的 UID 只显示前 3 位和后 2 位，中间用 * 代替（例如 `145******39`）；账户列表、提示和采集日志中的 UID 同样脱敏。
- 导出内容（PNG 完整页面、Excel、CSV、TXT、JSON）和导出文件名**始终脱敏**，不受「显示完整 UID」设置影响。脱敏过的 JSON 仍可导入预览，但不会绑定账号；需要保存时重新输入完整 UID。
- 发布说明、README、截图和问题反馈等公开内容中的 UID 必须脱敏（只保留前 3 位和后 2 位，例如 `123*******45`），不要写入完整 UID。
- 每次 OCR 采集只保留本次的 `local-state/runs/` 目录：开始新采集时旧目录自动删除；软件启动时也会清理遗留的旧目录，只保留最新一份。账号记录和最近一次网络获取的数据不受影响。

## 软件内更新

### 检查更新与当前版本

- 主界面左下角显示当前版本号（如 `v1.5.1`）；设置（左下角齿轮）中显示「当前版本：1.5.1（轻量版）」以及「检查更新」按钮，点击后会打开「软件更新」窗口。软件启动约 2.5 秒后也会在后台自动检查最新 GitHub Release 和同版本的新修订（正在采集时会跳过），发现新版本或修复更新时自动打开更新窗口，由你选择后台下载还是「暂不更新」。
- 更新窗口显示当前版本与最新版本/修订，可勾选要更新的版本（完整版 / 轻量版 / 极简版），并列出每个版本的更新方式与预计大小。窗口顶部会标明本次是「版本更新：v旧 → v新」还是「修复更新（同版本热修）：v版本 修订 旧 → 修订 新」，下方「修复内容」「更新内容」列出本次具体修复/更新了什么；按钮相应为「下载小更新」「下载修复」「下载完整包」或「下载并切换版本」，并可在未开始下载或已就绪时点「暂不更新」关闭窗口。

### 三个版本与版本切换

| 版本 | edition | 说明 |
| --- | --- | --- |
| 完整版 | `full` | 自带 .NET 10 Desktop Runtime、嵌入式 Python、OCR 与全部资源，下载即用 |
| 轻量版 | `lite` | 使用系统中的 .NET 10 Desktop Runtime 与 Python 3.13（需自行安装依赖） |
| 极简版（仅网络获取） | `netonly` | 仅网络获取；需系统已安装 .NET 10 Desktop Runtime（x64），不含 OCR 与立绘 |

- 程序自动识别当前安装的版本。更新时默认选中当前版本，也可以手动切换到其他版本。
- **切换版本总是下载所选版本的完整包**：即使目标版本号与当前版本相同，也不会使用小更新（各版本的文件集合与依赖不同）。更新窗口会提示「切换版本：将下载完整包」。
- 只有选择的版本与当前安装版本一致时，才可能使用同版本系列的小更新。

### 后台下载、暂停与停止

- 选择版本后点击下载按钮，程序会在后台下载并显示进度；**关闭更新窗口不会中断下载**，重新从设置点「检查更新」可再次打开窗口查看进度。启动自动检查弹窗时，可以直接点「暂不更新」关闭，不下载也不安装；之后仍可手动检查。
- 下载过程中可点「暂停」/「继续」；点「停止并清理」会取消当前下载或准备过程，并清理更新缓存（`local-state/updates/` 下的下载与暂存文件），之后需要重新下载。程序启动时也会清理遗留的更新缓存。
- 检查与下载阶段会按 Release 的 `SHA256SUMS` 校验清单和更新包的 SHA-256；下载完成后解压并准备更新。准备就绪后点「立即重启更新」，程序会关闭，由更新脚本替换程序文件并自动重启；账号与设置保留（见「local-state 保留」）。应用阶段的日志在 `local-state/update-apply.log`。
- 如果已经准备好一个更新、想改成其他版本，需要先点「停止并清理」，再重新选择并下载。

### 小更新：完整文件清单 + 累计增量包

从引入清单的版本开始，每个版本的安装目录根都带有一份 `update-manifest.json`，记录该版本**全部程序文件**的相对路径、SHA-256 和大小。清单不包含用户数据 `local-state/**`，也不包含 `update-manifest.json` 本身、`__pycache__/`、`*.pyc`、`Thumbs.db`、`.DS_Store`，以及运行期日志 `local_mitm_error.log`（任意层级同名文件、大小写不敏感；旧安装或脏构建目录里残留的 `collector/local_mitm_error.log` 不会进入更新清单）。所有程序文件都保留在安装目录中，客户端才能按目标清单逐个核对本地实际文件。

发布新版本时，除完整包外还会生成：

- `GachaDesktop-manifest-{edition}-v{to}.json`：目标版本的完整文件清单，携带 `revision`（修订号）、`fixes`（修复内容）、`features`（更新内容），以及可选相对 `base` 的累计增量包信息（`delta`）。
- `GachaDesktop-delta-{edition}-from-{base}-to-{to}.zip`（`revision > 1` 时为 `...-to-{to}-r{revision}.zip`）：只包含相对 `base` 新增或内容变更的目标文件；zip 根目录直接是 `files/<相对路径>`，不包含清单，也不包含被删除文件。

客户端检查更新时按以下条件判断能否使用小更新：

1. 两种触发：
   - **版本更新**：Release 版本比当前程序新，且所选版本与当前安装版本一致（切换版本见上一节，始终使用完整包）；
   - **修复更新（同版本热修）**：Release 版本等于当前程序版本，但清单 `revision` 大于本地 `update-manifest.json` 的 `revision`（不需要上传新版本号或新 tag）。
2. 找到清单资产 `GachaDesktop-manifest-{edition}-v{to}.json`，并通过 `SHA256SUMS` 校验；Release 的校验文件中必须有该清单行。版本更新时清单失败会回退完整包；同版本热修时没有可用的新修订或回退完整包则提示暂不可用。
3. 清单 `format == 1`、`version` 等于 Release 版本号、`edition` 与当前版本一致、`base <= version`、`revision >= 1`；`fixes`/`features` 为字符串数组；`files` 非空、路径安全且无重复、`sha256` 与 `size` 合法；`delta.files` 是 `files` 的子集；清单声明的 delta 资产存在且是 zip。
4. 当前程序版本 `>= manifest.base`，且当前版本与目标版本的主版本号相同（这是客户端支持的小更新跨度范围，没有其它跨度上限）。
5. 安装目录根的 `update-manifest.json` 存在且合法，其 `version` 等于当前程序版本、`edition` 等于当前版本；同版本热修还要求目标 `revision` 严格大于本地 `revision`。
6. 客户端按目标清单逐个读取本地实际文件并计算 SHA-256，找出缺失或内容不一致、需要变更的文件：只有这些文件**全部**列在 `delta.files` 中，且至少有 1 个文件需要变更时，才使用小更新；只要有任一需要变更的文件不在 `delta.files` 中（例如本地文件被改坏），就回退完整包（同版本热修若 Release 未提供完整包则提示无法直接应用）。如果本地文件已与目标清单完全一致：同版本热修只会把本地 `update-manifest.json` 同步到目标修订并视为已完成（不下载完整包）；版本更新时仍回退完整包。

版本更新时，任一条件不满足（当前版本低于 `manifest.base`、没有本地清单、版本跨度超出支持范围、清单没有 `delta` 或 delta 资产不存在、需要变更的文件未全部包含在 delta 中等）都会自动回退到所选版本的完整包；切换版本也始终使用完整包。同版本热修优先使用增量包（`base` 可以保持为 `1.5.0` 生成累计增量，这样 v1.5.0 和 v1.5.1 的用户都能覆盖），Release 若同时提供完整包则可在无法应用增量时回退完整包；即使 Release 只上传清单和增量包（不上传新完整包）也可以完成同版本热修。小更新只下载增量包，不会下载完整包；界面显示的是本地实际需要变更的文件数与增量包大小。

增量包是相对 `base` 的**累计**增量，`base` 不要求等于当前版本：例如发布 1.5.1 时以 1.5.0 为 `base` 生成 delta，当前为 1.5.0 的用户以及中间跳过的 1.5.x 用户都可以使用它——目标清单中内容未变的文件本地已一致，只要需要变更的文件都在 `delta.files` 中即可。脚本要求 `base <= 目标版本`；跨主版本（如 1.x → 2.x）时客户端不会使用小更新，会回退完整包。

小更新应用流程：下载增量包并校验 → 核对包内每个文件都在 `delta.files` 中，且大小、SHA-256 与目标清单一致 → 合并替换增量文件，并写入新的 `update-manifest.json`（保留 `local-state`）→ 删除旧清单中有而新清单中没有的文件（因此删除的文件不需要、也不应放进 delta zip）→ 自动重启。相对 `base` 新增或内容变更的目标文件必须出现在 delta 中。

### local-state 保留

- `local-state/` 保存账号、设置、采集截图、网络获取日志/快照（`local-state/net/`）和更新缓存（`local-state/updates/`）等用户数据。
- `local-state/**` 不进入清单和增量包；完整包更新镜像替换时显式排除 `local-state/`，小更新合并替换同样排除它，因此两种更新都会保留账号与设置。
- 用脚本生成清单和增量包时同样排除 `local-state/**`；发布完整包前请确认包内没有 `local-state/`。
- 网关运行期日志 `local_mitm_error.log` 不纳入更新清单：当前版本的源码把该日志写到 `local-state/net/`（已随 `local-state/**` 排除）；旧安装或脏构建目录里可能残留的 `collector/local_mitm_error.log` 由脚本按文件名忽略大小写、任意层级排除，不进入 `files` 或增量包。

### 文件命名、manifest 格式与 delta zip

- `--from-version` 与 `--to-version` 都使用三段数字版本号（如 `1.4.1`、`1.5.0`，不带 `v`）；`--to-version` 对应 Release tag 去掉 `v`（`v1.5.0` → `1.5.0`）。`--edition` 只能是 `full`、`lite`、`netonly`。
- 固定文件名：
  - 清单：`GachaDesktop-manifest-{edition}-v{to}.json`
  - 增量包：`GachaDesktop-delta-{edition}-from-{base}-to-{to}.zip`
  - 完整包：沿用现有发布命名，名称需包含 `-win-x64-{edition}` 并以 `.zip` 结尾（如 `GachaDesktop-win-x64-lite-v1.5.0.zip`）
  - `manifest.delta.asset` 必须与增量包文件名完全一致；发布时不要重命名清单或增量包。
- 清单 schema（字段名、顺序固定，不能增加额外字段；下面的示例只示意两个文件，实际 `files` 必须列出目标包的全部程序文件）：

```json
{
  "format": 1,
  "version": "1.5.1",
  "edition": "lite",
  "base": "1.5.0",
  "revision": 2,
  "fixes": ["修复日服/台服客户端进程识别问题", "网络获取在未识别到进程时仍可等待并保存"],
  "features": ["更新界面显示版本更新/修复更新及修复、更新说明"],
  "files": [
    {
      "path": "GachaDesktop.dll",
      "sha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
      "size": 123456
    },
    {
      "path": "collector/game_window.py",
      "sha256": "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210",
      "size": 7890
    }
  ],
  "delta": {
    "asset": "GachaDesktop-delta-lite-from-1.5.0-to-1.5.1-r2.zip",
    "files": ["GachaDesktop.dll", "collector/game_window.py"]
  }
}
```

- `revision`：修订号，默认 `1`；版本更新时一般为 `1`，同版本热修依次递增（`2`、`3`…）。`fixes`/`features` 分别为本次修复、更新/新增内容的字符串数组，会显示在更新窗口；`revision > 1` 时必须至少有一项非空。旧版 v1.5.0 清单没有这三个字段，客户端把缺失的 `revision` 当作 `1`。
- `files`：目标版本的**完整**程序文件清单，按 `path` 排序。`path` 一律使用 `/`，为相对安装目录根的路径，支持中文和空格，不能是绝对路径或包含 `..`。示例中的 `sha256` 是占位值，实际为 64 位小写十六进制。
- 排除项：`local-state/**`、任意层的 `update-manifest.json`、`__pycache__/`、`*.pyc`、`Thumbs.db`、`.DS_Store`，以及运行期日志 `local_mitm_error.log`（`collector/local_mitm_error.log` 或任意层级同名文件，大小写不敏感）；清单和 `delta.files` 的路径不得指向这些排除项。
- `delta`：为 `null`，或 `{"asset": "...zip", "files": [...]}`。`delta.files` 只列出相对 `base` 新增或 SHA-256 变化的目标文件（按路径排序），必须是 `files` 的子集；不含被删除文件，也不含未变化的文件。
  - 不传 `--old`（首次发布）：`base` 等于 `to`，`delta` 为 `null`。
  - 传了 `--old` 但相对 `base` 没有新增/变更文件（完全相同，或只有删除、只有被排除文件发生变化）：仍生成清单，`base` 为 `--from-version`，`delta` 为 `null`，**不生成**增量 zip。
  - 同版本热修：`--to-version` 与已发布版本相同（例如 `1.5.1`），`--revision` 递增，`--old` 仍可指向 `1.5.0` 基线以生成累计增量；也可指向上一修订的 `1.5.1` 包生成更小的热修增量（此时低于 `base` 的旧版本会回退完整包）。
- 增量 zip：根目录直接是 `files/<相对路径>`，条目集合与 `delta.files` **完全一致**（没有多余条目，也不包含 `update-manifest.json` 或其它清单文件）；条目按路径排序；每个文件的大小和 SHA-256 与目标清单一致。`revision == 1` 时文件名为 `GachaDesktop-delta-{edition}-from-{base}-to-{to}.zip`；`revision > 1` 时在末尾加 `-r{revision}`（例如 `...-to-1.5.1-r2.zip`），`manifest.delta.asset` 必须与文件名一致，避免替换 Release 资产时撞名。
- 完整包 zip 必须包含位于包根的 `update-manifest.json`（内容与外部清单一致）。全量更新使用镜像替换安装目录，如果包里没有这个文件，旧的 `update-manifest.json` 会被删掉，之后的小更新会因缺少本地清单而回退完整包。

### 发布流程与发布清单

脚本 `packaging/make_update_patch.py` 只依赖 Python 标准库，在项目根目录运行。`--old` 与 `--new` 都可以是解压目录或 zip，脚本会自动定位含 `GachaDesktop.exe` 的包根目录；输出文件名固定，不支持自定义文件名。`--revision` 指定修订号（默认 1），`--changes-file` 传入 `{"fixes":[...],"features":[...]}` 更新说明；脚本生成后会重新读取清单并校验增量包，通过后才写入输出目录。

推荐流程（对 `full`、`lite`、`netonly` 分别执行）：

1. 构建目标版本的完整包目录；上一版本目录或 zip 作为 `base`（首次发布不需要）。
2. 用脚本生成清单与增量包，把清单写入目标包根的 `update-manifest.json`，并更新 `SHA256SUMS.txt` 中的清单/增量包行。
3. 把已包含 `update-manifest.json` 的目标目录压成完整包 zip（名称含 `-win-x64-{edition}`）。如果先打了完整包 zip 再运行脚本，`--write-manifest` 无法改写 zip，需要手动把清单放进 zip 包根；脚本不会修改输入 zip。
4. 把完整包 zip 的 SHA-256 写入同一个 `SHA256SUMS.txt`（与清单、增量包行合并并保留其他行）。可以用打包流程统一计算；也可以先写入完整包行，再运行脚本的 `--sha256sums`（脚本只替换/追加清单与增量包行，其他行原样保留）。脚本可重复运行，产物一致。
5. 把所有资产一起上传到**同一个 GitHub Release**，tag 使用 `v{to}`（如 `v1.5.0`）。

增量小更新示例（轻量版 1.5.0 → 1.5.1）：

```powershell
python -B packaging/make_update_patch.py `
  --old "D:\release\1.5.0\GachaDesktop-win-x64-lite-v1.5.0" `
  --new "D:\release\1.5.1\GachaDesktop-win-x64-lite-v1.5.1" `
  --edition lite `
  --from-version 1.5.0 `
  --to-version 1.5.1 `
  --output-dir "D:\release\1.5.1\assets" `
  --sha256sums "D:\release\1.5.1\assets\SHA256SUMS.txt" `
  --write-manifest
```

首次发布（不传 `--old`，只生成完整清单，`base=to`、`delta=null`）：

```powershell
python -B packaging/make_update_patch.py `
  --new "D:\release\1.5.0\GachaDesktop-win-x64-lite-v1.5.0" `
  --edition lite `
  --to-version 1.5.0 `
  --output-dir "D:\release\1.5.0\assets" `
  --sha256sums "D:\release\1.5.0\assets\SHA256SUMS.txt" `
  --write-manifest
```

- 增量示例会生成 `GachaDesktop-manifest-lite-v1.5.1.json` 和 `GachaDesktop-delta-lite-from-1.5.0-to-1.5.1.zip`；首次发布示例会生成 `GachaDesktop-manifest-lite-v1.5.0.json`（无 delta）。`--write-manifest` 把同一份清单写入 `--new` 目录根的 `update-manifest.json`。对 `full`、`netonly` 换成对应目录与 `--edition` 重复执行。
- 传 `--old` 时 `--from-version` 必填且不能高于 `--to-version`；不传 `--old` 时即使给了 `--from-version` 也会按 `base=--to-version` 处理并提示忽略。`--from-version` 是增量基线 `base`，不必等于用户的当前版本（累计增量）。
- 如果 `--new` 是 zip，脚本不会修改输入 zip，`--write-manifest` 只会提示需要把 `update-manifest.json` 加进完整包 zip；推荐把 `--new` 指向解压目录，写好清单后再压缩。
- `--sha256sums` 会读取已有文件，替换/追加清单与增量包的行，保留注释、空行与其他行（如完整包行）；输出为 UTF-8 无 BOM 并沿用原换行风格，文件不存在时会新建。脚本不计算完整包 zip 的哈希，需由打包流程写入同一个 `SHA256SUMS.txt`。
- 生成后自检会重新读取清单并校验增量 zip：条目集合、顺序与 `delta.files` 一致，每个文件的大小、SHA-256 与清单一致，且没有多余路径。可用 `python -B tests/test_update_patch.py` 运行脚本的离线测试。

发布清单（每个需要发布的版本）：

| 资产 | 是否必需 | 说明 |
| --- | --- | --- |
| `GachaDesktop-win-x64-{edition}-v{to}.zip` | 版本更新时必需；同版本热修可选（建议同步替换） | 完整包；名称含 `-win-x64-{edition}` 且以 `.zip` 结尾；包内必须有包根的 `update-manifest.json`（同版本热修时内含最新 `revision`） |
| `GachaDesktop-manifest-{edition}-v{to}.json` | 必需 | 目标版本完整文件清单，文件名固定；同版本热修时替换原文件，`revision` 递增 |
| `GachaDesktop-delta-{edition}-from-{base}-to-{to}[-r{revision}].zip` | 有新增/变更文件时必需 | 仅当清单 `delta` 非空时存在；内容与 `delta.files` 完全一致；`revision > 1` 时文件名带 `-r{revision}` |
| `SHA256SUMS.txt` | 必需 | 至少包含清单行与 delta 行（如有），以及完整包行（如有）；同版本热修后必须重新上传；客户端取名称以 `SHA256SUMS` 开头、以 `.txt` 结尾的第一个资产，请只保留一份 |
| Release tag | 版本更新必需；同版本热修沿用已有 tag | `v{to}`，如 `v1.5.1`，对应清单中的 `version`（去掉 `v`） |

- 完整包及其**包内 `update-manifest.json`** 是最重要的兜底：Release 缺少清单资产、清单未通过 `SHA256SUMS` 校验、清单没有 `delta`、delta 资产不存在，或本地清单/文件不满足小更新条件时，客户端都会自动改用完整包；切换版本也依赖完整包。
- 上传前请确认 `SHA256SUMS.txt` 同时包含清单、增量包（如有）和完整包的正确哈希行；校验文件缺少增量包行会导致小更新下载校验失败。不要上传输出目录中残留的旧 manifest 或旧 delta（脚本在没有新增/变更文件时不会生成 delta；若输出目录留有同名旧 delta 会给出提示）。

#### 同版本热修 / 内容更新发布流程（v1.5.1 起）

v1.5.1 起，小修复或数据更新（例如游戏新增 UP 角色/灵子、只改 `collector/data/names.json`、`net_hero.json`、`net_soul.json`、`net_gacha.json`、`bundled/data/ui.json`、图标资源或 `collector/game_window.py` 等文件）可以**不升版本号、不新建 Release**：替换现有 `v1.5.1` Release 里的清单、增量包和 `SHA256SUMS` 即可，客户端启动时自动检查 `revision`，提示「修复更新（同版本热修）」。

1. 从已发布版本（例如 `v1.5.0` 的固定基线包）复制出新的目标包目录，版本仍为 `1.5.1`；替换需要修的一个或几个文件（不要删除 `update-manifest.json` 之外的用户文件；`local-state` 不参与）。
2. 写一个更新说明文件 `changes.json`，例如：

```json
{
  "fixes": ["修复部分服务器进程识别不到导致网络获取/OCR 不可用"],
  "features": ["新增 UP 角色与灵子数据"]
}
```

3. 生成清单/增量包（base 建议保持 1.5.0，生成累计增量，这样 1.5.0 与 1.5.1 用户都能直接取用；`--revision` 从 2 开始递增）：

```powershell
python -B packaging/make_update_patch.py `
  --old "D:\release\1.5.0\GachaDesktop-win-x64-lite-v1.5.0" `
  --new "D:\release\1.5.1\GachaDesktop-win-x64-lite-v1.5.1" `
  --edition lite `
  --from-version 1.5.0 `
  --to-version 1.5.1 `
  --revision 2 `
  --changes-file "D:\release\1.5.1\changes.json" `
  --output-dir "D:\release\1.5.1\assets" `
  --sha256sums "D:\release\1.5.1\assets\SHA256SUMS.txt" `
  --write-manifest
```

4. 把新的 `GachaDesktop-manifest-{edition}-v1.5.1.json`、`GachaDesktop-delta-{edition}-from-1.5.0-to-1.5.1-r2.zip` 和更新后的 `SHA256SUMS-v1.5.1.txt` 上传/替换到现有 `v1.5.1` Release（旧资产先删除或替换；Release tag/版本号不变）。完整包可选：若只上传增量包和清单，用户客户端可凭增量完成修复；若上传替换后的完整包（包内 `update-manifest.json` 应为 revision 2），本地文件被改坏的用户或新装用户也能直接得到修复后的完整版本。
5. 客户端在下次启动或手动检查时读取到同一版本但更高的 `revision`，在更新窗口显示「修复更新（同版本热修）：v1.5.1 修订 1 → 修订 2」以及修复/更新内容，用户选择「下载修复」或「暂不更新」。下载增量、校验、合并替换并写入新清单（revision 2）后重启，版本号仍是 1.5.1。

- 不建议对已发布版本重新生成 `revision=1` 的清单：客户端只会把 `revision` 更高的清单视为可用修复；每次热修都递增 revision。
- 旧版 v1.5.0 客户端不认识同版本热修（只认更高版本号），所以 v1.5.0 → v1.5.1 仍是「版本更新」；从 v1.5.1 起后续修复才走同版本热修。
- `--revision > 1` 时脚本要求至少有一个变更文件和非空 `fixes`/`features`；没有变化或只改了被排除项时无法生成有效热修。

### 旧版本与首次升级

- v1.5.0 之前的版本（含 1.4.1、1.3.x）没有内置更新器，第一次仍需手动下载并解压 v1.5.1 完整包。
- 已装 v1.5.0 的用户可以直接在软件内更新到 v1.5.1：v1.5.0 是首个携带 `update-manifest.json` 的版本，本次是版本更新，只下载 v1.5.0 → v1.5.1 的增量包，不需要重新下载完整包。
- v1.5.1 起支持同版本热修复/内容更新：以后的修复和新 UP/灵子数据可以通过替换少量文件完成，不再需要升级版本号；更新窗口会显示是版本更新还是修复更新，并列出修复/更新内容。
- v1.5.1 是后续热修的基线版本；清单新增 `revision`、`fixes`、`features` 字段，`base` 保持 `1.5.0` 可同时兼容 v1.5.0 与后续 v1.5.1 修订用户。
- 安装目录没有合法的 `update-manifest.json`（例如首次升级到带清单的版本、文件被删除或损坏、版本或 edition 与当前程序不一致）时，客户端不会使用小更新，而是下载所选版本的完整包；完整包安装完成后会带上新的 `update-manifest.json`，之后的小更新才会生效。

## 语言和名称对照

左下角齿轮打开「设置」，可分别选择显示语言和游戏语言。界面颜色与背景在左侧「UI设置」中调整。界面默认简体中文，游戏默认自动识别。OCR 采集前可直接在游戏内打开历史记录，按 F3 开始。开发者模式也在设置中。诊断日志保留原始语言。

简中、繁中、日文、英文共用 PP-OCRv5_mobile_rec。韩语可手动指定，使用 [korean_PP-OCRv5_mobile_rec](https://huggingface.co/PaddlePaddle/korean_PP-OCRv5_mobile_rec)。自动模式在需要时才尝试韩语。模型文件位于 models/official_models/korean_PP-OCRv5_mobile_rec。

名称表 `collector/data/names.json` 按游戏 ID 对齐简中、繁中、日文、英文和韩文，覆盖现有的 24 个角色与 78 个灵子。简中、繁中、日文和英文来自 Azur Promilia Wiki 的[角色](https://azurpromiliawiki.net/zh-cn/characters/)和[灵子](https://azurpromiliawiki.net/zh-cn/spirits/)列表。

韩文主名称按 ID 核对自 Azur Vibe 的[角色图鉴](https://azur.vibeattic.com/heroes)和[灵子图鉴](https://azur.vibeattic.com/souls)。洛卿使用 [AP.DB 双语条目](https://azurpromilia.kr/character/%EB%82%99%EA%B2%BD)的 `낙경`。部分社区写法和带角色前缀的灵子名作为别名，来自 AP.DB 的[角色](https://azurpromilia.kr/character)和[装备](https://azurpromilia.kr/equip)列表。星临者的男女写法都映射到已有的星临者条目。

新增译名时填写对应语言字段，其他已核实写法可添加到 `aliases`。未收录的韩文名称保留原文和能识别的星级。用于自动选择 OCR 模型的历史页标题候选在 `collector/data/buttons.json`。修改后重启软件。

## OCR 采集与本地文件

OCR 采集支持全屏和窗口化。首次使用时勾选要采集的卡池，选项会自动保存。点击「OCR采集」后切到游戏按 F3。采集过程中按 F3 暂停或继续，按 F4 停止本轮。程序用历史页上的两个图标定位，请保持历史记录界面可见，采集时保持游戏窗口的位置和大小。

F3 的窗口识别支持多区服：按游戏主程序名（`AzurPromilia.exe`、`AzurPromiliaJP.exe`、`AzurPromiliaTC.exe`、`AzurPromilia_TC.exe`、`AzurPromiliaGlobal.exe` 等）、游戏目录（`AZUPRO_JP`、`AzurPromilia_TC_game`、`AzurPromilia_Game` 等）和本地化游戏窗口标题识别游戏窗口，并排除启动器、Mod 管理器、优化工具、反作弊、崩溃处理器、浏览器等辅助窗口。这样日服/台服客户端按 F3 不会被误判为“未切到游戏窗口”。

采集入口也根据图标定位。程序从观测主页的兑换图标换算详情按钮，再通过概率说明图标和右上角关闭图标找到历史记录标签。历史页加载后，从原有双锚点定位卡池，翻页直接点击右下图标中心。

页码区域识别到数字（包括只有 1 页、显示 `1/1` 的卡池）就会正常采集；页码区域完全空白、识别不到数字时才按空池跳过。有内容但页码或名称截图识别失败的池也会单独跳过，日志会给出原因。本次仅更新成功采集的卡池，已有的其他卡池记录继续保留。

`local-state/` 在运行时建立，包含 UID 文件夹、导入后保存的账号数据、采集截图和用户配置，也包括 `local-state/net/` 里的网络获取日志、快照。发布项目时排除该目录。

游戏头像、灵子图标和立绘独立放在程序旁的 `resources/`，程序从该目录加载。资源来源见 `resources/来源.md`。

## 上游组件

- [.NET](https://dotnet.microsoft.com/download/dotnet/10.0) 和 [Windows Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)，相关许可和声明随运行时提供。
- [Microsoft Visual C++ x64 Redistributable](https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist)，完整包附微软签名的原版安装器，按安装器显示的许可条款使用。
- [Python](https://www.python.org/)，许可证随嵌入式运行时提供。Python wheel 由 [PyPI](https://pypi.org/) 分发，保留各 wheel 的许可和发行元数据。
- 网络获取使用 [pydivert](https://github.com/GreatFruitOmsk/pydivert)、[cryptography](https://cryptography.io/)、[lz4](https://github.com/python-lz4/python-lz4)、[protobuf](https://protobuf.dev/)；许可随对应 Python 包一并提供。
- PaddleOCR 的三个识别和检测模型采用 Apache-2.0，模型说明和许可位于 `models/official_models/`。[通用检测](https://huggingface.co/PaddlePaddle/PP-OCRv5_mobile_det) · [通用识别](https://huggingface.co/PaddlePaddle/PP-OCRv5_mobile_rec) · [韩语识别](https://huggingface.co/PaddlePaddle/korean_PP-OCRv5_mobile_rec)

项目源码采用 [MIT 许可证](LICENSE)。第三方组件和游戏资源按各自许可使用。

## 免责声明

「从网络获取」功能仅限个人学习、研究、技术交流，以及本人账号的数据备份和统计等非商业用途。使用时必须遵守所在地法律法规及游戏用户协议；因使用本功能产生的账号处罚、数据丢失或其他任何损失，均由使用者自行承担。完整条款见 [DISCLAIMER.md](DISCLAIMER.md)。
