# CS2 经典变异 · Dust II

Windows 本地单机模组，基于 CounterStrikeSharp。默认由 1 名玩家和 11 名 BOT 在 Dust II 上进行变异对战。

## 许可

本项目原创内容采用 [MIT NC（No Cloud）自定义许可](LICENSE)。NC 指禁止在公有云、私有云或混合云上部署、运行本项目或其修改版，包括免费和收费的云游戏与云端开服。允许本机和非云服务器运行，也允许在 GitHub 等平台托管、备份和分发文件。复制或分发时须保留完整许可。具体以 `LICENSE` 为准。

该许可在[标准 MIT](https://opensource.org/license/mit) 的基础上增加了云端使用限制。第三方组件和游戏资源各自遵循原许可。[CounterStrikeSharp v1.0.381 的许可例外](https://github.com/roflmuffin/CounterStrikeSharp/blob/v1.0.381/LICENSE) 明确列出 MIT，未明确涵盖本自定义许可。对外分发依赖该框架的插件前，需核实许可兼容性或取得相应授权。

## 玩法

- 开局随机分散，准备期 20 秒，随后随机产生两名母体。人类坚守 3 分钟获胜，全部感染则感染者获胜。
- 感染后原地转化，感染源回满生命。感染者阵亡后 3 秒复活。
- 人类伤害随感染人数增加，地图定时刷新补给箱。命中产生伤害飘字，累计造成 1000 点伤害触发“重创变异体”提示。
- 准备期按 **B** 选购装备。聊天输入 `!guns` 打开额外主武器菜单，`!cleargear` 清除道具记忆并保留主副武器。

## 变异体 BOT 追击

感染者在地面停滞约 1 秒时，插件会检查附近的人类和落脚点，尝试前进、侧绕或跳上低台。Dust II 的 B 门木板高点有专门的窗口绕行路线。辅助移动只调整 BOT 速度，感染仍须通过近战判定。

## 伤害与飘字

- 人类打变异体时，普通武器基础为 1.3 倍，高爆、燃烧瓶与燃烧弹为 4 倍。每次成功感染再乘以当前团队加成（每人 +10%，上限 +100%；初始母体不计）。
- AWP 未穿透的直击在上述计算后、命中部位和护甲结算前保底 210，不覆盖更高的团队加成。不回血、不升级时，满甲普通感染者（1800 血）两次头部加一次胸部或腹部即可击杀，顺序不限。高加成时可以更快；母体、精英及领主仍按自身血量结算。穿透命中保持原公式。
- 手雷、燃烧瓶和燃烧弹仍有飘字，颜色和普通命中一样。只向投掷者显示，按实际掉血计数；同一目标从首跳起 0.45 秒内的火焰伤害合并，避免密集重叠。

## 首次安装

1. 在 Windows x64 上安装 Steam、CS2 和 .NET 10 SDK。准备好 PowerShell、curl.exe 和 tar.exe。
2. 将仓库放在与 CS2 相同的 NTFS 卷中，放在游戏安装目录之外。启动器会在 `local/game` 中创建独立服务器目录，用硬链接共享 VPK 资源。请勿编辑其中的 VPK。
3. 在仓库根目录运行以下命令。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Setup.ps1
```

脚本下载 [Metamod:Source 2.0 build 1494](https://mms.alliedmods.net/mmsdrop/2.0/) 和 [CounterStrikeSharp 1.0.381 Windows 含运行时](https://github.com/roflmuffin/CounterStrikeSharp/releases/tag/v1.0.381)，核验 SHA-256 后解压至 `framework/` 并编译插件。离线构建时将对应压缩包以 `mm.zip`、`css.zip` 放在仓库根目录，在命令末尾加 `-Offline`。CS2 更新后可能需要调整依赖版本与校验值。

默认从 `C:\Program Files (x86)\Steam` 查找游戏。其他安装位置可设置环境变量，也可在当前 PowerShell 窗口中指定后直接启动。

```powershell
$env:STEAM_DIR = 'C:\Program Files (x86)\Steam'
$env:CS2_GAME_DIR = 'D:\SteamLibrary\steamapps\common\Counter-Strike Global Offensive\game'
.\ServerOnly.cmd
```

## 开服与连接

- **游戏已打开**　双击 `ServerOnly.cmd`，等待“服务器已启动”，点击“复制连接指令”。在 CS2 开发者控制台中粘贴整行命令并回车。点击“停止服务器”结束本地对局。
- **游戏未打开**　登录 Steam 后双击 `Start.cmd`，自动启动服务器与游戏并连接。结束后关闭专用服务器控制台。
- 仅用于本地练习。自动启动使用 `-insecure`，恢复正常在线游戏前请退出并从 Steam 重新启动 CS2。使用 UDP 27025 和每次启动随机生成的密码。不要转发连接指令或开放公网端口。

## 开发

修改 `Mutation/` 下的 C# 源码后执行 `dotnet build Mutation -c Release`，下次开服时启动器会复制新插件和 `mutation.cfg`。装备记忆保存在 `local/game/csgo/addons/counterstrikesharp/plugins/Mutation/local-loadout.json`。

本仓库仅包含模组源码、配置及启动脚本。游戏资源由本机 Steam 安装提供。Git 使用白名单，新增目录或其他类型的文件时请同时检查 `.gitignore`。请勿在这个工作目录执行 `git clean -fdx`，以免删除被忽略的本地文件。

离线数值回归测试（.NET 10，不需启动游戏）：`dotnet run --project tests/DamageTests.csproj -c Release`。
