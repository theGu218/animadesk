# AnimaDesk

轻量、完全离线运行的 Windows WPF 桌面宠物（`.NET 10` / `C#`，零第三方 NuGet 依赖）。

默认陪伴角色为基于 AI 拟人形象制作的 **GPT 娘**，追求**“认得出她、感觉她有自己的生活节奏，又能安静陪你做事、随时交回控制权”**的桌面陪伴体验。

---

## 核心特性

- **多种停放与活动方式**：
  - **自由悬停**：感知多显示器任务栏与软件窗口上沿（按实际净空与遮挡裁切），支持窗沿散步、晃腿坐姿、自主飞行与扑翅接住。
  - **原地站立**：放在哪儿就稳稳站定，可独立开关自主飞行与窗沿跟随。
  - **附近活动**：以松手位置为常驻点，在约四分之一屏幕的安全范围内横向散步、展翅换高度并适时返航；重新拖放即可更换常驻点。
- **自主生活、短期情绪与主动回应（P1～P5）**
  - **主动关注**。在「设置中心 → 行为偏好」选择偶尔、适中或经常。默认每 8～20 分钟有一次机会，忙碌时跳过。她可能偷偷看你，也可能在你空闲 10 分钟后恢复操作时打个招呼。安静陪伴时暂停。
  - **鼠标互动**。打开「常规 → 眼神跟随鼠标」并关闭鼠标穿透，靠近停留时她可能歪头。选「附近活动」后，她还可能朝鼠标方向走几步，停一会儿再回家。只在本机判断，不记录输入内容或鼠标轨迹。
  - **[短期情绪](docs/2027-01-01-短期情绪与主动回应.md)**。摸头后会愉悦一阵，深夜依然会犯困。10 秒内戳身体 4 次，她会短暂委屈，能自己恢复，也可以摸头安抚。心情只在本次运行中保留。
  - **学习与休息**：支持捧书阅读、写代码与摸头回应，按实际学习时长留出休息留白与舒缓小动作，避免一直循环学习。
  - **本地作息与精力**：早上 6～9 点渐醒、午后 12～16 点浅犯困、晚 19 点后渐懒；支持「夜间自动入睡」（凌晨 1:10～1:55 间空闲入睡、早 7 点自动醒来），完整保护互动、叫醒与手动哄睡。
- **细腻动画与轻内存占用**：
  - 右键「互动小动作」可以分别点播「托腮发呆」和「认真思考」。她也会根据困意和学习后的休息状态自主选择，另有动作可选时不会接连摆出两种托腮姿势。
  - 支持 2x 高清精灵图、局部二维分层微动（呼吸、眨眼、摆尾、抖翼、摸头回应）与视频提帧大动作（小翼飞行、双向散步、全身伸懒腰、蜷尾入睡）。
  - 外挂大图集采用轻校验、按需解码与闲置 30 秒自动释放（容量 2 LRU 缓存），主窗口启动工作集约 `145 MiB`，闲置回落约 `127 MiB`。
- **完整控制权与低打扰设计**：
  - 独立「设置中心」窗口与右键 / 系统托盘菜单三端同步，即时保存至 `%APPDATA%\AnimaDesk\settings.json`。
  - 支持活泼自由 / 安静陪伴切换、50%～200% 缩放（`Ctrl + 滚轮`）、鼠标穿透、多屏唤回主屏、13 方向防抖眼神跟随与可关闭的轻量文字气泡。

---

## 角色素材说明

- 由于整套高清动画图集体积较大，仓库已通过 [.gitignore](.gitignore) 排除 `characters/*/spritesheet.png` 及 `characters/*/animations/*.png`，仅保留程序源码、测试、辅助脚本、设计文档与清单配置 `characters/gpt-dragon/character.json`。
- 运行桌宠时，需在 `characters/gpt-dragon/` 目录下放置对应的 `spritesheet.png` 及可选外挂动画图集；未放置的可选外挂动作会自动平滑回退，不影响基础运行。
- 托腮发呆（V4，`Daydream`）使用 `animations/daydream-v1.png`，认真思考（V6，`Think`）使用 `animations/think-v3.png`。两套均为 8 列 × 13 行，每格 30 毫秒。请分开保存，缺少其中一套时仍能点播另一套。

---

## 项目结构

```text
AnimaDesk.sln
├── 启动AnimaDesk.bat                 # Windows 快捷启动脚本（首次运行自动 Debug 构建）
├── src/
│   ├── AnimaDesk.Core/               # 纯 C# 核心逻辑（零 WPF 依赖：状态机、物理、视线、微动、作息、配置）
│   └── AnimaDesk.App/                # WPF 桌面端（透明置顶渲染、Win32 窗沿感知、托盘、设置中心）
├── tests/
│   ├── AnimaDesk.Core.Tests/         # 独立确定性单元测试与 4×8 小时压测（267 项）
│   └── AnimaDesk.App.Checks/         # WPF 离屏渲染、睡眠、缓存与真实窗口回归检查
├── characters/
│   └── gpt-dragon/character.json     # 角色动作清单与帧时序配置（图集 PNG 需本地放置）
├── tools/                            # 图集重构与视频动画处理辅助脚本
└── docs/                             # 设计文档、自主生活规划与阶段验收记录
```

---

## 环境要求与构建运行

- **运行环境**：Windows 10 / 11，已安装 [.NET 10 SDK](https://dotnet.microsoft.com/)（项目为纯 .NET 10，无第三方 NuGet 依赖）。

### 编译与运行

```powershell
# 编译 Release 版本
dotnet build src/AnimaDesk.App/AnimaDesk.App.csproj -c Release

# 或直接运行（需本地已放置角色图集）
dotnet run --project src/AnimaDesk.App/AnimaDesk.App.csproj -c Release
```

也可以在放置好本地角色图集后，直接双击根目录的 `启动AnimaDesk.bat` 启动 Debug 版本。

### 运行自动化测试与检查

> `AnimaDesk.Core.Tests` 和 `AnimaDesk.App.Checks` 均为独立可执行程序，请使用 `dotnet run` 执行。

```powershell
# 运行全部核心逻辑测试与 32 小时确定性压测（267 项）
dotnet run --project tests/AnimaDesk.Core.Tests/AnimaDesk.Core.Tests.csproj -c Release

# 运行 WPF 离屏动作、缓存与睡眠检查（需本地具备角色图集）
dotnet run --project tests/AnimaDesk.App.Checks/AnimaDesk.App.Checks.csproj -c Release -- --motions
dotnet run --project tests/AnimaDesk.App.Checks/AnimaDesk.App.Checks.csproj -c Release -- --cache
dotnet run --project tests/AnimaDesk.App.Checks/AnimaDesk.App.Checks.csproj -c Release -- --sleep
```

---

## 文档导航

- 角色设计理念与动画制作约定：[docs/GPT娘-设计交接.md](docs/GPT娘-设计交接.md)
- 自主生活与附近活动路线图（P1～P7）：[docs/2026-12-31-自主生活与附近活动.md](docs/2026-12-31-自主生活与附近活动.md)
- 版本演进记录：[CHANGELOG.md](CHANGELOG.md)

---

## 开源协议

本项目采用 [MIT License](LICENSE) 开源。
