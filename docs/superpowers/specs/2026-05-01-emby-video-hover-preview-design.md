# Emby VideoHoverPreview 插件设计文档

## 概述

Emby Server 插件，鼠标悬停在 Web 客户端视频卡片上时，自动展示视频内容的帧轮播预览（类似 YouTube），预览帧由插件通过 FFmpeg 独立生成。

## 核心决策

| 决策点 | 选择 |
|--------|------|
| 插件类型 | Emby Server 插件 (C#/.NET) + Web 资源注入 |
| 预览形式 | 缩略图帧轮播 (120ms/帧，循环播放) |
| 帧数据来源 | 插件独立 FFmpeg 生成，不依赖 Trickplay |
| 生成时机 | 定时批量生成 (Scheduled Task) |
| 存储方式 | 统一目录，路径可配置，未配置禁用 |
| 目标客户端 | 仅 Emby Web 客户端 |
| 配置粒度 | 三档预设 + 高级自定义参数 |

---

## 架构

### 四大模块

```
VideoHoverPreviewPlugin (IPlugin, IHasWebResources)
├── PluginConfiguration
│   ├── StoragePath (未配置 → 功能禁用)
│   ├── Preset (Fast / Standard / HighQuality)
│   └── AdvancedParams
├── PreviewGenerationTask (IScheduledTask)
│   └── 扫描媒体库 → FFmpeg 抽帧 → 存 JPEG
├── PreviewController (IServerWebApiController)
│   ├── GET  /Plugin/VideoHoverPreview/{itemId}/Frames
│   ├── GET  /Plugin/VideoHoverPreview/{itemId}/Frame/{index}
│   ├── GET  /Plugin/VideoHoverPreview/{itemId}/Status
│   └── POST /Plugin/VideoHoverPreview/{itemId}/Generate
└── Web Resources (IServerWebResourceProvider)
    ├── hover-preview.js  → DOM 监听 + Canvas 轮播
    └── hover-preview.css → 预览层样式
```

### 数据流

```
媒体库视频 → 定时任务扫描 → FFmpeg 关键帧抽取
  → 存储为 {path}/{itemId}/001.jpg ... NNN.jpg + meta.json
  → SQLite 记录状态

用户悬停 → 注入的 JS 请求 GET /Frames
  → 预加载所有帧 → Canvas 轮播 (120ms/帧)
  → 悬停离开 → 销毁重叠层
```

---

## 配置设计

### 存储路径
- 配置键: `StoragePath`
- 未配置时：插件状态为禁用，Web 资源不注入，Scheduled Task 跳过，Emby 管理界面显示警告
- 配置后：立即生效，Scheduled Task 在下次触发时开始生成

### 生成预设

| 预设 | 帧数 | 宽度 | JPEG 质量 |
|------|------|------|-----------|
| 快速 | 12 | 240px | 65 |
| 标准 (默认) | 20 | 320px | 75 |
| 高质量 | 30 | 480px | 85 |

修改任意高级参数后，预设自动切换为「自定义」。

### 高级参数
- 帧数量 (FrameCount): 4-60
- 缩略图宽度 (FrameWidth): 120-720px
- JPEG 质量 (JpegQuality): 30-95
- 跳过片头百分比 (SkipStartPercent): 0-30
- 跳过片尾百分比 (SkipEndPercent): 0-30
- 帧采样策略 (SamplingStrategy): 均匀分布 / 固定间隔 / 场景检测(关键帧优先)

### 定时任务
- 继承 Emby IScheduledTask，在 Emby Scheduled Tasks 面板配置执行间隔
- 推荐: 每日凌晨执行
- 任务执行时：遍历媒体库视频 → 检查 plugin.db 状态 → 跳过已生成项 → 对未生成项调用 FFmpeg

---

## 存储设计

### 文件结构
```
{StoragePath}/
├── {itemId}/
│   ├── 001.jpg          # 帧文件，三位编号
│   ├── 002.jpg
│   ├── ...
│   ├── 020.jpg
│   └── meta.json        # 生成参数记录
├── {itemId}/
│   └── ...
└── plugin.db            # SQLite 索引
```

### meta.json
```json
{
  "itemId": "abc123",
  "generatedAt": "2026-05-01T03:00:00Z",
  "frameCount": 20,
  "width": 320,
  "height": 180,
  "duration": 6720,
  "intervalMs": 120
}
```

### plugin.db (SQLite)
```sql
CREATE TABLE ItemPreview (
    ItemId      TEXT PRIMARY KEY,
    Status      INTEGER NOT NULL DEFAULT 0,  -- 0=Pending, 1=Ready, 2=Failed
    FrameCount  INTEGER,
    GeneratedAt TEXT,
    ErrorMsg    TEXT
);
```

---

## API 设计

### GET /Plugin/VideoHoverPreview/{itemId}/Frames
返回帧列表和元数据。

```json
{
  "itemId": "abc123",
  "frameCount": 20,
  "frameWidth": 320,
  "frameHeight": 180,
  "duration": 6720,
  "intervalMs": 120,
  "frames": [
    "/Plugin/VideoHoverPreview/abc123/Frame/1",
    "/Plugin/VideoHoverPreview/abc123/Frame/2",
    "..."
  ]
}
```

### GET /Plugin/VideoHoverPreview/{itemId}/Frame/{index}
返回单帧 JPEG 图片 (`Content-Type: image/jpeg`)。支持浏览器缓存。

### GET /Plugin/VideoHoverPreview/{itemId}/Status
查询预览生成状态。

```json
{
  "itemId": "abc123",
  "status": "Ready",
  "frameCount": 20
}
```

### POST /Plugin/VideoHoverPreview/{itemId}/Generate
手动触发单个视频预览生成，返回 202 Accepted。

---

## 前端设计

### JS 注入 (hover-preview.js)

**DOM 监听策略：**
- 使用 MutationObserver 监听 Emby Web DOM 变化（Emby 是 SPA）
- 匹配视频卡片选择器（`.cardItem`, `.itemCard` 等）
- 为新出现的卡片绑定 hover 事件

**hover 交互流程：**
1. `mouseenter` → 200ms 延迟（防快速掠过误触发）
2. 超过延迟阈值 → 获取 `data-itemid` → 请求 `GET /Frames`
3. 显示 loading 浮层（卡片正上方）
4. 预加载全部帧 → 创建 Canvas → 开始轮播
5. 120ms/帧切换，循环播放
6. `mouseleave` → 立即销毁浮层，取消未完成请求
7. 加载超过 1.5s → 静默放弃，不展示错误

**Canvas 轮播层：**
- 位置: 卡片正上方浮动（`position: absolute`, `z-index: 999`）
- 底部进度条: 高亮当前帧对应的位置
- 右上角时间戳: 当前帧对应的时间码

### CSS 注入 (hover-preview.css)
- 预览层样式
- Loading spinner 动画
- 进度条样式
- 与 Emby 主题兼容（使用 CSS 变量继承 Emby 主题色）

### Emby DOM 适配说明
Emby Web 的 DOM 结构可能随版本变化。插件需要适配常见版本的卡片选择器。初期可针对 Emby 4.8+ 适配，后续跟进调整。

---

## FFmpeg 生成逻辑

### 核心命令
```bash
ffmpeg -ss {timestamp} -i "{videoPath}" -vframes 1 -s {width}x-1 -q:v {quality} "{outputPath}"
```

### 均匀分布策略 (默认)
1. 获取视频总时长 (duration)
2. 计算有效区间: `start = duration * skipStart%`, `end = duration * (1 - skipEnd%)`
3. 在有效区间均匀取 N 个时间点
4. 对每个时间点执行 ffmpeg seek + 单帧截图

### 错误处理
- FFmpeg 不可用: 任务标记失败，记录错误信息
- 单个视频失败: 跳过，继续下一个 (不中断批量任务)
- 磁盘空间不足: 检测写入错误，中止任务并报告

---

## 技术栈

| 层 | 技术 |
|----|------|
| 插件框架 | .NET (netstandard2.0 / net6.0+，跟随 Emby 目标框架) |
| 媒体处理 | FFmpeg (外部依赖，管理员自行安装) |
| 数据库 | SQLite (通过 Microsoft.Data.Sqlite) |
| 前端 | Vanilla JS + CSS (零依赖，直接注入) |
| Emby 扩展点 | IPlugin, IScheduledTask, IServerWebApiController, IServerWebResourceProvider |

---

## 待确认事项

1. Emby Server 具体的目标框架版本（需查看当前运行的 Emby 版本对应的 SDK）
2. Emby Web 实际 DOM 选择器（需抓取 Emby Web 页面确认卡片元素结构）
3. FFmpeg 路径配置（默认从 PATH 查找，是否需要单独配置 FFmpeg 路径）
