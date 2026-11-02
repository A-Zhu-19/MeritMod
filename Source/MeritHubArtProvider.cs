using System;
using System.IO;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.GauntletUI;
using TaleWorlds.Library;
using TaleWorlds.TwoDimension;
using IOPath = System.IO.Path;

namespace MeritMod.UI
{
    /// <summary>
    /// 【军务台 · 自备贴图】把 mod 自己的 PNG 喂给 Gauntlet 控件的公共载图器。
    ///
    /// ==================== 为什么走 TextureProvider（不是 Sprite） ====================
    /// 骑砍的 `Sprite="分类\名字"` 只认**图集资源**：官方图集打在 `AssetPackages\*.tpac` 里，
    /// 松散 PNG（`GUI\SpriteParts\` / `GUI\Sprites\`）在运行期**不是资源**（WorkshopMod 实机推翻过，见其经验库 §十一 / §十四）。
    /// 引擎给控件留的正路是 `TextureWidget` + `TextureProvider`：控件每帧向 provider 要纹理，
    /// provider 自己去读文件 ⇒ 不碰图集、不碰 tpac、换图不必重编。
    /// ⚠️ provider 靠**类名**登记（`TextureProviderFactory.CreateInstance(type.Name)`），
    ///   而本 mod 的 dll 由加载器延后加载、晚于引擎建表 ⇒ 必须自己补登记，
    ///   见 `MeritTextureProviderRegistry`（漏了就是"什么都没画 + 零日志"）。
    ///
    /// ==================== 兜底与量具 ====================
    /// · 三种载图方式依次尝试（原生 `OnlineImageTextureProvider` 同款 + 两条退路），全失败才放弃；
    /// · 失败后**不再重试**（`_failed` 闸），只留一条 Error ⇒ 不会每帧刷日志；
    /// · `SetTargetSize` 在尺寸变化时打一行（只在变化时打）—— 这是"控件到底有没有被排版、排成多大"的量具。
    /// </summary>
    public abstract class MeritHubArtProviderBase : TextureProvider
    {
        /// <summary>模块内相对目录（`PlatformFileType.Application` 的基准 = 游戏根）。</summary>
        private const string FolderRelative = "Modules/MeritMod/GUI/Sprites/MeritHub";

        private TaleWorlds.Engine.Texture _engineTexture;
        private TaleWorlds.TwoDimension.Texture _wrapped;
        private bool _failed;
        private bool _loggedReady;
        private int _lastLoggedW = -1;
        private int _lastLoggedH = -1;

        /// <summary>要加载的 PNG 文件名（相对 `GUI\Sprites\MeritHub\`）。</summary>
        protected abstract string FileName { get; }

        /// <summary>日志里用的中文名。</summary>
        protected abstract string Tag { get; }

        /// <summary>量具：控件被排版成多大（只在变化时打，稳态零成本）。</summary>
        public override void SetTargetSize(int width, int height)
        {
            try
            {
                if (width != _lastLoggedW || height != _lastLoggedH)
                {
                    _lastLoggedW = width;
                    _lastLoggedH = height;
                    MeritModSubModule.LogInfo(string.Format(
                        "[军务台贴图] {0} 控件尺寸 = {1}x{2}（纹理原生 {3}）", Tag, width, height, Describe(_engineTexture)));
                }
            }
            catch
            {
                // 量具绝不影响渲染
            }
            base.SetTargetSize(width, height);
        }

        protected override TaleWorlds.TwoDimension.Texture OnGetTextureForRender(TwoDimensionContext twoDimensionContext, string name)
        {
            try
            {
                if (_failed) return null;
                if (_wrapped != null) return _wrapped;

                TaleWorlds.Engine.Texture tex = null;

                // ① 首选：原生 OnlineImageTextureProvider 同款（游戏根 + 相对目录 + 文件名）
                try
                {
                    PlatformFilePath path = new PlatformFilePath(
                        new PlatformDirectoryPath(PlatformFileType.Application, FolderRelative), FileName);
                    tex = TaleWorlds.Engine.Texture.CreateTextureFromPath(path);
                }
                catch (Exception ex)
                {
                    MeritModSubModule.LogError("[军务台贴图] " + Tag + " CreateTextureFromPath 失败", ex);
                }

                // ② 兜底：把 PNG 字节直接交给引擎
                if (tex == null)
                {
                    try
                    {
                        string abs = IOPath.Combine(GetModuleRoot(), "GUI", "Sprites", "MeritHub", FileName);
                        if (File.Exists(abs))
                        {
                            byte[] bytes = File.ReadAllBytes(abs);
                            tex = TaleWorlds.Engine.Texture.CreateFromMemory(bytes);
                        }
                        else
                        {
                            MeritModSubModule.LogError("[军务台贴图] " + Tag + " 找不到文件：" + abs, null);
                        }
                    }
                    catch (Exception ex)
                    {
                        MeritModSubModule.LogError("[军务台贴图] " + Tag + " CreateFromMemory 失败", ex);
                    }
                }

                // ③ 兜底：按"文件夹 + 文件名"载
                if (tex == null)
                {
                    try
                    {
                        tex = TaleWorlds.Engine.Texture.LoadTextureFromPath(FileName, FolderRelative);
                    }
                    catch (Exception ex)
                    {
                        MeritModSubModule.LogError("[军务台贴图] " + Tag + " LoadTextureFromPath 失败", ex);
                    }
                }

                if (tex == null)
                {
                    _failed = true;
                    MeritModSubModule.LogError("[军务台贴图] " + Tag + " 三种载图方式全失败（这张图不会显示，面板退回原生画布）", null);
                    return null;
                }

                try { tex.SetTextureAsAlwaysValid(); } catch { /* 尽力而为：防止场景切换被判为可释放 */ }

                _engineTexture = tex;
                _wrapped = new TaleWorlds.TwoDimension.Texture(new EngineTexture(tex));
                if (!_loggedReady)
                {
                    _loggedReady = true;
                    MeritModSubModule.LogInfo("[军务台贴图] " + Tag + " 就绪：" + Describe(tex));
                }
                return _wrapped;
            }
            catch (Exception ex)
            {
                _failed = true;
                MeritModSubModule.LogError("[军务台贴图] " + Tag + " OnGetTextureForRender 异常", ex);
                return null;
            }
        }

        private static string Describe(TaleWorlds.Engine.Texture tex)
        {
            if (tex == null) return "null";
            try { return tex.Width + "x" + tex.Height; }
            catch { return "非 null（尺寸读取失败）"; }
        }

        /// <summary>dll 在 `Modules\&lt;Mod&gt;\bin\Win64_Shipping_Client\` ⇒ 上两级 = 模块根。</summary>
        private static string GetModuleRoot()
        {
            try
            {
                string asmPath = typeof(MeritHubArtProviderBase).Assembly.Location;
                if (string.IsNullOrEmpty(asmPath)) return null;
                string dir = IOPath.GetDirectoryName(asmPath);
                if (string.IsNullOrEmpty(dir)) return null;
                return IOPath.GetFullPath(IOPath.Combine(dir, "..", ".."));
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>
    /// 【军务台】整幅面板底图 —— `GUI\Sprites\MeritHub\hub_panel.png`。
    /// 用法（prefab）：`&lt;TextureWidget TextureProviderName="MeritHubArtPanelProvider" ... /&gt;`
    /// </summary>
    public class MeritHubArtPanelProvider : MeritHubArtProviderBase
    {
        protected override string FileName { get { return "hub_panel.png"; } }
        protected override string Tag { get { return "面板底图"; } }
    }
}
