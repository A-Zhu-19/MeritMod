using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;
using TaleWorlds.MountAndBlade.View.MissionViews;
using TaleWorlds.MountAndBlade.View.Screens;

namespace MeritMod.Core
{
    /// <summary>
    /// 【老兵头顶"旗帜牌"的金边】—— **这才是维护者说的那个圆圈**。
    ///
    /// <para>⭐⭐ **真身（2026-09-26 反编译定位，勿再认错）**：战斗里"**每个友军头顶一个、带黑边的家族旗帜小牌**"
    /// 来自原生 **`MissionAgentLabelView`**（`TaleWorlds.MountAndBlade.View`）：
    /// · 每个兵生成时 `OnAgentBuild` → `InitAgentLabel(agent, banner)` 造一块牌 ——
    ///   `MetaMesh.GetCopy("troop_banner_selection")`（**牌子的网格**）+ 材质 `agent_label_with_tableau`，
    ///   贴图 `DiffuseMap` = 该兵所属**家族旗帜（banner）**渲染出来的 tableau、`DiffuseMap2` = `banner_top_of_head`（**边框那张图**）；
    /// · 挂在 `AgentVisuals` 的 `BodyMeshTypes.Label` 槽上，**头顶 +2 米**（`_meshOffset = (0,0,2f)`）；
    /// · 显示时机 = `IndicatorsActive = _alwaysShowFriendlyTroopBanners || Input.IsGameKeyDown(5)`
    ///   ⇒ **按住 Alt**（或开了「始终显示友军旗帜」选项）才出现；
    /// · 牌子的尺寸/淡出由 `SetVectorArgument2(20, 0.4, 0.44, α)` 每帧推给 shader（0.4 = 旗面宽、0.44 = **含黑边的整牌宽**）。
    /// </para>
    ///
    /// <para>⚠️⚠️ **别再用"自建 Gauntlet 层画头像标记"那条路去做"头顶的圆"** —— 那是**另一套系统**
    /// （`MissionNameMarker*`，只在城镇/村庄等任务里创建，战斗里得我们自己建层），画出来的是**另一个圆**，
    /// 维护者一眼就看出"跟原生那个不是一个"（原话："按 alt 后会显示两个⚪"）。
    /// ⇒ 现在保留的那个自建层**只负责"名字"**（维护者说名字不错），**不再画圆圈**。</para>
    ///
    /// <para>【本类做什么】把**老兵的**那块牌子的**边框贴图**换成我们自己的**金色边框**：
    /// 读原材料的材质 → `CreateCopy()` → `SetTexture(DiffuseMap2, 金框贴图)` → `MetaMesh.SetMaterial(...)`。
    /// 尺寸、位置、Alt 时机、淡出**全部保持原生**（我们只换贴图，不碰 mesh 的 vector 参数）。</para>
    ///
    /// 【贴图从哪来】不新增任何资源文件：运行时用 `Texture.CreateFromByteArray` **现场画**一张
    /// 中间透明、四周金边的方形贴图（失败再退 `CreateFromMemory`）；两条都失败会打 LogError（不静默）。
    /// ⚠️ 首次运行还会把原生那张边框贴图 `banner_top_of_head` **导出**到 `Configs\MeritMod\dump\` 供比对
    /// （只在第一场战斗做一次；导出失败只记一行日志）。
    /// </summary>
    public static class MeritVeteranLabelPlate
    {
        private const string AgentMeshesFieldName = "_agentMeshes";
        private const string LabelMaterialResource = "agent_label_with_tableau";
        private const string BorderTextureResource = "banner_top_of_head";

        /// <summary>金框贴图边长（像素）</summary>
        private const int FrameSize = 128;

        /// <summary>金框厚度（像素，四周各这么宽；其余透明）</summary>
        private const int FrameThickness = 11;

        /// <summary>扫描间隔（毫秒）—— 认老兵/补新生成的兵用；不参与 Alt 时机</summary>
        private const int SweepIntervalMs = 1000;

        private static Texture _goldFrame;
        private static bool _goldFrameTried;
        private static string _goldFrameSource;

        private static FieldInfo _agentMeshesField;
        private static bool _fieldSearched;

        /// <summary>已换过金框的牌子（Agent → 当前那块 MetaMesh）；⚠️ 防每秒重复 CreateCopy 造成材质泄漏</summary>
        private static readonly Dictionary<Agent, MetaMesh> _gilded = new Dictionary<Agent, MetaMesh>();

        private static long _lastSweepTick;
        private static int _gildedCount;
        private static bool _loggedReady;
        private static bool _dumpTried;

        /// <summary>每场战斗开始/结束时清账</summary>
        public static void Reset(string reason)
        {
            _goldFrame = null;
            _goldFrameTried = false;
            _goldFrameSource = null;
            _fieldSearched = false;
            _agentMeshesField = null;
            _gilded.Clear();
            _lastSweepTick = 0;
            _gildedCount = 0;
            _loggedReady = false;
            _dumpTried = false;
            MeritDebug.Log("头衔", "[头衔] 老兵金框：已复位（" + reason + "）");
        }

        /// <summary>本场已换成金框的老兵数（日志/自检用）</summary>
        public static int GildedCount
        {
            get { return _gildedCount; }
        }

        /// <summary>
        /// 有 Agent 生成时立刻试一次（原生 `MissionAgentLabelView.OnAgentBuild` 会给它造牌，
        /// 但两个行为的回调先后顺序不保证 ⇒ 这里试一次、扫描再兜底一次）。
        /// </summary>
        public static void TryGildOnSpawn(Agent agent)
        {
            try
            {
                if (agent == null) return;
                if (!IsEnabled()) return;
                if (!IsVeteran(agent)) return;

                MissionAgentLabelView view = GetLabelView();
                if (view == null) return;

                IDictionary meshes = GetAgentMeshes(view);
                if (meshes == null || !meshes.Contains(agent)) return;

                Gild(agent, meshes[agent] as MetaMesh);
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[头衔] 老兵金框：单兵上框异常", ex);
            }
        }

        /// <summary>每帧调用（内部按秒节流）</summary>
        public static void Tick()
        {
            try
            {
                if (!IsEnabled()) return;

                long now = Environment.TickCount;
                if (_lastSweepTick != 0 && now - _lastSweepTick < SweepIntervalMs) return;
                _lastSweepTick = now;

                TryDumpBorderTexture();

                MissionAgentLabelView view = GetLabelView();
                if (view == null) return;

                IDictionary meshes = GetAgentMeshes(view);
                if (meshes == null) return;

                var toGild = new List<KeyValuePair<Agent, MetaMesh>>();
                foreach (DictionaryEntry entry in meshes)
                {
                    Agent agent = entry.Key as Agent;
                    MetaMesh mesh = entry.Value as MetaMesh;
                    if (agent == null || mesh == null) continue;
                    if (!IsVeteran(agent)) continue;
                    toGild.Add(new KeyValuePair<Agent, MetaMesh>(agent, mesh));
                }

                for (int i = 0; i < toGild.Count; i++)
                {
                    Agent a = toGild[i].Key;
                    MetaMesh m = toGild[i].Value;
                    MetaMesh done;
                    if (_gilded.TryGetValue(a, out done) && ReferenceEquals(done, m)) continue;   // 同一块牌子已换过 ⇒ 跳过
                    Gild(a, m);
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[头衔] 老兵金框：扫描异常", ex);
            }
        }

        // ---------------------------------------------------------------- 内部

        /// <summary>把一名老兵的牌子换成"金框贴图"（幂等：贴图已是金框就跳过）</summary>
        private static void Gild(Agent agent, MetaMesh mesh)
        {
            try
            {
                if (agent == null || mesh == null) return;

                Texture frame = GetGoldFrame();
                if (frame == null) return;   // 造不出来已经在 GetGoldFrame 里报过错，这里不重复刷屏

                Material baseMaterial = null;
                try
                {
                    Mesh first = mesh.GetMeshAtIndex(0);
                    if (first != null) baseMaterial = first.GetMaterial();
                }
                catch (Exception ex)
                {
                    MeritDebug.Log("头衔", "[头衔] 老兵金框：读原材质失败，改用资源材质（" + ex.Message + "）");
                }

                if (baseMaterial == null) baseMaterial = Material.GetFromResource(LabelMaterialResource);
                if (baseMaterial == null)
                {
                    MeritModSubModule.LogError("[头衔] 老兵金框：材质取不到，本兵跳过",
                        new Exception("agent_label_with_tableau 与原地材质都是 null"));
                    return;
                }

                Material copy = baseMaterial.CreateCopy();
                if (copy == null)
                {
                    MeritModSubModule.LogError("[头衔] 老兵金框：材质复制失败，本兵跳过", new Exception("CreateCopy 返回 null"));
                    return;
                }

                copy.SetTexture(Material.MBTextureType.DiffuseMap2, frame);
                mesh.SetMaterial(copy);

                _gilded[agent] = mesh;   // 登记：这块牌子已经是金框了（原生重建牌子时会自动重换）

                _gildedCount++;
                if (!_loggedReady)
                {
                    _loggedReady = true;
                    MeritModSubModule.LogInfo("[头衔] 老兵金框已生效：牌子边框贴图＝" + _goldFrameSource
                        + "（" + FrameSize + "×" + FrameSize + "、边宽 " + FrameThickness + " 像素）；"
                        + "尺寸/位置/按住 Alt 的时机全部保持原生");
                }
                else if (_gildedCount % 5 == 0)
                {
                    MeritDebug.Log("头衔", "[头衔] 老兵金框：本场已换 " + _gildedCount + " 位老兵的牌子");
                }
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[头衔] 老兵金框：换贴图失败（本兵跳过）", ex);
            }
        }

        /// <summary>现场画一张"四周金边、中间透明"的方形贴图（不新增资源文件）</summary>
        private static Texture GetGoldFrame()
        {
            if (_goldFrameTried) return _goldFrame;
            _goldFrameTried = true;

            try
            {
                byte[] pixels = BuildFramePixels(FrameSize, FrameThickness);

                // ① 首选：原始像素数组（BGRA）
                Texture tex = Texture.CreateFromByteArray(pixels, FrameSize, FrameSize);
                if (tex != null && tex.IsLoaded())
                {
                    _goldFrame = tex;
                    _goldFrameSource = "运行时生成（CreateFromByteArray）";
                    return _goldFrame;
                }

                MeritDebug.Log("头衔", "[头衔] 老兵金框：CreateFromByteArray 不可用，改试 CreateFromMemory");

                // ② 次选：自己拼一份未压缩 DDS（BGRA8）交给引擎
                byte[] dds = BuildDds(pixels, FrameSize, FrameSize);
                Texture tex2 = Texture.CreateFromMemory(dds);
                if (tex2 != null && tex2.IsLoaded())
                {
                    _goldFrame = tex2;
                    _goldFrameSource = "运行时生成（CreateFromMemory/DDS）";
                    return _goldFrame;
                }

                MeritModSubModule.LogError("[头衔] 老兵金框：两种运行时造贴图都失败 ⇒ 老兵牌子仍是原生黑边",
                    new Exception("CreateFromByteArray 与 CreateFromMemory 都不可用"));
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[头衔] 老兵金框：造贴图异常", ex);
            }
            return _goldFrame;
        }

        /// <summary>金框像素：四周 <paramref name="thickness"/> 像素金边，中间透明</summary>
        private static byte[] BuildFramePixels(int size, int thickness)
        {
            byte[] px = new byte[size * size * 4];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    bool border = x < thickness || y < thickness || x >= size - thickness || y >= size - thickness;
                    int i = (y * size + x) * 4;
                    if (border)
                    {
                        // BGRA：金 (R=255, G=205, B=64)
                        px[i] = 64;
                        px[i + 1] = 205;
                        px[i + 2] = 255;
                        px[i + 3] = 255;
                    }
                    else
                    {
                        px[i] = 0;
                        px[i + 1] = 0;
                        px[i + 2] = 0;
                        px[i + 3] = 0;
                    }
                }
            }
            return px;
        }

        /// <summary>把 BGRA 像素包成未压缩 DDS（`CreateFromMemory` 的兜底格式）</summary>
        private static byte[] BuildDds(byte[] pixels, int width, int height)
        {
            int headerSize = 128;
            byte[] dds = new byte[headerSize + pixels.Length];

            WriteAscii(dds, 0, "DDS ");
            WriteInt(dds, 4, 124);                       // dwSize
            WriteInt(dds, 8, 0x1 | 0x2 | 0x4 | 0x1000 | 0x80000);  // CAPS|HEIGHT|WIDTH|PIXELFORMAT|LINEARSIZE
            WriteInt(dds, 12, height);
            WriteInt(dds, 16, width);
            WriteInt(dds, 20, width * 4);                // pitch
            WriteInt(dds, 24, 0);                        // depth
            WriteInt(dds, 28, 0);                        // mipmaps
            // 32..75 reserved（全 0）
            WriteInt(dds, 76, 32);                       // ddspf.dwSize
            WriteInt(dds, 80, 0x1 | 0x40);               // DDPF_ALPHAPIXELS | DDPF_RGB
            WriteInt(dds, 84, 0);                        // fourCC
            WriteInt(dds, 88, 32);                       // bitcount
            WriteInt(dds, 92, 0x00FF0000);               // R mask
            WriteInt(dds, 96, 0x0000FF00);               // G mask
            WriteInt(dds, 100, 0x000000FF);              // B mask
            WriteInt(dds, 104, unchecked((int)0xFF000000));   // A mask
            WriteInt(dds, 108, 0x1000);                  // DDSCAPS_TEXTURE
            // 112..127 reserved2

            Buffer.BlockCopy(pixels, 0, dds, headerSize, pixels.Length);
            return dds;
        }

        private static void WriteAscii(byte[] buffer, int offset, string text)
        {
            for (int i = 0; i < text.Length; i++) buffer[offset + i] = (byte)text[i];
        }

        private static void WriteInt(byte[] buffer, int offset, int value)
        {
            buffer[offset] = (byte)(value & 0xFF);
            buffer[offset + 1] = (byte)((value >> 8) & 0xFF);
            buffer[offset + 2] = (byte)((value >> 16) & 0xFF);
            buffer[offset + 3] = (byte)((value >> 24) & 0xFF);
        }

        /// <summary>取原生那块牌子的边框贴图原图（一次性导出，供比对金框粗细）</summary>
        private static void TryDumpBorderTexture()
        {
            if (_dumpTried) return;
            _dumpTried = true;

            try
            {
                Texture original = Texture.GetFromResource(BorderTextureResource);
                if (original == null)
                {
                    MeritDebug.Log("头衔", "[头衔] 老兵金框：原生边框贴图 " + BorderTextureResource + " 取不到，跳过导出");
                    return;
                }

                string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Personal),
                    "Mount and Blade II Bannerlord", "Configs", "MeritMod", "dump");
                System.IO.Directory.CreateDirectory(dir);
                string path = System.IO.Path.Combine(dir, BorderTextureResource + ".png");
                original.SaveToFile(path, false);

                MeritModSubModule.LogInfo("[头衔] 老兵金框：原生边框贴图已导出（比对用）→ " + path
                    + "（原图 " + original.Width + "×" + original.Height + "）");
            }
            catch (Exception ex)
            {
                MeritDebug.Log("头衔", "[头衔] 老兵金框：导出原生边框贴图失败（不影响功能）：" + ex.Message);
            }
        }

        private static MissionAgentLabelView GetLabelView()
        {
            Mission mission = Mission.Current;
            if (mission == null) return null;
            return mission.GetMissionBehavior<MissionAgentLabelView>();
        }

        /// <summary>反射拿原生那块 `_agentMeshes`（`Dictionary&lt;Agent, MetaMesh&gt;`；用 `IDictionary` 免泛型转换坑）</summary>
        private static IDictionary GetAgentMeshes(MissionAgentLabelView view)
        {
            try
            {
                if (!_fieldSearched)
                {
                    _fieldSearched = true;
                    _agentMeshesField = typeof(MissionAgentLabelView).GetField(AgentMeshesFieldName,
                        BindingFlags.NonPublic | BindingFlags.Instance);
                    if (_agentMeshesField == null)
                    {
                        MeritModSubModule.LogError("[头衔] 老兵金框：找不到原生字段 " + AgentMeshesFieldName
                            + "（原生改过？⇒ 金框不可用，其余功能不受影响）", new Exception("反射字段为 null"));
                    }
                }
                if (_agentMeshesField == null || view == null) return null;
                return _agentMeshesField.GetValue(view) as IDictionary;
            }
            catch (Exception ex)
            {
                MeritModSubModule.LogError("[头衔] 老兵金框：读原生牌子表异常", ex);
                return null;
            }
        }

        private static bool IsVeteran(Agent agent)
        {
            try
            {
                return MeritVeteranBinder.IsBoundVeteran(agent);
            }
            catch
            {
                return false;
            }
        }

        private static bool IsEnabled()
        {
            MeritMod.MeritModSettings cfg = MeritMod.MeritModSettings.Instance;
            return cfg == null || cfg.MeritTitleSystemEnabled;
        }
    }
}
