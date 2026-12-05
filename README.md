[![img](https://img.shields.io/github/stars/LOVAHE/BBDownT?label=%E7%82%B9%E8%B5%9E)](https://github.com/LOVAHE/BBDownT)  [![img](https://img.shields.io/github/last-commit/LOVAHE/BBDownT?label=%E6%9C%80%E8%BF%91%E6%8F%90%E4%BA%A4)](https://github.com/LOVAHE/BBDownT/commits)  [![img](https://img.shields.io/github/release/LOVAHE/BBDownT?label=%E6%9C%80%E6%96%B0%E7%89%88%E6%9C%AC)](https://github.com/LOVAHE/BBDownT/releases)  [![img](https://img.shields.io/github/license/LOVAHE/BBDownT?label=%E8%AE%B8%E5%8F%AF%E8%AF%81)](https://github.com/LOVAHE/BBDownT)  [![Build Latest](https://github.com/LOVAHE/BBDownT/actions/workflows/build_latest.yml/badge.svg)](https://github.com/LOVAHE/BBDownT/actions/workflows/build_latest.yml)  [![CodeQL](https://github.com/LOVAHE/BBDownT/actions/workflows/codeql.yml/badge.svg?branch=v2)](https://github.com/LOVAHE/BBDownT/actions/workflows/codeql.yml)

> 本项目仅供个人学习、研究和非商业性用途。使用本工具时，需自行确保遵守相关法律法规，特别是与版权相关的法律条款。开发者不对因使用本工具而产生的任何版权纠纷或法律责任承担责任。请谨慎使用，并仅在有合法授权的情况下使用相关内容。

# BBDownT
一个命令行式哔哩哔哩下载器. Bilibili Downloader.

本项目接手自 [BBDown](https://github.com/nilaoda/BBDown)，后续项目名称、命令和文档均以 `BBDownT` 为准。

# 注意
本软件混流时需要外部程序：

* 普通视频：[ffmpeg](https://www.gyan.dev/ffmpeg/builds/) ，或 [mp4box](https://gpac.wp.imt.fr/downloads/)
* 杜比视界：ffmpeg5.0以上或新版mp4box.

# 快速开始

> 本仓库是上游 [LOVAHE/BBDownT](https://github.com/LOVAHE/BBDownT) 的 fork，`main` 分支基于上游 `v2` 分支开发，除上游功能外还包含一批上游尚未发布的新功能：下载时写出 `bbdownt.json` 元数据、已存在成片只刷元数据（`--metadata-only`）、已下载番剧批量追更（`update-downloaded`/`ud`）、按系列批量下载与追新季（`-S`/`--select-series`、`ud -ns/--new-seasons`）、`--update` 用本机 nupkg 重新打包重装等，详见下文使用教程。**本仓库不发布任何预编译产物**：nuget.org 与 GitHub Releases 上的 `BBDownT` 都是上游版本，不含本仓库的改动；需要使用本仓库的代码时请按下文自行构建。

## 自行构建

环境要求：.NET SDK 9（本仓库 CI 使用 9.0.317）。

### 直接运行

```
dotnet build BBDownT.sln
dotnet run --project BBDownT -- "https://www.bilibili.com/video/BV1qt4y1X7TW"
```

### 打包并重装 

Windows 下可以用仓库根的 `install.ps1` ：重新打包并以本机 nupkg 重装：

```
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

*PS: `--update` 在 Windows 下从 store 内运行时会退化为分离式后台进程（结果写入 `BBDownT.update.result.json`，下次启动才汇报），而 `install.ps1` 一直阻塞到完成，适合脚本化或 CI 之外的本地迭代。脚本不使用 `--update`，因此不会生成上述中间文件。*

常用参数：

```
.\install.ps1                                  # 打包到 <仓库根>\artifacts 并重装（默认）
.\install.ps1 -NoPack                          # 跳过打包，直接用 artifacts 里已有的 nupkg 重装
.\install.ps1 -NoPack -SourceDir D:\artifacts  # 指定其它 nupkg 源目录
.\install.ps1 -Global | -Local | -ToolPath X   # 显式指定作用域（默认自动探测）
.\install.ps1 -SkipRecordSource                # 不写 BBDownT --set-update-source 记录
```

实现要点与 `--update` 保持一致：只使用 `--source`（替换全部源，不会装到上游同名版本）、统一 `uninstall` + `install` 而非 `dotnet tool update`、版本不高于已装版本时自动追加 `--allow-downgrade`、卸载失败仅告警并继续安装、安装前后备份/补缺恢复 cookie 与配置文件。差别在于：脚本不做旧程序集的文件占用探测，改为执行前直接检查是否有正在运行的 `BBDownT`（有则拒绝继续，避免卸载半失败留下跑旧代码的安装），且不做落地程序集与源包的 SHA-256 比对，收尾只校验 `dotnet tool list` 的版本与候选包一致并确认 store 里的 `BBDownT.dll` 存在。

未检测到已安装的 dotnet tool 时会自动走首次安装路径（全局安装），因此从零开始也能一条命令完成。要求本机装有 .NET SDK 9，脚本兼容 Windows PowerShell 5.1 与 PowerShell 7。

### 发布独立二进制

指定 `-r` 时会启用 Native AOT：
```
dotnet publish BBDownT -r win-x64 -c Release -o artifact
```
产物为 `artifact/BBDownT.exe`（其他平台是无扩展名的 `artifact/BBDownT`），改名后命令名随之变化。可用 RID 与上游 CI 保持一致：`win-x64`、`win-arm64`、`osx-x64`、`osx-arm64`、`linux-x64`、`linux-arm64`。

Native AOT 需要系统的 C 链接器：Windows 需 Visual Studio C++ 生成工具，Linux 需 clang/lld 及对应的 sysroot。

Linux 产物还要注意 glibc 兼容性：上游 CI 在 Ubuntu 18.04 容器内构建以兼容较老的发行版，`linux-arm64` 还依赖专用的交叉编译容器，本地一般无法直接完成，建议直接使用上游 Release 产物。

### 运行测试

```
dotnet test BBDownT.sln
```

# 开始使用
目前命令行参数支持情况
```
Description:
  BBDownT是一个免费且便捷高效的哔哩哔哩下载/解析软件.
  下载单个视频: BBDownT <url> [选项]
  追更/批量处理已下载目录: BBDownT ud <目录> [选项]
  仅 ud 可用的参数见 BBDownT ud --help.

Usage:
  BBDownT <url> [command] [options]

Arguments:
  <url>  视频地址 或 av|bv|BV|ep|ss

Options:
  -tv, --use-tv-api                                            使用TV端解析模式
  -app, --use-app-api                                          使用APP端解析模式
  -intl, --use-intl-api                                        使用国际版(东南亚视频)解析模式
  --use-mp4box                                                 使用MP4Box来混流
  -e, --encoding-priority <encoding-priority>                  视频及音频编码的选择优先级, 用逗号分割 例: "hevc,av1,avc,flac,eac3,m4a"；与 -q 同时使用时越靠前越优先
  -q, --dfn-priority <dfn-priority>                            画质优先级,用逗号分隔 例: "8K 超高清, 1080P 高码率, HDR 真彩, 杜比视界"；与 -e 同时使用时越靠前越优先
  -info, --only-show-info                                      仅解析音视频和字幕信息，不下载；配合 --sub-only 仅列出字幕
  --show-all                                                   展示所有分P标题
  -aria2, --use-aria2c                                         调用aria2c进行下载(默认使用内置下载器, 需显式传入本参数才会启用aria2)
  --no-aria2                                                   强制使用内置下载器(当前版本默认即为内置下载器, 保留该参数用于兼容旧命令)
  -ia, --interactive                                           交互式选择音视频和字幕；字幕支持多选
  -hs, --hide-streams                                          不要显示所有可用音视频流
  -mt, --multi-thread                                          使用多线程下载(默认开启)
  --simply-mux                                                 精简混流，不增加描述、作者等信息
  --video-only                                                 仅下载视频；与 --audio-only 同时使用时下载两条独立主流并跳过混流，源不支持时失败
  --audio-only                                                 仅下载音频；与 --video-only 同时使用时下载两条独立主流并跳过混流，源不支持时失败
  --danmaku-only                                               仅下载弹幕；本次要产出的格式都已存在则跳过下载（`ud` 下总是重新下载刷新）
  --sub-only                                                   仅下载字幕
  --cover-only                                                 仅下载封面
  --debug                                                      输出调试日志
  --skip-mux                                                   跳过混流步骤
  --no-faststart                                               重新封装时不把 moov 前置(仅影响 --metadata-only 与 --apply-metadata): 省掉把整个文件重写一遍的开销, 大目录写回快近一倍; 代价是 HTTP 渐进式直连播放时首包变慢, 本地播放与 Emby/Jellyfin/Plex 读本地文件无影响
  --skip-subtitle                                              跳过字幕下载
  --skip-cover                                                 跳过封面下载
  --metadata-only                                              输出文件已存在时仅更新其元数据(标题/描述/封面/章节/字幕)，不重新下载或重编码音视频流；会保留原文件已有的音频语言/字幕标题等标签，接口只返回试看片段时先校验原文件为完整正片再刷新(需要 ffprobe)
  --force-http                                                 下载音视频时强制使用HTTP协议替换HTTPS(默认开启)
  -dd, --download-danmaku                                      下载弹幕；本次要产出的格式都已存在则跳过下载（`ud` 下总是重新下载刷新）
  -ddf, --download-danmaku-formats <download-danmaku-formats>  指定需下载的弹幕格式, 用逗号分隔, 可选 xml/ass/proto, 默认: "xml,ass,proto"
  --skip-ai                                                    跳过AI字幕下载(默认开启)
  --subtitle-language <subtitle-language>                      筛选字幕语言，逗号分隔；zh/en 匹配语言族，zh-Hans/ai-zh 精确匹配
  --ai-subtitle-policy <ai-subtitle-policy>                    字幕AI策略: exclude/include/prefer-human/only；显式指定时优先于 --skip-ai
  --video-ascending                                            视频升序(最小体积优先)
  --audio-ascending                                            音频升序(最小体积优先)
  --allow-pcdn                                                 不替换PCDN域名, 仅在正常情况与--upos-host均无法下载时使用
  -F, --file-pattern <file-pattern>                            使用内置变量自定义单P存储文件名:
  
                                                               <videoTitle>: 视频主标题
                                                               <pageNumber>: 视频分P序号
                                                               <pageNumberWithZero>: 视频分P序号(前缀补零)
                                                               <pageTitle>: 视频分P标题
                                                               <bvid>: 视频BV号
                                                               <aid>: 视频aid
                                                               <cid>: 视频cid
                                                               <dfn>: 视频清晰度
                                                               <res>: 视频分辨率
                                                               <fps>: 视频帧率
                                                               <videoCodecs>: 视频编码
                                                               <videoBandwidth>: 视频码率
                                                               <audioCodecs>: 音频编码
                                                               <audioBandwidth>: 音频码率
                                                               <ownerName>: 上传者名称
                                                               <ownerMid>: 上传者mid
                                                               <publishDate>: 收藏夹/番剧/合集发布时间
                                                               <videoDate>: 视频发布时间(分p视频发布时间与<publishDate>相同)
                                                               <apiType>: API类型(TV/APP/INTL/WEB)
  
                                                               默认为: <videoTitle>
                                                               当启用 -S(按系列下载)且未显式给 -F/-M 时, PGC 系列默认为: <seriesTitle>/<videoTitle>
                                                               显式给 -F 或 -M 中任意一个时, 视为自定义目录结构, 不再自动插入 <seriesTitle>/; 要程序定位系列目录请在模板里写 <seriesTitle>。
                                                               UGC 合集(普通投稿)使用固定命名, 忽略 -F/-M。
  -M, --multi-file-pattern <multi-file-pattern>                使用内置变量自定义多P存储文件名:
  
                                                               默认为: <videoTitle>/[P<pageNumber>]<pageTitle>
                                                               当启用 -S(按系列下载)且未显式给 -F/-M 时, PGC 系列默认为: <seriesTitle>/<videoTitle>/[P<pageNumber>]<pageTitle>
                                                               显式给 -F 或 -M 中任意一个时, 视为自定义目录结构, 不再自动插入 <seriesTitle>/; 要程序定位系列目录请在模板里写 <seriesTitle>。
                                                               UGC 合集(普通投稿)使用固定命名, 忽略 -F/-M。
  -p, --select-page <select-page>                              选择指定分p或分p范围: (-p 8 或 -p 1,2 或 -p 3-5 或 -p ALL 或 -p LAST 或 -p 3,5,LATEST); 未指定时按输入形态取默认: 一般投稿与 md 整季入口下全集(md 不含 PV), ep/ss 链接或带 ?p=N 的只下接口锁定的那一集
  -S, --select-series <select-series>                          按名称选择系列下要下载的季/电影, 或普通投稿合集(含无分区合集)里的分区; 逗号分隔, 每项可写 "季名=选集": -S ALL 或 -S "黎明前奏 日配版" 或 -S "黎明前奏 日配版=1-3,U探泰拉=ALL"; PGC 季名可写系列菜单短名或完整作品名, UGC 写分区名且序号按分区内计, UGC 合集使用固定命名并忽略 -F/-M; 无分区的 UGC 合集(接口只有一个默认分区)平铺到合集目录, 用 -S "正片=1-3" 或直接 -S 1-3/-S LAST; 纯序号只在无分区合集里解释; 未写 =选集时下载整季/整个分区; 与 -p/--select-page 互斥(选集写进 -S), 可与 --interactive、--select-video/--select-audio/--select-subtitle 同用
  --language <language>                                        设置混流的音频语言(代码), 如chi, jpn等
  --audio-language <audio-language>                            选择配音语言，精确匹配 -info 列出的代码；仅默认WEB/DASH模式，输出文件附加语言后缀
  -ua, --user-agent <user-agent>                               指定user-agent；登录态默认使用持久化浏览器配置，匿名默认使用随机user-agent
  -c, --cookie <cookie>                                        设置字符串cookie用以下载网页接口的会员内容
  -token, --access-token <access-token>                        设置access_token用以下载TV/APP接口的会员内容
  --aria2c-args <aria2c-args>                                  调用aria2c的附加参数(默认包含"-x16 -s16 -j16 --min-split-size=1M"等, 使用时注意字符串转义)
  --work-dir <work-dir>                                        设置程序的工作目录
  --ffmpeg-path <ffmpeg-path>                                  设置ffmpeg的路径
  --mp4box-path <mp4box-path>                                  设置mp4box的路径
  --aria2c-path <aria2c-path>                                  设置aria2c的路径
  --upos-host <upos-host>                                      自定义upos服务器
  --force-replace-host                                         强制替换下载服务器host(默认开启)
  --save-archives-to-file                                      将下载过的视频记录到本地文件中, 用于后续跳过下载同个视频
  --delay-per-page <delay-per-page>                            设置下载合集分P之间的下载间隔时间(单位: 秒, 默认无间隔)
  --download-all                                               导出UP主空间TXT清单后，按清单逐条下载全部投稿
  --delay-per-video <delay-per-video>                          批量下载时视频之间的间隔秒数，默认10；update-downloaded(ud) 的目录之间默认3，0为不等待
  --host <host>                                                指定BiliPlus host(使用BiliPlus需要access_token, 不需要cookie, 解析服务器能够获取你账号的大部分权限!)
  --ep-host <ep-host>                                          指定BiliPlus EP host(用于代理api.bilibili.com/pgc/view/web/season, 大部分解析服务器不支持代理该接口)
  --tv-host <tv-host>                                          自定义tv端接口请求Host(用于代理api.snm0516.aisee.tv)
  --area <area>                                                (hk|tw|th) 使用BiliPlus时必选, 指定BiliPlus area
  --config-file <config-file>                                  读取指定的BBDownT本地配置文件(默认为: BBDownT.config)
  --update                                                     使用本机 nupkg 重新打包并重装 dotnet tool；需单独使用
  --set-update-source <set-update-source>                      记录用于 --update 重装的 nupkg 源目录（含 BBDownT.*.nupkg）；需单独使用
  --migrate                                                    手动迁移程序目录中的旧版BBDown配置、登录文件和下载记录
  --api-token <api-token>                                      服务器API鉴权Token，监听非本机地址且未配置时会自动生成
  --version                                                    Show version information
  -?, -h, --help                                               Show help and usage information


Commands:
  login                        通过APP扫描二维码以登录您的WEB账号
  logintv                      通过APP扫描二维码以登录您的TV账号
  gui                          启动本地图形参数助手: 在浏览器里选择参数, 确认后以子进程执行同一套命令行
  serve                        以服务器模式运行
  ud, update-downloaded <dir>  按各目录 bbdownt.json 记载的来源链接追更已下载番剧; 已下完的集会跳过下载, 只补新集并刷新弹幕/元数据; --json-only 可只迁移 bbdownt.json 不下载; --export-metadata 与 --apply-metadata 把元数据先写到视频外部再并发写回, 比 --metadata-only 逐文件整读整写快得多; --export-metadata-local 同样导出 sidecar 但一个字都不从接口取, 它按目录树扫视频文件, 因此不要求目录里有 bbdownt.json; -ns/--new-seasons 重读系列菜单, 把系列清单里还没有的季按 -S 的方式下载并登记
```

标有【仅 ud】的参数（`-em`、`-eml`、`-am`、`-cm`、`-sd`、`--json-only`、`-ns`/`--new-seasons`）只出现在 `BBDownT ud --help` 的 Options 里，根命令和 `login`/`logintv`/`serve` 的帮助不会再列出；`BBDownT ud --help` 的用法行也只列 ud 自己的参数，不会再出现根命令的 `<url>`。

`login`/`logintv` 除继承上面的全局参数外，还各自带有两个二维码呈现参数（`BBDownT login --help` 的节选）：

```
Usage:
  BBDownT login [options]

Options:
  -img, --qr-image                                             用系统默认图片查看器打开二维码，此时不再在终端打印
  -qs, --qr-style <qr-style>                                   终端二维码渲染方式: compact/block；compact(默认)用半角块, 宽高各减半, block 用双整块 ██, 供渲染不出半角块的终端使用；与 -img 同时使用时忽略
  ...
```

# 图形参数助手（GUI）

不想背参数时，用浏览器点一遍就行。GUI 本身不下载任何东西，它只是一层“参数助手”：在网页里选好参数，页面实时拼出一条 `BBDownT ...` 命令；点开始后才把这条命令原样交给一个独立子进程去执行。

启动方式二选一：

- 在终端里直接敲 `BBDownT`（不带任何参数）。输出被重定向（脚本、管道、CI）时不会进 GUI，仍按原样提示缺视频地址。
- 显式 `BBDownT gui`。子命令存在，所以 `BBDownT gui --help` 也能看到它。

两种情况都会在 `127.0.0.1` 上起一个临时端口的 HTTP 服务，然后打开默认浏览器。`BBDOWN_GUI_NO_BROWSER=1` 可以只起服务、不自动开浏览器。GUI 运行期间终端不再打印日志，全部输出都进“追更 / ud”页目录浏览下方的运行日志卡片；只有自动打开浏览器失败时，才会把服务地址写回终端，免得你找不到入口。

页面上能做什么：

- 全部参数按组折叠展示，取值、别名、说明、默认值都直接来自真正解析用的那批 `Option`，不另维护一份文案。提交前用同一棵命令树解析校验，页面显示的命令就是最终执行的命令。
- `-p`/`-S` 特殊照顾：填地址后点“解析”，分P列表、番剧季、合集分区都会列出来勾选；解析出分P后页面勾选就是唯一依据，`-p` 会显式写出：全选写 `-p ALL`，部分选择自动压缩成 `1-3,5`（只选最后一P就写该页码），一个分P都不勾会提示“没有勾选任何分P”并阻止提交，不会悄悄退回下载全部。系列按 `季名=选集` 拼，没写选集写 `=ALL`。每季/每个合集分区都可以单独“选集明细”，把该季的真实集数与标题列出来逐集勾选；`-S` 与 `-p` 互斥，使用一侧会自动折叠另一张卡片：一旦用了 `-S`，页面会锁住分P勾选并**不再生成 `-p`**，选集只写进 `季名=选集`；展开选集明细后，每集还可单独“选轨”，轨道按 P 号套到本次选中的每一季/分区。解析失败（未登录、网络）时退回手填。
- 页面顶部会显示运行依赖检测结果：`ffmpeg`/`ffprobe`/`mp4box`/`aria2c` 在不在 `PATH`（或程序目录）。缺 `ffmpeg` 会红字警告（默认混流需要）；缺 `mp4box`/`aria2c` 时对应开关（`--use-mp4box`、`--use-aria2c`/`--aria2c-args`）直接隐藏，不再给你一个点了必然失败的选项。兼容旧命令的 `--no-aria2` 也没有实际作用，GUI 不展示。
- 解析与校验的进度、告警都写入“追更 / ud”页目录浏览下方的运行日志卡片，终端在参数阶段保持安静。
- 每个分P有独立的“选择轨道”面板，默认折叠，展开才联网取该P的视频/音频/字幕清单；系列/合集分区的“选集明细”里每集也有同样的“选轨”按钮。选完写进隐藏参数 `--select-video`/`--select-audio`/`--select-subtitle`（`P号:序号`，多条用分号，字幕 `P号:id[,id]`，`P号:` 表示这P不要字幕），给了就不再进 `-ia` 的逐项提问。清单的取数与排序和下载侧共用同一段代码，页面里的“第 N 条”就是下载时的下标；改了 `-e`/`-q`/配音语言这类会重排轨道的参数时，已选轨道会被清空并要求重选。
- `login`/`logintv` 直接在网页里完成：出二维码图片、轮询状态、成功后写 `BBDownT.data` / `BBDownTTV.data`，不用回终端。
- `ud`（追更）与 `--update`/`--migrate` 也有对应表单。`serve` 不在 GUI 范围内。

点“开始”之后：

1. 页面离开参数阶段，终端恢复控制台并回显完整命令（含 Cookie 等敏感值，复制给别人前先看一眼）。
2. 拉起一个独立子进程，参数就是页面里那条命令；子进程的标准输入/输出/错误直接继承当前终端，进度条和日志都在你启动 BBDownT 的那个窗口里。
3. 父进程当薄壳等子进程退出，然后带着同样的退出码一起退出；网页在子进程启动后立即切到“已启动”页面。

Ctrl+C 会同时发给父子两个进程：第一次交给下载任务收尾，第二次强制退出父进程。没有在网页上放“退出”按钮——关掉页面不会结束任何东西，要停就回终端按 Ctrl+C。

安全边界：只监听 `127.0.0.1`、随机端口、校验 `Host` 头，没有鉴权 Token；因此别把它暴露到局域网，也不要在这台机器上跑不可信的网页时长期开着它。

细节与取舍见 [`devdocs/gui.md`](devdocs/gui.md)。

# 使用教程

<details>
<summary>弹幕格式</summary>

---

`-dd` 可以产出三种格式，用 `-ddf` 挑选其中一种或几种，各自的来源互不影响：

| 格式 | 产物 | 来源 |
| --- | --- | --- |
| `xml` | `<视频同名>.xml` | `comment.bilibili.com/<cid>.xml`，一次请求 |
| `ass` | `<视频同名>.ass` | 由上面那次 xml 渲染而来，不额外请求 |
| `proto` | `<视频同名>.proto` | `api.bilibili.com/x/v2/dm/web/seg.so?oid=<cid>&type=1&segment_index=<n>`，逐段请求后把各段原始 protobuf 顺序拼接成一个 `DmSegMobileReply`（protobuf 消息拼接即合并 `elems`） |

- `proto` 是二进制文件，定义见 `BBDownT.Core/APP/Response/dmseg.proto`，可用 `protoc --decode_raw` 解出全部弹幕。
- 分段接口不登录也返回 200，但内容是抽样的；未设置 cookie 时程序会提示，登录后才是完整弹幕池。
- 分段数按视频时长推算（6 分钟一段），超出实际段数的请求返回 304，按空段处理；因此只要求 `proto` 时完全不访问 comment.bilibili.com。

</details>

<details>
<summary>配置文件 (NEW)</summary>

---

在`2.1.4`或更高版本中，BBDownT支持读取本地配置文件以简化命令行的手动输入。

如果没有指定`--config-file`，则默认读取程序同目录下的`BBDownT.config`文件；若指定该参数，则读取对应文件。

普通启动只读取BBDownT自己的配置文件，不会自动探测、迁移旧版BBDown的配置、登录文件或下载归档。

一个典型的配置文件:
```config
#本文件是BBDownT程序的配置文件
#以#开头的都会被程序忽略
#然后剩余非空白内容程序逐行读取，对于一个选项，其参数应当在下一行出现

#例如下面将设置输出文件名格式
--file-pattern
<videoTitle>[<dfn>]

--multi-file-pattern
<videoTitle>/[P<pageNumber>]<pageTitle>[<dfn>]

#下面设置下载多个分P时，每个分P的下载间隔为2秒
--delay-per-page
2

#开启弹幕下载功能
--download-danmaku
```

配置文件同样作用于 `ud` 追更子命令：写在这里的 `-dd`、`-p` 等相当于每次追更都带上它们，命令行上显式给出的同名参数优先。注意 `-dd` 写在配置里会让所有目录都刷新弹幕，覆盖"按各目录记录的用法判断"这一默认行为。

</details>

<details>
<summary>迁移旧版配置和登录信息</summary>

---

如果需要继续使用旧版 BBDown 的配置、登录信息或下载归档，请单独执行：
```
BBDownT --migrate
```

迁移程序所在目录中的文件，映射关系如下：

| 旧文件 | 新文件 |
| --- | --- |
| `BBDown.config` | `BBDownT.config` |
| `BBDown.data` | `BBDownT.data` |
| `BBDownTV.data` | `BBDownTTV.data` |
| `BBDownApp.data` | `BBDownTApp.data` |
| `BBDown.archives` | `BBDownT.archives` |

如果目标文件已经存在，程序会跳过该项，不会覆盖目标文件。迁移成功后，原文件会改名为带有`.migrated-时间戳`后缀的备份文件。迁移过程中出现错误时，命令会返回非零状态。

`--migrate`必须单独使用，不能与视频地址或其他参数同时使用。

</details>

<details>
<summary>下载归档 (--save-archives-to-file)</summary>

---

启用 `--save-archives-to-file` 后，已下载记录写入程序目录的 `BBDownT.archives`；新记录使用 `aid:cid`，每个分P独立归档。旧的 aid 记录保留：仅在原始视频页列表确认该 aid 只有一个分P时沿用；多P或页数未知时逐页检查，不把旧记录视为所有分P均已完成。只选一个分P也不会改变原始视频的页数判断。

</details>

<details>
<summary>自定义输出文件名格式 (NEW)</summary> 

---

在`2.1.4`或更高版本中，BBDownT支持自定义合并时的文件名组成。
|  代码   | 含义  |
|  ----  | ----  |
`<videoTitle>`|视频主标题
`<pageNumber>`|视频分P序号
`<pageNumberWithZero>`|视频分P序号(前缀补零)
`<pageTitle>`|视频分P标题
`<bvid>`|视频BV号
`<aid>`|视频aid
`<cid>`|视频cid
`<dfn>`|视频清晰度
`<res>`|视频分辨率
`<fps>`|视频帧率
`<videoCodecs>`|视频编码
`<videoBandwidth>`|视频码率
`<audioCodecs>`|音频编码
`<audioBandwidth>`|音频码率
`<ownerName>`|上传者名称(下载番剧时，该值为"")
`<ownerMid>`|上传者mid(下载番剧时，该值为"")
`<publishDate>`|收藏夹/番剧/合集发布时间(yyyy-MM-dd_HH-mm-ss)
`<videoDate>`|视频发布时间(分P视频发布时间与`<publishDate>`相同)
`<apiType>`|API类型（TV/APP/INTL/WEB）
`<seriesTitle>`|番剧系列名，仅 `-S`（`--select-series`）流程替换
`<seasonTitle>`|当前季名称，仅 `-S`（`--select-series`）流程替换

默认多P模板是 `<videoTitle>/[P<pageNumber>]<pageTitle>`，序号**不补零**。`<pageNumberWithZero>` 的补零宽度取自当次接口取到的分P总数的位数，因此番剧更新集数跨过 9→10 时同一集会拼出另一个文件名，"已存在则跳过"的检查随之失效而把整集重下一遍（旧版曾默认使用它，这就是重复文件的来源）；默认模板改用 `<pageNumber>` 后与分P总数无关，追更不会再因更新集数而改名重下。确实需要补零对齐（纯字典序的排序器会把 `[P10]` 排在 `[P1]` 前面）时，自己带上 `-M "<videoTitle>/[P<pageNumberWithZero>]<pageTitle>"`，并注意同一目录每次都用同一个模板。

同一系列的电影和动画可能共用同一个 `<videoTitle>`（例如"罗小黑战记"的国创与剧场版），光看标题无法区分。程序按 PGC 接口的 `show_season_type` 判断类型并分流目录：下载电影时若同名目录里放的是非电影作品，电影写进 `<videoTitle>1`；下载动画时若同名目录里放的是电影，先把旧目录改名 `<videoTitle>1`，新内容仍写原名目录。`<videoTitle>1` 里若已经是另一部电影（重拍片），电影不会混写进去，改按下一段的顺延规则另存。目录名不等于 `<videoTitle>`（自定义 `-F`/`-M` 模板）以及只刷元数据、导出 sidecar、抽弹幕/封面时不参与分流。

同一标题下有两部不同的作品时（《狮子王》1994 与 2019 这样的重拍片、同名不同季、不同语言版），先下载的占 `<videoTitle>`，后来者的内容写进 `<videoTitle>(1)`，还有第三部就 `<videoTitle>(2)` 顺延；顺延目录里已经是同一部作品（`season_id` 相同）时直接复用，反复下载不会越排越多。电影之间同样按这条规则拆，不再使用 `desktop.ini` 伪装原名。判不出作品身份（目录里没有 `bbdownt.json`、链接不是 PGC、接口反查失败）时不动目录，仍按原名写，避免把同一部作品拆成两个目录。

`bbdownt.json` 会记录 `seasonId` 与 `showSeasonType`：之后的同名冲突判定直接读这两个键，不再请求接口；旧文件没有这两个键时仍按链接反查一次，写入时取不到值就保留旧记录，不会把已有身份洗掉。

</details>

<details>
<summary>WEB/TV鉴权</summary>  

---
  
扫码登录网页账号：
```
BBDownT login
```
然后按照提示操作。登录成功后会同时保存用于刷新Cookie的`ac_time_value`，后续运行时会在需要时自动刷新本地Cookie。

二维码默认用半角块`▀▄█`画在终端里，宽高各只有旧版双整块的一半（登录码约65列×33行，旧版是130列×65行）；终端字体渲染不出半角块时用`-qs block`退回双整块：

```
BBDownT login -qs block
```

屏幕太小放不下字符码时用`-img`，程序会把二维码写进系统临时目录并调用系统默认图片查看器打开（此时不再打印字符码；无桌面环境如SSH、容器下会打印图片路径，可自行取出打开）：

```
BBDownT login -img
```

两种方式都不会再在工作目录生成`qrcode.png`。

扫码登录云视听小电视账号：
```
BBDownT logintv
```
然后按照提示操作，二维码呈现参数同上。

*PS: `-img`依赖系统的默认图片查看器（Windows的文件关联、macOS的`open`、Linux的`xdg-open`），调用失败时会打印图片路径而不是报错中断登录；若字符码显示花乱，多半是终端字体的问题，换`-qs block`或`-img`即可*

手动加载网页cookie：
```
BBDownT -c "SESSDATA=******" "https://www.bilibili.com/video/BV1qt4y1X7TW"
```
如需手动Cookie也支持自动刷新，请同时包含`bili_jct`和`ac_time_value`。旧版本生成的`BBDownT.data`如果缺少`ac_time_value`，需要重新执行一次`BBDownT login`。

手动加载云视听小电视token：
```
BBDownT -tv -token "******" "https://www.bilibili.com/video/BV1qt4y1X7TW"
```

</details>

<details>
<summary>APP鉴权</summary>  

---

> TV登录产生的`access_token`也可以给APP接口使用。可复制`BBDownTTV.data`到`BBDownTApp.data`使程序自动读取.

目前程序无法自动获取鉴权信息，推荐通过**抓包**来获取.

在请求Header中寻找键为`authorization`的项，其值形为`identify_v1 5227************1`，其中的`5227************1`就是token(access_key)

获取后手动通过`-token`命令加载, 或写入`BBDownTApp.data`使程序自动读取.
  
```
BBDownT -app -token "******" "https://www.bilibili.com/video/BV1qt4y1X7TW"
```

</details>

<details>
<summary>常用命令</summary>  

---

下载普通视频：
```
BBDownT "https://www.bilibili.com/video/BV1qt4y1X7TW"
```
使用TV接口下载(粉丝量大的UP主基本上是无水印片源)：
```
BBDownT -tv "https://www.bilibili.com/video/BV1qt4y1X7TW"
```
当分P过多时，默认会隐藏展示全部的分P信息，你可以使用如下命令来显示所有每一个分P。
```
BBDownT --show-all "https://www.bilibili.com/video/BV1At41167aj"
```
选择下载某些分P的三种情况：
* 单个分P：10
```
BBDownT "https://www.bilibili.com/video/BV1At41167aj?p=10"
BBDownT -p 10 "https://www.bilibili.com/video/BV1At41167aj"
```
* 多个分P：1,2,10
```
BBDownT -p 1,2,10 "https://www.bilibili.com/video/BV1At41167aj"
```
* 范围分P：1-10
```
BBDownT -p 1-10 "https://www.bilibili.com/video/BV1At41167aj"
```
下载番剧全集：
```
BBDownT -p ALL "https://www.bilibili.com/bangumi/play/ss33073"
```
下载完成后输出目录里会写出 `bbdownt.json`，之后出了新集可以直接追更，不用再记链接：
```
BBDownT ud "D:\Anime"
```
`ud` 只接受目录作为位置参数（不接视频地址）；详见"追更已下载的番剧"。

</details>

<details>
<summary>配音语言选择</summary>

查看视频当前及可选的配音语言。配音列表位于音视频流列表之后，默认版本标记为 `[默认]` 并在终端中以绿色显示；AI 版本标记为 `[AI]`，显式选择其他版本时另标记 `[当前]`：

```bash
BBDownT -info "BVxxxx"
```

如果列表中包含 `en-US`，可以选择这个版本，或仅保存它的音频：

```bash
BBDownT --audio-language en-US "BVxxxx"
BBDownT --audio-language en-US --audio-only "BVxxxx"
```

- 语言代码以该视频的 `-info` 列表为准，上面的 `en-US` 只是示例。一次选择一个代码，不区分大小写，但必须完整匹配；`en` 不会自动匹配 `en-US`。
- 不指定时沿用接口默认版本；需要原声时，选择列表中对应原声的代码。此功能使用平台已有配音，不生成翻译或配音。
- 目前仅支持默认 WEB 模式下的 DASH 音视频流，不能与 `-tv`、`-app`、`-intl`、`--sub-only`、`--cover-only`、`--danmaku-only` 一起使用。
- 找不到语言或接口未确认返回该版本时直接报错，不会静默改回默认版本。选择后重新获取整套音视频地址，视频画面也可能随平台翻译版本变化。
- 显式选择会在最终输出及主音视频临时文件名中加入后缀，如 `视频.audio-en-us.mp4` 或 `视频.audio-en-us.m4a`，防止和其他配音版本混淆。
- 配合 `--save-archives-to-file` 时，显式配音版本不读写默认配音的下载归档；常规混流模式由带语言后缀的输出文件判断是否已下载，`--skip-mux` 仍走已有原始流下载流程。
- `--language` 仍只设置封装文件的音轨语言标签，例如 `--language eng`。字幕仍由 `--subtitle-language` 和 AI 字幕策略选择，不会因切换配音自动改选。
- 参数也可写入配置文件。`-ia` 仍选择音视频规格，配音语言通过 `--audio-language` 指定。

</details>

<details>
<summary>字幕选择</summary>

国内视频字幕使用新版字幕接口，自动解析编码后的字幕地址，不再回退到旧版播放器、视频详情或 gRPC 字幕接口。国际站继续使用其独立字幕接口。

---

查看可用字幕及筛选结果，不下载字幕文件：
```
BBDownT -info --sub-only "https://www.bilibili.com/video/BV1qt4y1X7TW"
```

下载中英文字幕，同语言优先选择普通(CC)字幕，没有时保留AI字幕：
```
BBDownT --sub-only --subtitle-language zh,en --ai-subtitle-policy prefer-human "https://www.bilibili.com/video/BV1qt4y1X7TW"
```

`--subtitle-language`用逗号分隔多个语言，不区分大小写。`zh`、`en`会匹配同一语言族的字幕，例如`ai-zh`、`en-US`；`zh-Hans`、`ai-zh`等带连字符的代码只匹配对应语言。不指定时不限制字幕语言。

`--ai-subtitle-policy`支持以下选项：

| 选项 | 含义 |
| --- | --- |
| `exclude` | 排除AI字幕 |
| `include` | 包含AI字幕 |
| `prefer-human` | 同语言族有普通(CC)字幕时跳过AI字幕，否则保留AI字幕 |
| `only` | 仅下载AI字幕 |

不指定策略时沿用`--skip-ai`，默认跳过AI字幕；显式指定策略时优先使用该策略。语言和策略参数也可以写入配置文件。

手动选择需要下载的字幕，并允许AI字幕出现在候选中：
```
BBDownT --sub-only -ia --skip-ai false "https://www.bilibili.com/video/BV1qt4y1X7TW"
```
然后按照提示输入从1开始的字幕序号，支持逗号列表、范围、`ALL`或`NONE`。直接回车保留所有候选，输入错误会重新询问。使用`-info`时只显示列表，不进行交互。

`-p`、文件名模板和`--skip-subtitle`同样适用；没有符合条件的字幕时会给出提示。同语言存在多条字幕时，文件名会增加轨道标识，避免互相覆盖。

*PS: 程序先筛选语言，再应用AI策略，因此指定`zh-Hans`不会自动改选`ai-zh`。普通(CC)是平台分类，不保证人工校对；来源未知的字幕在`prefer-human`策略下会保留，但不会替代AI字幕。*

</details>

<details>
<summary>只刷新已存在文件的元数据 (--metadata-only)</summary>

---

`--metadata-only` 在输出文件已存在时不再下载音视频，而是以该文件为输入重新封装，只写回最新元数据(标题/描述/封面/章节/字幕)，音视频流保持 `-c copy` 搬运。刷新写入 `.partial` 暂存文件（默认在视频同目录；`ud` 下可用 `--scratch-dir` 把它放到另一块盘），成功后才原子替换；ffmpeg 失败、暂存文件缺失或暂存时长与原文件对不上时，原文件保持字节级不变。

刷新会先用 ffprobe 读回原文件已有的容器与流级标签(音频语言、字幕标题等)再写回，因为封装命令关闭了元数据继承；`--language`(音轨语言标签)未指定、字幕接口不再返回同一条字幕时，不读回来就会被清成 `und`。`--simply-mux` 与 `--skip-mux` 下不做标签透传(前者本就不写这些标签，后者不触发刷新)。

接口只返回试看片段(付费内容 + 会员过期)时，元数据仍来自未被门控的番剧信息接口，因此可以继续刷新，但必须先确认已存在的文件是一集完整正片：文件存在且非空、其时长接近接口给出的整集时长(容差 `max(3s, 1%)`)。任一条件不满足就停止并说明原因，绝不把试看片段洗成"已下载完成"，也不写下载归档。文件名模板若含 `<dfn>`/`<res>`/`<fps>`/`<videoCodecs>`/`<videoBandwidth>`/`<audioCodecs>`/`<audioBandwidth>` 这些来自轨道的占位符，试看响应拼不出原来的文件名，同样会被拒绝。

用 `--save-archives-to-file` 且该分P已记录在归档中时，程序会在分P调度阶段直接跳过整个分P，`--metadata-only` 不会执行；需要重刷元数据时请去掉该参数或清理对应归档行。

要一次刷新一个目录下所有已下载的番剧，用 `BBDownT ud <目录> --metadata-only`：它会按各目录 `bbdownt.json` 记载的分P自动处理，不需要逐个目录重跑（见"追更已下载的番剧"）。

这个一步式的刷新要把每一集整读一遍再写出第二份完整文件，还要逐目录串行、目录之间默认等待 10 秒，集数多时很慢。目录很大时请改用下面这个分两步的做法。

</details>

<details>
<summary>把元数据先写到视频外部，再并发写回 (--export-metadata / --apply-metadata)</summary>

---

与 `--metadata-only` 同样的效果，拆成两步，各自只做该做的事：

```bash
# 第一步：只联网取元数据 + 读文件头，写到视频外部。不改动任何视频文件，很快。
BBDownT ud "D:\Anime" --export-metadata

# 第二步：不联网（除一次文件头比对），把外挂元数据并发写回视频。
BBDownT ud "D:\Anime" --apply-metadata -cm 4
```

**为什么快**：`--metadata-only` 慢在三处——刷新前照样跑完下载侧的全部接口请求；每个文件都要先 ffprobe 读回原文件标签、再让 ffmpeg 整读整写一遍、最后再 ffprobe 校验一次时长；而且全程串行，目录之间还要等 `--delay-per-video`（ud 目录之间默认 3 秒）。导出步骤把"取数据 + 读原文件标签"一次性落到 sidecar 里，写回步骤不再调任何接口，并且同时跑 `-cm` 个。剩下还能省的就是下面这三条。

**章节与混流同源**：番剧的 `Main`/`Intro`/`Outro` 命名与"章节铺满整集时长"只存在于播放响应的片头片尾分段里（详见 `devdocs/bangumi-chapters.md`），普通视频的章节来自 player 接口。所以导出按混流同样的顺序取章节：player 接口的 `view_points` → 播放响应的分段 → 文件里已有的章节。少了中间那一层，番剧就会一路退到"文件里已有的章节"，把早年写入的 `正片` 或空标题原样抄进 sidecar，写回等于什么都没刷。代价是番剧每集多一次播放接口请求（只在 `view_points` 为空时才发）；实测该字段在需要大会员的试看响应里同样存在，会员过期也能拿到章节。

**落盘形态**：每个视频旁一个 `<视频名>.meta.json`，外加一个同名 `<视频名>.meta/` 附属目录（封面、字幕）。sidecar 里除了标题/艺术家/描述/发布时间/章节，还存着导出时读回的**原文件容器与流级标签**，所以写回阶段不必再像 `--metadata-only` 那样为了取回这些标签而先读一遍原文件（写回时只做一次轻量的头部比对，见下）。附属目录每次导出都整体重建，上游已撤掉的字幕不会残留。

```
D:\Anime\某番剧\
    [P3]某番剧.mp4
    [P3]某番剧.meta.json          # 元数据本体
    [P3]某番剧.meta\
        cover.jpg
        sub-1.srt
```

**生命周期**：写回成功、或比对后确认"已经是最新"的文件，其 `.meta.json` 与 `.meta/` 都会被删除（字幕此刻已封进容器）；失败的文件原文件字节级不变、sidecar 保留，修好环境后直接重跑 `--apply-metadata` 即可续上。`--only-show-info` 两步都是干跑，且写回侧的干跑会连"哪些集已经不需要重写"一起报出来。

**为什么写回还能更快**：

- *已经是最新就不重写*。写回前每个文件先做一次 ffprobe 头部读取（不读整文件），把文件现有的容器标签、逐流标签、流数量、章节与 sidecar 算出的"写回之后应该是什么"逐项比对；完全一致就跳过 ffmpeg、直接清理 sidecar。1 GB 一集实测：真重写约 6 秒，判定已一致约 0.5 秒。判定标准是"期望值都已存在且相等"，任何不确定（探测失败、时长不符、标签缺失、要封的封面/字幕数量对不上）一律保守重写。期望值与实际下发给 ffmpeg 的 `-metadata` 参数由同一份代码算出，不会出现"以为已一致其实没写"。`--simply-mux` 的期望是"清空标签"，因此文件里还留着用户标签时不会被跳过（ffmpeg 自己补的 `language=und` 占位不算用户标签）。
- *`--no-faststart` 少写一整遍*。默认封装带 `-movflags faststart`，ffmpeg 为把 `moov` 挪到文件开头，写完还要再整文件重写一遍——等于每集两遍全量写入。关掉这一遍后 1 GB 实测从约 6.1 秒降到约 4.9 秒，机械盘上差距更大。代价是 `moov` 落在文件尾部：本地播放、Emby/Jellyfin/Plex 读本地文件都无感，只有 HTTP 渐进式直连推流的首包会慢些。`--metadata-only` 同样认这个开关；新下载的首次混流不受影响。
- *Ctrl+C 可以中途停，重跑就接着做*。按一次 Ctrl+C：不再为新文件起 ffmpeg、杀掉在跑的、丢弃半截暂存文件，然后打印 `已中断：写回 n，已是最新 m，剩余 k` 并以退出码 130 结束。原文件全部完好（写回走暂存文件 + 原子替换，没写完绝不动原文件；用了 `--scratch-dir` 时整集虽然写在别的盘，发布仍是目标卷上的一次改名），未处理文件的 sidecar 全数保留，重跑同一条命令即从断点继续，已完成的不会重复重写。再按一次 Ctrl+C 仍是立即强退。硬杀留下的 `.文件名.<GUID>.partial.<扩展名>` 孤儿暂存文件会在下次写回时自动清掉（视频目录与 `--scratch-dir` 目录两处都扫）——只清严格匹配该命名、且一分钟以内没被改过的，避免误伤另一个正在运行的实例。下载/追更/服务器/登录等其余长任务同样认这套中断语义，见"随时 Ctrl+C 中断"一节。

**整集暂存换一块盘（`--scratch-dir` / `-sd`）**：默认那个整集暂存文件写在视频旁边，于是同一根磁头一边顺序读源文件、一边顺序写整集输出——机械盘（尤其 SMR）上这两股流互相踩踏。指定 `-sd` 后 ffmpeg 把整集写到那个目录，写完再拷回目标卷的发布位，最后照旧一次同卷改名顶上原文件。发布仍然只是一次 rename，所以拷贝没跑完绝不可能伤到原文件；Ctrl+C 能落在这次拷贝的中间（逐块检查），被打断的那一集算"已中断"、原文件一个字节没动，重跑接着来。只有该目录与目标文件真的**不同卷**才生效：同卷、目录建不出来/不可写、测不出余量，一律自动退回"在视频旁边暂存"并说明原因——这个参数只决定快慢，绝不决定成败。

实测单集 1.36 GB（媒体在 Seagate ST4000VX015 SMR 盘、`%TEMP%` 在 KIOXIA NVMe，真实 ffmpeg 负载）：

| 整集暂存位置 | faststart | 墙钟 |
|---|---|---|
| 视频旁边（默认） | 开 | 252s |
| 视频旁边（默认） | `--no-faststart` | 161s |
| NVMe（`-sd %TEMP%`） | `--no-faststart` | 33s |
| NVMe（`-sd %TEMP%`） | 开 | **37s** |

33 秒已经贴着"无论如何都要往机械盘写一遍"的地板（1.36 GB ÷ 实测落盘速率 40 MB/s ≈ 34 秒），也就是说收益全部来自读写分流，不是少写了字节。附带一个结论：暂存换到固态之后，`faststart` 的代价从 91 秒掉到 4 秒，不必再为了速度牺牲它（`--no-faststart` 依旧保留，两块盘都在机械盘上时它仍是更省的那个）。

用法与坑：`-sd %TEMP%`（Windows）或 `-sd /mnt/nvme/tmp`（Linux，需单独挂载，`/tmp` 与 `/home` 同属一个文件系统时会自动退回）；目录不存在会创建，写回前还会清掉上次硬杀留在暂存目录里的半集文件。每个并发 worker 各占约一整集的空间，所以 `-cm 4` 配 2 GB 的剧集要准备约 8 GB；起批前会按最大一集做预检，连一集都放不下就直接报红退出，够单集却不够并发时提示该把 `-cm` 降到几。两个分区同属一块物理盘时会被判成"不同卷"，于是白拷一遍——只是慢一点，不会错。`ud` 的 `--metadata-only` 一步式刷新同样认这个参数。

**并发数怎么调**：`-cm`（`--concurrent-mux`）默认 4，取值 1-16。SSD 上 4-8 个 ffmpeg 通常能近乎线性压缩总耗时；机械盘尤其是 NAS/网络盘上并发越高越可能互相抢带宽，建议 1-2。`--debug` 时会强制串行，以免多个文件的调试日志交错。用了 `-sd` 时并发还受暂存盘余量约束（每个 worker 各占约一整集）。

**定位方式**：导出按 `bbdownt.json` 里 `pages[].file` 记的成品文件名定位（没记录时退回当前 `-F/-M` 模板），视频改名或换模板后请重新导出；写回则完全按 sidecar 扫描整棵目录树，不读 `bbdownt.json`、不需要文件名模板，因此视频目录整体搬到别的盘上也能写回。若某个文件在导出后又被重新下载过（大小对不上），写回会跳过它并提示重跑导出，绝不把旧元数据盖到新文件上。

**没产出时会告诉你为什么**：某个目录一个 sidecar 都没写出、或某个文件被跳过时，日志给出具体原因——`跳过 P3: 找不到已存在的输出文件, 试过 bbdownt.json 记录的 <完整路径> 与 按模板拼出的 <完整路径>`、`有 bbdownt.json 但读不出来源(既无 url 又无 sourceId, 或 JSON 损坏)`，每个目录末尾还有一行 `写出 n 个 sidecar, 跳过 m 个, 共 k 页`。若 `k` 远小于 `bbdownt.json` 记载的分P数，前面会有 `追更跳过接口已不存在的分P: …`，说明上游改了这部番剧的分P结构（合集、撤集、番外重排）；这种情况宁可不写——按页号去猜一个文件会把别的集的元数据盖到当前集上。

**与其他参数的关系**：`--export-metadata` 不需要 ffmpeg（只需要 ffprobe），`--apply-metadata` 需要 ffmpeg 且不能与 `--skip-mux` 同时使用；两者互斥，也必须与 `--metadata-only`、`--json-only`、`--danmaku-only`、`--sub-only`、`--cover-only` 等独占模式分开给。`--export-metadata`、`--apply-metadata`、`--scratch-dir`、`--json-only` 都只用于 `ud`（按目录扫描，不接受视频链接）；根命令给这些参数会直接报错，帮助里也只在 `BBDownT ud --help` 列出。`--scratch-dir` 不与任何模式互斥（它只挪暂存文件的位置），但只与 `--export-metadata` 同给时用不到——导出只写几百字节的 JSON 与封面/字幕，刻意不走暂存卷；与 `--skip-mux` 同给同样用不到（没有封装可做）。导出侧仍受试看片段保护：已存在的文件时长明显短于整集时只告警跳过。

</details>

<details>
<summary>不从接口取，只从视频文件本身取 (--export-metadata-local / -eml)</summary>

---

`--export-metadata` 的产物形态与 `--apply-metadata` 的消费方式完全不变，只把**数据源**从 B 站接口换成视频文件自己：ffprobe 读容器与流标签、读章节，ffmpeg 把封面那条 `attached_pic` 流和内嵌字幕流抽成文件。于是不登录、不联网、不需要 `bbdownt.json`，任何来源的视频都能处理。

```bash
# 先看会动哪些文件、每个文件到底有没有封面和字幕可抽（干跑只要 ffprobe，不需要 ffmpeg）
BBDownT ud "D:\Anime" --export-metadata-local --only-show-info

# 导出：一个字都不从接口取，全部来自文件本身
BBDownT ud "D:\Anime" --export-metadata-local

# 手改 .meta.json（或换掉 .meta\cover.jpg、往 .meta\ 里加 sub-2.srt 并在 subtitles 里登记）
# 然后照常写回
BBDownT ud "D:\Anime" --apply-metadata
```

**两个导出的分工**：

| | `--export-metadata` | `--export-metadata-local` |
|---|---|---|
| 标题/分P名/简介/UP 主 | B 站接口（`VideoInfo`/分P） | 容器里已有的 `title`/`album`/`comment`/`artist` |
| 章节 | `view_points` → 播放响应分段 → 文件里的章节 | 只有文件里已有的章节 |
| 封面 | 下载接口给的图 | 从 `attached_pic` 流抽出来 |
| 字幕 | 字幕接口下载 | 从内嵌字幕流抽出来 |
| 范围 | `bbdownt.json` 记过的分P | 目录树里所有 mp4 家族文件 |
| 网络 | 要（登录态、接口） | 完全不要 |
| 需要的二进制 | ffprobe | ffprobe **和** ffmpeg（抽流） |

字段映射是写回规则 `BuildContainerWrites` 的逆运算，所以对一个本来就带着这些标签的文件，导出后紧接着 `--apply-metadata` 会被判成"已是最新"：一次 ffmpeg 都不起，实测那一步只读一次文件头就返回。**它不会替你补全信息**——文件里没有的简介、UP 主、分P标题，它给不出，那要用 `--export-metadata`。它的用处是：离线环境刷新、把元数据取出来看一眼、以及"导出 → 手改 → 写回"这个编辑闭环，顺带把第三方文件的标签补齐到 mp4 的规范键位上。

**只处理 `.mp4` / `.m4a` / `.m4v`**：写回侧固定按 mp4 容器封装（`-f mp4`），给 `.mkv`/`.webm`/`.mp3` 导出 sidecar，一旦被 `--apply-metadata` 消费就是把容器原地换掉——那是转格式，不是刷元数据。所以这类文件只告警跳过，需要自行转封装或改用 `--export-metadata`。

**字幕要么全导、要么一条都不导**：写回时只要 sidecar 带了新字幕，旧字幕流就不再被搬运。于是"能抽几条抽几条"会让抽不出的那一条（位图字幕 `pgs`/`dvd`/`dvb` 需要 OCR、未知编码、ffmpeg 失败）在写回后从视频里**消失**。反过来，sidecar 里 `subtitles` 为空时，写回会把原字幕流连同它的语言与轨名**逐字搬回去**，完全无损。所以只要有一条还原不了就整批不导，并点名是哪一条。同理，字幕轨的 `language`+`名称` 必须能还原成本程序写进去时用的那个语言键——只对得上语言码而对不上轨名（说明这条轨不是本程序写的）也一律不导，免得把原作者起的轨名改掉。想要逐字保住字幕轨，`--skip-subtitle` 比让它导出来更直接。

**封面的安全门**：只在"恰好两条视频流、且 `attached_pic` 排在最后一条"时才导封面。写回有封面时只保留主流再加新封面，若封面排在 `v:0` 而正片在 `v:1`，抽它写回就会把正片丢掉。判不过就不导，此时写回把两条视频流原样保留。

**与其他参数的关系**：与 `--export-metadata`、`--apply-metadata` 三者互斥（同一个流程的三步，每次只给一个），也不能与 `--metadata-only`/`--json-only` 同给；只用于 `ud`（按目录树扫描，不接受视频链接）。`--skip-cover`/`--skip-subtitle` 在这里表示"不抽对应素材"。`-cm` 同样管它的并发（抽封面/抽字幕是 ffmpeg 进程）。`--scratch-dir` 用不上——导出只写小 JSON 与抽出来的素材。`--simply-mux` 会被记进 sidecar 并在写回时生效，而它的语义就是"清空标签"，所以 `-eml --simply-mux` 产出的 sidecar 写回会把文件里的用户标签清掉，这是这个开关本来的意思，不是 bug。中断与幂等：按一次 Ctrl+C 已写出的 sidecar 全留、重跑接着做；某个文件的 sidecar 还没过期（视频没被换过、也没在导出后被改写过、素材文件都还在）时会跳过它，所以中途打断后重跑不会把整库再抽一遍。

</details>

<details>
<summary>按系列批量下载番剧 (--select-series / -S)</summary>

---

番剧页顶部的分季菜单来自 `pgc/view/web/simple/season?ep_id=` 的 `result.seasons[]`，`-S` 就是把这份菜单交给你挑：给任意一集的链接，只下这个系列里的指定季或电影。

```
BBDownT "https://www.bilibili.com/bangumi/play/ep789546" -S ALL
BBDownT "https://www.bilibili.com/bangumi/play/ep789546" -S "小刻的画图写话 中配版"
BBDownT "https://www.bilibili.com/bangumi/play/ep789546" -S "黎明前奏 日配版=1-3,U探泰拉"
```

**名称两种写法都认**：菜单上的短名（`seasons[].season_title`，如"黎明前奏 日配版"）和完整作品名（单季接口的 `title`，如"明日方舟：黎明前奏"）。短名先匹配，没命中才逐季补查 `title`。短名和完整名同时命中多季时报错并列出候选，不做静默选择。

**每季独立的选集**：`季名=选集`，逗号分隔多项，项内用 `=` 分栏而不是空格——空格会让 `-S` 提前结束、后面的词被当成新参数。不给 `=选集` 的季下整季正片，不会退化成第 1 集。`-S` 与 `-p/--select-page` 互斥：`-p` 是单视频/`ud` 的分P选择，系列模式要选集就写进 `-S` 的值里，同时给会直接报错。

**选轨**：`-S` 下 `--interactive`、`--select-video`/`--select-audio`/`--select-subtitle` 都可用，P 号按每一季自己的集号计——同一份选择会套到本次选中的每一季（例如 `--select-video "1:5;2:5"` 表示每季第 1、2 集用第 5 条视频流）。显式给了某P的轨道就不再对该P提问；`--interactive` 只在没有显式轨道的分P上逐个询问。

**目录结构**：分两种情况。

不给 `-F`/`-M`（默认模板）时，程序自动管理系列层：先看当前目录下有没有本系列已有的文件夹——先认同目录里 `kind: "series"` 且 `seriesId` 对得上的（目录被改过名也认得），再退而认同名的容器目录（子目录里已经有 `bbdownt.json`）。找到就把这次下载并进去并更新那份系列 json；找不到就自动建 `<seriesTitle>/`，把这次下载并进去，此前平铺在当前目录里的同系列季目录也会一并挪进来（只挪本次选中、同一卷内的季；挪不动会告警，该季重下）。所以默认模板总是产出 `系列名/季名/视频`，并写得出系列 json。

显式给了 `-F` 或 `-M` 就视为自定义结构，程序不再替你插层：模板里写了 `<seriesTitle>` 就按模板走；没写就完全按模板平铺，不建系列目录、不写系列 json（会告警提示）。两个变量只在 `-S` 流程里替换，普通下载仍按原样处理模板。想自定义命名又要系列目录，就在模板里写 `<seriesTitle>` / `<seasonTitle>`：

```
-M "<seriesTitle>/<seasonTitle>/[P<pageNumber>]<pageTitle>"
```

同名但直接放着季 json 的扁平目录不会被当成系列容器，程序会另建 `<系列名>_series`，不会覆盖它的来源信息。

**系列目录里的 `bbdownt.json`**：`kind` 为 `"series"`，记系列身份（`seriesId`、`seriesTitle`、`sourceUrl`）与全部季的清单，每季带 `seasonId`、`menuTitle`、`dir`（实际落盘目录名）、`state`（`skipped`/`done`/`failed`）。季目录自己的 `bbdownt.json` 照旧保留，两者互不覆盖。系列文件先整批写一遍 `skipped`，每季跑完改写该季状态，所以中断后重跑能看出哪些季没做完。

**失败继续**：某一季下载失败不打断整批，后面的季照跑，最后统一汇总失败季并返回非零。电影与动画共用 `<videoTitle>` 时（罗小黑那种）沿用既有的同名分流，电影仍落 `罗小黑战记1`，`dir` 记的就是分流后的真实目录名。

**`ud` 认识系列目录**：`kind: "series"` 的目录被 `ud` 命中时会自动展开成它的季目录逐个追更，也可以直接 `ud` 某个季目录，父级仍是系列目录。系列目录本身不参与"分P数大于 1"那套筛选。

**追更系列后来新增的季**：系列 json 记着 `sourceUrl` 与接口当时给出的全部 `seasons[]`。加 `-ns`（`--new-seasons`）时 `ud` 会用 `sourceUrl` 重读一次系列菜单，把菜单里有、清单里没有的季按 `-S` 的方式整季下载，并写回 `state`/`dir`/`title`：

```
BBDownT ud "D:\Anime\明日方舟" -ns
BBDownT ud "D:\Anime" -ns
```

新季目录名取完整 `title`（与 `-S` 一致），落到 `系列目录/<季标题>/`。整季几十集会真的下载，所以默认不自动做，需要时显式给这个开关；与 `--json-only`/`--danmaku-only`/`--metadata-only`/`--export-metadata`/`--export-metadata-local`/`--apply-metadata` 互斥，也只接受 `ud`。`seasons[]` 为空的旧版 json 会告警跳过（否则等于整系列重下），`source: "ugc"` 的合集目录不参与（它的追更走视频级发现）。`--only-show-info` 与它同给时只列出发现的新季与选集，不建目录、不写 json。

**普通投稿合集（含无分区）**：`-S` 也认 UGC 合集（`ugc_season`）。输入必须是合集里某个视频的单视频链接（`/video/BV...`），程序从 `view` 接口读出全部分区与视频；合集页链接（`/collection/...`、`/medialist/...`）仍按原来的整列表平铺下载。

有多个分区时，分区名与 PGC 季名同一套写法，`分区名=1-3` 里的序号是**分区内**的序号，视频内部的分P全下：

```
BBDownT "https://www.bilibili.com/video/BV1NGxxzhEka" -S "函数=1-3"
BBDownT "https://www.bilibili.com/video/BV1NGxxzhEka" -S ALL
```

接口只返回一个默认分区（标题为空或“正片”）时，页面上就是“没有分区”。这类合集直接平铺到 `合集名/`，不再套一层 `正片/`，文件名仍是 `[P全集序号]分区内序号 视频标题.mp4`。选集统一用“正片”称呼这个默认分区，也可以直接写序号（纯序号只在无分区合集里解释）：

```
BBDownT "https://www.bilibili.com/video/BV1hMkWzVEXW" -S "正片=1-3"
BBDownT "https://www.bilibili.com/video/BV1hMkWzVEXW" -S 1-3
BBDownT "https://www.bilibili.com/video/BV1hMkWzVEXW" -S ALL
```

UGC 模式的文件名由程序固定，不吃 `-M`/`-F` 模板，也忽略全局 `-p`（都会告警）。有分区时落到 `合集名/分区名/`；无分区时落到 `合集名/`。多P视频追加 `_P{分P号}_{分P名}`。例如 `[P17]1 函数的概念.mp4` 表示"合集第 17 个、分区第 1 个"；无分区合集里两个序号相同。

每个分区目录一份 `bbdownt.json`（`kind: "partition"`），`sources[]` 按 `bvid` 合并该分区下已下载的每个视频，各带 `url`、`title`、`pages[]` 与 `globalIndex`/`localIndex`；顶层 `title` 是分区名（无分区合集写“正片”），`url` 兼容旧读取写第一个来源。无分区合集只有这一份清单，不再写 `kind: "series"` 的系列清单。旧版本已经下成 `合集名/正片/` 的目录会被识别并沿用，不会为了改成平铺而重下一遍。

`ud` 命中 `kind: "partition"` 的目录时，把它当作多来源容器：逐个 `sources[]` 追更，文件名按 `globalIndex`/`localIndex` 重建 `[Px]y` 前缀，已下过的视频照常跳过。无分区合集的根目录同样是一份 `kind: "partition"` 清单，所以 `ud 合集目录` 也能直接追更。

分区清单只记已下载过的来源，光靠它发现不了合集后来新增的视频，所以 `ud` 会先用清单里的 bvid 重读一次合集接口，按 `sectionId` 找到本分区，把清单里没有的视频补进本次任务（`--danmaku-only`/`--metadata-only`/`--export-metadata` 不触发这步，只处理已记载的产物）。无分区合集的清单可能没有有效的 `sectionId`（写 0），此时按“唯一的默认分区”认。新增视频按当前接口顺序编号；已有来源的 `globalIndex`/`localIndex` 不重排，它们对应磁盘上已经按老前缀命名的文件。追新视频请直接 `ud 合集目录` 或 `ud 分区目录`，也可以重跑 `-S`（已下的会跳过）。

</details>

<details>
<summary>追更已下载的番剧 (update-downloaded / ud)</summary>

---

下载时写出的 `bbdownt.json` 现在还会记录本次用法：显式给了 `-p` 时记为 `selectPage`，开了 `-dd` 时把生效的弹幕格式记为 `danmakuFormats`。`update-downloaded`（短名 `ud`）就是靠这两个字段判断"这个目录当初是怎么下的、要不要顺带刷弹幕"，然后按记录的来源链接重跑一次下载。已下完的集会被既有的"输出文件已存在则跳过"逻辑跳过，因此一次追更只会补下新集。两个标记只增不清：`selectPage` 记成 `ALL` 之后，后来单独补下一集（`-p 3`）不会把它降级回窄范围，`danmakuFormats` 也不会因为某次没带 `-dd` 而消失。

`bbdownt.json` 的完整结构（脚本也可以直接读它定位来源）。带 `version` 字段判别结构版本（当前为 `2`）；程序合并写入时会原样保留它不认识的键（顶层与 `pages[]` 条目两级都是），外部脚本可以放心往 `extra` 扩展位里写自己的数据：

| 键 | 说明 |
| --- | --- |
| `version` | 结构版本，当前为 `2`；旧版文件在下次写入时自动升级 |
| `sourceId` | 原样记录的下载输入（链接或 `av`/`BV`/`ep`/`ss`） |
| `url` | 由 `sourceId` 归一出的来源链接，追更重跑用的就是它；两者都没有时该目录会被追更跳过 |
| `title` | 视频/番剧标题 |
| `updatedAt` | 最近一次写入时间（含时区偏移） |
| `selectPage` | 当初显式传入的 `-p`，如 `ALL`、`1,3-5`；没传过 `-p` 则不写 |
| `danmakuFormats` | 当初下载的弹幕格式，如 `xml,ass,proto`；没下过弹幕则不写 |
| `media` | view 级媒体元数据：`aid`、`bvid`、`epid`、`ownerName`、`pubTime`（unix 秒）；只写拿到的键 |
| `download` | 可重放的下载参数快照：`filePattern`、`multiFilePattern`、`encodingPriority`、`dfnPriority`、`audioLanguage`、`subtitleLanguage`、`aria2c`；默认值（空串/false）不写，缺省即默认 |
| `pages[]` | 每个分P一条：`page` 分P序号、`file` 成品文件名、`xml`/`ass`/`proto` 弹幕文件名（磁盘上存在才写）、`title`/`cid`/`dur`/`res` view 级分P数据、`quality`/`fps`/`codecs`/`audioCodecs` 实际选中的流信息（试看响应时不写，保留旧值） |
| `extra` | 自由扩展位：程序从不生成也从不删除，供外部脚本使用 |

`ud` 的位置参数是**目录**，不接视频地址；链接一律从各目录的 `bbdownt.json` 读取，省略位置参数时依次回落到 `--work-dir` 与当前目录。

```
# 追更仓库根下的所有番剧目录
BBDownT ud "D:\Anime"

# 只追更某一部: 直接把该番剧目录传进去（其下有 bbdownt.json）
BBDownT ud "D:\Anime\葬送的芙莉莲"

# 只要新弹幕，不碰音视频
BBDownT ud "D:\Anime" --danmaku-only

# 只刷新已下载集的元数据（标题/简介/章节/字幕）
BBDownT ud "D:\Anime" --metadata-only

# 同样的效果分两步走：先把元数据写到视频外部（不碰视频，快），再并发写回（大目录快得多）
BBDownT ud "D:\Anime" --export-metadata
BBDownT ud "D:\Anime" --apply-metadata -cm 4

# 只更新 bbdownt.json 本身: 补全 version/media/download 等新字段、登记新集, 不下载任何媒体
BBDownT ud "D:\Anime" --json-only

# 干跑: 只打印每个目录将执行什么，不落盘
BBDownT ud "D:\Anime" --only-show-info
```

入选与刷新规则：

- 目录入选条件按模式不同：
  - `--json-only`（迁移）只要目录下有可读的 `bbdownt.json` 就会被处理，不受"当初按全集下载"的限制。
  - `--danmaku-only` / `--metadata-only` 只处理 `bbdownt.json` 里记载过的分P，因此单分P的目录同样会被处理；记载里一个分P都没有则跳过（没有可刷新的产物）。
  - 常规追更要补新集，才要求 `bbdownt.json` 记载的分P数量大于 1（旧版文件的证据）**或** `selectPage` 为 `ALL`；显式带上 `-p ALL` **或** `-dd` 时该筛选作废，所有含 `bbdownt.json` 的目录都会被处理（`-dd` 对记载过更窄 `-p` 的目录仍不放宽，那等于当初刻意只下了某几集）。
- 弹幕刷新需要 `danmakuFormats` 存在（当初用了 `-dd`）**或** 每个分P都记载了 `xml`/`ass`/`proto`（旧版文件的证据）。显式带上 `-dd` 时所有入选目录都会刷弹幕，`--danmaku-only` 则无条件刷。当初带 `-dd` 下载的目录，追更时下的新集会自带弹幕。
- 弹幕不受"文件已存在则跳过"影响：`ud` 下弹幕总是重新下载覆盖（刷新弹幕正是追更的语义），而根命令下 `-dd`/`--danmaku-only` 遇到齐全的弹幕文件会跳过。
- 入选目录若标记为全集下载（或旧文件的分P数大于1），追更会自动按 `-p ALL` 执行以取到新集；显式传入的 `-p` 优先。
- `--danmaku-only` 与 `--metadata-only` 是"只刷新已下载条目"的独占模式：只处理 `bbdownt.json` 里已记载的那些分P，不会去取新集。`--sub-only`、`--cover-only`、`--video-only`、`--audio-only`、`--download-all`、`--interactive` 与 `ud` 同时使用会直接报错。
- `--export-metadata` 与 `--metadata-only` 一样只处理记载过的分P（并优先按 `pages[].file` 记的成品文件名定位），只是产物是视频外部的 sidecar 而不是重写视频；`--apply-metadata` 不读 `bbdownt.json`，而是扫描目录树里所有 `.meta.json` 并发写回；`--export-metadata-local` 同样扫整棵目录树里的视频文件（不要求 `bbdownt.json`），只是数据源换成文件本身。三个参数互斥、也不能与 `--metadata-only`/`--json-only` 同用。详见上两节。
- `--json-only` 是迁移模式：只把各目录的 `bbdownt.json` 更新到最新结构（补全 `version`/`media`/`download` 与分P的 `cid`/`title` 等字段、登记新集），全程不调播放接口、不写任何媒体文件。与 `--danmaku-only`/`--metadata-only` 互斥，且只接受 `ud`。
- `-ns`/`--new-seasons` 是"补新季"：对 `kind: "series"` 的 PGC 系列目录重读系列菜单，把清单里没有的季整季下载并登记。它与上面那些"只刷新已有产物"的开关（`--json-only`/`--danmaku-only`/`--metadata-only`/`--export-metadata`/`--export-metadata-local`/`--apply-metadata`）互斥，且只接受 `ud`；`seasons[]` 为空的旧版系列 json 会跳过，避免把整个系列下一遍。
- 独占模式下记载的集号若在当前接口里已经不存在（撤集、`ss` 重新映射到别的季、目录改名），只会告警跳过该集，不影响该目录的其余分P。

执行位置由传入的目录决定，恒为"含 `bbdownt.json` 的目录的父目录"：默认多P模板把成品写在 `视频标题\[P1]分P标题.mp4` 下，只有在这个父目录里执行才会命中既有成品并跳过。因此把番剧目录本身传给 `ud` 与把它的父目录传给 `ud` 是等价的，后者只是会顺带处理兄弟目录。

追更时如果上游改了标题、或自定义的 `-F`/`-M` 与当初下载时不一致，程序会拼出另一个文件名而认不出既有成品，从而重下一遍；保持与当初一致的模板就不会出现这种情况。`--apply-metadata` 与 `--export-metadata-local` 不受这条影响：前者按 sidecar 里记的文件名定位，后者直接扫目录树里的视频文件，都与当前模板无关（但视频改名后需要重新导出）。

逐目录串行执行，目录之间等待 `--delay-per-video`（ud 不写该参数时默认 3 秒）；单个目录失败只记录并继续，结束时汇总"共 N 个目录，成功 n，失败 f，耗时 t"，有失败则以非零码退出。旧版 `bbdownt.json` 在首次追更后会被自动补写上新字段。`--apply-metadata` 与 `--export-metadata-local` 是不按这套节奏执行的模式：它们一次扫描整棵目录树、按 `-cm` 并发，不等待 `--delay-per-video`（没有接口要限速）。

**大会员过期后的迁移**：`bbdownt.json` 的全部字段要么来自视频/番剧详情接口（`media`、分P 的 `cid`/`title`/`dur`），要么来自本地命令行参数（`download`），都不经过受会员权限限制的播放接口。因此大会员时期下载的目录，会员过期后用 `BBDownT ud <目录> --json-only` 也能完整迁移到新结构；`--metadata-only` 对这类目录同样可用（接口只返回试看片段时会先用 ffprobe 校验既有文件是完整正片再刷新）。唯一拿不到的是流级字段（`quality`/`fps`/`codecs`），已有旧值会保留、没有则缺省，不影响追更。

</details>

<details>
<summary>下载个人空间全部投稿</summary>

---

直接输入UP主的空间地址，可以导出该UP主的全部投稿视频地址：
```
BBDownT "https://space.bilibili.com/123456"
```
视频地址会保存到工作目录下的`UP主名称的投稿视频.txt`文件中。

如果你需要自动下载这些视频，可以加上`--download-all`：
```
BBDownT --download-all "https://space.bilibili.com/123456"
```
程序会先保存完整的视频地址文件，保存成功后再按顺序逐个下载。

默认每个视频下载完成后等待10秒再下载下一个，你可以使用如下命令调整间隔：
```
BBDownT --download-all --delay-per-video 15 "https://space.bilibili.com/123456"
```
将`--delay-per-video`设为`0`可以取消等待。如果一个视频有多个分P，分P之间的间隔仍然使用`--delay-per-page`设置。

其他下载参数也可以一起使用，例如只下载音频，并保存到指定目录：
```
BBDownT --download-all --audio-only --work-dir "./downloads" "https://space.bilibili.com/123456"
```

如果某个视频下载失败，程序会等待指定间隔后继续下载下一个，最后统一提示失败数量。有失败项时，命令会返回失败状态。

*PS: 这里只会读取本次生成的txt文件，暂不支持直接传入已有的txt文件。与`--only-show-info`同时使用时只导出视频地址。*

</details>

<details>
<summary>API服务器</summary>

启动服务器（自定义监听地址和端口）：

```shell
BBDownT serve -l http://0.0.0.0:12450
```

不带 `-l` 时默认监听 `http://127.0.0.1:23333`；监听非本机地址时会启用 API Token（`--api-token` 指定或写入配置文件，未配置时启动自动生成）。任务队列、下载根目录、允许任务传入的自定义项等服务器配置见 [json-api-doc.md](./json-api-doc.md) 的"服务器配置"一节。

API服务器不支持HTTPS配置，如果有需要请自行使用nginx等反向代理进行配置

API详细请参考[json-api-doc.md](./json-api-doc.md)

</details>

<details>
<summary>随时 Ctrl+C 中断，重跑就接着做</summary>

长任务期间按一次 Ctrl+C 会**协作收尾**而不是硬杀：不再起新的下载/混流进程、掐掉正在跑的 ffmpeg 与 aria2c、丢弃半截的暂存文件，然后打印还剩多少、以退出码 **130** 结束。**再按一次 Ctrl+C 仍旧立即强退**（收尾卡住时的逃生舱）。

覆盖的范围：

| 场景 | 按一次 Ctrl+C 之后 |
|---|---|
| 下载视频链接（多分P） | 打印 `已中断：完成 n/m 个分P，剩余 k 个未开始`；已完成且已混流的文件照旧跳过 |
| `ud` 追更 / 个人空间批量 | 打印完成/剩余的目录（投稿）数，未开始的目录一个都没被碰过 |
| `--export-metadata` / `--export-metadata-local` / `--apply-metadata` | sidecar 与已完成文件全留，重跑同一条命令从断点继续 |
| 多线程分片下载 | 已下完的分片与其续传校验器原地保留，只丢掉本次没下完的部分 |
| `serve` | 解除监听、掐掉在跑的任务（状态记为"已按 Ctrl+C 中断"）、队列里没启动的不再启动，并打印三类计数 |
| `login` / `logintv` | 停止扫码轮询，删除临时二维码图片，**不写任何 Cookie** |

**什么会被保留**：`.vclip/.aclip` 分片及其 `.resume` 校验器、`<名>.tmp` 单文件断点及其校验器、aria2c 的 `.aria2` 控制文件与半成品、`.meta.json` sidecar、已经混流完成的文件、`bbdownt.json` 与下载归档。**什么会被删**：混流写到一半的 `.<文件名>.<GUID>.partial.<扩展名>` 暂存文件（原文件从未被动过）。上一次被硬杀留下的这种孤儿文件，会在下一次写回时自动清掉——视频目录里按目标文件的名字严格匹配，`--scratch-dir` 目录里按同一套命名形状匹配，两处都只清一分钟内没被改过的，不会误伤另一个正在运行的实例。

**两条边界**：交互式选择（`-p` 选分P、选字幕、`--interactive`）阻塞在键盘读取上，这时 Ctrl+C 仍旧是直接退出；`--update`/`--set-update-source` 自更新流程保持原来的硬退语义。

**一个已知代价**：aria2c 是被强杀的，它来不及把内存缓存落盘，重跑时可能对那一个文件重新校验甚至重下（`--continue=true --allow-overwrite=true`）。最坏是多下一遍该文件，不会出现静默截断的成品。

网络超时与用户中断的区分靠取消闸门的状态，不靠异常类型（两者都是 `TaskCanceledException`）；因此真正的网络失败仍旧走红色报错、退出码 1。

</details>

# 演示
![1](https://user-images.githubusercontent.com/20772925/88686407-a2001480-d129-11ea-8aac-97a0c71af115.gif)

下载完毕后在当前目录查看MP4文件：

![2](https://user-images.githubusercontent.com/20772925/88478901-5e1cdc00-cf7e-11ea-97c1-154b9226564e.png)

# 致谢

* https://github.com/nilaoda/BBDown
* https://github.com/bggRGjQaUbCoE/PiliPlus
* https://github.com/Shane32/QRCoder
* https://github.com/icsharpcode/SharpZipLib
* https://github.com/protocolbuffers/protobuf
* https://github.com/grpc/grpc
* https://github.com/dotnet/command-line-api
* https://github.com/FFmpeg/FFmpeg
* https://github.com/gpac/gpac
* https://github.com/aria2/aria2
