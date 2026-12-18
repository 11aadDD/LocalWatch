# 课程适配器

程序支持登录后读取在线课程，也支持用户导入本地课程文件。在线课程会保存到用户数据目录
（`%LOCALAPPDATA%\LocalWatch\site\online\<courseId>-<clazzId>\`），供后续读取和续跑。

## 站点配置（site.json）

字段和取值范围以 `site.schema.json` 为准；源码侧校验在 `src\SiteCatalog.cs` 的 `Options.Validate()`。
在界面里走「设置 → 展开高级设置」编辑并导出保存；程序只接受不含登录凭据的配置。

| 字段 | 说明 |
|---|---|
| `baseHost` | 站点主机名，如 `mooc1.chaoxing.com`（必须含点，3–253 字符） |
| `source` | `files`（本地清单文件）或 `public`（直连站点抓公开清单） |
| `courseId` `clazzId` `cpi` | 课程 / 班级 / 人员标识，纯数字；`source=public` 时 `courseId`、`clazzId` 必填 |
| `enc` | 课程访问校验参数；由在线同步自动从 `stucoursemiddle` 页取得并带入，可缺省为空 |
| `coursePath` | 课程首页路径，如 `/mooc-ans/mycourse/studentcourse` |
| `cardsPath` | 章节任务点路径，如 `/mooc-ans/knowledge/cards` |
| `studyPath` | 学习页路径，如 `/mooc-ans/mycourse/studentstudy` |
| `chapterPattern` | 从课程首页取章节的正则，必须含命名分组 `id` 与 `body` |
| `leftPattern` | 取「剩余任务数」的正则，必须含命名分组 `left` |
| `pollSeconds` | 采样间隔，2–5 |
| `loadSeconds` | 进入学习页后等待媒体加载的秒数，5–180 |
| `timeoutMinutes` | 单个视频的最长等待分钟数，1–60（超时后按 `retries` 重试） |
| `retries` | 单个视频的重试次数，0–6 |
| `maxPages` | 每章最多翻多少页任务点，1–1000 |
| `maxConsecutiveErrors` | 连续失败多少次后结束本轮，1–50 |
| `verificationMinutes` | 遇到 9010 / 访问验证时冻结等待人工的最长分钟数，1–30 |

规则约束：`source=files` 时从所选文件夹读 `studentcourse.html` 与 `cards-<chapterId>-<页>.html`；
任务点解析看 `insertvideo`（进入队列）和 `insertdoc` 等其它类型（只计数，不处理）；
翻页以「本页没有任何任务点」为结束判据。

## 运行摘要（summary-*.json）

写在 `%LOCALAPPDATA%\LocalWatch\site\`：`runId`、`appVersion`、`courseId`、`clazzId`、
`result`（`SUCCESS` / `PARTIAL_SUCCESS` / `FAILED` / `STOPPED` / `NEEDS_ATTENTION` / `NO_TASKS`）、
`stopReason`、`startedAt`、`endedAt`、`seconds`、`total`、`completed`、`skipped`、`failed`、
`remaining`、`needsAttention`、`failures`。

## 测试

`build.cmd test` 执行单元断言（`tests\Tests.cs`）、运行器/CLI 场景（`tests\RcChecks.cs`）、
本地夹具测试（`tests\SiteTests.cs`）和 preview smoke（`tools\Preview.cs`）。
