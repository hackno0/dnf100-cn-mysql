# DNF100 · MySQL 测试快照

本项目提供100CN测试源码、简易注册登录器、GM后台及部署脚本。服务器使用Linux和MySQL，游戏电脑使用Windows x64。完整客户端和运行组件放在本仓库的Release分卷中，源码仓库不保存玩家数据库、服务器密码、私钥或运行日志。

**这是功能仍在开发中的测试快照。** 当前发布提供搭建、注册登录和GM测试入口；任务、副本、商城等玩法需要继续逐项验证，不能据此视为全功能运营版本。

## 新服务器

使用Ubuntu24.04 LTS x86_64，准备4核、8GB内存和30GB可用磁盘作为测试配置。需要访问GitHub与MySQL容器镜像源。新部署会生成自己的数据库和GM密码。

用有仓库权限的GitHub账号登录`gh`，从Release `v0.1.0-test`下载`dnf100-linux-server.tar.gz`、`install_server.py`和`release-files.json`。将前两个文件传到新服务器，替换下面的公网地址后执行：

```bash
sudo python3 install_server.py --host YOUR_SERVER_IP_OR_DNS --bundle ./dnf100-linux-server.tar.gz
```

安装程序仅接受新的独立目录。默认目录`/opt/dnf100`、服务`dnf100.service`、MySQL容器`dnf100-mysql`；不会覆盖已有部署。证书、MySQL、频道表、活动配置、注册和GM一起配置。

安装后取回`/opt/dnf100/connection.json`给游戏电脑。初始GM账号密码只在服务器`/opt/dnf100/config/initial-access.json`中；`/opt/dnf100/config/server.crt`是可分发的公钥证书。

云防火墙/安全组开放TCP18443（游戏）和18081（GM）；MySQL只绑定本机。GM默认使用本次生成的自签名证书，管理员可以导入公钥证书或使用自己的HTTPS反向代理。游戏连接保持证书指纹、主机名和有效期验证。

## 新游戏电脑

Windows10/11 x64，安装PowerShell7、Git和GitHub CLI，准备至少120GB可用空间。下载Release可使用GitHub CLI。

```powershell
gh auth login
gh repo clone hackno0/dnf100-cn-mysql
cd dnf100-cn-mysql
pwsh -File deploy/Install-Client.ps1 -Destination C:\DNF100 -ConnectionFile C:\Downloads\connection.json
```

脚本下载Windows接入包和31个完整客户端分卷，校验、解压并配置服务器。打开`C:\DNF100\DNF100Launcher.exe`，先注册账号，再登录游戏。账号3—30位小写字母、数字或`_.-`，密码6—64位。重复注册不会覆盖原密码。“GM后台”按钮打开当前服务器后台，登录器不包含GM密码。

默认界面源码在`SimpleLauncher`，提供注册、登录和GM入口；配套游戏启动宿主位于`100CN/02-开发源码/100CN启动器`。

## 源码与维护

Windows构建需要PowerShell7和.NET10 SDK，跨平台运行时从NuGet官方源下载。普通部署直接使用Release，不需编译工具或Flutter。

```powershell
pwsh -File deploy/build_release.ps1
```

当前GM源码位于`100CN/02-开发源码/精灵的诗歌/src/FreshRoot/RemoteGm`，由服务端内置HTTPS提供，包含现有转职、任务、次数恢复、邮件及撤销功能。

详细安装接续、备份恢复见[部署说明](docs/部署说明.md)，重打包见[源码与发行布局](docs/源码与发行布局.md)，验证范围见[交付验证](docs/交付验证.md)。新部署使用`deploy`流程及现场生成的连接文件。
