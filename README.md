# OHC-PC01A · Train Sim World 5

桥接程序用 Windows USB HID 读取实体档位，通过游戏的本地接口移动驾驶室手柄。它会自动识别以下车型的两端驾驶室。

| 路线 | 车型 |
| --- | --- |
| 西海岸主线 | Class 350/1、Class 377/2 |
| 布莱顿主线 | 南方铁路 Class 377/4、Gatwick Express Class 387/2 |
| 训练中心 | Class 323 |

1. 连接手柄，双击 OHC-PC01A-TSW5.exe。游戏尚未运行时，点「启动 TSW5（API）」。也可以在 Steam 的 TSW5 启动选项里加上 -HTTPAPI，以后直接从 Steam 启动。
2. 进入支持车型的驾驶席并停车。把实体手柄放在最大常用制动档，Class 350/1 用 B8，其余车型用 B3。点「接管并切回游戏」。若 Windows 未自动切换，按 Alt+Tab 返回游戏。
3. 接管时，桥接程序会把游戏主手柄对齐到实体的空档或制动档。之后每次拨动，桥接程序都会读取游戏档位来确认。如果用键盘或鼠标移动过游戏手柄，拨动实体手柄即可重新对齐。换车或换端之后重新接管。

| 实体主手柄 | Class 350/1 | Class 377/2、377/4、387/2、323 |
| --- | --- | --- |
| P1–P4 | P1–P4 | P1–P4 |
| P5 | P4 | P4 |
| N | 空档 | 空档 |
| B1–B8 | 12.5% 起，每档加 12.5%，B8 为 100% | B1–B3 同名，B4–B8 保持 B3 |
| EB | 紧急制动 | 紧急制动 |

快速降低牵引档时，驾驶室手柄会依次经过中间档位。例如 P4 快速回空档时，HUD 会依次显示 P3、P2、P1、N。拨入制动档或 EB 会立即结束这段过渡。

勾选「同时使用实体换向器」后，Class 350/1 在 B8（100% 常用制动）时换向，其余车型在 N 时换向。实体「前／切／后」分别对应游戏的「前进／切（空档）／后退」。游戏换向器的「关闭」档可用鼠标操作。主钥匙、电源、鸣笛、车门和警报确认继续用游戏原有操作。

如果游戏窗口外移动了实体手柄，返回游戏后再拨一次才会发送新档位。若断开手柄或离开驾驶席，重新连接或入座后再点「接管并切回游戏」。如果拨杆同时触发游戏菜单，可在 Steam 库中打开 TSW5 的「属性 → 控制器」，将该游戏的 Steam 输入设为禁用。

窗口分别显示 TSW5 API 和驾驶席的连接状态。绿色表示已连接，红色表示未连接。右上角的「黑夜模式」开关会即时切换主题，程序会记住选择。

如果启动按钮触发 Steam 注册表不可写提示，请检查 EXE 是否从低完整性目录运行。把 EXE 放到普通应用目录（例如 C:\Software\OHC-PC01A-TSW5）再启动。也可以为游戏设置 -HTTPAPI 并从 Steam 库启动。

[更新日志](CHANGELOG.md)

## 下载与构建

Windows x64 可执行文件可在 [Releases](../../releases) 下载。发布的 EXE 使用本地自签名证书，Windows 可能显示 SmartScreen 提示。

在包含 `Bridge.cs` 和 `Bridge.ico` 的目录中，用 PowerShell 运行以下命令构建。

```powershell
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /target:winexe /codepage:65001 /reference:System.Web.Extensions.dll /win32icon:Bridge.ico /out:OHC-PC01A-TSW5.exe Bridge.cs
```

程序在本机读取 TSW5 生成的 API 密钥，并只向 `127.0.0.1:31270` 发送游戏控制请求。
