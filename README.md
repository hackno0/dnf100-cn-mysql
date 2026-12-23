# DNF100 · MySQL 测试快照

> 本源码采用【甘之克少】发布的100CN典藏单机版。
>
> 交流测试QQ群：**1075457470**
>
> **仅供朋友间研究使用，不对外宣传、不公开开服。**

本项目提供 100CN 测试源码、简易注册登录器、GM 后台及部署脚本。服务器使用 Linux 和 MySQL，游戏电脑使用 Windows x64。源码仓库不保存玩家数据库、服务器密码、私钥或运行日志。

**这是功能仍在开发中的测试快照。** 当前发布提供搭建、注册登录和GM测试入口；任务、副本、商城等玩法需要继续逐项验证，不能据此视为全功能运营版本。

**完整客户端、登录器与服务端下载：[v0.1.0-test 下载页（展开 Assets）](https://github.com/hackno0/dnf100-cn-mysql/releases/tag/v0.1.0-test)。**

## 开始前准备什么

| 准备项目 | 要求与用途 |
| --- | --- |
| 测试服务器 | Ubuntu 24.04 LTS **x86_64**，建议 4 核 CPU、8GB 内存、至少 30GB 可用磁盘；有 root 或 sudo 权限。 |
| 服务器网络 | 有游戏电脑能访问的 IPv4 地址或域名；可访问 Ubuntu 软件源及 MySQL 容器镜像源。安装程序会安装缺少的 Docker 和运行依赖，并使用 MySQL 8.4。 |
| 服务器工具 | Python 3；Ubuntu 24.04 默认的 Python 3.12 可用。默认安装到新的独立目录 `/opt/dnf100`。 |
| 游戏电脑 | Windows 10/11 **x64**，预留至少 **120GB** 可用磁盘；下载、拼接、解压期间会同时保留多份客户端资源。登录器启动游戏时需要管理员授权。 |
| 游戏电脑工具 | **PowerShell 7.2 或更新版本、Git、GitHub CLI（`gh`）**。下面的自动安装命令在 PowerShell 7 中执行。 |
| 连接配置 | 先完成服务器安装，再把服务器生成的 `/opt/dnf100/connection.json` 复制到游戏电脑，例如 `C:\Downloads\connection.json`。 |
| 端口 | 云安全组和服务器防火墙放行 **TCP 18443（游戏）**；需要远程管理时放行 **TCP 18081（GM）**。MySQL 仅绑定服务器本机。 |

普通架设直接使用预编译发行包，不需要安装 Visual Studio、.NET SDK 或 Flutter，也不需要预先准备玩家数据库。新安装会生成独立的空 MySQL 数据库与 GM 账号密码。

## 客户端在哪下载，要下载哪些文件

打开 **[Release 下载页](https://github.com/hackno0/dnf100-cn-mysql/releases/tag/v0.1.0-test)**，向下找到 **Assets** 并展开完整文件列表。可直接使用浏览器下载；按下方自动安装步骤操作时，脚本会下载所需客户端文件。

| 文件或入口 | 下载与用途 |
| --- | --- |
| [完整客户端分卷（下载页）](https://github.com/hackno0/dnf100-cn-mysql/releases/tag/v0.1.0-test) | `client-assets.zip.001` 至 `client-assets.zip.031`，**共 31 卷，约 33.1GB，必须全部齐全**。配套脚本按顺序拼接、校验并解压，单个分卷不能独立使用。 |
| [dnf100-windows-access.zip](https://github.com/hackno0/dnf100-cn-mysql/releases/download/v0.1.0-test/dnf100-windows-access.zip) | Windows 接入包，包含简易注册登录器、游戏启动组件、连接配置与客户端下载脚本；需要配合完整客户端分卷使用。 |
| [dnf100-linux-server.tar.gz](https://github.com/hackno0/dnf100-cn-mysql/releases/download/v0.1.0-test/dnf100-linux-server.tar.gz) | Linux 服务端运行包，给服务器使用。 |
| [install_server.py](https://github.com/hackno0/dnf100-cn-mysql/releases/download/v0.1.0-test/install_server.py) | 新服务器安装脚本，与 Linux 服务端运行包一起使用。 |
| [release-files.json](https://github.com/hackno0/dnf100-cn-mysql/releases/download/v0.1.0-test/release-files.json) | 服务端与 Windows 接入包的校验清单。 |
| [client-assets.json](https://github.com/hackno0/dnf100-cn-mysql/releases/download/v0.1.0-test/client-assets.json) | 31 个客户端分卷的名称、大小与校验清单，客户端下载脚本会自动获取。 |

仓库顶部 **Code → Download ZIP** 下载的是源码；完整游戏资源请从上面的 **Release → Assets** 下载。首次架设按下面的顺序：**安装服务器 → 取回连接文件 → 安装客户端 → 注册登录**。

## 第一步：安装新服务器

从上面的下载表获取 `dnf100-linux-server.tar.gz`、`install_server.py` 和 `release-files.json`，把这三个文件放到新服务器的同一个目录。将命令中的 `YOUR_SERVER_IP_OR_DNS` 替换成服务器实际使用的 IPv4 地址或域名，在该目录执行：

```bash
sudo python3 install_server.py --host YOUR_SERVER_IP_OR_DNS --bundle ./dnf100-linux-server.tar.gz
```

安装程序仅接受新的独立目录。默认目录`/opt/dnf100`、服务`dnf100.service`、MySQL容器`dnf100-mysql`；不会覆盖已有部署。证书、MySQL、频道表、活动配置、注册和GM一起配置。

安装后取回`/opt/dnf100/connection.json`给游戏电脑。初始GM账号密码只在服务器`/opt/dnf100/config/initial-access.json`中；`/opt/dnf100/config/server.crt`是可分发的公钥证书。

云防火墙/安全组开放TCP18443（游戏）和18081（GM）；MySQL只绑定本机。GM默认使用本次生成的自签名证书，管理员可以导入公钥证书或使用自己的HTTPS反向代理。游戏连接保持证书指纹、主机名和有效期验证。

## 第二步：安装游戏电脑与客户端

先把服务器生成的 `/opt/dnf100/connection.json` 复制到游戏电脑的 `C:\Downloads\connection.json`。确认已准备好上表中的 Windows 工具与磁盘空间，然后打开 **PowerShell 7**：

```powershell
gh auth login
gh repo clone hackno0/dnf100-cn-mysql
cd dnf100-cn-mysql
pwsh -File deploy/Install-Client.ps1 -Destination C:\DNF100 -ConnectionFile C:\Downloads\connection.json
```

脚本下载Windows接入包和31个完整客户端分卷，校验、解压并配置服务器。打开`C:\DNF100\DNF100Launcher.exe`，先注册账号，再登录游戏。账号3—30位小写字母、数字或`_.-`，密码6—64位。重复注册不会覆盖原密码。“GM后台”按钮打开当前服务器后台，登录器不包含GM密码。

`gh auth login` 用于配置 GitHub CLI 的下载身份，按提示登录自己的 GitHub 账号即可。安装目录 `C:\DNF100` 必须不存在或为空；可以改成其他新目录。下载中断后的接续步骤见[部署说明](docs/部署说明.md#windows中断后接续)，已下载完整的分卷会校验后跳过。

默认界面源码在`SimpleLauncher`，提供注册、登录和GM入口；配套游戏启动宿主位于`100CN/02-开发源码/100CN启动器`。

## 源码与维护

Windows构建需要PowerShell7和.NET10 SDK，跨平台运行时从NuGet官方源下载。普通部署直接使用Release，不需编译工具或Flutter。

```powershell
pwsh -File deploy/build_release.ps1
```

当前GM源码位于`100CN/02-开发源码/精灵的诗歌/src/FreshRoot/RemoteGm`，由服务端内置HTTPS提供，包含现有转职、任务、次数恢复、邮件及撤销功能。

详细安装接续、备份恢复见[部署说明](docs/部署说明.md)，重打包见[源码与发行布局](docs/源码与发行布局.md)，验证范围见[交付验证](docs/交付验证.md)。新部署使用`deploy`流程及现场生成的连接文件。
