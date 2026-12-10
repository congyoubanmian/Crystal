# Crystal 服务端 Linux 控制台版（Server.Console）

`Server.Console` 是不依赖 WinForms 的服务端启动程序，可以在 Linux（也可以在 Windows）上运行。
游戏逻辑仍然是 `Server/`（Server.Library），这里只负责启动、停止、输出日志，并提供一个网页管理面板。

本目录的原创代码属于服务端组件，按仓库 [LICENSE](../LICENSE) 的划分采用 GPL-3.0-only。

## 环境要求

- .NET 8 SDK（编译）或 .NET 8 + ASP.NET Core 8 运行时（只运行）
- 一套游戏数据库：`Server.MirDB`、`Configs/`、`Envir/`、`Maps/`

## 中文数据库

[Crystal.Database](https://github.com/Suprcode/Crystal.Database) 里的 `cjlaaa` 是中文数据库，
物品、怪物、地图名和 NPC 对话都是中文（1139 个脚本文件中 868 个含中文）。
它的数据库版本是 105，服务端启动时会自动升级到当前版本 117。

```bash
git clone --depth 1 --filter=blob:none --no-checkout https://github.com/Suprcode/Crystal.Database.git
cd Crystal.Database && git sparse-checkout set cjlaaa && git checkout
```

`Jev` 数据库更新、内容更多，但都是英文，没有中文翻译。

## 安装（systemd）

```bash
sudo ./Server.Console/deploy/install.sh /path/to/Crystal.Database/cjlaaa
sudo nano /opt/crystal/appsettings.json     # 设置 Admin:Token
sudo nano /opt/crystal/Configs/Setup.ini    # 修改 GMPassword 等
sudo systemctl start crystal-server
journalctl -u crystal-server -f             # 查看日志
```

脚本会把程序发布到 `/opt/crystal`，并把 `Setup.ini` 的 `IPAddress` 改成 `0.0.0.0`、设置 `Language=Chinese`。
防火墙需要放行游戏端口 7000/TCP。

手动运行：

```bash
dotnet publish Server.Console -c Release -o /opt/crystal
cd /opt/crystal && dotnet Server.Console.dll
```

`Ctrl+C` 或 `systemctl stop` 会先停止游戏世界并保存账号、行会、商店数据，再退出。

## 配置

| 位置 | 项 | 说明 |
|---|---|---|
| `Configs/Setup.ini` `[General]` | `Language=Chinese` | 服务端提示语言，读取 `Localization/Chinese.json` |
| `Configs/Setup.ini` `[General]` | `Multithreaded`、`ThreadLimit` | 怪物 AI 线程数，见下面的资源说明 |
| `Configs/Setup.ini` `[Network]` | `IPAddress`、`Port` | 监听地址，外网访问要用 `0.0.0.0` |
| `appsettings.json` `Admin` | `Enabled`、`Url`、`Token` | 网页管理面板；也可用环境变量 `Admin__Token` |

## 网页管理面板

默认监听 `http://127.0.0.1:8090`，只接受本机访问。所有接口都要带 `Authorization: Bearer <Token>`。
没有配置 Token 时，每次启动会在日志里打印一个随机 Token。

远程使用时不要直接把 `Url` 改成 `0.0.0.0`，推荐 SSH 隧道或带 HTTPS 的反向代理：

```bash
ssh -L 8090:127.0.0.1:8090 user@your-server   # 然后在本机浏览器打开 http://127.0.0.1:8090
```

面板分六页：

- **概览**：对应 WinForms 服务端主窗口。运行状态、在线玩家、踢人、全服公告、日志（服务器/聊天/调试）、
  重启游戏世界、清除封禁 IP。
- **账号**：对应账号编辑窗口。按账号、角色名或 IP 搜索；设置管理员、封禁（原因、到期时间、快捷 1/7/30 天、永久）、
  要求下次登录改密码；重置密码；查看账号下的角色。修改立即生效，封禁时如果账号在线会被踢下线。
- **角色**：对应 WinForms 的玩家信息窗口，并补上了物品、技能、标记的编辑。
  - 账号在线时只能执行在线操作（踢下线、杀死、杀死宠物、送回绑定点、发消息）和禁言；修改数据前要先踢下线，
    否则客户端缓存的数据会和服务端不一致。
  - 离线时可以改角色名（检查重名和命名规则）、等级、经验、PK 值、性别、发型、当前位置、绑定点、金币、元宝，
    恢复已删除的角色；给背包或任务背包添加物品，修改数量、持久、附加属性，删除物品（包括身上装备）；
    学习、删除技能，改技能等级和快捷键；开关标记。
  - 所有修改都放到游戏线程里执行（`Envir.RunOnGameThread`），不会和游戏循环或账号存档同时修改数据。
  - 禁言不会写进存档，服务器重启后失效，这是原有行为。
- **数据库**：编辑物品、怪物、NPC、魔法、地图的基础字段，可以新增物品、怪物、NPC、地图（魔法不能新增）。
  地图还可以编辑刷怪点、安全区、传送点、矿区，怪物编号、地图编号旁边会显示对应的名称，不存在的编号保存时会被拒绝。
  还有任务（数据库里的字段）、商城（上架时输入物品编号）和攻城（弓箭手、城门、城墙、攻城器械、旗帜、控制点、附加地图）。
  - **可视化编辑地图**：在地图记录里点“可视化编辑”，画出地图的可走/墙格子（服务端直接读 `.map` 文件，
    不需要客户端素材），叠加刷怪点、安全区、传送点、矿区和 NPC。滚轮缩放，拖动空白处或右键平移；
    选中后拖动移动位置，右侧面板改数量、范围、目标地图等；工具栏的“+ 刷怪点”等按钮点地图即可添加；
    Delete 键删除。点“保存到编辑副本”后和其他修改一样需要“应用修改”。
  - **删除**：物品、怪物、NPC、地图、任务、商城、攻城可以删除（魔法不能）。删除前会检查引用：
    - 其他数据还指向它时拒绝删除并列出位置，例如怪物还在刷怪点里、物品还在商城里、地图上还有 NPC 或传送点指向它、
      任务是别的任务的前置任务；
    - 玩家数据和文本文件提到它时（背包、仓库、行会仓库、邮件、拍卖里的物品，站在这张地图上的角色，
      掉落/脚本/任务/配方文件里的行）列出来让你确认后再删。删除后这些物品会在加载时消失，文件里的行会失效。
    - 删除和其他修改一样先进编辑副本，点“应用修改”才生效，点“放弃修改”可以撤销。
  - 新增记录时，编号从“数据库里的计数器”和“已用最大编号”中较大的那个往上加。现有数据库里计数器可能比已用编号小
    （cjlaaa 的物品就是这样），WinForms 编辑器会因此生成重复编号。
  类里有些公开字段不会被 `Save()` 写进数据库（例如任务奖励、怪物的脚本标记），这些字段不显示，免得改了白改。
- **文件**：编辑 `Envir/` 下的文本文件：掉落、任务文本、配方、NPC 脚本、系统脚本、巡逻路线、名单。
  - 掉落和配方文件保存前会检查格式和物品名，有错误时列出行号，点击跳到对应行；确认后可以强制保存。
  - 保存时保留原文件的 BOM 和换行符，旧文件备份到 `Back Up/Files/`；如果文件在打开后被别人改过，会拒绝覆盖。
  - 掉落和 NPC 脚本改完后点“重新加载”立即生效；任务文本、配方、路线、名单需要重启游戏世界。
  - 只能编辑这几个目录里的 `.txt` 文件（系统设置目录 `Configs/` 还可以编辑 `.ini`），路径里的 `..` 等越界写法会被拒绝。
  - **系统设置**：`Configs/` 下的 `Setup.ini`、行会、钓鱼、邮件、精炼、婚姻、师徒、宝石、商品、矿区等设置文件。
    `.ini` 保存前检查格式（服务端按原样匹配段名和键名，所以多余的空格也会报错）。改完点“应用设置”：
    服务端重启游戏世界并重新读取所有设置。没点应用就停服的话，停服时也会先读取文件，不会被内存里的旧值覆盖。

### 数据库修改怎么生效

和 WinForms 编辑器一样，修改先保存在编辑副本里。页面顶部出现黄色提示条后，点“应用修改”：
服务端会停止游戏世界、把编辑副本写入 `Server.MirDB`（旧文件先备份到 `Back Up/Database/`）、再启动游戏世界。
在线玩家会被断开，所以最好在维护时间操作。点“放弃修改”会从 `Server.MirDB` 重新加载编辑副本。

注意：

- 编辑副本是启动时加载的。应用修改时写入的是编辑副本，运行期间游戏世界写进数据库的变化
  （例如商城库存）会被编辑副本覆盖，WinForms 编辑器也是这样。
- 掉落文件和 NPC 脚本是按名称引用物品、怪物的。改名后需要手动修改这些文件，页面保存前会提示。
- NPC 数据里的 `CollectQuestIndexes`、`FinishQuestIndexes` 只被读写、游戏逻辑没有用到，所以没有做编辑。
  任务和 NPC 的关联在任务的 `NpcIndex` 字段里。
  掉落、任务、商城、行会、攻城等编辑器也还没有网页版，见 [WEB-MIGRATION.md](WEB-MIGRATION.md)。

## 网页游戏客户端（第一阶段）

`Server.Console` 同时启动一个面向玩家的网页服务，默认 `http://127.0.0.1:8091`（`appsettings.json` 的 `Game` 段）：

- `/`：网页客户端。可以注册账号、登录、创建/删除角色、进入游戏，用键盘或鼠标走路、跑步，攻击、拾取，聊天，
  显示 HP/MP/经验和附近的玩家、怪物、NPC。
- `/ws`：WebSocket 网关。每个浏览器连接在服务端内部转成一个到游戏端口的 TCP 连接，协议和桌面客户端完全一样，
  所以服务端游戏逻辑不用改。玩家的真实 IP 会登记给服务端（`ProxiedConnections`），`MaxIP` 和封 IP 按玩家生效，
  不会因为都来自 127.0.0.1 而互相影响。
- 桌面客户端和网页客户端可以同时在线，互相看得见。

**画面目前是占位图形**：地图只画可走/墙格子，角色、怪物、NPC 是带名字的圆点。真实画面需要桌面客户端
`Data/` 目录里的 `.lib` 素材，这些素材不在仓库里（版权属于原游戏），需要你提供后再做转换和渲染，见
[WEB-MIGRATION.md](WEB-MIGRATION.md)。

对外开放时，把 `Game:Url` 留在 127.0.0.1，用 nginx/Caddy 做 HTTPS 反向代理（WebSocket 需要转发 `Upgrade` 头），
并把 `Game:TrustForwardedHeaders` 设为 `true`，服务端才会从 `X-Forwarded-For` 取玩家 IP。
不要在没有反向代理时打开这个选项，否则玩家可以伪造 IP。

## 资源占用（实测）

在 8 核 / 30 GB 的 Linux 机器上，用 `cjlaaa` 数据库（389 张地图、约 6.3 万只怪物）、0 名玩家测得：

| 配置 | 常驻内存 | 空闲 CPU |
|---|---|---|
| `Multithreaded=False` | 约 3.2 GB | 约 1 核 |
| `Multithreaded=True`、`ThreadLimit=2` | 约 3.4 GB | 约 1.6 核 |
| `Multithreaded=True`、`ThreadLimit=4` | 约 3.5 GB | 约 2.9 核 |

主循环不休眠，没有玩家时也会占满分到的 CPU 核，Windows 版也是这样。
所以 `ThreadLimit` 不要超过服务器核数减 1。

## Linux 相关改动

- `PathHelper.Resolve`：数据库和脚本里的路径是在 Windows 上写的，用 `\` 分隔，大小写也不统一
  （例如地图 `D2001` 对应文件 `d2001.map`）。在 Linux 上会先把 `\` 换成 `/`，找不到文件时再按不区分大小写匹配。
  Windows 上不做任何处理。
- 语言目录改用 `Path.Combine`，原来的 `@".\Localization\"` 在 Linux 上会变成一个奇怪的目录名。
- `log4net.config` 用 `/` 作为日志目录分隔符，日志写在 `Logs/` 下。
