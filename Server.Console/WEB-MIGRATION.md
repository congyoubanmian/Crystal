# 不能在 Linux 上运行的组件：网页化评估

代码行数是统计 `*.cs` 文件得到的。

| 组件 | 代码量 | 不能在 Linux 上运行的原因 | 网页化方案 | 状态 |
|---|---|---|---|---|
| 服务端主窗口（`Server.MirForms/SMain`） | 约 670 行 | WinForms | 内置在 Server.Console 的网页管理面板 | **已完成** |
| 服务端数据库编辑器（`Server.MirForms` 中约 40 个窗口） | 约 4.8 万行（含 Designer） | WinForms | 网页 CRUD 后台，复用 `Server.Library` 的数据类 | **已完成** |
| 游戏客户端（`Client/`） | 约 7.3 万行 | SlimDX/Direct3D 9、WinForms、NAudio、WebView2 | 重写渲染、输入和音频层，再加一个 WebSocket 网关 | **第一阶段完成**：网关、协议、登录/选角、走路、攻击、聊天（占位画面） |
| 素材编辑器（`LibraryEditor`）、素材查看器（`LibraryViewer`） | 约 5600 行 / 1150 行 | WinForms、System.Drawing、Squish (DXT) | 先做网页查看器，再做导入导出 | 未开始 |
| 更新管理工具（`AutoPatcherAdmin`、`AutoPatcherAdminV2`） | 约 1500 行 / 4100 行 | WinForms、WinSCP | 只服务于 Windows 客户端；改成网页客户端后不再需要 | 不建议做 |

## 1. 服务端主窗口（已完成）

见 [README.md](README.md) 的"网页管理面板"一节。

## 2. 数据库编辑器

WinForms 服务端除了主窗口，还有物品、怪物、NPC、地图、任务、魔法、掉落、商城、行会、攻城、账号、角色等编辑窗口。
它们读写的都是 `Envir.Edit` 里的 `*InfoList` 对象，最后调用 `SaveDB()` 写回 `Server.MirDB`。

已完成（`Server.Console/DbAdminApi.cs`）：
- `GET/PUT/POST /api/db/{type}`：用反射读取数据类的公开字段，支持文本、数字（按类型检查范围）、开关、枚举、
  多选枚举、坐标、颜色、属性表（`Stats`）。数据类以后新增字段时，网页上会自动出现。
- `/api/db/apply`：停止游戏世界 → 保存编辑副本 → 启动游戏世界。
- `/api/accounts`：账号搜索、封禁、管理员、重置密码。
- 嵌套列表：地图的刷怪点、安全区、传送点、矿区（整表提交，新刷怪点自动分配 `RespawnIndex`，编号引用会校验）。
- 任务、商城表；未被 `Save()` 持久化的字段自动隐藏。
- 角色编辑（`CharacterAdminApi.cs`）：基本信息、物品、技能、标记、在线操作；修改在游戏线程执行，在线时锁定。
- 攻城表及其嵌套列表；`Configs/` 设置文件编辑和重新加载（行会、钓鱼、邮件等系统设置都在这些文件里）。
- 地图可视化编辑器（`MapGridApi.cs`、`wwwroot/mapeditor.js`）：服务端用新的 `Map.LoadCellsOnly` 只读格子，
  不创建刷怪和 NPC；前端 Canvas 画格子和各类区域，支持缩放、平移、拖动、添加、删除。
- 删除记录（`DeleteCheck.cs`）：数据库引用阻止删除，玩家数据和文本文件引用需要确认。
- 文本文件编辑器（`FileAdminApi.cs`）：掉落、任务文本、配方、NPC/系统脚本、路线、名单；掉落和配方带校验；
  可以热重载掉落和 NPC 脚本。

还没做：
- 行会数据（成员、仓库、等级）：行会是运行时对象，WinForms 版也只编辑行会设置

数据库管理端已全部完成。

现在的临时办法：在 Windows 上用 WinForms 服务端编辑数据库，再把 `Server.MirDB` 上传到 Linux（替换前先停服）。

## 3. 游戏客户端（网页版）

可以复用的部分：
- `Shared/`：网络包定义（约 280 种服务端包、150 种客户端包）、枚举、物品和魔法数据结构。
- 服务端游戏逻辑完全不用改。

必须重写的部分：

| 层 | 现在 | 网页版 |
|---|---|---|
| 渲染 | SlimDX Direct3D 9，约 70 个 `.lib` 素材库 | WebGL（PixiJS），或者 Blazor WebAssembly 加 Canvas |
| 素材 | `.lib` 文件，每张图用 GZip 压缩 | 离线转换成 PNG/WebP 图集，按地图和角色按需加载 |
| 网络 | `TcpClient` 直接连 7000 端口 | 浏览器只能用 WebSocket：服务端加 WebSocket 监听，或者前面放 websockify 转发 |
| 界面 | 36 个对话框文件，基于 `MirControl` 自绘 | 在新渲染层上重写 `MirControl` 系列控件 |
| 声音 | NAudio | Web Audio API |
| 内嵌网页 | WebView2 | 不需要 |

两条技术路线：
- **Blazor WebAssembly（C#）**：`Shared/` 和很多客户端逻辑可以直接搬过来。缺点是首次加载要下载几 MB 的运行时，大量绘制调用要跨 JS 互操作，有性能开销。
- **TypeScript + PixiJS**：性能和加载速度更好，但网络包和数据结构都要用 TypeScript 重写一遍，并且要和 C# 端保持同步。

工作量估计：一名熟悉传奇客户端的开发者，做到能登录、走路、打怪、聊天，大约需要 2–3 个月；
功能完整（行会、交易、商城、英雄、所有技能特效等）要 6 个月以上。

分阶段进度：
1. **已完成**：WebSocket 网关（`GameWeb.cs`，带真实 IP 登记）、浏览器协议层（`wwwroot-game/proto.js`，
   包编号由服务端从共享枚举生成，不写死）、注册/登录/选角/创建/删除、进入游戏、走路/跑步（客户端预测，服务端纠正）、
   攻击、拾取、聊天、HP/MP/经验、附近对象。画面是占位图形。用 Node 脚本对真实服务端做了端到端测试。
2. **需要你提供素材**：桌面客户端的 `Data/` 目录（`.lib` 文件）。之后写跨平台的 `.lib` → PNG 图集转换工具，
   画出真实地图（`Map/` 素材库）、角色、怪物、NPC 和动画。动画帧的对应关系在 `Client/MirObjects/Frames.cs`，要逐个移植。
3. 背包、装备、NPC 对话、商店
4. 技能和特效、组队、行会、交易、邮件、拍卖等其余功能
5. 声音（Web Audio）

## 4. 素材工具

`.lib` 的格式在 `Client/MirGraphics/MLibrary.cs` 里（LibVersion 3，图片用 GZip 压缩）。
网页客户端本来就需要一个 `.lib` 转 PNG 图集的转换工具，网页素材查看器可以基于这个工具来做。
编辑功能（导入图片、DXT 压缩）可以先继续用 Windows 版工具。
