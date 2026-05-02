# Video Hover Preview — Emby 插件

鼠标悬停在视频缩略图上时自动播放预览片段（MP4），类似 YouTube 的悬停预览。

## 安装

1. 将 `VideoHoverPreview.dll` 放入 Emby 的插件目录：`{ProgramData}\plugins\`
2. 重启 Emby Server

首次启动自动完成：配置生成、存储目录创建、web 联结建立、定时任务注册。

## 配置

配置文件位于：`{ProgramData}\plugins\configurations\VideoHoverPreview.json`

```json
{
  "StoragePath": "D:/embyserver-win-x64-4.8.11.0/programdata/videohoverpreview",
  "ClipIntervalMinutes": 5,
  "ClipDurationSeconds": 2,
  "FrameWidth": 480,
  "SkipStartPercent": 5,
  "SkipEndPercent": 5
}
```

| 参数 | 说明 | 默认值 |
|------|------|--------|
| `StoragePath` | 预览文件存放路径。支持 `/` 和 `\` | `{ProgramData}\videohoverpreview` |
| `ClipIntervalMinutes` | 每隔多少分钟采一个片段 | `5` |
| `ClipDurationSeconds` | 每个片段时长（秒） | `2` |
| `FrameWidth` | 视频宽度（像素），高度自适应 | `480` |
| `SkipStartPercent` | 跳过片头百分比 | `5` |
| `SkipEndPercent` | 跳过片尾百分比 | `5` |

修改配置后需重启 Emby，并删除 `{StoragePath}\preview_status.json` 后重新执行定时任务。

## 使用

1. Emby 仪表盘 → 定时任务 → 执行「**Generate Video Hover Previews**」
2. 浏览媒体库，鼠标悬停在视频卡片上即可看到预览
3. 鼠标移开暂停，再次悬停从断点继续播放

## 存储结构

```
{StoragePath}/
  9076/
    preview.mp4     ← 合成的预览视频
    meta.json       ← 元数据
  9079/
    preview.mp4
    meta.json
  preview_status.json  ← 生成状态（已生成/失败）
```

- 片段数 = `ceil(视频总时长秒 / (ClipIntervalMinutes × 60))`
- 预览总时长 = 片段数 × `ClipDurationSeconds`
- 例如：2小时视频 = `ceil(7200/300)` = 24 片段 × 2秒 = 48 秒预览

## 卸载

1. 停止 Emby Server
2. 删除 `{ProgramData}\plugins\VideoHoverPreview.dll`
3. 运行 `uninstall_vhp.bat`（或手动删除 `dashboard-ui\hover-preview.js`、`hover-preview.css`、`vhp-frames` 联结、`index.html` 中的注入标签）
4. 重启 Emby

> 如果仅删除 DLL 未清理 web 文件，预览功能会在 2 分钟内自动失效（心跳检测机制）。

## 技术架构

```
Plugin.dll (53KB, 零外部依赖)
├── 生成层: FFmpeg 提取片段 → concat 拼接为 preview.mp4
├── 存储层: 文件系统 + JSON 状态追踪
├── Web 层: JS/CSS 嵌入资源 → 启动时注入 dashboard-ui
└── 心跳: 每 30s 更新 → 前端检测 DLL 存活
```

前端使用 `<video>` 标签，`WeakMap` 缓存实现断点续播，事件委托检测卡片。
