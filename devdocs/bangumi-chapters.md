# 番剧片头片尾转章节

实现日期：2026-10-12。目标是把番剧播放接口返回的 `clip_info_list` 稳定地转成媒体章节，并记录一次针对线上接口的实测结论，避免后续按想象扩充枚举。

## 功能与入口

- 只有番剧路径会生成这类章节：`Parser.ParseAsync` 在 `bangumi`（`ep:` 链接或 cheese）为真时调用 `PlayResponseMapper.MapClipInfo`（`BBDownT.Core\Parser.cs:299-303`），普通视频仍走 `view_points`。
- 结果落在 `ParsedResult.ExtraPoints`，由 `Program` 在分P 没有 `view_points` 时赋给 `p.points`（`BBDownT\Program.cs:805-808`、`:1072`），最终由 `BBDownTUtil.GetFFmpegMetaString` 写成 `[CHAPTER]` 元数据。
- `--export-metadata` 走**同一套三层顺序**（`Program.Methods.cs` 的 `ExportOnePageSidecar`：`view_points` → 播放响应的分段 → 文件已有章节），且只在 `view_points` 为空时才发这次播放接口。漏掉中间那层时番剧会一路退到"文件已有章节"，把改名之前写入的 `正片`/空标题原样抄进 sidecar，写回后看起来"什么都没刷新"——这就是 2026-10-13 那次修复的内容。实测响应里的分段与是否登录、是否试看无关，会员过期同样能取到。
- 接口只返回空分段（或字段不可用）时**不写任何章节**，不会退化成一条覆盖全片的章节。
- `--export-metadata-local` **不参与**这三层顺序：它的章节只有第三层（文件里已有的），这是刻意的——本地导出不该为了章节去读一次播放响应，那会让它重新依赖登录态和网络，而这个参数存在的理由就是"一个字都不从接口取"。别把上面那条 `clip_info` 逻辑"修"到它身上。代价要说明白：文件里原本写着 `正片` 时，`-eml` 会把 `正片` 原样搬进 sidecar，紧接着的 `--apply-metadata` 会判"已是最新"而什么都不改；要把中文 `正片` 刷成英文 `Main`，用的是 `--export-metadata`（它会走第二层），不是 `-eml`。

## 实测数据（2026-10-12）

用仓库既有的请求形态（`/pgc/player/web/v2/playurl`，`fnval=4048&module=bangumi&otype=json&qn=112`）采样约 120 个真实剧集，覆盖日番/国创/纪录片/少儿/PV 花絮分P/动态漫，并对照登录态与匿名试看：咒术回战 ep809337·ep811399、葬送的芙莉莲 ep1809212-15、孤独摇滚 ep706289、排球少年 ep279762、鬼灭之刃 ep830493-94、牧神记 ep3537948-50、凡人修仙传 ep3854817、灵笼 ep1633651-54、时光代理人 ep5137678、关于我转生变成史莱姆这档事 ep1396054-55、名侦探柯南、档案、这就是中国、成也萧河、万古至尊等。

| 项 | 实测结果 |
|---|---|
| 位置 | 恒在 `result.video_info.clip_info_list`，DASH(`type=DASH`)、MP4(`durl`)、匿名试看三种响应都一样 |
| 形态 | 只出现**数组**，从不缺失、从不为单个对象；空数组 `[]` 约占 60%（PV/花絮/SP 分P、动态漫、短篇、部分老番） |
| 字段 | 每条恰好 5 个键：`materialNo`（恒为 0）、`start`、`end`（**秒**）、`toastText`、`clipType`，无多余键 |
| clipType | 92 条分段中只有 `CLIP_TYPE_OP` 与 `CLIP_TYPE_ED`，未出现预告/广告/前情提要/彩蛋等新枚举 |
| toastText | 只有 `即将跳过片头` / `即将跳过片尾` 两种文案 |
| 条数 | 1 或 2 条，2 条时 OP 必在 ED 之前；OP-only（咒术 ep809337 307-395／全长 1419、牧神记 ep3537949、灵笼 ep1633654）与 ED-only（史莱姆 ep1396055 1388-1476／全长 1481、鬼灭 ep830494 2004-2302／全长 2430）都真实存在 |
| 边界 | `start` 可以 >0（前情/开场白，实测 15~490 秒）也可以 =0；ED 的 `end` 多数等于 `round(timelength/1000)`，但会比全长少 5~6 秒（1475 vs 1481），个别只到 2302（全长 2430） |
| 试看 | 匿名 `is_preview=1` 时 `timelength` 仍是整集时长（实测 1420073），`durl[0].length` 只有约 180 秒，而分段区间按整集给出 |

## 命名与铺满规则

| 来源 | 章节标题 |
|---|---|
| `clipType == CLIP_TYPE_OP`（或文案含 片头/OP/Intro） | `Intro` |
| `clipType == CLIP_TYPE_ED`（或文案含 片尾/ED/Outro） | `Outro` |
| 分段之间、分段之前、以及最后一段到整集时长之间的空隙 | `Main` |
| 无 `clipType` 且 `toastText` 去掉「即将跳过」后仍有文字 | 原样使用接口文案（如「广告」） |
| 无 `clipType` 且文案为空 | `Main` |

`MapClipInfo` 的处理顺序：取分段 → 按时长裁剪 → 按 `start` 排序 → 去重叠 → 补空隙与尾部。三点约束：

- **裁剪**只在拿到整集时长（`TotalDurationSeconds > 0`，来自 `timelength` 或 `dash.duration`）时进行，`start >= end` 的分段直接丢弃；时长未知时不猜，行为回退为只按接口区间铺排。
- **空隙阈值 2 秒**：秒级取整会让 ED 的 `end` 与全长差出 1 秒，这种噪声不该变成一个章节；5~6 秒的真实空隙仍保留。
- **尾部补全**是本次新增：此前只在分段*之间*补 `Main`，OP-only 单集的最后 70%+ 内容没有任何章节（`ffprobe` 看是章节在 395 秒就结束）。

单位约定：接口的 `start`/`end` 是**秒**，写 FFmpeg 时乘 1000（`BBDownT\BBDownTUtil.cs:498-513`，`TIMEBASE=1/1000`）。

## 命名兼容

标题统一成英文后，只有新下载的文件或重新刷元数据的文件会是 `Main`。历史文件里的中文 `正片` 章节用 `BBDownT ud <目录> --metadata-only` 或分两步的 `--export-metadata` + `--apply-metadata` 都能原地刷新（不重编码音视频流）。两条路径的章节来源必须一致：`--export-metadata` 也要在读不到 `view_points` 时去读播放响应的分段，否则它会退回"文件里已有的章节"，把改名之前的 `正片`/空标题原样抄回去，刷新看着成功实则什么都没改（2026-10-13 线上踩到，见 `devdocs\update-downloaded.md` 的导出路径一节）。README 与 devdocs 里“完整正片”的说法指的是整集内容（试看校验语境，见 `devdocs\update-downloaded.md`），与章节标题无关，保持不变。

## 已知不处理

- **空 `clip_info_list`**：不给那约 60% 的单集造出一条无意义的整片章节，也避免 `--metadata-only` 回填时用假章节覆盖文件里已有的章节（`BBDownT\BBDownTMuxer.cs:320` 会优先沿用原文件章节）。
- **匿名试看**：分段的区间按整集给出，因此试看产物里会出现指向内容之外的 `Outro`（实测文件只有 180 秒，章节落在 1330 秒）。要修就得按实际下载内容的时长（`durl` 总长或选中轨 `dur`）裁剪，而不是 `timelength`，与本次改名/铺满无关，留作后续。
- **`materialNo`**：实测恒为 0，同一集不存在多版本片头分段，因此不把它编进标题。
