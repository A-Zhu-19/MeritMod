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

        /// <summary>优先获取游戏自动加载的sprite，手动加载仅作后备</summary>
        private static Sprite GetOrLoadSprite(UIContext context, string spriteName, string pngPath)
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
            string[] resourceNames = new string[]
            {
                "MeritMod/GUI/Sprites/MeritMod/merit_icon.png",
                "GUI/Sprites/MeritMod/merit_icon.png",
                "merit_icon.png"
            };
            foreach (string resName in resourceNames)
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
