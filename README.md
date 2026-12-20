# WSL-AppPods

**v1.0.0.0 · 源码原型 · Windows on Arm / WSL2 / Ubuntu 26.04**

让国产聊天和网盘应用只使用完成任务所需的资源，尽量少接触无关的个人信息。比如，用百度网盘下载一个文件时，它只需要自己的下载目录，不需要浏览整个 Windows 用户目录，也不需要打开麦克风和摄像头。

WSL-AppPods 用无特权 Podman 容器运行应用，用 WSLg 显示独立窗口。Windows 端提供快捷启动、任务栏图标和托盘菜单。当前版本面向愿意手动配置的开发者，尚无一键安装器或图形化权限管理器。

**Resource limits and file isolation for Chinese desktop apps on Windows on Arm.** Each app gets a separate profile and download directory. Media access is opt-in for the messaging apps.

## 默认权限

| 应用 | 运行方式 | Pod 总内存上限 | 可读写的 Windows 下载子目录 | 音频与摄像头 |
| --- | --- | --- | --- | --- |
| QQ | Linux ARM64 | tencent · 2 GiB | `WSL/QQ` | 默认关闭，可选 |
| 微信 | Linux ARM64 | tencent · 2 GiB | `WSL/微信` | 默认关闭，可选 |
| 百度网盘 | 默认 ARM64 客户端，另有独立网页窗口及 x86-64 转译版 | baidu · 2 GiB | `WSL/百度网盘` | 不挂载 |
| 夸克网盘 | Chromium 独立网页窗口 | netdisk · 2 GiB | `WSL/夸克网盘` | 不挂载 |
| 123 云盘 | Chromium 独立网页窗口 | netdisk · 2 GiB | `WSL/123云盘` | 不挂载 |

三个 Pod 各自限制为 2 GiB，不另加交换空间。进程数上限为每个容器 512。达到内存上限时，应用可能被终止。实际限制依赖宿主 cgroup 配置。

- 文件访问按应用分开。根文件系统只读，应用配置保存在各自的 Linux 目录。挂载下载目录时检查规范路径。应用可以读取、修改或删除放进自己目录的全部文件。
- 容器以普通用户运行，移除全部 Linux capabilities，启用 `no-new-privileges`。基于本机 Podman 默认策略调整 Chromium 在用户命名空间内所需的 `chroot` 规则。见 [策略生成器](linux/profile.py)。
- 开启音频会同时提供播放和麦克风接口。摄像头桥由客户端开始视频流触发，使用本机管道传帧。用户授权设备后，应用可自行请求使用，桥接程序无法判断是否正在通话。

### 仍然开放的边界

应用可以联网。项目没有过滤上传内容、遥测或局域网请求，也没有封锁 WSLg 剪贴板、限制 CPU、GPU、磁盘容量或网络带宽。应用依然能读取用户主动提供的文件和账号信息。容器共用 Linux 内核和 WSLg 图形服务，无法抵御所有恶意软件或宿主漏洞。

本项目不对特定应用是否存在违规行为作判断。请按自己的需求决定是否开启可选权限。

## 从源码开始

建议在新的 WSL 发行版中试用。脚本面向名称为 `Ubuntu-26.04` 的 WSL2 实例、ARM64、启用 systemd 的普通用户（UID 1000）、rootless Podman、pasta 和 cgroup v2。Windows 端需要 WSLg、.NET 10 SDK 和对应的 ARM64 Desktop Runtime。

### 1. 先检查源码

在 Ubuntu 中安装 Git、Python 3、Make 后运行以下命令。测试使用临时目录和模拟的 Podman 命令，不会启动真实应用、摄像头或传输文件。

```sh
git clone https://github.com/AFT-Sakee01/WSL-AppPods.git
cd WSL-AppPods
make check
```

### 2. 准备镜像

另需 Podman、curl、tar、file 和可用的 WSLg。先用 `mkdir -p linux/images/packages` 创建目录，从供应商取得 Debian 安装包并核实架构。将 ARM64 版 QQ、微信、百度网盘分别保存为 `qq.deb`、`wechat.deb`、`baidu-arm64.deb`，另将 amd64 版百度网盘保存为 `baidu.deb`。四个文件都放在 `linux/images/packages`。

本机验证的 [ARM64 版 4.17.7](https://issuecdn.baidupcs.com/issue/netdisk/LinuxGuanjia/4.17.7/baidunetdisk_4.17.7_arm64.deb) 是旧版，不能保证服务端长期支持。该文件的 SHA-256 为 `f8f5ed988f071c92570b163f06c001cbd7ededc1cca313756ea6cfa4814cb776`。

```sh
make images
```

仅百度 x86-64 客户端镜像使用 Box64 v0.4.4 和 x86-64 图形库。入口显式调用转译器，不在 WSL 注册全局 binfmt。

构建使用本地 `localhost/wslgui:*` 镜像标签，会更新同名标签。标题栏构建会下载固定版本的 xwayland-satellite，校验 SHA-256 后应用补丁。安装包版本、内核或 WSLg 版本变化可能需要调整脚本。

### 3. 创建三个 Pod

在 Windows 用户的“下载”目录下创建 `WSL` 文件夹，然后在 Ubuntu 中运行以下命令。路径指向该文件夹，不能指向整个用户目录。示例假设使用默认的 Windows 下载路径。

```sh
win_home="$(cmd.exe /d /c 'echo %USERPROFILE%' | tr -d '\r')"
bash linux/setup "$(wslpath -u "$win_home")/Downloads/WSL"
~/.local/bin/wsl-pod-app qq
```

`linux/setup` 只用于首次配置。遇到同名 Pod 或原有配置时会停止。应用键为 `qq`、`wechat`、`baidu`、`baidu-web`、`baidu-native`、`quark` 和 `123pan`。可用 `podman ps -a` 和 `podman pod inspect tencent baidu netdisk` 检查状态。

**QQ 和微信文件定位**　通过 Windows 启动器打开应用，在聊天中双击已下载的文件。Windows 资源管理器会尝试切到前台并选中文件。要阅读或运行文件，请在资源管理器里自行打开。容器中的 `/home/desktop/Downloads` 分别对应 Windows 的 `下载/WSL/QQ` 和 `下载/WSL/微信`。在 QQ 中使用「另存为」时，选择这个 Downloads 目录即可在 Windows 里找到文件。

微信若请求打开 `xwechat_files/<账号>/msg/file/` 下的附件，会将该单个文件复制到 `下载/WSL/微信/微信附件`。同名同内容的文件直接复用，内容不同则给副本加编号。副本会保留在 Windows 中。未下载、已移动或仅存在于其他私有缓存中的文件无法定位。

文件定位依赖 Windows 托盘程序。容器内的 `xdg-open` 和 `org.freedesktop.FileManager1` 通过各自配置目录中的 Unix 套接字传递相对路径。托盘只接受应用对应下载目录内现有的文件和目录，拒绝越界路径及重解析点。应用可主动请求显示该目录内的项目，托盘按应用限制请求频率。

**中文输入**　Windows 键盘切到英文，在应用内用拼音输入，按空格选词，用 `Ctrl+空格` 切换中英文。各容器在自己的 X11 和 D-Bus 会话中运行 Fcitx 5，首次启动建立拼音配置。词库和输入历史保存在各自的 Linux 配置目录中。启动参数禁用云拼音和剪贴板历史插件。网盘网页窗口通过专用 XWayland 运行。

**聊天窗口**　QQ 和微信使用客户端自带的按钮。在非最大化的主窗口中，拖动顶部中间的空白处即可移动窗口。右侧保留给原生按钮。拖动由 WSLg 处理，画面和鼠标输入区域一起移动。窗口组件转发最小化、最大化和还原请求。保存对话框独立显示。QQ 使用容器内的临时目录存放 Chromium 共享数据，仍受 Pod 内存上限约束。

**把 Windows 文件放进 QQ 或微信**　启动托盘并打开目标聊天。任选一种操作。

- 从资源管理器或桌面把本地普通文件拖到主窗口的聊天区域，窗口出现蓝色提示后松开。
- 在资源管理器复制文件，聚焦聊天输入框，按 `Ctrl+V`。仅在剪贴板含文件且目标聊天主窗口位于前台时，托盘才临时注册这个快捷键。文字和图片继续使用原剪贴板通道。

每次最多 100 个文件。文件夹、网络共享、链接和部分云盘占位文件不支持。文件会复制到对应下载目录的 `Windows 导入` 子目录下，原文件保留。取消发送或聊天未接收时副本也会保留，可从下载目录中手动清理。复制期间请保持目标窗口处于前台。托盘通过标准输入传递相对路径，容器内使用 Xdnd 或临时文件剪贴板交给客户端。工具不会按回车或点击发送。

**百度网盘**　Windows 启动器参数 `baidu` 对应 ARM64 客户端。ARM64 版以独立窗口显示，使用专用的 `sat-baidu`。主窗口保留标题栏，QQ 登录页和设置页不再创建额外的标题栏表面。设置页右上角的「×」只关闭当前设置窗口。该按钮由容器内的 `baidu-close` 提供，匹配应用类名和中文标题「设置」。若客户端更改标题或切换语言，按钮可能不显示。Chromium 使用容器内的临时目录存放共享数据，内存仍受 Pod 限制。

另可通过 Ubuntu 的 `~/.local/bin/wsl-pod-app baidu-web` 打开网页版，或用 `~/.local/bin/wsl-pod-app baidu-native` 打开保留的 x86-64 转译客户端。三个版本的配置与登录信息分开。下载时选择 `/home/desktop/Downloads`，该目录映射到 Windows 的 `下载/WSL/百度网盘`。其他 Linux 路径不会映射到 Windows 下载目录。切换前请先退出正在运行的版本。网页版可能要求客户端接管下载，转译版在 2 GiB 上限下可能因内存不足退出。

**可选设备**　只有首次配置前设置 `APPPODS_AUDIO=1` 才会为腾讯应用挂载 WSLg 音频套接字。摄像头还需要手动审核 [camera](camera/) 下的 systemd 模板、替换占位符并准备匹配内核的 v4l2loopback 模块及 Windows 桥接程序。确认两个虚拟节点正确后才可选择 `APPPODS_CAMERA=1`。安装脚本不会加载内核模块。

### 4. 构建 Windows 端

在 Windows 本地磁盘的源码副本中运行 PowerShell。构建只写入 `artifacts/`，不会替换现有安装。

```powershell
.\windows\build.ps1
```

将 `artifacts` 内的 `launch`、`tray-bin`、`camera` 三个目录复制到一个新的 `%LOCALAPPDATA%\WSL-AppPods` 目录。可自行放入有使用权的 `qq.ico`、`wechat.ico`、`baidu.ico`、`quark.ico` 和 `123pan.ico`。图标和应用安装包均不随仓库分发。

```powershell
& "$env:LOCALAPPDATA\WSL-AppPods\launch\WslApp.exe" qq
```

把同样的程序路径和应用键用于 Windows 快捷方式。启动器会尝试唤回已有窗口，托盘菜单支持打开、访问专属下载目录和确认退出。若未提供图标文件，任务栏可能继续显示 WSLg 默认图标。

## 源码导航

| 目录 | 内容 |
| --- | --- |
| [windows](windows/) | C# 启动器、托盘、窗口图标、Windows 摄像头读取器 |
| [linux](linux/) | 镜像配方、Pod 配置、应用入口和事件监听 |
| [display](display/) | 独立标题栏、拖动、关闭、最小化与悬停反馈补丁 |
| [camera](camera/) | 可选的 Linux 视频流转发和服务模板 |
| [tests](tests/) · [Docs](Docs/) | 隔离参数测试、功能和接口索引、版本记录 |

## 许可与第三方内容

原创代码采用 [MIT](LICENSE)。[xwayland-satellite](https://github.com/Supreeeme/xwayland-satellite/tree/v0.8.3) 及相关源文件修改适用 [MPL-2.0](display/LICENSE)。第三方应用、图标、内核模块和商标归各自权利人所有。本项目与应用供应商无隶属关系。
