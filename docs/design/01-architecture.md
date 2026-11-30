# pdf-x · 原生架构与性能预算简报

**第一阶段设计评审稿 · Windows 10 / 11 · 2026-11-30**  
首条验收路径是双击一篇论文，看到可读的第一页，悬停引用查看图表，然后继续在原行阅读。将启动到首帧、翻页到清晰瓦片、打开引用到预览可读分别计时。SumatraPDF 用于对照启动和内存，Sioyek 用于对照深读操作次数。两者均使用同一份文件、相同 DPI、相同冷缓存条件。当前数字是立项目标，尚待原生样机测量。[SumatraPDF](https://github.com/sumatrapdfreader/sumatrapdf) · [Sioyek](https://github.com/ahrm/sioyek)

## 线程与所有权

```mermaid
flowchart LR
  U["WinUI 3 STA · 输入 / 标签 / 视口"] -->|"页锚点、缩放桶、代次"| Q["SPSC 请求环 64"]
  Q --> R["固定后台光栅线程 · 唯一 PDFium 所有者"]
  R -->|"LibraryImport · 填充 BGRA 槽"| C["SPSC 完成环 16"]
  C -->|"合并唤醒 · DispatcherQueue"| U
  U -->|"局部 Invalidate"| V["CanvasVirtualControl · RegionsInvalidated"]
  V -->|"按脏区开 DrawingSession"| G["Win2D / Direct2D · 图集、色彩、叠层"]
  G --> P["合成器 · 已有瓦片随手势缩放"]
  U -->|"上传完成，归还槽号"| F["SPSC 空闲槽环"]
  F --> R
  R -->|"不可变文本 / 矩形副本"| B["有界后台池 · 索引、匹配、笔记排版"]
  B -->|"批量结果 + 查询代次"| U
```

- UI 线程保存每个视口的文档、页内 PDF 点坐标、缩放和旋转。滚动时只发布可见页及前后一屏需求。标签、Portal、分屏共享文档会话，各自持有视口。布局用页高前缀和做二分定位，大文档使用窗口化的虚拟画布并在区段边界重置局部原点，避免巨幅表面和浮点坐标漂移。
- 一个进程只初始化一份 PDFium。加载、页对象访问、取字、解析链接、光栅、关闭和销毁全部投递到同一个固定工作线程。后台池中的通用任务只消费复制出的数据。每个文档各开一个渲染线程仍会违反 PDFium 的进程级约束。真实并行解码如有需要，另行评估独立进程及其内存成本。[PDFium C ABI 和线程约束](https://pdfium.googlesource.com/pdfium/+/main/public/fpdfview.h)
- 三个环各有一个生产者和一个消费者。槽内容写完后以 release 发布写游标，消费方以 acquire 读取，处理后才移动读游标。请求按主视口中心、其余可见区域、Portal/副栏可见区、预取排序，交互中的副栏提升为主优先级。请求环满时 UI 保留最新视口快照，等工作线程腾出空间再发；完成环满时工作线程停取新瓦片，可在事件上休眠。UI 永远无需等空槽。
- 瓦片键由文件版本、页号、旋转、DPI、量化缩放级和物理瓦片坐标构成。视口代次用于判废，不进入共享原图缓存键。关闭标签先撤销订阅，再等待工作队列归还所有引用，最后在所有者线程关闭页和文档。跨标签复用仍有效的瓦片；队列里的旧页可在取出时丢弃。
- 目标瓦片 256×256 物理像素，BGRA8，每块 256 KiB。用 `FPDFBitmap_CreateEx` 包装对齐的原生缓冲，设置步幅、底色、裁剪和整页变换，页面按需读取。图像只在确定上传 API 已消费 CPU 数据后归还槽；异步上传保留槽至完成信号。每帧限制提交量和耗时，避免一次滚动回调清空整条队列。
- `CanvasVirtualControl` 的 `RegionsInvalidated` 在 UI 上为每个失效矩形开 `CreateDrawingSession(region)`，绘制命中纹理。缺块先复用邻近分辨率纹理，补齐后只失效对应区域。惯性由合成器连续变换缓存图层，缩放暂稳约 80 ms 后补高分辨率。标尺单独使用视口大小的透明 Win2D 层，只重绘遮罩变更区域。设备丢失时递增设备代次，清空相关纹理并在 `CreateResources(NewDevice)` 重建可见区。[Win2D 局部重绘](https://microsoft.github.io/Win2D/WinUI3/html/E_Microsoft_Graphics_Canvas_UI_Xaml_CanvasVirtualControl_RegionsInvalidated.htm) · [设备丢失](https://learn.microsoft.com/en-us/windows/apps/develop/win2d/handling-device-lost)

## 首版预算

参考机定为 4 核移动 CPU、16 GB 内存、NVMe、集成显卡、1920×1080、125% DPI。120 Hz 项单独连接 120 Hz 屏。文件集固定 SHA-256，含 500 页文本型论文合集（约 100 MB）、大型扫描文档和一张巨幅矢量图。后两者单独报告峰值和解码长尾。

| 项目 | 验收预算 | 起止点与口径 |
|---|---:|---|
| 冷启动窗口可交互 | P50 ≤250 ms，P95 ≤450 ms | 进程创建到首个已呈现且可处理输入的窗口帧 |
| 双击 500 页论文至首屏可读 | 冷 P95 ≤1 s | 含进程启动、文件打开、可见正文首批瓦片呈现；大纲和全文索引延后 |
| 空窗口 / 单栏 500 页静置 | ≤40 MB / **<60 MB** | 十进制 MB；打开后停止输入 30 s，采样 10 s 取最大进程私有工作集 |
| 瓦片池（全窗口共享） | CPU ≤4 MiB；GPU ≤16 MiB | 16 个 CPU 槽；GPU 最多 64 块等价纹理，含空位、旧级别、保护掩模，超额先撤预取 |
| 120 Hz 连续滚动与缩放 | 合成帧间隔 P95 ≤8.34 ms；掉帧率 <1% | 连续捏合 10 s 重复 30 次；UI 提交 P95 ≤2 ms，记录最长卡帧 |
| 缩放响应 / 最终清晰 | 输入至首次可见变化 P95 ≤16.7 ms；停止至中心瓦片清晰 P95 ≤150 ms | 已有预览纹理，记录输入时间戳、呈现及瓦片代次 |
| Portal / 全文搜索 | 已缓存可读预览 P95 ≤100 ms；已索引首批命中 P95 ≤80 ms | 扣除主动悬停等待；冷索引分别报告首条及全部完成时间 |

私有工作集按空壳 40 MB、文档解码和字体 9 MB、CPU 槽约 4.2 MB、文本索引驻留 3 MB、其余约 3 MB 分摊。页和字体使用有界 LRU，索引分段落盘，图库和 Direct2D 虚拟表面由所有视口共享预算或独立计入系统曲线。GPU 专用/共享显存、总工作集、Private Bytes 和文件映射另列，避免用工作集修剪制造低占用。双栏、扫描件、建索引和后台标签另测峰值；内存紧张先释放预取、隐藏视口及旧缩放级。

用 Release Native AOT 包，WPR/WPA 记录进程创建、文件 I/O、私有工作集及应用事件，PresentMon/ETW 关联输入和合成呈现。每个冷启动样本均恢复同一冷系统快照或重启，至少 30 次；热启动另表。逐项比较基线版本、P50/P95、峰值和帧轨迹。若 WinUI 空壳超预算，记录实测分项，阻止把目标写成发布成绩。

## 原生边界与实现门槛

1. C# 15、.NET 11、WinUI 3、Windows App SDK、WinUI 3 版 Microsoft.Graphics.Win2D。Windows 10 首轮验证选 22H2，另测 Windows 11，先覆盖 win-x64，再在真机测 win-arm64。按 RID 打包对应的 pdfium.dll，保持可重复构建、上游 revision 与第三方许可证清单；开源主项目许可证留待维护者确定。[C# 15](https://learn.microsoft.com/en-us/dotnet/csharp/whats-new/csharp-15) · [.NET 11 SDK](https://dotnet.microsoft.com/ja-jp/download/dotnet/11.0)
2. interop 层按所选 PDFium 头文件精确声明调用约定、长度和返回类型。源生成 `[LibraryImport]`，句柄、指针及定长数值采用 blittable 形态；文件名边界一次编码。自定义读回调固定生命周期，GC 无需固定大像素数组。绑定避免运行时封送桩，文件读取、原生调用和 GPU 上传仍分别计时。
3. CommunityToolkit.Mvvm 的 partial ViewModel 以 `[ObservableProperty]` 生成通知，以 `[RelayCommand]` 生成命令；XAML 通过根的类型化 ViewModel 和模板 `x:DataType` 访问。笔记、会话、书签使用显式版本 DTO 和 `[JsonSerializable]` 声明的 `JsonSerializerContext`；读写均传生成的类型信息。
4. 下一阶段的第一道关卡是最小切片：在两个系统上以 `PublishAot=true` 实际发布启动，验证 WinRT 投影、Win2D 控件、色彩效果、标题栏、PDFium 打开一页、命令和笔记往返。锁定验证过的依赖版本，记录并处理所有裁剪/AOT 分析警告。阶段一仅做布局和行为建模。[Native AOT 发布](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/) · [Windows App SDK AOT 支持](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/release-notes/windows-app-sdk-1-6)
