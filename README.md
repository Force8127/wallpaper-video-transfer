# wallpaper视频转存工具

**从 Wallpaper Engine 原封面里找到喜欢的壁纸，批量保存原视频，或把整个壁纸项目打包带走。** 支持跨盘识别 Steam 库，默认保留原件和订阅。

**[下载 Windows 便携版 v2.1.0（ZIP）](https://github.com/Force8127/wallpaper-video-transfer/releases/download/v2.1.0/VideoTransfer-v2.1.0-win-x64.zip)**　·　[所有版本](https://github.com/Force8127/wallpaper-video-transfer/releases)　·　[反馈问题](https://github.com/Force8127/wallpaper-video-transfer/issues)

## 下载与安装

适用于 **Windows 10 / 11 64 位**，需要 .NET Framework 4.8 或更高版本。无需安装程序，也无需开发工具。

1. 点击上方下载链接。若在发布页下载，请选 `VideoTransfer-v2.1.0-win-x64.zip`。标有 `Source code` 的文件是源码。
2. 右键 ZIP，选择 **全部解压**，放到有写入权限的普通文件夹。
3. 双击 **VideoTransfer.exe** 即可启动。若提示缺少运行环境，可前往 [微软 .NET Framework 下载页](https://dotnet.microsoft.com/zh-cn/download/dotnet-framework) 获取运行时。
4. 首次使用建议先选一张壁纸，指定创意工坊以外的目标文件夹，保持默认设置完成转存，打开目标文件夹核对结果。

> 本版未加数字签名。请从本仓库下载。若 Windows 提示未知发布者，请先核对来源和下方校验值，不要关闭系统防护。

## 该选哪种转存方式？

| 想做什么 | 怎么选 | 会得到什么 |
| --- | --- | --- |
| 在播放器里观看视频壁纸 | 使用默认视频模式 | 原始视频文件，不重新编码，按「标题 [作品 ID]」命名 |
| 备份场景壁纸、网页壁纸或视频项目 | 勾选右上角 **转存完整壁纸** | 每个作品一个 `Wallpaper-作品编号.zip`，保留项目配置、封面和本地资源的目录结构 |
| 整理普通下载视频 | 切换到 **本地视频**，拖入文件或文件夹 | 按原文件名保存的视频，文件夹仅读取第一层 |

完整备份只包含项目目录中已有的文件，不含账号设置和外部依赖。它不会把场景转成 MP4，也不会取消订阅。解压备份可以查看项目文件，恢复使用时仍可能需要对应的外部资源。

## 浏览与转存

- **找壁纸**：自动检测多个 Steam 库。可按标题或作品 ID 搜索、按大小或时间排序。搜索会取消隐藏项的勾选，切换目录或刷新会清空壁纸选择。
- **看封面**：悬停播放 GIF，单击放大，左右键切换，Esc 返回。可切换列表或隐藏封面。
- **批量保存**：勾选标题旁的复选框，选择目标文件夹后开始转存。完成后可在「查看结果」中核对每一项。
- **遇到重名**：视频同名且内容一致时复用已有副本，内容不同时自动编号。重复备份 ZIP 也会编号，不覆盖旧备份。

## 原文件和订阅安全吗？

默认只复制，写入后逐字节校验。视频模式下，只有主动勾选移除、确认清单且副本通过校验后，才会尝试通过 Steam 取消对应订阅，或将普通本地视频移到回收站。一次移除 10 项及以上还需输入数量。

**退订会影响当前登录的 Steam 账号。** 私密或已下架的作品可能无法重新订阅。停止任务不会撤销已经完成的操作。只想留一份副本时，请保持默认设置。

## 常见问题

**没有找到壁纸？** 确认 Steam 已完成下载，点击「重新检测」。也可以手动选择 Steam 库、Wallpaper Engine 安装目录或该库下的 `steamapps\workshop\content\431960`。只看到部分作品时，检查是否处于仅显示视频的默认模式。

**转存失败或空间不足？** 选择空间充足的普通本地文件夹，避免指向创意工坊、符号链接或源文件所在目录。先查看失败项目的提示，必要时分批处理。

**无法自动退订？** 确认 Steam 在线且账号正确。自动退订仅支持已核验的 Valve 接口版本 08.97.99.70。接口不兼容时可先只复制，再到 Wallpaper Engine 手动退订。若结果不明确，先核对订阅列表，避免重复提交。

**如何更新或卸载？** 等待转存结束，退出程序后解压新版即可。程序旁的「转存位置.txt」记录上次选择的目录。卸载时删除程序和这份配置即可，注意保留自己的视频和备份。

<details>
<summary>核对 v2.1.0 安装包的 SHA-256</summary>

在下载目录打开 PowerShell，执行以下命令。

```powershell
Get-FileHash .\VideoTransfer-v2.1.0-win-x64.zip -Algorithm SHA256
```

应与 [SHA256SUMS.txt](https://github.com/Force8127/wallpaper-video-transfer/releases/download/v2.1.0/SHA256SUMS.txt) 里的 ZIP 记录一致。校验不一致时请勿运行。

```text
9cae0c36bd87645d802f95bc7f90e672aad86be2a9016b30b9b430c874e949ad
```
</details>

## 从源码构建

在符合上述系统要求的 Windows 电脑上，从仓库根目录打开 PowerShell。

```powershell
.\build.ps1
.\tests\run.ps1
```

构建使用系统的 .NET Framework 编译器，输出到 `dist`。离线测试使用临时样本和模拟 Steam 接口。仓库不附带 Steam DLL 或用户壁纸。

[版本记录](CHANGELOG.md) · [自动构建与测试](https://github.com/Force8127/wallpaper-video-transfer/actions)

反馈问题时请提供软件版本、Windows 版本、操作步骤和错误提示。请隐去私人路径、账号和壁纸内容。

本工具由第三方独立开发，与 Valve 和 Wallpaper Engine 无官方关联。请尊重壁纸作者的授权范围。
## 开源许可证

本项目的软件和配套文档采用 [MIT 许可证](LICENSE)，版权署名为 Force8127。允许使用、修改、再分发和商用，无需公开修改后的源码。分发软件副本或其重要部分时，请保留版权声明和许可声明。

本许可不授予第三方壁纸、Steam 或 Wallpaper Engine 的任何权利。
