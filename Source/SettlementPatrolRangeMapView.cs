using System;
using System.Collections.Generic;
using SandBox;
using SandBox.View.Map;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Engine;
using TaleWorlds.Library;

namespace MeritMod
{
    /// <summary>
    /// 大地图王国边界与小定居点悬停区域：王国边界使用双线，
    /// 鼠标悬停地面时高亮最近定居点的 Voronoi 区域。
    /// </summary>
    public sealed class SettlementPatrolRangeMapView : MapView
    {
        private sealed class Site
        {
            public Settlement Settlement;
            public Vec2 Position;
            public string FactionId;
            public uint Color;
        }

        private sealed class BoundarySegment
        {
            public Vec2 Start;
            public Vec2 End;
            public uint ColorA;
            public uint ColorB;
            public Vec2 SiteA;
            public Vec2 SiteB;
            public bool IsKingdomBoundary;
            public readonly List<GameEntity> Entities = new List<GameEntity>();
        }

        private readonly List<GameEntity> _boundaryEntities = new List<GameEntity>();
        private readonly List<GameEntity> _highlightEntities = new List<GameEntity>();
        private readonly List<GameEntity> _fillEntities = new List<GameEntity>();
        private readonly List<BoundarySegment> _boundarySegments = new List<BoundarySegment>();

        // ⭐ 2026-10-15 维护者定案：填色**高度与透明度改为代码常量**（原两个 MCM 滑块已删除 ——
        //   它们改了必须重启才生效，"没有便捷性"）。要调数值直接改这两个常量。
        /// <summary>第三阶段王国填色相对地面的高度（维护者 2026-10-15 定：5）</summary>
        public const float FillHeight = 5f;

        /// <summary>第三阶段王国填色透明度（1 = 不透明纯色块）</summary>
        public const float FillAlpha = 1f;

        private float _lastMapAlpha = -1f;
        private float _lastFillAlpha = -1f;
        private List<Site> _sites;
        private Vec2 _mapMin;
        private Vec2 _mapMax;
        private Settlement _hoveredSettlement;
        private bool _built;
        private bool _loggedFailure;
        private float _ownershipCheckElapsed;
        private string _ownershipSnapshot;
        private int _buildRevision;

        // 读取实际归属而不只依赖夺城事件：分封、家族换国、王国颜色变化也必须触发重建。
        // 每秒至多检查一次；不每帧重新计算 Voronoi，也不依赖游戏时间推进。
        public static string CaptureOwnershipSnapshot()
        {
            var snapshot = new System.Text.StringBuilder();
            foreach (Settlement settlement in Settlement.All)
            {
                if (settlement == null || settlement.IsHideout ||
                    (!settlement.IsTown && !settlement.IsCastle && !settlement.IsVillage)) continue;
                Clan clan = settlement.OwnerClan;
                Kingdom kingdom = clan == null ? null : clan.Kingdom;
                snapshot.Append(settlement.StringId).Append('|')
                    .Append(clan == null ? "" : clan.StringId).Append('|')
                    .Append(kingdom == null ? "" : kingdom.StringId).Append('|')
                    .Append(kingdom == null ? 0u : kingdom.PrimaryBannerColor).Append(';');
            }
            return snapshot.ToString();
        }

        protected override void CreateLayout() { }

        /// <summary>本帧是否允许显示区域划分（维护者 2026-10-15：MCM 那一项改成**整个视图的总开关**）</summary>
        private static bool MasterSwitchOn
        {
            get
            {
                try
                {
                    MeritModSettings ms = MeritModSettings.Instance;
                    return ms == null || ms.MapKingdomLabelsEnabled;
                }
                catch { return true; }   // 读不到配置时不静默关掉玩家功能
            }
        }

        /// <summary>总开关被关掉时的一次性收尾：实体留着只压成全透明 —— 重新打开时不用重建网格。</summary>
        private void HideAllForMasterSwitchOff()
        {
            if (!_built) return;
            foreach (BoundarySegment segment in _boundarySegments)
            {
                foreach (GameEntity entity in segment.Entities)
                {
                    if (entity != null) entity.SetAlpha(0f);
                }
            }
            foreach (GameEntity entity in _fillEntities)
            {
                if (entity != null) entity.SetAlpha(0f);
            }
            ClearHighlight();
            _lastMapAlpha = 0f;
            _lastFillAlpha = 0f;
        }

        protected override void OnMapScreenUpdate(float dt)
        {
            if (Campaign.Current == null) return;

            // ⭐ 总开关（MCM「大地图显示区域划分」）在这里一次拦死：关闭时**不建网格、不刷显示**，
            //   连归属快照轮询都跳过。维护者在原版地图上要的是"完全无痕"，不是"画了再藏"。
            //   ⚠️ 放在本方法最前面：打开游戏时若配置就是关的，连 Voronoi 都不算（省一次建图开销）。
            if (!MasterSwitchOn)
            {
                HideAllForMasterSwitchOff();
                return;
            }

            _ownershipCheckElapsed += dt;
            if (_ownershipSnapshot == null || _ownershipCheckElapsed >= 1f)
            {
                _ownershipCheckElapsed = 0f;
                string snapshot = CaptureOwnershipSnapshot();
                if (!string.Equals(snapshot, _ownershipSnapshot, StringComparison.Ordinal))
                {
                    bool changed = _ownershipSnapshot != null;
                    _ownershipSnapshot = snapshot;
                    ClearBoundaries();
                    ClearFills();
                    ClearHighlight();
                    _boundarySegments.Clear();
                    _hoveredSettlement = null;
                    _built = false;
                    _loggedFailure = false;
                    _lastMapAlpha = -1f;
                    _lastFillAlpha = -1f;
                    if (changed)
                        MeritModSubModule.LogInfo("[地图范围] 归属快照变化：边界/填色已失效，等待地图就绪后重建");
                }
            }
            if (!_built)
                TryBuild();
            if (_built)
                UpdateMapDisplay();
        }

        protected override void OnFinalize()
        {
            ClearBoundaries();
            ClearFills();
            _boundarySegments.Clear();
        }

        private void TryBuild()
        {
            try
            {
                if (Campaign.Current == null || Campaign.Current.MapSceneWrapper == null)
                    return;
                MapScene mapScene = Campaign.Current.MapSceneWrapper as MapScene;
                if (mapScene == null || mapScene.Scene == null || !mapScene.Scene.IsLoadingFinished())
                    return;

                // 上次若在建网格中途失败，重试前清除半成品，避免每次重试叠加实体。
                ClearBoundaries();
                ClearFills();
                _boundarySegments.Clear();
                float maxHeight;
                mapScene.GetMapBorders(out _mapMin, out _mapMax, out maxHeight);
                _sites = BuildSites();
                List<BoundarySegment> segments = BuildBoundaries(_sites, _mapMin, _mapMax);
                foreach (BoundarySegment segment in segments)
                {
                    _boundarySegments.Add(segment);
                    CreateBoundaryEntities(mapScene, segment);
                }
                foreach (Site site in _sites)
                {
                    List<Vec2> cell = BuildCell(site, _sites, _mapMin, _mapMax);
                    if (cell.Count >= 3)
                    {
                        float fillHeight = FillHeight;
                        GameEntity fill = CreatePolygonEntity(mapScene, cell, WithAlpha(site.Color, 0xFF), fillHeight);
                        if (fill != null) _fillEntities.Add(fill);
                    }
                }

                _built = true;
                _buildRevision++;
                MeritModSubModule.LogInfo(string.Format(
                    "[地图范围] 边界填色重建完成：修订={0}，站点={1}，边界段={2}，填色实体={3}",
                    _buildRevision, _sites.Count, segments.Count, _fillEntities.Count));
                MeritModSubModule.LogInfo(string.Format(
                    "[地图范围] 已绘制王国直线边界：站点 {0} 个，边界段 {1} 段，实体 {2} 个；填色为完整纯色 Voronoi 区域，高度偏移={3:0.0}",
                    _sites.Count, segments.Count, _boundaryEntities.Count,
                    FillHeight));
            }
            catch (Exception ex)
            {
                if (!_loggedFailure)
                {
                    _loggedFailure = true;
                    MeritModSubModule.LogError("[地图范围] 王国边界绘制失败", ex);
                }
            }
        }

        private void UpdateHover()
        {
            try
            {
                MapScreen screen = MapScreen;
                if (screen == null || !screen.IsReady || screen.SceneLayer == null ||
                    screen.MapCameraView == null || screen.MapCameraView.Camera == null ||
                    screen.MapScene == null || _sites == null)
                    return;

                Vec2 mousePixel = screen.Input.GetMousePositionPixel();
                Vec2 viewport = screen.SceneLayer.ScreenPointToViewportPoint(mousePixel);
                Vec3 near = Vec3.Zero;
                Vec3 far = Vec3.Zero;
                screen.MapCameraView.Camera.ViewportPointToWorldRay(ref near, ref far, viewport);

                PathFaceRecord face = PathFaceRecord.NullFaceRecord;
                float distanceSquared;
                Vec3 hit;
                bool isOnLand;
                screen.GetCursorIntersectionPoint(ref near, ref far, out distanceSquared, out hit,
                    ref face, out isOnLand);
                if (distanceSquared >= 100000000000f || !isOnLand)
                {
                    SetHoveredSettlement(null);
                    return;
                }

                Vec2 position = hit.AsVec2;
                Site nearest = FindNearestSite(position);
                SetHoveredSettlement(nearest == null ? null : nearest.Settlement);
            }
            catch (Exception ex)
            {
                if (!_loggedFailure)
                {
                    _loggedFailure = true;
                    MeritModSubModule.LogError("[地图范围] 悬停区域检测失败", ex);
                }
            }
        }

        private Site FindNearestSite(Vec2 position)
        {
            Site nearest = null;
            float best = float.MaxValue;
            foreach (Site site in _sites)
            {
                float d = DistanceSquared(position, site.Position);
                if (d < best)
                {
                    best = d;
                    nearest = site;
                }
            }
            return nearest;
        }

        private void SetHoveredSettlement(Settlement settlement)
        {
            if (_hoveredSettlement == settlement)
                return;
            _hoveredSettlement = settlement;
            ClearHighlight();
            if (settlement == null)
                return;

            MapScene mapScene = Campaign.Current.MapSceneWrapper as MapScene;
            if (mapScene == null || mapScene.Scene == null)
                return;
            Site site = null;
            foreach (Site candidate in _sites)
            {
                if (candidate.Settlement == settlement) { site = candidate; break; }
            }
            if (site == null)
                return;

            List<Vec2> cell = BuildCell(site, _sites, _mapMin, _mapMax);
            if (cell.Count < 3)
                return;
            float fillHeight = FillHeight;
            GameEntity fill = CreatePolygonEntity(mapScene, cell, WithAlpha(site.Color, 0xFF), fillHeight);
            if (fill != null)
                _highlightEntities.Add(fill);
            for (int i = 0; i < cell.Count; i++)
            {
                GameEntity edge = CreateLineEntity(mapScene, cell[i], cell[(i + 1) % cell.Count], 0.45f,
                    WithAlpha(site.Color, 0xE0));
                if (edge != null)
                    _highlightEntities.Add(edge);
            }
            MeritModSubModule.LogInfo(string.Format("[地图范围] 悬停高亮定居点区域：{0}，顶点 {1}",
                settlement.StringId, cell.Count));
        }

        private static List<Site> BuildSites()
        {
            var sites = new List<Site>();
            foreach (Settlement settlement in Settlement.All)
            {
                if (settlement == null || settlement.IsHideout || !settlement.Position.IsOnLand)
                    continue;
                if (!settlement.IsTown && !settlement.IsCastle && !settlement.IsVillage)
                    continue;
                Kingdom kingdom = settlement.OwnerClan == null ? null : settlement.OwnerClan.Kingdom;
                sites.Add(new Site
                {
                    Settlement = settlement,
                    Position = settlement.Position.ToVec2(),
                    FactionId = kingdom == null ? "neutral" : kingdom.StringId,
                    Color = kingdom == null ? 0xFFB0B0B0u : NormalizeColor(kingdom.PrimaryBannerColor)
                });
            }
            return sites;
        }

        private static List<BoundarySegment> BuildBoundaries(List<Site> sites, Vec2 min, Vec2 max)
        {
            var result = new List<BoundarySegment>();
            for (int i = 0; i < sites.Count; i++)
            {
                for (int j = i + 1; j < sites.Count; j++)
                {
                    Site a = sites[i];
                    Site b = sites[j];
                    bool isKingdomBoundary = a.FactionId != b.FactionId;
                    Vec2 start;
                    Vec2 end;
                    if (!BuildBisectorSegment(a.Position, b.Position, sites, i, j, min, max, out start, out end))
                        continue;
                    if (DistanceSquared(start, end) < 9f)
                        continue;
                    result.Add(new BoundarySegment { Start = start, End = end, ColorA = a.Color,
                        ColorB = b.Color, SiteA = a.Position, SiteB = b.Position,
                        IsKingdomBoundary = isKingdomBoundary });
                }
            }
            return result;
        }

        private static List<Vec2> BuildCell(Site target, List<Site> sites, Vec2 min, Vec2 max)
        {
            var polygon = new List<Vec2>
            {
                new Vec2(min.x, min.y), new Vec2(max.x, min.y),
                new Vec2(max.x, max.y), new Vec2(min.x, max.y)
            };
            foreach (Site other in sites)
            {
                if (other == target) continue;
                Vec2 normal = other.Position - target.Position;
                float right = Dot(other.Position, other.Position) - Dot(target.Position, target.Position);
                polygon = ClipPolygon(polygon, normal, right);
                if (polygon.Count < 3) break;
            }
            return polygon;
        }

        private static List<Vec2> ClipPolygon(List<Vec2> polygon, Vec2 normal, float right)
        {
            var result = new List<Vec2>();
            if (polygon.Count == 0) return result;
            for (int i = 0; i < polygon.Count; i++)
            {
                Vec2 a = polygon[i];
                Vec2 b = polygon[(i + 1) % polygon.Count];
                float da = 2f * Dot(normal, a) - right;
                float db = 2f * Dot(normal, b) - right;
                bool insideA = da <= 0f;
                bool insideB = db <= 0f;
                if (insideA) result.Add(a);
                if (insideA != insideB)
                {
                    float t = da / (da - db);
                    result.Add(a + (b - a) * t);
                }
            }
            return result;
        }

        private static bool BuildBisectorSegment(Vec2 a, Vec2 b, List<Site> sites, int aIndex, int bIndex,
            Vec2 min, Vec2 max, out Vec2 start, out Vec2 end)
        {
            start = Vec2.Zero; end = Vec2.Zero;
            Vec2 delta = b - a;
            float lengthSquared = Dot(delta, delta);
            if (lengthSquared < 0.0001f) return false;
            Vec2 direction = new Vec2(-delta.y, delta.x);
            direction = direction / (float)Math.Sqrt(Dot(direction, direction));
            Vec2 midpoint = (a + b) * 0.5f;
            float extent = (float)Math.Sqrt((max.x - min.x) * (max.x - min.x) +
                (max.y - min.y) * (max.y - min.y)) * 2f;
            start = midpoint - direction * extent;
            end = midpoint + direction * extent;
            Vec2 line = end - start;
            float tMin = 0f;
            float tMax = 1f;
            for (int k = 0; k < sites.Count; k++)
            {
                if (k == aIndex || k == bIndex) continue;
                Vec2 normal = sites[k].Position - a;
                float right = Dot(sites[k].Position, sites[k].Position) - Dot(a, a);
                float value = 2f * Dot(normal, start) - right;
                float slope = 2f * Dot(normal, line);
                if (Math.Abs(slope) < 0.00001f)
                {
                    if (value > 0f) return false;
                    continue;
                }
                float crossing = -value / slope;
                if (slope > 0f) tMax = Math.Min(tMax, crossing);
                else tMin = Math.Max(tMin, crossing);
                if (tMin > tMax) return false;
            }
            if (!ClipCoordinate(start.x, line.x, min.x, true, ref tMin, ref tMax)) return false;
            if (!ClipCoordinate(start.x, line.x, max.x, false, ref tMin, ref tMax)) return false;
            if (!ClipCoordinate(start.y, line.y, min.y, true, ref tMin, ref tMax)) return false;
            if (!ClipCoordinate(start.y, line.y, max.y, false, ref tMin, ref tMax)) return false;
            if (tMin > tMax) return false;
            start += line * tMin;
            end = start + line * (tMax - tMin);
            return true;
        }

        private static bool ClipCoordinate(float origin, float direction, float bound, bool lower,
            ref float tMin, ref float tMax)
        {
            if (Math.Abs(direction) < 0.00001f)
                return lower ? origin >= bound : origin <= bound;
            float crossing = (bound - origin) / direction;
            if (lower)
            {
                if (direction > 0f) tMin = Math.Max(tMin, crossing);
                else tMax = Math.Min(tMax, crossing);
            }
            else
            {
                if (direction > 0f) tMax = Math.Min(tMax, crossing);
                else tMin = Math.Max(tMin, crossing);
            }
            return tMin <= tMax;
        }

        private void CreateBoundaryEntities(MapScene mapScene, BoundarySegment segment)
        {
            const float offset = 0.9f;
            const float width = 0.28f;
            Vec2 line = segment.End - segment.Start;
            float length = (float)Math.Sqrt(Dot(line, line));
            if (length < 0.001f) return;
            Vec2 normal = new Vec2(-line.y / length, line.x / length);
            Vec2 midpoint = (segment.Start + segment.End) * 0.5f;
            if (Dot(segment.SiteA - midpoint, normal) < 0f) normal = normal * -1f;
            if (!segment.IsKingdomBoundary)
            {
                GameEntity single = CreateLineEntity(mapScene, segment.Start, segment.End, width, segment.ColorA);
                if (single != null)
                {
                    segment.Entities.Add(single);
                    _boundaryEntities.Add(single);
                }
                return;
            }

            GameEntity a = CreateLineEntity(mapScene, segment.Start + normal * offset,
                segment.End + normal * offset, width, segment.ColorA);
            GameEntity b = CreateLineEntity(mapScene, segment.Start - normal * offset,
                segment.End - normal * offset, width, segment.ColorB);
            if (a != null)
            {
                segment.Entities.Add(a);
                _boundaryEntities.Add(a);
            }
            if (b != null)
            {
                segment.Entities.Add(b);
                _boundaryEntities.Add(b);
            }
        }

        private void UpdateMapDisplay()
        {
            MapScreen screen = MapScreen;
            if (screen == null || screen.MapCameraView == null || screen.MapCameraView.Camera == null)
                return;
            float distance = screen.MapCameraView.CameraDistance;
            float alpha = distance < 150f ? 0f : 1f;
            float fillAlpha = distance >= 350f ? FillAlpha : 0f;
            if (Math.Abs(alpha - _lastMapAlpha) < 0.01f && Math.Abs(fillAlpha - _lastFillAlpha) < 0.01f)
                return;
            bool boundaryChanged = Math.Abs(alpha - _lastMapAlpha) >= 0.01f;
            _lastMapAlpha = alpha;
            _lastFillAlpha = fillAlpha;
            MeritModSubModule.LogInfo(string.Format(
                "[地图范围] 显示状态更新：相机距离={0:0.0}，边界透明度={1:0.0}，填色透明度={2:0.0}，填色实体={3}",
                distance, alpha, fillAlpha, _fillEntities.Count));
            if (boundaryChanged)
            {
                foreach (BoundarySegment segment in _boundarySegments)
                {
                    foreach (GameEntity entity in segment.Entities)
                    {
                        if (entity != null)
                            entity.SetAlpha(alpha);
                    }
                }
            }
            foreach (GameEntity entity in _fillEntities)
            {
                if (entity != null)
                    entity.SetAlpha(alpha * fillAlpha);
            }
        }

        /// <summary>
        /// 纯色 Voronoi 单元填充：整块三角形扇直接绘制，不做地形裁剪。
        /// 高度偏移只抬升顶点，用于把色块放到地面之上的观察高度。
        /// </summary>
        private static GameEntity CreatePolygonEntity(MapScene mapScene, List<Vec2> polygon, uint color, float heightOffset)
        {
            Mesh mesh = Mesh.CreateMesh(true);
            mesh.SetMaterial("vertex_color_blend_mat");
            UIntPtr handle = mesh.LockEditDataWrite();
            try
            {
                Vec2 origin = polygon[0];
                for (int i = 1; i < polygon.Count - 1; i++)
                {
                    Vec2 b = polygon[i];
                    Vec2 c = polygon[i + 1];
                    Vec3 p0 = GroundPoint(mapScene, origin, heightOffset);
                    Vec3 p1 = GroundPoint(mapScene, b, heightOffset);
                    Vec3 p2 = GroundPoint(mapScene, c, heightOffset);
                    mesh.AddTriangle(p0, p1, p2, Vec2.Zero, Vec2.Zero, Vec2.Zero, color, handle);
                }
            }
            finally { mesh.UnlockEditDataWrite(handle); }
            mesh.ComputeNormals();
            mesh.RecomputeBoundingBox();
            GameEntity entity = GameEntity.CreateEmpty(mapScene.Scene, false, true, true);
            entity.AddMesh(mesh, true);
            MatrixFrame identity = MatrixFrame.Identity;
            entity.SetGlobalFrame(in identity, true);
            entity.SetVisibilityExcludeParents(true);
            entity.SetReadyToRender(true);
            return entity;
        }

        private static GameEntity CreateLineEntity(MapScene mapScene, Vec2 start, Vec2 end, float width, uint color)
        {
            Vec3 p0 = GroundPoint(mapScene, start);
            Vec3 p1 = GroundPoint(mapScene, end);
            Vec2 line = end - start;
            float length = (float)Math.Sqrt(Dot(line, line));
            if (length < 0.001f) return null;
            Vec2 normal = new Vec2(-line.y / length * width, line.x / length * width);
            Vec3 a = new Vec3(p0.x - normal.x, p0.y - normal.y, p0.z);
            Vec3 b = new Vec3(p0.x + normal.x, p0.y + normal.y, p0.z);
            Vec3 c = new Vec3(p1.x + normal.x, p1.y + normal.y, p1.z);
            Vec3 d = new Vec3(p1.x - normal.x, p1.y - normal.y, p1.z);
            Mesh mesh = Mesh.CreateMesh(true);
            mesh.SetMaterial("vertex_color_blend_mat");
            UIntPtr handle = mesh.LockEditDataWrite();
            try
            {
                mesh.AddTriangle(a, b, c, Vec2.Zero, Vec2.Zero, Vec2.Zero, color, handle);
                mesh.AddTriangle(a, c, d, Vec2.Zero, Vec2.Zero, Vec2.Zero, color, handle);
                AddRoundCap(mesh, handle, p0, width, color);
                AddRoundCap(mesh, handle, p1, width, color);
            }
            finally { mesh.UnlockEditDataWrite(handle); }
            mesh.ComputeNormals();
            mesh.RecomputeBoundingBox();
            GameEntity entity = GameEntity.CreateEmpty(mapScene.Scene, false, true, true);
            entity.AddMesh(mesh, true);
            MatrixFrame identity = MatrixFrame.Identity;
            entity.SetGlobalFrame(in identity, true);
            entity.SetVisibilityExcludeParents(true);
            entity.SetReadyToRender(true);
            return entity;
        }

        private static void AddRoundCap(Mesh mesh, UIntPtr handle, Vec3 center, float radius, uint color)
        {
            const int steps = 8;
            Vec3 previous = new Vec3(center.x + radius, center.y, center.z);
            for (int i = 1; i <= steps; i++)
            {
                float angle = (float)(Math.PI * 2.0 * i / steps);
                Vec3 next = new Vec3(center.x + (float)Math.Cos(angle) * radius,
                    center.y + (float)Math.Sin(angle) * radius, center.z);
                mesh.AddTriangle(center, previous, next, Vec2.Zero, Vec2.Zero, Vec2.Zero, color, handle);
                previous = next;
            }
        }

        private static Vec3 GroundPoint(MapScene mapScene, Vec2 position)
        {
            return GroundPoint(mapScene, position, 0.8f);
        }

        private static Vec3 GroundPoint(MapScene mapScene, Vec2 position, float heightOffset)
        {
            CampaignVec2 point = new CampaignVec2(position, true);
            float height = 0f;
            mapScene.GetHeightAtPoint(in point, ref height);
            return new Vec3(position.x, position.y, height + heightOffset);
        }

        private void ClearHighlight()
        {
            foreach (GameEntity entity in _highlightEntities)
            {
                try { if (entity != null) entity.Remove(0); }
                catch (Exception ex) { MeritModSubModule.LogError("[地图范围] 清理悬停高亮失败", ex); }
            }
            _highlightEntities.Clear();
        }

        private void ClearFills()
        {
            foreach (GameEntity entity in _fillEntities)
            {
                try { if (entity != null) entity.Remove(0); }
                catch (Exception ex) { MeritModSubModule.LogError("[地图范围] 清理王国填充实体失败", ex); }
            }
            _fillEntities.Clear();
        }

        private void ClearBoundaries()
        {
            foreach (GameEntity entity in _boundaryEntities)
            {
                try { if (entity != null) entity.Remove(0); }
                catch (Exception ex) { MeritModSubModule.LogError("[地图范围] 清理王国边界实体失败", ex); }
            }
            _boundaryEntities.Clear();
        }

        private static uint NormalizeColor(uint color) { return (color & 0x00FFFFFFu) | 0xD0000000u; }
        private static uint WithAlpha(uint color, byte alpha) { return (color & 0x00FFFFFFu) | ((uint)alpha << 24); }
        private static float Dot(Vec2 a, Vec2 b) { return a.x * b.x + a.y * b.y; }
        private static float DistanceSquared(Vec2 a, Vec2 b)
        {
            float x = a.x - b.x;
            float y = a.y - b.y;
            return x * x + y * y;
        }
    }
}
