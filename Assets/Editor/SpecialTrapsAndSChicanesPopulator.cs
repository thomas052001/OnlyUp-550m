using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using ParkourTraps.Traps;

namespace OnlyUp.EditorTools
{
    /// <summary>
    /// 在現有手動調整好的版型上補充「S型障礙通道（S-Chicane）」、「會動的雷射門（LaserBarrierTrap_Moving）」與
    /// 「十字旋轉木頭（CrossWoodTrap）」之獨立編輯器工具（選單：Tools/LevelDesign/Populate Special Traps And S-Chicanes）：
    /// 1. 絕對零改動：嚴禁移動、旋轉、縮放、刪除或修改任何現有平台（含 PfCont*）、User_Checkpoints、Traps 與 AutoPopulatedTraps。
    /// 2. 獨立容器與一鍵復原：所有新物件統一置於 World_ChainedRemodel/AutoSpecialTrapsAndSChicanes，支援 Ctrl+Z 一鍵撤銷，
    ///    且不自動覆寫儲存場景檔，由使用者檢查後決定是否 Ctrl+S。
    /// 3. 嚴格防浮空「寧缺勿濫」驗證：
    ///    - 執行前呼叫 Physics.SyncTransforms()，一律使用 Physics.RaycastAll(..., QueryTriggerInteraction.Ignore)。
    ///    - S型護欄：中心＋底面四角（5 點）全中同宿主平台且四角落差 <= 0.20m，單側保證保留 >= 1.30m 清晰通道。
    ///    - 會動的雷射門：起點／中點／終點左右兩腳（6 點）全穩踩同宿主平台，前後保留 2.2m 安全邊界。
    ///    - 十字旋轉木頭：僅限傾角 <= 12° 開闊平台，底座中心＋旋轉半徑外圍 4 方位點全有支撐，且旋轉掃掠區 OverlapBox 零撞牆。
    /// </summary>
    public static class SpecialTrapsAndSChicanesPopulator
    {
        private const string RemodelRootName    = "World_ChainedRemodel";
        private const string SpecialRootName    = "AutoSpecialTrapsAndSChicanes";
        private const string ToppledDeckName    = "ToppledFacade_WalkableDeck";
        private const string ZeroFrictionPath   = "Assets/Prefabs/TrapPlatforms/Materials/PhysMat_AntiJumpWall_ZeroFriction.physicMaterial";

        // 安全區、防重疊與地形條件門檻
        private const float SafeZoneClearRadius     = 4.00f; // 距起點／存檔點／SafePad 4.0m 內不生成
        private const float ExistingTrapClearRadius = 4.50f; // 距既有陷阱／護欄 4.5m 內不生成
        private const float EntryExitCleanMargin    = 2.00f; // 平台出入口各保留 2.0m 乾淨起降區
        private const float LaserPatrolEndMargin    = 2.20f; // 會動雷射門巡邏前後安全邊界
        private const float MaxCornerHeightDelta    = 0.20f; // 嚴格多點落地容差 <= 0.20m
        private const float MicroEmbedDepth         = 0.02f; // 底面微嵌入 0.02m 防視覺漏縫

        // 三類特殊障礙門檻
        private const float ChicaneMinLength        = 10.00f;
        private const float ChicaneMinWidth         = 3.50f;
        private const float ChicaneMaxSlopeDeg      = 18.00f;
        private const float ChicaneMinClearLane     = 1.35f; // 單側嚴格保留 >= 1.3m 通道
        private const float ChicaneRowSpacing       = 3.45f; // 3.0m ~ 4.0m 前後間隔

        private const float MovingLaserMinLength    = 7.50f;
        private const float MovingLaserMinWidth     = 3.60f;
        private const float MovingLaserFootHalfX    = 1.85f; // LaserBarrierTrap 兩腳半寬（總寬 3.85m）

        private const float CrossWoodMaxSlopeDeg    = 12.00f;
        private const float CrossWoodSweepRadius    = 2.15f; // CrossWoodTrap 橫臂長 4.2m -> 半徑 2.15m
        private const float CrossWoodMinWidth       = 5.20f;
        private const float CrossWoodMinLength      = 8.50f;
        private const float AntiJumpWallHeight      = 7.00f;

        private static readonly string[] NonWalkableKeywords =
        {
            "Tree", "Leaf", "Leaves", "Grass", "Foliage", "Bush", "Plant", "Flower", "Shrub", "Palm", "Trunk", "Canopy",
            "Prop", "Decor", "Sign", "Lamp", "Pole", "Antenna", "Chimney", "Pipe", "Vent", "Fence",
            "Trap", "Barrier", "Barricade", "AntiJumpWall", "BottomCap", "CheckpointRing", "CheckpointFlag", "FinishRing",
            "Spike", "Mine", "Laser", "RollingLog", "LogSpawner"
        };

        private static readonly string[] IgnoredRootNames =
        {
            "World_2KM", "StartingPlaza_0m", "User_Checkpoints", "OnlyUp_Manager", "OnlyUp_HUD_Canvas",
            "Main Camera", "Directional Light", "Global Volume", "EventSystem", "Player_RagdollTest"
        };

        private class SpecialAssetKit
        {
            public GameObject MovingLaserPrefab;
            public string MovingLaserPath;
            public GameObject RotatingCrossPrefab;
            public string RotatingCrossPath;
            public readonly List<GameObject> ConcreteBarriers = new List<GameObject>();
            public readonly List<string> ConcreteBarrierPaths = new List<string>();
            public PhysicsMaterial ZeroFrictionMat;
        }

        private class WalkableSurface
        {
            public GameObject Root;
            public bool IsManualRoot;
            public Vector3 Center;
            public Vector3 RightAxis;
            public Vector3 UpAxis;
            public Vector3 ForwardAxis;
            public float HalfWidth;
            public float HalfLength;
            public float SlopeAngleDeg;
            public Bounds WorldBounds;
        }

        private class RunStats
        {
            public int PlatformsScanned;
            public int SChicaneGroupsCreated;
            public int SChicaneBarricadesCreated;
            public int SChicaneAntiJumpWallsCreated;
            public int MovingLasersCreated;
            public int RotatingCrossesCreated;

            public int SkippedBySafeZone;
            public int SkippedByExistingTrap;
            public int SkippedByAntiFloatCheck;
            public int SkippedBySweepCollision;
        }

        [MenuItem("Tools/LevelDesign/Populate Special Traps And S-Chicanes", priority = 16)]
        public static void PopulateSpecialTrapsAndSChicanes()
        {
            Scene activeScene = SceneManager.GetActiveScene();
            if (!activeScene.IsValid() || !activeScene.isLoaded)
            {
                Debug.LogError("[SpecialTrapsAndSChicanes] 找不到有效的開啟中場景。");
                return;
            }

            GameObject remodelRoot = FindRootObjectByName(activeScene, RemodelRootName);
            if (remodelRoot == null)
            {
                Debug.LogError($"[SpecialTrapsAndSChicanes] 場景「{activeScene.name}」中找不到 {RemodelRootName}。");
                return;
            }

            // 1. 掃描專案現有 Assets/Prefabs 與 Concrete Barriers
            SpecialAssetKit kit = DiscoverSpecialPrefabs();
            if (kit.MovingLaserPrefab == null && kit.RotatingCrossPrefab == null && kit.ConcreteBarriers.Count == 0)
            {
                Debug.LogError("[SpecialTrapsAndSChicanes] 找不到任何可用的動態陷阱或水泥護欄 Prefab。");
                return;
            }

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Populate Special Traps And S-Chicanes");
            int undoGroup = Undo.GetCurrentGroup();

            var stats = new RunStats();
            var savedChunkStates = new List<(GameObject go, bool wasActive)>();

            try
            {
                // 暫時啟用 World_ChainedRemodel 及其 Chunk 以完整 Raycast，結束後原樣還原
                if (!remodelRoot.activeSelf)
                {
                    savedChunkStates.Add((remodelRoot, false));
                    remodelRoot.SetActive(true);
                }
                for (int i = 0; i < remodelRoot.transform.childCount; i++)
                {
                    GameObject ch = remodelRoot.transform.GetChild(i).gameObject;
                    if (ch != null && !ch.activeSelf && ch.name != SpecialRootName)
                    {
                        savedChunkStates.Add((ch, false));
                        ch.SetActive(true);
                    }
                }

                // 只清空並重建獨立資料夾 AutoSpecialTrapsAndSChicanes，絕不碰任何既有平台或舊陷阱
                Transform oldSpecial = remodelRoot.transform.Find(SpecialRootName);
                if (oldSpecial != null)
                {
                    Undo.DestroyObjectImmediate(oldSpecial.gameObject);
                }

                GameObject specialRoot = new GameObject(SpecialRootName);
                Undo.RegisterCreatedObjectUndo(specialRoot, "Create AutoSpecialTrapsAndSChicanes Folder");
                specialRoot.transform.SetParent(remodelRoot.transform, false);
                specialRoot.transform.localPosition = Vector3.zero;
                specialRoot.transform.localRotation = Quaternion.identity;
                specialRoot.transform.localScale = Vector3.one;

                // 強制同步所有手動調整後的平台 Collider
                Physics.SyncTransforms();

                // 2. 收集安全保護區（起點、1~6 存檔點、SafePad、終點平台半徑 4.0m）與所有既有陷阱（半徑 4.5m）
                List<Vector3> safeCenters = CollectSafeZoneCenters(activeScene);
                List<Bounds> safeBounds = CollectSafeZoneBounds(activeScene);
                List<Vector3> occupiedPositions = CollectExistingTrapAndBarrierPositions(activeScene, specialRoot.transform);

                // 3. 掃描全場景可踩踏平台（含 Chunk_00~05、ToppledFacade_WalkableDeck、根目錄 PfCont* 等手動物件）
                List<WalkableSurface> surfaces = CollectAllWalkableSurfaces(activeScene, remodelRoot, specialRoot.transform);
                surfaces.Sort((a, b) => a.Center.y.CompareTo(b.Center.y));
                stats.PlatformsScanned = surfaces.Count;

                // 4. 依地形節奏分配三類特殊障礙（每塊平台最多配置 1 種主題，不塞太滿、不與舊陷阱打架）
                int themeCycle = 0;
                for (int i = 0; i < surfaces.Count; i++)
                {
                    WalkableSurface surf = surfaces[i];
                    float totalWidth = surf.HalfWidth * 2.0f;
                    float totalLength = surf.HalfLength * 2.0f;

                    // 快速檢查平台中心是否整個落在起點／存檔點保護區內
                    if (IsInAnySafeZone(surf.Center, safeCenters, safeBounds))
                    {
                        stats.SkippedBySafeZone++;
                        continue;
                    }

                    bool canCross = kit.RotatingCrossPrefab != null &&
                                    surf.SlopeAngleDeg <= CrossWoodMaxSlopeDeg &&
                                    totalWidth >= CrossWoodMinWidth &&
                                    totalLength >= CrossWoodMinLength;

                    bool canChicane = kit.ConcreteBarriers.Count > 0 &&
                                      surf.SlopeAngleDeg <= ChicaneMaxSlopeDeg &&
                                      totalLength >= ChicaneMinLength &&
                                      totalWidth >= ChicaneMinWidth;

                    bool canMovingLaser = kit.MovingLaserPrefab != null &&
                                          totalLength >= MovingLaserMinLength &&
                                          totalWidth >= MovingLaserMinWidth;

                    if (!canCross && !canChicane && !canMovingLaser) continue;

                    // 依輪替節奏嘗試配置（優先順序依序輪換：S型障礙 -> 會動雷射門 -> 十字旋轉木頭），
                    // 若首選因 4.5m 防重疊或嚴格防浮空檢查被放棄，則自動退選下一種適合該地形的障礙
                    int primary = themeCycle % 3;
                    bool placedAny = false;

                    for (int attempt = 0; attempt < 3 && !placedAny; attempt++)
                    {
                        int mode = (primary + attempt) % 3;
                        if (mode == 0 && canChicane)
                        {
                            placedAny = TryPopulateSChicaneOnSurface(
                                surf, kit, specialRoot.transform, safeCenters, safeBounds, occupiedPositions, stats);
                        }
                        else if (mode == 1 && canMovingLaser)
                        {
                            placedAny = TryPopulateMovingLaserOnSurface(
                                surf, kit, specialRoot.transform, safeCenters, safeBounds, occupiedPositions, stats, i);
                        }
                        else if (mode == 2 && canCross)
                        {
                            placedAny = TryPopulateRotatingCrossOnSurface(
                                surf, kit, specialRoot.transform, safeCenters, safeBounds, occupiedPositions, stats, i);
                        }
                    }

                    if (placedAny) themeCycle++;
                }

                EditorUtility.SetDirty(specialRoot);
                // 僅標記場景已修改（不直接覆寫存檔，讓使用者檢視後自行 Ctrl+S 或 Ctrl+Z）
                EditorSceneManager.MarkSceneDirty(activeScene);
            }
            finally
            {
                for (int i = savedChunkStates.Count - 1; i >= 0; i--)
                {
                    if (savedChunkStates[i].go != null)
                        savedChunkStates[i].go.SetActive(savedChunkStates[i].wasActive);
                }
                Physics.SyncTransforms();
                Undo.CollapseUndoOperations(undoGroup);
                SceneView.RepaintAll();
            }

            // 5. 輸出 Console 報告（不覆寫場景檔）
            var sb = new StringBuilder();
            sb.AppendLine($"========== [SpecialTrapsAndSChicanes] S型障礙與動態陷阱生成報告（場景：{activeScene.name}）==========");
            sb.AppendLine($"【1. 掃描到的障礙 Prefab】");
            sb.AppendLine($"  • 會動的雷射門：{(kit.MovingLaserPrefab != null ? $"{kit.MovingLaserPrefab.name} ({kit.MovingLaserPath})" : "未找到")}");
            sb.AppendLine($"  • 十字旋轉木頭：{(kit.RotatingCrossPrefab != null ? $"{kit.RotatingCrossPrefab.name} ({kit.RotatingCrossPath})" : "未找到")}");
            sb.AppendLine($"  • S型障礙護欄：共 {kit.ConcreteBarriers.Count} 種（{(kit.ConcreteBarriers.Count > 0 ? string.Join(", ", kit.ConcreteBarriers.ConvertAll(b => b.name)) : "無")}）＋ 7m 零摩擦 AntiJumpWall");
            sb.AppendLine($"【2. 本次成功新增統計（獨立置於 {RemodelRootName}/{SpecialRootName}，支援 Ctrl+Z 一鍵撤銷）】");
            sb.AppendLine($"  ★ S型障礙通道（S-Chicane）：{stats.SChicaneGroupsCreated} 組（共 {stats.SChicaneBarricadesCreated} 座護欄、{stats.SChicaneAntiJumpWallsCreated} 面 7m 零摩擦 AntiJumpWall）");
            sb.AppendLine($"  ★ 會動的雷射門（Moving Laser Gate）：{stats.MovingLasersCreated} 組");
            sb.AppendLine($"  ★ 十字旋轉木頭（Rotating Cross）：{stats.RotatingCrossesCreated} 組");
            sb.AppendLine($"【3. 寧缺勿濫安全跳過統計（共掃描可走平台 {stats.PlatformsScanned} 座）】");
            sb.AppendLine($"  • 因嚴格防浮空／多點落地檢查（<= {MaxCornerHeightDelta:F2}m）安全跳過：{stats.SkippedByAntiFloatCheck} 個點位");
            sb.AppendLine($"  • 因旋轉掃掠區 OverlapBox 撞牆／障礙物安全跳過：{stats.SkippedBySweepCollision} 個點位");
            sb.AppendLine($"  • 因距離既有陷阱 < {ExistingTrapClearRadius:F1}m 安全跳過：{stats.SkippedByExistingTrap} 個點位");
            sb.AppendLine($"  • 因位於起點／存檔點 {SafeZoneClearRadius:F1}m 安全區跳過：{stats.SkippedBySafeZone} 個點位");
            sb.AppendLine("【提醒】本工具未自動覆寫場景檔，且未改動任何現有平台或舊陷阱；檢查滿意後請手動按 Ctrl + S 存檔（或 Ctrl + Z 一鍵復原）。");
            sb.AppendLine("==========================================================================================");
            Debug.Log(sb.ToString());
        }

        // =========================================================================
        // 1. 掃描專案現有動態陷阱與護欄 Prefab
        // =========================================================================

        private static SpecialAssetKit DiscoverSpecialPrefabs()
        {
            var kit = new SpecialAssetKit
            {
                ZeroFrictionMat = AssetDatabase.LoadAssetAtPath<PhysicsMaterial>(ZeroFrictionPath)
            };

            // 搜尋 Assets/Prefabs 尋找會動的雷射門與十字旋轉木頭
            string[] prefabGuids = AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/Prefabs" });
            Array.Sort(prefabGuids, StringComparer.Ordinal);

            for (int i = 0; i < prefabGuids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(prefabGuids[i]);
                if (string.IsNullOrEmpty(path) || path.IndexOf("/_Internal/", StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;

                string fileName = Path.GetFileNameWithoutExtension(path);
                GameObject go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (go == null) continue;

                // 會動的雷射門
                if (kit.MovingLaserPrefab == null &&
                    (fileName.IndexOf("LaserBarrierTrap_Moving", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     fileName.IndexOf("MovingLaser", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     fileName.IndexOf("PatrolLaser", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     fileName.IndexOf("SlidingLaser", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     fileName.IndexOf("LaserGate", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     (go.GetComponent<MovingTrap>() != null && go.GetComponentInChildren<LaserBarrierTrap>(true) != null)))
                {
                    kit.MovingLaserPrefab = go;
                    kit.MovingLaserPath = path;
                }

                // 十字旋轉木頭
                if (kit.RotatingCrossPrefab == null &&
                    (fileName.IndexOf("CrossWood", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     fileName.IndexOf("RotatingCross", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     fileName.IndexOf("CrossLog", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     fileName.IndexOf("Spinner", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     fileName.IndexOf("Sweeper", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    kit.RotatingCrossPrefab = go;
                    kit.RotatingCrossPath = path;
                }
            }

            // 搜尋現有水泥護欄（Concrete Barriers）
            string barrierDir = "Assets/Sector Warzone/Concrete Barriers/Prefabs";
            if (AssetDatabase.IsValidFolder(barrierDir))
            {
                string[] bGuids = AssetDatabase.FindAssets("t:Prefab", new[] { barrierDir });
                Array.Sort(bGuids, StringComparer.Ordinal);
                for (int i = 0; i < bGuids.Length; i++)
                {
                    string path = AssetDatabase.GUIDToAssetPath(bGuids[i]);
                    GameObject go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                    if (go != null)
                    {
                        kit.ConcreteBarriers.Add(go);
                        kit.ConcreteBarrierPaths.Add(path);
                    }
                }
            }

            return kit;
        }

        // =========================================================================
        // 2A. S型障礙通道（S-Chicane）：左擋一半 -> 右擋一半 -> 左擋一半（3~4 組）
        // =========================================================================

        private static bool TryPopulateSChicaneOnSurface(
            WalkableSurface surf,
            SpecialAssetKit kit,
            Transform specialParent,
            List<Vector3> safeCenters,
            List<Bounds> safeBounds,
            List<Vector3> occupiedPositions,
            RunStats stats)
        {
            float usableMinF = -surf.HalfLength + EntryExitCleanMargin;
            float usableMaxF =  surf.HalfLength - EntryExitCleanMargin;
            float usableLen = usableMaxF - usableMinF;
            if (usableLen < ChicaneRowSpacing * 2.0f) return false;

            // 決定 3 組或 4 組（前後間隔 3.0m ~ 4.0m）
            int rowCount = usableLen >= (ChicaneRowSpacing * 3.0f + 0.8f) ? 4 : 3;
            float totalWidth = surf.HalfWidth * 2.0f;

            // 確保單側至少保留 >= 1.35m 清晰通道，絕不把路堵死
            float maxBarricadeWidth = Mathf.Clamp(totalWidth - ChicaneMinClearLane - 0.35f, 1.50f, totalWidth * 0.58f);
            if (maxBarricadeWidth < 1.50f) return false;

            Vector3 flatFwdXZ = FlattenDir(surf.ForwardAxis);
            var tempGroupBarriers = new List<GameObject>();
            var tempGroupPositions = new List<Vector3>();

            // 先建一個子群組方便辨識與復原
            GameObject groupGo = new GameObject($"SChicane_{surf.Root.name}");
            groupGo.transform.SetParent(specialParent, false);
            groupGo.transform.localPosition = Vector3.zero;
            groupGo.transform.localRotation = Quaternion.identity;

            for (int r = 0; r < rowCount; r++)
            {
                float t = rowCount > 1 ? (r / (float)(rowCount - 1)) : 0.5f;
                float fCoord = Mathf.Lerp(usableMinF + 0.4f, usableMaxF - 0.4f, t);

                // 左右交錯：左擋一半 -> 右擋一半 -> 左擋一半
                float sideSign = (r % 2 == 0) ? -1.0f : 1.0f;
                float targetCenterRight = sideSign * (surf.HalfWidth - maxBarricadeWidth * 0.5f - 0.18f);

                Vector3 probePos = surf.Center + surf.ForwardAxis * fCoord + surf.RightAxis * targetCenterRight;

                if (IsInAnySafeZone(probePos, safeCenters, safeBounds))
                {
                    stats.SkippedBySafeZone++;
                    continue;
                }
                if (IsNearAnyPoint(probePos, occupiedPositions, ExistingTrapClearRadius))
                {
                    stats.SkippedByExistingTrap++;
                    continue;
                }

                GameObject barrierPrefab = kit.ConcreteBarriers[r % kit.ConcreteBarriers.Count];
                if (TrySpawnValidatedChicaneBarricade(
                    barrierPrefab, surf, probePos, flatFwdXZ, maxBarricadeWidth,
                    kit.ZeroFrictionMat, groupGo.transform, stats, out GameObject spawnedBarrier))
                {
                    tempGroupBarriers.Add(spawnedBarrier);
                    tempGroupPositions.Add(spawnedBarrier.transform.position);
                }
            }

            // 至少須成功落位 3 組才構成完整 S型蛇行通道，否則整組放棄（「寧缺勿濫」）
            if (tempGroupBarriers.Count < 3)
            {
                UnityEngine.Object.DestroyImmediate(groupGo);
                return false;
            }

            Undo.RegisterCreatedObjectUndo(groupGo, "Create S-Chicane Group");
            for (int i = 0; i < tempGroupPositions.Count; i++)
            {
                occupiedPositions.Add(tempGroupPositions[i]);
            }

            stats.SChicaneGroupsCreated++;
            stats.SChicaneBarricadesCreated += tempGroupBarriers.Count;
            stats.SChicaneAntiJumpWallsCreated += tempGroupBarriers.Count;
            return true;
        }

        private static bool TrySpawnValidatedChicaneBarricade(
            GameObject barrierPrefab,
            WalkableSurface surf,
            Vector3 probeWorld,
            Vector3 flatFwdXZ,
            float targetWidth,
            PhysicsMaterial zeroFrictionMat,
            Transform parent,
            RunStats stats,
            out GameObject spawned)
        {
            spawned = null;

            if (!TryRaycastHostWalkable(probeWorld, surf, out RaycastHit centerHit))
            {
                stats.SkippedByAntiFloatCheck++;
                return false;
            }

            GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(barrierPrefab, parent);
            go.name = $"SChicane_Barricade";

            Vector3 nrm = centerHit.normal.normalized;
            Quaternion alignedRot = Quaternion.FromToRotation(Vector3.up, nrm) * Quaternion.LookRotation(flatFwdXZ, Vector3.up);
            go.transform.SetPositionAndRotation(centerHit.point, alignedRot);
            Physics.SyncTransforms();

            // 測量護欄原始寬度（沿 local X），調整 X 軸縮放使寬度精準等於 targetWidth（高度與厚度不變）
            ComputeLocalFootprintWithoutAntiJumpWall(go.transform, out Vector3 localBase, out float rawHalfW, out float rawHalfL);
            float rawWidth = Mathf.Max(0.2f, rawHalfW * 2.0f);
            float scaleXFactor = Mathf.Clamp(targetWidth / rawWidth, 0.55f, 1.55f);
            Vector3 ls = go.transform.localScale;
            go.transform.localScale = new Vector3(ls.x * scaleXFactor, ls.y, ls.z);
            Physics.SyncTransforms();

            ComputeLocalFootprintWithoutAntiJumpWall(go.transform, out localBase, out float halfW, out float halfL);

            // 將實際 Bounds.min.y 壓平到撞擊表面下 0.02m（防視覺漏縫）
            Vector3 worldBaseOffset = go.transform.TransformVector(localBase);
            go.transform.position = centerHit.point - worldBaseOffset - nrm * MicroEmbedDepth;
            Physics.SyncTransforms();

            // 嚴格五點落地檢查：中心＋底面四角全中同一宿主平台且四角高度落差 <= 0.20m
            Vector3 baseCenterWorld = go.transform.TransformPoint(localBase);
            if (!VerifyFivePointOnHost(
                baseCenterWorld, nrm, go.transform.right.normalized, go.transform.forward.normalized,
                halfW * 0.98f, halfL * 0.98f, surf, ignoreRoot: go.transform))
            {
                UnityEngine.Object.DestroyImmediate(go);
                stats.SkippedByAntiFloatCheck++;
                return false;
            }

            // 掛載 7.0m 高零摩擦 AntiJumpWall 防止玩家直接跳過護欄
            AttachSevenMeterAntiJumpWall(go, zeroFrictionMat);
            spawned = go;
            return true;
        }

        // =========================================================================
        // 2B. 會動的雷射門（Moving Laser Gate）：起點／中點／終點 6 點全落地驗證
        // =========================================================================

        private static bool TryPopulateMovingLaserOnSurface(
            WalkableSurface surf,
            SpecialAssetKit kit,
            Transform specialParent,
            List<Vector3> safeCenters,
            List<Bounds> safeBounds,
            List<Vector3> occupiedPositions,
            RunStats stats,
            int seedIndex)
        {
            if (kit.MovingLaserPrefab == null) return false;

            float totalLen = surf.HalfLength * 2.0f;
            float maxPatrolSpan = totalLen - (LaserPatrolEndMargin * 2.0f);
            if (maxPatrolSpan < 2.4f) return false;

            // 巡邏距離控制在安全範圍（2.4m ~ 8.5m），確保來回移動前後皆保留 2.2m 安全邊界
            float patrolDist = Mathf.Clamp(maxPatrolSpan, 2.4f, 8.5f);
            float halfPatrol = patrolDist * 0.5f;

            Vector3 midProbe = surf.Center;
            Vector3 startProbe = surf.Center - surf.ForwardAxis * halfPatrol;
            Vector3 endProbe = surf.Center + surf.ForwardAxis * halfPatrol;

            // 檢查起點、中點、終點皆不可落入安全區（4.0m）或既有陷阱區（4.5m）
            Vector3[] keyPts = { startProbe, midProbe, endProbe };
            for (int k = 0; k < keyPts.Length; k++)
            {
                if (IsInAnySafeZone(keyPts[k], safeCenters, safeBounds))
                {
                    stats.SkippedBySafeZone++;
                    return false;
                }
                if (IsNearAnyPoint(keyPts[k], occupiedPositions, ExistingTrapClearRadius))
                {
                    stats.SkippedByExistingTrap++;
                    return false;
                }
            }

            // 先對中點發射 Raycast 取得真實表面法線與高度
            if (!TryRaycastHostWalkable(midProbe, surf, out RaycastHit midHit))
            {
                stats.SkippedByAntiFloatCheck++;
                return false;
            }

            Vector3 nrm = midHit.normal.normalized;
            Vector3 flatFwdXZ = FlattenDir(surf.ForwardAxis);
            Quaternion alignedRot = Quaternion.FromToRotation(Vector3.up, nrm) * Quaternion.LookRotation(flatFwdXZ, Vector3.up);
            Vector3 trackFwd = alignedRot * Vector3.forward;
            Vector3 trackRight = alignedRot * Vector3.right;

            // 嚴格 6 點落地驗證：起點、中點、終點三處的「左右兩腳（±1.85m）」共 6 點全部穩穩踩在同一宿主平台上
            float[] trackOffsets = { -halfPatrol, 0f, halfPatrol };
            for (int t = 0; t < trackOffsets.Length; t++)
            {
                Vector3 stationCenter = midHit.point + trackFwd * trackOffsets[t];
                for (int side = -1; side <= 1; side += 2)
                {
                    Vector3 footPt = stationCenter + trackRight * (side * MovingLaserFootHalfX);
                    if (!TryRaycastHostAlongNormal(footPt, nrm, surf, null, out RaycastHit footHit))
                    {
                        stats.SkippedByAntiFloatCheck++;
                        return false;
                    }

                    // 腳點與斜面平面偏差不可超過 0.20m，且法線需與斜面一致
                    float planeDelta = Vector3.Dot(footHit.point - stationCenter, nrm);
                    if (Mathf.Abs(planeDelta) > MaxCornerHeightDelta || Vector3.Dot(footHit.normal.normalized, nrm) < 0.88f)
                    {
                        stats.SkippedByAntiFloatCheck++;
                        return false;
                    }
                }
            }

            // 通過全部 6 點檢驗 -> 生成並壓平貼齊表面（微嵌入 0.02m）
            GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(kit.MovingLaserPrefab, specialParent);
            go.name = $"Special_MovingLaser_{surf.Root.name}";
            go.transform.SetPositionAndRotation(midHit.point, alignedRot);
            Physics.SyncTransforms();

            ComputeLocalFootprintWithoutAntiJumpWall(go.transform, out Vector3 localBase, out _, out _);
            Vector3 worldBaseOffset = go.transform.TransformVector(localBase);
            go.transform.position = midHit.point - worldBaseOffset - nrm * MicroEmbedDepth;
            Physics.SyncTransforms();

            // 設定 MovingTrap 沿走廊前後軸（local Z = Vector3.forward）巡邏，並精準填入安全巡邏距離與錯開相位
            MovingTrap mover = go.GetComponent<MovingTrap>();
            if (mover != null)
            {
                SerializedObject so = new SerializedObject(mover);
                SerializedProperty dirP = so.FindProperty("moveDirection");
                if (dirP != null) dirP.vector3Value = Vector3.forward;
                SerializedProperty distP = so.FindProperty("moveDistance");
                if (distP != null) distP.floatValue = patrolDist;
                SerializedProperty centerP = so.FindProperty("centerOnRoot");
                if (centerP != null) centerP.boolValue = true;
                SerializedProperty speedP = so.FindProperty("moveSpeed");
                if (speedP != null) speedP.floatValue = 2.6f;
                SerializedProperty phaseP = so.FindProperty("phaseOffset");
                if (phaseP != null) phaseP.floatValue = (seedIndex * 0.27f) % 1.0f;
                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(mover);
            }

            Undo.RegisterCreatedObjectUndo(go, "Create Special Moving Laser Gate");
            occupiedPositions.Add(startProbe);
            occupiedPositions.Add(midHit.point);
            occupiedPositions.Add(endProbe);
            stats.MovingLasersCreated++;
            return true;
        }

        // =========================================================================
        // 2C. 十字旋轉木頭（Rotating Cross）：底座＋旋轉外圍 4 方位點支撐 ＋ 掃掠區 OverlapBox 零撞牆
        // =========================================================================

        private static bool TryPopulateRotatingCrossOnSurface(
            WalkableSurface surf,
            SpecialAssetKit kit,
            Transform specialParent,
            List<Vector3> safeCenters,
            List<Bounds> safeBounds,
            List<Vector3> occupiedPositions,
            RunStats stats,
            int seedIndex)
        {
            if (kit.RotatingCrossPrefab == null) return false;
            if (surf.SlopeAngleDeg > CrossWoodMaxSlopeDeg) return false;

            Vector3 probePos = surf.Center;
            if (IsInAnySafeZone(probePos, safeCenters, safeBounds))
            {
                stats.SkippedBySafeZone++;
                return false;
            }
            if (IsNearAnyPoint(probePos, occupiedPositions, ExistingTrapClearRadius))
            {
                stats.SkippedByExistingTrap++;
                return false;
            }

            if (!TryRaycastHostWalkable(probePos, surf, out RaycastHit centerHit))
            {
                stats.SkippedByAntiFloatCheck++;
                return false;
            }

            Vector3 nrm = centerHit.normal.normalized;
            Vector3 flatFwdXZ = FlattenDir(surf.ForwardAxis);
            Quaternion alignedRot = Quaternion.FromToRotation(Vector3.up, nrm) * Quaternion.LookRotation(flatFwdXZ, Vector3.up);
            Vector3 surfRight = alignedRot * Vector3.right;
            Vector3 surfFwd = alignedRot * Vector3.forward;

            // 1. 底座中心＋旋轉半徑外圍 4 個方位點（+X, -X, +Z, -Z）往下皆須有同一實心宿主平台支撐
            Vector3[] perimeterOffsets =
            {
                surfRight * CrossWoodSweepRadius,
                -surfRight * CrossWoodSweepRadius,
                surfFwd * CrossWoodSweepRadius,
                -surfFwd * CrossWoodSweepRadius
            };

            for (int p = 0; p < perimeterOffsets.Length; p++)
            {
                Vector3 perimPt = centerHit.point + perimeterOffsets[p];
                if (!TryRaycastHostAlongNormal(perimPt, nrm, surf, null, out RaycastHit pHit))
                {
                    stats.SkippedByAntiFloatCheck++;
                    return false;
                }
                float delta = Vector3.Dot(pHit.point - centerHit.point, nrm);
                if (Mathf.Abs(delta) > MaxCornerHeightDelta || Vector3.Dot(pHit.normal.normalized, nrm) < 0.88f)
                {
                    stats.SkippedByAntiFloatCheck++;
                    return false;
                }
            }

            // 2. 旋轉掃掠區域 OverlapBox 檢查：確保旋轉半徑內完全不撞周圍牆壁、護欄或其他平台
            Vector3 sweepCenter = centerHit.point + nrm * 1.05f;
            Vector3 sweepHalfExtents = new Vector3(CrossWoodSweepRadius + 0.25f, 0.52f, CrossWoodSweepRadius + 0.25f);
            Collider[] overlapHits = Physics.OverlapBox(sweepCenter, sweepHalfExtents, alignedRot, ~0, QueryTriggerInteraction.Collide);

            for (int i = 0; i < overlapHits.Length; i++)
            {
                Collider col = overlapHits[i];
                if (col == null) continue;
                // 忽略自己正下方當作地板的 ToppledFacade_WalkableDeck（高度在 y=0 以下，但若稍微擦到宿主斜坡底面則忽略，只攔截牆壁／護欄／其他物件）
                if (col.transform.IsChildOf(surf.Root.transform))
                {
                    if (col.gameObject.name == ToppledDeckName || col.bounds.max.y <= centerHit.point.y + 0.35f)
                        continue;
                }
                stats.SkippedBySweepCollision++;
                return false;
            }

            // 3. 全部檢驗通過 -> 生成並將實際 Bounds.min.y 壓平貼齊表面（微嵌入 0.02m）
            GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(kit.RotatingCrossPrefab, specialParent);
            go.name = $"Special_RotatingCross_{surf.Root.name}";
            go.transform.SetPositionAndRotation(centerHit.point, alignedRot);
            Physics.SyncTransforms();

            ComputeLocalFootprintWithoutAntiJumpWall(go.transform, out Vector3 localBase, out _, out _);
            Vector3 worldBaseOffset = go.transform.TransformVector(localBase);
            go.transform.position = centerHit.point - worldBaseOffset - nrm * MicroEmbedDepth;
            Physics.SyncTransforms();

            // 微調旋轉方向與相位錯開，保留原本已調好的擊飛與布娃娃力道不變
            RotatingTrap rotComp = go.GetComponent<RotatingTrap>();
            if (rotComp != null)
            {
                SerializedObject so = new SerializedObject(rotComp);
                SerializedProperty speedP = so.FindProperty("rotationSpeed");
                if (speedP != null) speedP.floatValue = (seedIndex % 2 == 0) ? 72f : -72f;
                SerializedProperty phaseP = so.FindProperty("phaseOffset");
                if (phaseP != null) phaseP.floatValue = (seedIndex * 0.6f) % 4.0f;
                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(rotComp);
            }

            Undo.RegisterCreatedObjectUndo(go, "Create Special Rotating Cross");
            occupiedPositions.Add(centerHit.point);
            stats.RotatingCrossesCreated++;
            return true;
        }

        // =========================================================================
        // 嚴格防浮空多點落地與 Raycast 輔助
        // =========================================================================

        private static bool VerifyFivePointOnHost(
            Vector3 baseCenterWorld,
            Vector3 surfaceNormal,
            Vector3 rightAxis,
            Vector3 fwdAxis,
            float halfW,
            float halfL,
            WalkableSurface hostSurf,
            Transform ignoreRoot)
        {
            Vector3 nrm = surfaceNormal.sqrMagnitude > 0.01f ? surfaceNormal.normalized : Vector3.up;
            if (!TryRaycastHostAlongNormal(baseCenterWorld, nrm, hostSurf, ignoreRoot, out RaycastHit cHit))
                return false;

            float minDelta = 0f, maxDelta = 0f;
            for (int sx = -1; sx <= 1; sx += 2)
            {
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Vector3 cornerPt = baseCenterWorld + rightAxis * (sx * halfW) + fwdAxis * (sz * halfL);
                    if (!TryRaycastHostAlongNormal(cornerPt, nrm, hostSurf, ignoreRoot, out RaycastHit kHit))
                        return false;

                    float delta = Vector3.Dot(kHit.point - cHit.point, nrm);
                    if (Mathf.Abs(delta) > MaxCornerHeightDelta) return false;
                    if (Vector3.Dot(kHit.normal.normalized, nrm) < 0.88f) return false;
                    if (delta < minDelta) minDelta = delta;
                    if (delta > maxDelta) maxDelta = delta;
                }
            }

            return (maxDelta - minDelta) <= MaxCornerHeightDelta;
        }

        private static bool TryRaycastHostWalkable(Vector3 probeWorld, WalkableSurface hostSurf, out RaycastHit bestHit)
        {
            bestHit = default;
            if (hostSurf == null || hostSurf.Root == null) return false;

            Vector3 origin = new Vector3(probeWorld.x, hostSurf.WorldBounds.max.y + 3.0f, probeWorld.z);
            float rayLen = hostSurf.WorldBounds.size.y + 6.5f;
            RaycastHit[] hits = Physics.RaycastAll(origin, Vector3.down, rayLen, ~0, QueryTriggerInteraction.Ignore);

            bool found = false;
            float bestYDiff = float.MaxValue;
            for (int i = 0; i < hits.Length; i++)
            {
                RaycastHit h = hits[i];
                if (!IsValidHostHit(h, hostSurf, null)) continue;

                float yDiff = Mathf.Abs(h.point.y - probeWorld.y);
                if (yDiff < bestYDiff)
                {
                    bestYDiff = yDiff;
                    bestHit = h;
                    found = true;
                }
            }
            return found;
        }

        private static bool TryRaycastHostAlongNormal(
            Vector3 pointWorld,
            Vector3 surfaceNormal,
            WalkableSurface hostSurf,
            Transform ignoreRoot,
            out RaycastHit bestHit)
        {
            bestHit = default;
            if (hostSurf == null || hostSurf.Root == null) return false;

            Vector3 nrm = surfaceNormal.sqrMagnitude > 0.01f ? surfaceNormal.normalized : Vector3.up;
            RaycastHit[] hits = Physics.RaycastAll(pointWorld + nrm * 1.25f, -nrm, 2.65f, ~0, QueryTriggerInteraction.Ignore);

            bool found = false;
            float bestDist = float.MaxValue;
            for (int i = 0; i < hits.Length; i++)
            {
                RaycastHit h = hits[i];
                if (!IsValidHostHit(h, hostSurf, ignoreRoot)) continue;

                if (h.distance < bestDist)
                {
                    bestDist = h.distance;
                    bestHit = h;
                    found = true;
                }
            }
            return found;
        }

        private static bool IsValidHostHit(RaycastHit h, WalkableSurface hostSurf, Transform ignoreRoot)
        {
            if (h.collider == null || h.collider.isTrigger) return false;
            if (ignoreRoot != null && h.transform.IsChildOf(ignoreRoot)) return false;
            if (h.normal.y < 0.55f) return false;
            if (!h.transform.IsChildOf(hostSurf.Root.transform)) return false;
            return IsTrueWalkableStructuralCollider(h.collider, hostSurf.Root.transform);
        }

        private static void AttachSevenMeterAntiJumpWall(GameObject barrierGo, PhysicsMaterial zeroFrictionMat)
        {
            if (barrierGo == null) return;
            ComputeLocalFootprintWithoutAntiJumpWall(barrierGo.transform, out Vector3 localBase, out float halfW, out float halfL);

            GameObject wall = new GameObject("AntiJumpWall_SChicane7m");
            wall.transform.SetParent(barrierGo.transform, false);
            wall.layer = 0;

            float lossyY = Mathf.Max(0.05f, Mathf.Abs(barrierGo.transform.lossyScale.y));
            float localWallHeight = AntiJumpWallHeight / lossyY;

            wall.transform.localPosition = new Vector3(localBase.x, localBase.y + localWallHeight * 0.5f, localBase.z);
            wall.transform.localRotation = Quaternion.identity;
            wall.transform.localScale = Vector3.one;

            BoxCollider col = wall.AddComponent<BoxCollider>();
            col.size = new Vector3(Mathf.Max(0.4f, halfW * 2.0f), localWallHeight, Mathf.Max(0.25f, halfL * 2.0f));
            col.isTrigger = false;
            if (zeroFrictionMat != null) col.sharedMaterial = zeroFrictionMat;
        }

        // =========================================================================
        // 平台掃描、安全區、既有陷阱收集與共用輔助
        // =========================================================================

        private static List<WalkableSurface> CollectAllWalkableSurfaces(Scene scene, GameObject remodelRoot, Transform specialRoot)
        {
            var list = new List<WalkableSurface>();
            var visited = new HashSet<GameObject>();

            CollectInRemodelRecursive(remodelRoot.transform, specialRoot, visited, list);

            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (root == null || !root.activeInHierarchy) continue;
                if (root == remodelRoot || IsIgnoredRootName(root.name)) continue;
                if (root.GetComponent<Camera>() != null || root.GetComponent<Light>() != null || root.GetComponent<Canvas>() != null) continue;
                if (root.GetComponent<TrapBase>() != null || root.GetComponent<RollingLogSpawner>() != null) continue;
                if (root.GetComponent<CheckpointZone>() != null || root.GetComponent<FinishZone>() != null) continue;

                CollectManualRootRecursive(root.transform, visited, list);
            }

            return list;
        }

        private static void CollectInRemodelRecursive(
            Transform current,
            Transform specialRoot,
            HashSet<GameObject> visited,
            List<WalkableSurface> list)
        {
            for (int i = 0; i < current.childCount; i++)
            {
                Transform child = current.GetChild(i);
                if (child == null || child == specialRoot) continue;
                GameObject go = child.gameObject;
                string n = go.name;

                if (n == "Traps" || n == "Props" || n == "SideDecor" || n == "AutoPopulatedTraps" ||
                    n == SpecialRootName || n == "World_KillZone")
                {
                    continue;
                }
                if (n.StartsWith("CheckpointRing", StringComparison.OrdinalIgnoreCase) ||
                    n.StartsWith("FinishRing", StringComparison.OrdinalIgnoreCase) ||
                    n.IndexOf("SafePad", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n == "Finish_Platform" || n == "StartingPlaza_0m" ||
                    n.StartsWith("TwinWide_", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (n.StartsWith("Chunk_", StringComparison.OrdinalIgnoreCase))
                {
                    CollectInRemodelRecursive(child, specialRoot, visited, list);
                    continue;
                }

                if (visited.Add(go) && TryAnalyzeWalkableSurface(go, isManualRoot: false, out WalkableSurface surf))
                {
                    list.Add(surf);
                }
            }
        }

        private static void CollectManualRootRecursive(Transform current, HashSet<GameObject> visited, List<WalkableSurface> list)
        {
            if (current == null || !current.gameObject.activeInHierarchy) return;
            GameObject go = current.gameObject;
            string n = go.name;

            if (go.GetComponent<TrapBase>() != null || go.GetComponent<RollingLogSpawner>() != null ||
                go.GetComponent<CheckpointZone>() != null || go.GetComponent<FinishZone>() != null)
            {
                return;
            }

            bool isFolder = go.GetComponent<Collider>() == null &&
                            go.GetComponent<Renderer>() == null &&
                            !PrefabUtility.IsAnyPrefabInstanceRoot(go) &&
                            n.IndexOf("PfCont", StringComparison.OrdinalIgnoreCase) < 0 &&
                            current.childCount > 0;

            if (isFolder)
            {
                for (int i = 0; i < current.childCount; i++)
                    CollectManualRootRecursive(current.GetChild(i), visited, list);
                return;
            }

            if (visited.Add(go) && TryAnalyzeWalkableSurface(go, isManualRoot: true, out WalkableSurface surf))
            {
                if (surf.HalfWidth * 2.0f >= 2.0f && surf.HalfLength * 2.0f >= 5.0f)
                {
                    list.Add(surf);
                }
            }
        }

        private static bool TryAnalyzeWalkableSurface(GameObject go, bool isManualRoot, out WalkableSurface surf)
        {
            surf = null;
            if (go == null) return false;

            Collider[] allCols = go.GetComponentsInChildren<Collider>(false);
            var walkCols = new List<Collider>();
            Bounds combined = default;
            bool hasBounds = false;
            BoxCollider toppledDeck = null;

            for (int i = 0; i < allCols.Length; i++)
            {
                Collider c = allCols[i];
                if (!IsTrueWalkableStructuralCollider(c, go.transform)) continue;
                walkCols.Add(c);
                if (c.gameObject.name == ToppledDeckName && c is BoxCollider bc) toppledDeck = bc;
                if (!hasBounds) { combined = c.bounds; hasBounds = true; }
                else combined.Encapsulate(c.bounds);
            }

            if (!hasBounds || walkCols.Count == 0) return false;

            if (toppledDeck != null)
            {
                Transform dt = toppledDeck.transform;
                Vector3 ls = dt.lossyScale;
                float hx = Mathf.Abs(toppledDeck.size.x * ls.x) * 0.5f;
                float hz = Mathf.Abs(toppledDeck.size.z * ls.z) * 0.5f;

                Vector3 topCenter = dt.TransformPoint(toppledDeck.center + new Vector3(0f, toppledDeck.size.y * 0.5f, 0f));
                Vector3 fwd = dt.forward.normalized;
                Vector3 right = dt.right.normalized;
                Vector3 up = dt.up.normalized;
                if (fwd.y < -0.02f) { fwd = -fwd; right = -right; }

                surf = new WalkableSurface
                {
                    Root = go,
                    IsManualRoot = isManualRoot,
                    Center = topCenter,
                    RightAxis = right,
                    UpAxis = up,
                    ForwardAxis = fwd,
                    HalfWidth = hx,
                    HalfLength = hz,
                    SlopeAngleDeg = Vector3.Angle(up, Vector3.up),
                    WorldBounds = combined
                };
                return true;
            }

            Transform slopeChild = go.transform.Find("SlopeSurface");
            if (slopeChild != null)
            {
                Vector3 fwd = slopeChild.forward.normalized;
                Vector3 right = slopeChild.right.normalized;
                Vector3 up = slopeChild.up.normalized;
                if (fwd.y < -0.02f) { fwd = -fwd; right = -right; }

                float hx = Mathf.Abs(slopeChild.lossyScale.x) * 0.5f;
                float hy = Mathf.Abs(slopeChild.lossyScale.y) * 0.5f;
                float hz = Mathf.Abs(slopeChild.lossyScale.z) * 0.5f;

                surf = new WalkableSurface
                {
                    Root = go,
                    IsManualRoot = isManualRoot,
                    Center = slopeChild.position + up * hy,
                    RightAxis = right,
                    UpAxis = up,
                    ForwardAxis = fwd,
                    HalfWidth = hx,
                    HalfLength = hz,
                    SlopeAngleDeg = Vector3.Angle(up, Vector3.up),
                    WorldBounds = combined
                };
                return true;
            }

            Transform frameTr = go.transform;
            for (int i = 0; i < go.transform.childCount; i++)
            {
                Transform c = go.transform.GetChild(i);
                if (c != null && (c.name.IndexOf("Tilted", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                  c.name.IndexOf("Carriage", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    frameTr = c;
                    break;
                }
            }

            Vector3 axX = frameTr.right.normalized;
            Vector3 axY = frameTr.up.normalized;
            Vector3 axZ = frameTr.forward.normalized;

            float minX = float.PositiveInfinity, maxX = float.NegativeInfinity;
            float minY = float.PositiveInfinity, maxY = float.NegativeInfinity;
            float minZ = float.PositiveInfinity, maxZ = float.NegativeInfinity;

            for (int i = 0; i < walkCols.Count; i++)
            {
                Bounds b = walkCols[i].bounds;
                Vector3 c = b.center;
                Vector3 e = b.extents;
                for (int sx = -1; sx <= 1; sx += 2)
                for (int sy = -1; sy <= 1; sy += 2)
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Vector3 p = c + new Vector3(e.x * sx, e.y * sy, e.z * sz);
                    float px = Vector3.Dot(p, axX);
                    float py = Vector3.Dot(p, axY);
                    float pz = Vector3.Dot(p, axZ);
                    if (px < minX) minX = px; if (px > maxX) maxX = px;
                    if (py < minY) minY = py; if (py > maxY) maxY = py;
                    if (pz < minZ) minZ = pz; if (pz > maxZ) maxZ = pz;
                }
            }

            float spanX = maxX - minX;
            float spanZ = maxZ - minZ;

            Vector3 fwdAxis = axZ;
            Vector3 rightAxis = axX;
            float halfL = spanZ * 0.5f;
            float halfW = spanX * 0.5f;
            if (spanX > spanZ * 1.15f)
            {
                fwdAxis = axX;
                rightAxis = -axZ;
                halfL = spanX * 0.5f;
                halfW = spanZ * 0.5f;
            }
            if (fwdAxis.y < -0.02f) { fwdAxis = -fwdAxis; rightAxis = -rightAxis; }

            Vector3 computedTopCenter = axX * ((minX + maxX) * 0.5f) + axY * maxY + axZ * ((minZ + maxZ) * 0.5f);

            surf = new WalkableSurface
            {
                Root = go,
                IsManualRoot = isManualRoot,
                Center = computedTopCenter,
                RightAxis = rightAxis,
                UpAxis = axY,
                ForwardAxis = fwdAxis,
                HalfWidth = halfW,
                HalfLength = halfL,
                SlopeAngleDeg = Vector3.Angle(axY, Vector3.up),
                WorldBounds = combined
            };
            return true;
        }

        private static List<Vector3> CollectSafeZoneCenters(Scene scene)
        {
            var list = new List<Vector3>();
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (root == null) continue;
                foreach (CheckpointZone cp in root.GetComponentsInChildren<CheckpointZone>(true))
                    if (cp != null) list.Add(cp.transform.position);
                foreach (FinishZone fz in root.GetComponentsInChildren<FinishZone>(true))
                    if (fz != null) list.Add(fz.transform.position);
            }
            return list;
        }

        private static List<Bounds> CollectSafeZoneBounds(Scene scene)
        {
            var list = new List<Bounds>();
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (root == null) continue;
                foreach (Transform tr in root.GetComponentsInChildren<Transform>(true))
                {
                    if (tr == null) continue;
                    string n = tr.name;
                    if (n == "StartingPlaza_0m" || n == "Finish_Platform" ||
                        n.IndexOf("SafePad", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        Bounds b = ComputeColliderBounds(tr.gameObject);
                        b.Expand(new Vector3(SafeZoneClearRadius * 2.0f, 7.0f, SafeZoneClearRadius * 2.0f));
                        list.Add(b);
                    }
                }
            }
            return list;
        }

        private static List<Vector3> CollectExistingTrapAndBarrierPositions(Scene scene, Transform ignoreRoot)
        {
            var list = new List<Vector3>();
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (root == null) continue;
                foreach (TrapBase tb in root.GetComponentsInChildren<TrapBase>(true))
                    if (tb != null && (ignoreRoot == null || !tb.transform.IsChildOf(ignoreRoot))) list.Add(tb.transform.position);
                foreach (RollingLogSpawner sp in root.GetComponentsInChildren<RollingLogSpawner>(true))
                    if (sp != null && (ignoreRoot == null || !sp.transform.IsChildOf(ignoreRoot))) list.Add(sp.transform.position);
                foreach (MovingTrap mt in root.GetComponentsInChildren<MovingTrap>(true))
                    if (mt != null && (ignoreRoot == null || !mt.transform.IsChildOf(ignoreRoot))) list.Add(mt.transform.position);
                foreach (Transform tr in root.GetComponentsInChildren<Transform>(true))
                {
                    if (tr == null || (ignoreRoot != null && tr.IsChildOf(ignoreRoot))) continue;
                    if (tr.name.IndexOf("ChokeBarricade", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        tr.name.IndexOf("ConcreteBarrier", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        tr.name.IndexOf("Concrete Barrier", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        list.Add(tr.position);
                    }
                }
            }
            return list;
        }

        private static bool IsInAnySafeZone(Vector3 pos, List<Vector3> centers, List<Bounds> boundsList)
        {
            float rSqr = SafeZoneClearRadius * SafeZoneClearRadius;
            for (int i = 0; i < centers.Count; i++)
                if ((pos - centers[i]).sqrMagnitude <= rSqr) return true;
            for (int i = 0; i < boundsList.Count; i++)
                if (boundsList[i].Contains(pos)) return true;
            return false;
        }

        private static bool IsNearAnyPoint(Vector3 pos, List<Vector3> pts, float radius)
        {
            float rSqr = radius * radius;
            for (int i = 0; i < pts.Count; i++)
                if ((pos - pts[i]).sqrMagnitude <= rSqr) return true;
            return false;
        }

        private static bool IsTrueWalkableStructuralCollider(Collider col, Transform platformRoot)
        {
            if (col == null || !col.enabled || col.isTrigger) return false;
            if (col.gameObject.name == ToppledDeckName) return true;

            if (col.GetComponentInParent<TrapBase>() != null ||
                col.GetComponentInParent<RollingLogSpawner>() != null ||
                col.GetComponentInParent<MovingTrap>() != null ||
                col.GetComponentInParent<RotatingTrap>() != null ||
                col.GetComponentInParent<CheckpointZone>() != null ||
                col.GetComponentInParent<FinishZone>() != null)
            {
                return false;
            }

            Transform cur = col.transform;
            while (cur != null && cur != platformRoot)
            {
                string n = cur.name;
                for (int k = 0; k < NonWalkableKeywords.Length; k++)
                {
                    if (n.IndexOf(NonWalkableKeywords[k], StringComparison.OrdinalIgnoreCase) >= 0)
                        return false;
                }
                cur = cur.parent;
            }
            return true;
        }

        private static void ComputeLocalFootprintWithoutAntiJumpWall(
            Transform tr,
            out Vector3 localBaseOffset,
            out float halfW,
            out float halfL)
        {
            Matrix4x4 worldToLocal = tr.worldToLocalMatrix;
            bool hasBounds = false;
            Bounds lb = default;

            Renderer[] rends = tr.GetComponentsInChildren<Renderer>(false);
            for (int i = 0; i < rends.Length; i++)
            {
                if (rends[i] == null || rends[i].gameObject.name.StartsWith("AntiJumpWall", StringComparison.OrdinalIgnoreCase)) continue;
                EncapsulateInLocal(rends[i].bounds, worldToLocal, ref lb, ref hasBounds);
            }

            Collider[] cols = tr.GetComponentsInChildren<Collider>(false);
            for (int i = 0; i < cols.Length; i++)
            {
                if (cols[i] == null || cols[i].gameObject.name.StartsWith("AntiJumpWall", StringComparison.OrdinalIgnoreCase)) continue;
                EncapsulateInLocal(cols[i].bounds, worldToLocal, ref lb, ref hasBounds);
            }

            if (!hasBounds)
            {
                localBaseOffset = Vector3.zero;
                halfW = 0.40f;
                halfL = 0.40f;
                return;
            }

            localBaseOffset = new Vector3(lb.center.x, lb.min.y, lb.center.z);
            halfW = Mathf.Max(0.15f, lb.extents.x);
            halfL = Mathf.Max(0.15f, lb.extents.z);
        }

        private static void EncapsulateInLocal(Bounds wb, Matrix4x4 worldToLocal, ref Bounds lb, ref bool hasBounds)
        {
            Vector3 c = wb.center;
            Vector3 e = wb.extents;
            for (int sx = -1; sx <= 1; sx += 2)
            for (int sy = -1; sy <= 1; sy += 2)
            for (int sz = -1; sz <= 1; sz += 2)
            {
                Vector3 lp = worldToLocal.MultiplyPoint3x4(c + new Vector3(e.x * sx, e.y * sy, e.z * sz));
                if (!hasBounds) { lb = new Bounds(lp, Vector3.zero); hasBounds = true; }
                else lb.Encapsulate(lp);
            }
        }

        private static Bounds ComputeColliderBounds(GameObject go)
        {
            Collider[] cols = go.GetComponentsInChildren<Collider>(true);
            bool has = false;
            Bounds b = default;
            for (int i = 0; i < cols.Length; i++)
            {
                if (cols[i] == null || cols[i].isTrigger) continue;
                if (!has) { b = cols[i].bounds; has = true; }
                else b.Encapsulate(cols[i].bounds);
            }
            return has ? b : new Bounds(go.transform.position, Vector3.one * 2.0f);
        }

        private static bool IsIgnoredRootName(string name)
        {
            for (int i = 0; i < IgnoredRootNames.Length; i++)
                if (string.Equals(name, IgnoredRootNames[i], StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        private static Vector3 FlattenDir(Vector3 v)
        {
            v.y = 0f;
            return v.sqrMagnitude > 0.0001f ? v.normalized : Vector3.forward;
        }

        private static GameObject FindRootObjectByName(Scene scene, string name)
        {
            foreach (GameObject root in scene.GetRootGameObjects())
                if (root != null && root.name == name) return root;
            return null;
        }
    }
}
