using System;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.GauntletUI;
using TaleWorlds.TwoDimension;
using TaleWorlds.TwoDimension.Standalone;

namespace MeritMod
{
    /// <summary>
    /// 运行时从PNG加载纹理，注册为Sprite，并添加到原生brush的层中
    /// 不依赖XML重定义，直接在运行时修改brush
    /// </summary>
    public static class MeritSpriteLoader
    {
        /// <summary>从GauntletLayer构造函数补丁捕获的UIContext</summary>
        public static UIContext CapturedUIContext { get; private set; }

        private static bool _initialized = false;
        private static readonly object _lock = new object();

        /// <summary>由GauntletLayer构造函数补丁调用</summary>
        public static void CaptureUIContext(UIContext context)
        {
            if (context != null && CapturedUIContext == null)
            {
                CapturedUIContext = context;
                MeritModSubModule.LogInfo($"[SpriteLoader] 已捕获UIContext");
            }
        }

        /// <summary>
        /// 加载期诊断日志（列 sprite / ResourceDepot 命中情况，排错用）。
        /// 受 MCM「开发者选项 → 调试日志总开关」控制，关闭时一行也不产生。
        /// </summary>
        private static void SpriteDiag(string message)
        {
            if (!Core.MeritDebug.MasterEnabled) return;
            MeritModSubModule.LogInfo(message);
        }

        /// <summary>确保自定义sprite和brush层已注册（只执行一次）</summary>
        public static void EnsureSprites()
        {
            if (_initialized) return;
            if (CapturedUIContext == null) return;

            lock (_lock)
            {
                if (_initialized) return;
                try
                {
                    // 诊断：列出SpriteData中所有含merit的sprite，确认游戏是否自动加载了PNG
                    var allSprites = CapturedUIContext.SpriteData.Sprites.Keys
                        .Where(k => k.IndexOf("merit", StringComparison.OrdinalIgnoreCase) >= 0)
                        .ToList();
                    SpriteDiag($"[SpriteLoader] SpriteData中含merit的sprite({allSprites.Count}个): " +
                        (allSprites.Count > 0 ? string.Join(", ", allSprites) : "无"));

                    // 也列出所有以M开头的sprite（前20个），帮助确认命名格式
                    var mSprites = CapturedUIContext.SpriteData.Sprites.Keys
                        .Where(k => k.StartsWith("M", StringComparison.OrdinalIgnoreCase))
                        .Take(20).ToList();
                    SpriteDiag("[SpriteLoader] 以M开头的sprite(前20): " + string.Join(", ", mSprites));

                    string dllPath = Assembly.GetExecutingAssembly().Location;
                    string modRoot = Directory.GetParent(
                        Directory.GetParent(
                            Directory.GetParent(dllPath).FullName).FullName).FullName;
                    string pngPath = Path.Combine(modRoot, "GUI", "Sprites", "MeritMod", "merit_icon.png");

                    // 把mod的GUI/Sprites目录注册到ResourceDepot，让游戏能找到我们的PNG
                    try
                    {
                        var rd = CapturedUIContext.ResourceDepot;
                        string spritesDir = Path.Combine(modRoot, "GUI", "Sprites");
                        rd.AddLocation(modRoot + "\\", "GUI\\Sprites");
                        rd.CollectResources();
                        SpriteDiag($"[SpriteLoader] 已注册ResourceDepot路径: {spritesDir}");
                        // 列出ResourceDepot能找到的png
                        var found = rd.GetFiles("", "png", false);
                        var meritPngs = found.Where(f => f.IndexOf("merit", StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                        SpriteDiag($"[SpriteLoader] ResourceDepot中merit相关png({meritPngs.Count}个): " +
                            (meritPngs.Count > 0 ? string.Join(", ", meritPngs) : "无"));
                    }
                    catch (Exception ex)
                    {
                        SpriteDiag($"[SpriteLoader] ResourceDepot注册失败: {ex.Message}");
                    }

                    // 1. 优先用游戏自动加载的sprite，手动加载仅作后备
                    Sprite sprite = GetOrLoadSprite(CapturedUIContext, "MeritMod\\merit_icon", pngPath);
                    if (sprite == null)
                    {
                        MeritModSubModule.LogError("[SpriteLoader] Sprite加载失败，跳过brush修改", new Exception("sprite为null"));
                        return;
                    }

                    // 2. 运行时修改brush：添加merit层
                    AddLayerToBrush(CapturedUIContext, "MapBar.Left.Button.Backgrounds", "merit", sprite);
                    AddLayerToBrush(CapturedUIContext, "MapBar.Left.Icons", "merit", sprite);

                    _initialized = true;
                    SpriteDiag("[SpriteLoader] 自定义sprite和brush层注册完成");
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("[SpriteLoader] 注册失败", ex);
                }
            }
        }

        /// <summary>
        /// **只取"引擎已登记"的精灵**：`SpriteData` 里有就返回，没有就返回 <c>null</c>。
        ///
        /// ⚠️⚠️ **绝不退回手动加载**（2026-09-26 实测代价）：`GUI\Sprites\*.png` 引擎**不会**自动登记，
        /// 退回 `OpenGLTexture.FromFile` 手动加载出来的纹理**可能是黑的**（本项目旧注释早就写了这句，
        /// 这次真踩到：日志 `手动Sprite注册成功 …（可能渲染为黑色）`，游戏里就是一个黑块）。
        /// 所以这里宁可返回 null（由调用方改用**原生精灵**），也不用"可能是黑的"那张图。
        /// </summary>
        private static Sprite GetEngineRegisteredSprite(UIContext context, string spriteName, string pngPath, string[] resourceNames)
        {
            try
            {
                if (context.SpriteData.SpriteExists(spriteName)) return context.SpriteData.GetSprite(spriteName);

                string altName = spriteName.Replace('\\', '/');
                if (context.SpriteData.SpriteExists(altName)) return context.SpriteData.GetSprite(altName);

                // 再按 ResourceDepot 的相对路径试几种写法（去掉扩展名、斜杠两种方向都试）
                if (resourceNames != null)
                {
                    for (int i = 0; i < resourceNames.Length; i++)
                    {
                        string raw = resourceNames[i];
                        if (string.IsNullOrEmpty(raw)) continue;
                        string noExt = raw.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                            ? raw.Substring(0, raw.Length - 4) : raw;
                        string[] candidates = new string[]
                        {
                            noExt,
                            noExt.Replace('/', '\\'),
                            "GUI\\Sprites\\" + noExt.Replace('/', '\\')
                        };
                        for (int c = 0; c < candidates.Length; c++)
                        {
                            if (context.SpriteData.SpriteExists(candidates[c]))
                                return context.SpriteData.GetSprite(candidates[c]);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                SpriteDiag("[SpriteLoader] 查询已登记精灵失败(" + spriteName + "): " + ex.Message);
            }
            return null;
        }

        /// <summary>优先获取游戏自动加载的sprite，手动加载仅作后备（`resourceNames` 为 ResourceDepot 里的候选相对路径）</summary>
        private static Sprite GetOrLoadSprite(UIContext context, string spriteName, string pngPath, string[] resourceNames = null)
        {
            // 尝试1：反斜杠命名（游戏自动加载的sprite通常用这个格式）
            if (context.SpriteData.SpriteExists(spriteName))
            {
                SpriteDiag($"[SpriteLoader] 使用自动加载的sprite: {spriteName}");
                return context.SpriteData.GetSprite(spriteName);
            }

            // 尝试2：正斜杠命名
            string altName = spriteName.Replace('\\', '/');
            if (context.SpriteData.SpriteExists(altName))
            {
                SpriteDiag($"[SpriteLoader] 使用自动加载的sprite(正斜杠): {altName}");
                return context.SpriteData.GetSprite(altName);
            }

            // 自动加载未找到，后备：手动加载（注意：手动OpenGLTexture可能渲染为黑色）
            SpriteDiag($"[SpriteLoader] 自动加载未找到，尝试手动加载: {spriteName}");

            if (!File.Exists(pngPath))
            {
                MeritModSubModule.LogError($"[SpriteLoader] PNG不存在: {pngPath}", new FileNotFoundException(pngPath));
                return null;
            }

            // 优先用ResourceDepot加载（走游戏管线，会生成mipmap，不会黑）
            OpenGLTexture glTex = null;
            string[] names = resourceNames != null && resourceNames.Length > 0
                ? resourceNames
                : new string[]
                {
                    "MeritMod/GUI/Sprites/MeritMod/merit_icon.png",
                    "GUI/Sprites/MeritMod/merit_icon.png",
                    "merit_icon.png"
                };
            foreach (string resName in names)
            {
                try
                {
                    SpriteDiag($"[SpriteLoader] 尝试ResourceDepot加载: {resName}");
                    glTex = OpenGLTexture.FromFile(context.ResourceDepot, resName);
                    if (glTex != null && glTex.IsLoaded())
                    {
                        SpriteDiag($"[SpriteLoader] ResourceDepot加载成功: {resName}");
                        break;
                    }
                }
                catch (Exception ex)
                {
                    SpriteDiag($"[SpriteLoader] ResourceDepot加载失败({resName}): {ex.Message}");
                }
            }

            // 后备：直接文件路径加载（可能缺mipmap导致黑色）
            if (glTex == null || !glTex.IsLoaded())
            {
                SpriteDiag($"[SpriteLoader] 后备: 直接文件路径加载");
                glTex = OpenGLTexture.FromFile(pngPath);
            }

            if (glTex == null || !glTex.IsLoaded())
            {
                MeritModSubModule.LogError("[SpriteLoader] OpenGLTexture加载失败", new Exception("所有加载方式均失败"));
                return null;
            }

            Texture texture = new Texture(glTex);
            int width = texture.Width;
            int height = texture.Height;
            SpriteDiag($"[SpriteLoader] 手动纹理尺寸: {width}x{height}");

            // 创建SpriteCategory
            SpriteCategory category = new SpriteCategory("MeritMod", 1, true);
            category.SpriteSheets.Add(texture);

            // 创建SpritePart（尺寸=纹理实际尺寸，UV自动为0~1采样整张图）
            SpritePart part = new SpritePart(spriteName, category, width, height);
            part.SheetID = 0;
            part.SheetX = 0;
            part.SheetY = 0;
            SetBackingField(part, "<MinU>k__BackingField", 0f);
            SetBackingField(part, "<MinV>k__BackingField", 0f);
            SetBackingField(part, "<MaxU>k__BackingField", 1f);
            SetBackingField(part, "<MaxV>k__BackingField", 1f);
            SetBackingField(part, "<SheetWidth>k__BackingField", width);
            SetBackingField(part, "<SheetHeight>k__BackingField", height);

            // 创建SpriteGeneric
            SpriteNinePatchParameters ninePatch = new SpriteNinePatchParameters(0, 0, 0, 0);
            SpriteGeneric sprite = new SpriteGeneric(spriteName, part, ninePatch);

            // 注册到SpriteData
            context.SpriteData.Sprites[spriteName] = sprite;
            SpriteDiag($"[SpriteLoader] 手动Sprite注册成功: {spriteName}（可能渲染为黑色）");
            return sprite;
        }

        /// <summary>运行时向指定brush添加层（如果层不存在）</summary>
        private static void AddLayerToBrush(UIContext context, string brushName, string layerName, Sprite sprite)
        {
            try
            {
                BrushFactory factory = context.BrushFactory;
                Brush brush = factory.GetBrush(brushName);
                if (brush == null)
                {
                    MeritModSubModule.LogError($"[SpriteLoader] brush不存在: {brushName}", new Exception("GetBrush返回null"));
                    return;
                }

                // 检查层是否已存在
                BrushLayer existing = brush.GetLayer(layerName);
                if (existing != null)
                {
                    SpriteDiag($"[SpriteLoader] 层已存在，更新sprite: {brushName}/{layerName}");
                    existing.Sprite = sprite;
                    existing.Color = new TaleWorlds.Library.Color(1f, 1f, 1f, 1f);
                    existing.ColorFactor = 1f;
                    existing.AlphaFactor = 1f;
                    existing.ImageFitType = ImageFit.ImageFitTypes.Contain;
                    existing.ImageFitHorizontalAlignment = ImageFit.ImageHorizontalAlignments.Center;
                    existing.ImageFitVerticalAlignment = ImageFit.ImageVerticalAlignments.Center;
                    return;
                }

                // 创建新层（必须设Color=白色，否则new BrushLayer默认Color=黑色导致图标全黑）
                BrushLayer layer = new BrushLayer();
                layer.Name = layerName;
                layer.Sprite = sprite;
                layer.Color = new TaleWorlds.Library.Color(1f, 1f, 1f, 1f);
                layer.ColorFactor = 1f;
                layer.AlphaFactor = 1f;
                layer.ImageFitType = ImageFit.ImageFitTypes.Contain;
                layer.ImageFitHorizontalAlignment = ImageFit.ImageHorizontalAlignments.Center;
                layer.ImageFitVerticalAlignment = ImageFit.ImageVerticalAlignments.Center;
                brush.AddLayer(layer);
                SpriteDiag($"[SpriteLoader] 已添加层: {brushName}/{layerName}");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError($"[SpriteLoader] 添加层失败: {brushName}/{layerName}", ex);
            }
        }

        /// <summary>
        /// 【老兵头顶标记的样式】把"金色轮廓图标"与"金色名字"两个样式**运行时注入**原生 brush
        /// （`NameMarker.VisualBrush` / `NameMarker.TextBrush`）。
        ///
        /// <para>**为什么用运行时注入而不是重定义 brush XML**：本项目已有先例 `MapBar.Merit.xml` 是**整份重定义**
        /// 原生 brush（要抄全全部原生层，游戏一更新就烂）；而 `Brush.AddStyle` 是**公开**方法
        /// （`TaleWorlds.GauntletUI\Brush.cs:310`，v1.3.15 同）⇒ 加一个样式不动原生任何东西，最安全。</para>
        ///
        /// <para>**金色轮廓怎么来的**：同一个图标精灵放**两层** —— 底层放大 4 像素并染成金色（`Extend*` 取负值 = 向外扩），
        /// 上层原图覆盖 ⇒ 露出来的那一圈就是金边。**不需要画新图**；之后维护者想换成手绘图标，
        /// 只要把 `GUI\Sprites\MeritMod\merit_veteran_icon.png` 放进去即可（本方法会自动优先用原生图标、
        /// 取不到原生图标时才用它）。</para>
        ///
        /// <para>幂等；失败一律打日志（缺图标/缺 brush 都不静默），失败时 marker 会退回原生默认样式。</para>
        /// </summary>
        public static void EnsureMarkerStyles()
        {
            if (MarkerStylesReady) return;
            UIContext context = CapturedUIContext;
            if (context == null) return;

            lock (_lock)
            {
                if (MarkerStylesReady) return;
                try
                {
                    Brush visual = context.BrushFactory.GetBrush("NameMarker.VisualBrush");
                    if (visual == null)
                    {
                        MeritModSubModule.LogError("[头衔] 找不到 brush: NameMarker.VisualBrush", new Exception("GetBrush 返回 null"));
                        return;
                    }

                    // ① 图标精灵：**只用"引擎已登记的精灵"**（原生精灵，或引擎自己登记过的自带图）。
                    //    ⚠️⚠️ **绝不使用"手动加载"的结果**（2026-09-26 实测：`GUI\Sprites` 里的 PNG 引擎**没有**自动登记，
                    //    退回 `OpenGLTexture.FromFile` 手动加载后日志自己都写着"可能渲染为黑色" ⇒ 维护者看到的是一个**黑块**）。
                    //    优先级：自带的金色徽记（引擎登记过才用）→ 原生**圆形底图**（`FormationMarker.TeamType` 的
                    //    `General\compass\target_background`，就是原生那个圆圈标识的底图，染成金色）→ 原生贵族图标。
                    Sprite iconSprite = null;
                    string spriteSource = null;

                    try
                    {
                        string pngPath = Path.Combine(ModRoot(), "GUI", "Sprites", "MeritMod", "merit_veteran_icon.png");
                        iconSprite = GetEngineRegisteredSprite(context, "MeritMod\\merit_veteran_icon", pngPath,
                            new string[]
                            {
                                "MeritMod/GUI/Sprites/MeritMod/merit_veteran_icon.png",
                                "GUI/Sprites/MeritMod/merit_veteran_icon.png",
                                "merit_veteran_icon.png"
                            });
                        if (iconSprite != null) spriteSource = "自带金色徽记图";
                    }
                    catch (Exception ex)
                    {
                        SpriteDiag("[SpriteLoader] 取自带徽记图失败: " + ex.Message);
                    }

                    if (iconSprite == null)
                    {
                        try
                        {
                            // 原生圆圈底图（编队标记那个圆圈用的就是它）—— 保证可用、形状就是"圆圈"
                            Brush teamBrush = context.BrushFactory.GetBrush("FormationMarker.TeamType");
                            BrushLayer circleLayer = teamBrush != null ? teamBrush.GetLayer("Default") : null;
                            if (circleLayer != null) iconSprite = circleLayer.Sprite;
                            if (iconSprite != null) spriteSource = "原生圆圈底图（染金）";
                        }
                        catch (Exception ex)
                        {
                            SpriteDiag("[SpriteLoader] 取原生圆圈底图失败: " + ex.Message);
                        }
                    }

                    if (iconSprite == null)
                    {
                        try
                        {
                            Style noble = visual.GetStyle("noble");
                            if (noble != null && noble.GetLayer(0) != null) iconSprite = noble.GetLayer(0).Sprite;
                            if (iconSprite != null) spriteSource = "原生贵族图标";
                        }
                        catch (Exception ex)
                        {
                            SpriteDiag("[SpriteLoader] 取原生 noble 图标失败: " + ex.Message);
                        }
                    }

                    if (iconSprite == null)
                    {
                        MeritModSubModule.LogError("[头衔] 图标精灵取不到（自带图未登记、原生圆圈/贵族图标都取不到），金色标记样式未注入",
                            new Exception("iconSprite == null"));
                        return;
                    }

                    // ② 图标样式（单层）
                    //    ⚠️ 染色策略：**原生图标要染金**（它本身是素色/队伍色）；**自带金图不再染**（再乘一次金会发暗）
                    TaleWorlds.Library.Color iconTint =
                        spriteSource == "自带金色徽记图" ? new TaleWorlds.Library.Color(1f, 1f, 1f, 1f) : MarkerGold;
                    bool iconOk = EnsureIconStyle(visual, Core.MeritTitleData.IconTypeVeteran, iconSprite, iconTint);

                    // ③ 名字样式：**不再注入**（维护者 2026-09-26 明确"名字用正常颜色"，别改成金色）
                    //    返回 false ⇒ provider 会用原生 `Friendly`（我方绿字），与原生死死一致
                    bool textOk = false;

                    // ⚠️ 图标成功才算"样式就绪"
                    MarkerStylesReady = iconOk;
                    MarkerTextStyleReady = textOk;

                    if (iconOk)
                    {
                        MeritModSubModule.LogInfo("[头衔] 老兵标记样式已就绪：图标＝" + spriteSource
                            + "（金色）、名字＝原生颜色 —— 标记**常显**，不必按 Alt");
                    }
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("[头衔] 注入老兵标记样式失败（退回原生样式）", ex);
                    MarkerStylesReady = false;
                    MarkerTextStyleReady = false;
                }
            }
        }

        /// <summary>
        /// 注入**图标样式**（单层）。
        ///
        /// ⚠️⚠️ **三条硬约束（2026-09-25 实测崩溃换来的，改这里前先读完）**：
        /// 1. **`style.DefaultStyle` 必须有值**：`Style.get_FontColor` 之类在"未显式设置"时是
        ///    `return DefaultStyle.FontColor;`（`Style.cs:141-160`）⇒ 自造样式的 `DefaultStyle == null` 时**一读就 NRE**；
        /// 2. 而原生名牌面板**每次设 `NameType` 都会 `Brush.Clone()` → `Brush.FillFrom` → 逐样式读写这些属性**
        ///    （`BrushWidget.get_Brush`；`Brush.FillFrom:377-386`）⇒ 那个 NRE 会把整块名牌面板的绑定打坏，
        ///    实测随后 **0xC0000005 崩游戏**；
        /// 3. **样式里的层名必须是这个 brush 自带的层名**（`NameMarker.VisualBrush` 只自带一个 `Default`）：
        ///    `FillFrom` 是**按层名逐层复制**的（`Style.FillFrom:587-590`，用 `_layers[name]` 索引）⇒
        ///    自己造一个叫 `gold` 的层名 ⇒ 克隆时 `KeyNotFoundException`。
        ///    ⇒ 所以**放弃"两层叠出金边"的做法**，改用**单层 + 自带金色徽记图**（视觉上就是金色图标）。
        /// </summary>
        private static bool EnsureIconStyle(Brush brush, string styleName, Sprite sprite, TaleWorlds.Library.Color tint)
        {
            try
            {
                if (brush.GetStyle(styleName) != null) return true;   // 幂等

                BrushLayer layer = new BrushLayer();
                layer.Name = "Default";                     // ⚠️ 必须与 brush 自带层同名（约束 3）
                layer.Sprite = sprite;
                layer.Color = tint;                         // 原生图标染金 / 自带金图保持原色
                layer.ColorFactor = 1f;
                layer.AlphaFactor = 1f;
                layer.ImageFitType = ImageFit.ImageFitTypes.Contain;
                layer.ImageFitHorizontalAlignment = ImageFit.ImageHorizontalAlignments.Center;
                layer.ImageFitVerticalAlignment = ImageFit.ImageVerticalAlignments.Center;

                Style style = new Style(new BrushLayer[] { layer });
                style.DefaultStyle = brush.DefaultStyle;    // ⚠️ 约束 1：先给兜底，之后所有 getter 才安全
                style.Name = styleName;

                // 自证：属性读得出来才算好样式（读不出来立刻撤掉，绝不留下半坏样式污染 brush）
                TaleWorlds.Library.Color probe = style.FontColor;
                float probeSize = style.FontSize;

                brush.AddStyle(style);

                // 再加一道：从 brush 侧按名字取回来、把图标尺寸所需的那条路也走一遍
                Style check = brush.GetStyle(styleName);
                if (check == null || check.GetLayer(0) == null || check.GetLayer(0).Sprite == null)
                {
                    brush.RemoveStyle(styleName);
                    MeritModSubModule.LogError("[头衔] 图标样式自证失败（已撤回）", new Exception("GetStyle/GetLayer(0)/Sprite 有空值"));
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                try { brush.RemoveStyle(styleName); } catch { }
                MeritModSubModule.LogError("[头衔] 注入图标样式失败（已撤回，退回原生图标）", ex);
                return false;
            }
        }

        /// <summary>
        /// 注入**名字样式**（金色 + 黑描边）。规则同上：`DefaultStyle` 必须指向 brush 的默认样式
        /// （顺带把字体也继承过来，避免 `Font == null`），样式里**不放任何层**（原生文本样式也没有层）。
        /// </summary>
        private static bool EnsureTextStyle(Brush brush, string styleName, TaleWorlds.Library.Color gold)
        {
            try
            {
                if (brush.GetStyle(styleName) != null) return true;   // 幂等

                Style style = new Style(new BrushLayer[0]);
                style.DefaultStyle = brush.DefaultStyle;    // 字体/描边等未设置项回落到 brush 默认样式
                style.Name = styleName;
                style.FontColor = gold;
                style.TextOutlineColor = new TaleWorlds.Library.Color(0f, 0f, 0f, 1f);
                style.TextOutlineAmount = 0.8f;

                if (style.Font == null)
                {
                    brush.RemoveStyle(styleName);
                    MeritModSubModule.LogError("[头衔] 名字样式拿不到字体（已撤回，名字用原生颜色）", new Exception("style.Font == null"));
                    return false;
                }

                brush.AddStyle(style);
                if (brush.GetStyle(styleName) == null)
                {
                    MeritModSubModule.LogError("[头衔] 名字样式自证失败（已撤回）", new Exception("GetStyle 返回 null"));
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                try { brush.RemoveStyle(styleName); } catch { }
                MeritModSubModule.LogError("[头衔] 注入名字样式失败（已撤回，名字用原生颜色）", ex);
                return false;
            }
        }

        /// <summary>
        /// 把注入的样式**撤掉**（自愈用：标记层 tick 出错时调用，下一帧会用原生样式重建，避免带着坏样式继续跑）
        /// </summary>
        public static void InvalidateMarkerStyles(string reason)
        {
            try
            {
                UIContext context = CapturedUIContext;
                if (context == null) return;
                if (!MarkerStylesReady && !MarkerTextStyleReady) return;

                try
                {
                    Brush visual = context.BrushFactory.GetBrush("NameMarker.VisualBrush");
                    if (visual != null) visual.RemoveStyle(Core.MeritTitleData.IconTypeVeteran);
                }
                catch { }
                try
                {
                    Brush text = context.BrushFactory.GetBrush("NameMarker.TextBrush");
                    if (text != null) text.RemoveStyle(Core.MeritTitleData.NameTypeVeteran);
                }
                catch { }

                MarkerStylesReady = false;
                MarkerTextStyleReady = false;
                MeritModSubModule.LogInfo("[头衔] 已撤回注入的标记样式（" + reason + "），下一帧改用原生样式重建");
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[头衔] 撤回标记样式失败", ex);
            }
        }

        /// <summary>老兵标记的金色（金边 / 金色名字共用）</summary>
        private static readonly TaleWorlds.Library.Color MarkerGold = new TaleWorlds.Library.Color(1f, 0.82f, 0.25f, 1f);

        /// <summary>金边向外扩的像素（`Extend*` 取负值 = 放大）</summary>
        private const float GoldOutlinePixels = 4f;

        /// <summary>老兵标记样式是否已注入（幂等标志）</summary>
        public static bool MarkerStylesReady { get; private set; }

        /// <summary>金色名字样式是否已注入（与图标分开，互不牵连）</summary>
        public static bool MarkerTextStyleReady { get; private set; }

        /// <summary>模组根目录（由 dll 路径上溯三级：bin\Win64_Shipping_Client\ → 模组根）</summary>
        private static string ModRoot()
        {
            string dllPath = Assembly.GetExecutingAssembly().Location;
            return Directory.GetParent(Directory.GetParent(Directory.GetParent(dllPath).FullName).FullName).FullName;
        }

        /// <summary>通过反射设置backing field（用于只读自动属性）</summary>
        private static void SetBackingField(object obj, string fieldName, object value)
        {
            FieldInfo field = obj.GetType().GetField(fieldName,
                BindingFlags.NonPublic | BindingFlags.Instance);
            if (field != null)
            {
                field.SetValue(obj, value);
            }
        }
    }

    /// <summary>Harmony补丁：捕获GauntletLayer的UIContext</summary>
    [HarmonyPatch(typeof(GauntletLayer), MethodType.Constructor)]
    [HarmonyPatch(new Type[] { typeof(string), typeof(int), typeof(bool) })]
    public static class GauntletLayerUIContextCapturePatch
    {
        static void Postfix(GauntletLayer __instance)
        {
            try
            {
                if (__instance != null && __instance.UIContext != null)
                {
                    MeritSpriteLoader.CaptureUIContext(__instance.UIContext);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[SpriteLoader] 捕获UIContext异常", ex);
            }
        }
    }
}
