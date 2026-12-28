using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using ParkourTraps.Traps;

namespace OnlyUp.EditorTools
{
    /// <summary>
    /// 在目前手動調整好的版型上補充陷阱工具（選單：Tools/LevelDesign/Populate Traps On Current Layout）：
    /// 1. 嚴禁移動、旋轉、縮放或刪除任何現有平台與手動擺放的物件（含既有陷阱）。
    /// 2. 掃描 World_ChainedRemodel 底下所有層級（ToppledFacade_WalkableDeck / TiltedRamp / Container / Subway / Chunk_00~05）
    ///    以及場景根目錄下手動新增的可走平台（如 PfCont* 貨櫃等）。
    /// 3. 依地形自動搭配已調好擊飛力道的現有陷阱 Prefab（不改動任何擊飛數值）：
    ///    - 長斜坡／放倒大樓斜面：高點優先擺放 RollingLogSpawner（限寬），中段每隔 6~10m 配置 LaserBarrierTrap_Timed 與 FloorSpikeTrap。
    ///    - 平頂平台／車廂／手動貨櫃：配置 Zig-Zag LandmineTrap_Delayed 或正面 FloorSpikeTrap（寬平台兩側補 ChokeBarricade + 7m 零摩擦 AntiJumpWall）。
    /// 4. 嚴格執行 Physics.SyncTransforms()、五點落地檢查（四角高度落差 <= 0.25m）、3.5m 現有陷阱防疊加、
    ///    起點／存檔點 3.5m 安全區與平台出入口各 1.9m 乾淨起落區；所有新陷阱統一置於 World_ChainedRemodel/AutoPopulatedTraps 並支援 Ctrl+Z 一鍵撤銷。
    /// </summary>
    public static class CurrentLayoutTrapPopulator
    {
        private const string RemodelRootName    = "World_ChainedRemodel";
        private const string PopulatedRootName  = "AutoPopulatedTraps";
        private const string ToppledDeckName    = "ToppledFacade_WalkableDeck";

        // 既定已調好擊飛力道的陷阱與護欄 Prefab 路徑（嚴禁改動其擊飛數值）
        private const string PrefabLandmineDelayed  = "Assets/Prefabs/Traps/LandmineTrap_Delayed.prefab";
        private const string PrefabFloorSpikeA      = "Assets/Prefabs/Traps/FloorSpikeTrap_A.prefab";
        private const string PrefabFloorSpikeB      = "Assets/Prefabs/Traps/FloorSpikeTrap_B.prefab";
        private const string PrefabLaserTimed       = "Assets/Prefabs/Traps/LaserBarrierTrap_Timed.prefab";
        private const string PrefabRollingLogSpawn  = "Assets/Prefabs/Traps/RollingLogSpawner.prefab";
        private const string PrefabConcreteBarrier1 = "Assets/Sector Warzone/Concrete Barriers/Prefabs/PRE_Concrete Barrier_1.prefab";
        private const string PrefabConcreteBarrier2 = "Assets/Sector Warzone/Concrete Barriers/Prefabs/PRE_Concrete Barrier_2.prefab";
        private const string ZeroFrictionPhysMatPath = "Assets/Prefabs/TrapPlatforms/Materials/PhysMat_AntiJumpWall_ZeroFriction.physicMaterial";

        // 節奏、密度與安全區參數
        private const float ExistingTrapClearRadius = 3.50f; // 半徑 3.5m 內有現存陷阱則不重疊生成
        private const float SafeZoneClearRadius     = 3.50f; // 距離起點／存檔點／SafePad 半徑 3.5m 內嚴禁生成
        private const float EntryExitCleanMargin    = 1.90f; // 每塊平台入口與出口各保留 1.9m 乾淨起跳／落腳區
        private const float SlopeStationSpacing     = 7.80f; // 長斜坡陷阱間距（6m~10m）
        private const float FlatStationSpacing      = 5.60f; // 平頂／貨櫃／車廂陷阱間距
        private const float MaxCornerHeightDelta    = 0.25f; // 五點落地檢查：四角相對中心高度落差上限（防跨屋頂稜線）
        private const float MicroEmbedDepth         = 0.02f; // 貼地微嵌入 0.02m 防漏縫
        private const float RollingLogClearance     = 0.15f; // 滾木生成器離地＝半徑 + 0.15m
        private const float AntiJumpWallHeight      = 7.00f;

        private static readonly string[] NonWalkableKeywords =
        {
            "Tree", "Leaf", "Leaves", "Grass", "Foliage", "Bush", "Plant", "Flower", "Shrub", "Palm", "Trunk", "Canopy",
            "Prop", "Decor", "Sign", "Lamp", "Pole", "Antenna", "Chimney", "Pipe", "Vent", "Fence",
            "Trap", "Barrier", "Barricade", "AntiJumpWall", "BottomCap", "CheckpointRing", "CheckpointFlag", "FinishRing",
            "Spike", "Mine", "Laser", "RollingLog", "LogSpawner"
        };

        private static readonly string[] IgnoredRootObjectNames =
        {
            "World_2KM", "StartingPlaza_0m", "User_Checkpoints", "OnlyUp_Manager", "OnlyUp_HUD_Canvas",
            "Main Camera", "Directional Light", "Global Volume", "EventSystem", "Player_RagdollTest"
        };

        private class TrapAssetKit
        {
            public GameObject LandmineDelayed;
            public GameObject FloorSpikeA;
            public GameObject FloorSpikeB;
            public GameObject LaserTimed;
            public GameObject RollingLogSpawner;
            public GameObject ConcreteBarrierA;
            public GameObject ConcreteBarrierB;
            public PhysicsMaterial ZeroFrictionMat;
        }

        private class SurfaceTarget
        {
            public GameObject Root;
            public bool IsManualRootPlatform;
            public bool IsSlope;
            public Vector3 Center;
            public Vector3 RightAxis;
            public Vector3 UpAxis;
            public Vector3 ForwardAxis; // 沿行走方向（斜坡為低點 -> 高點）
            public float HalfWidth;
            public float HalfLength;
            public float MinY;
            public float MaxY;
            public Bounds WorldBounds;
            public List<Collider> WalkableColliders = new List<Collider>();
        }

        private class PopulateStats
        {
            public int PlatformsScannedTotal;
            public int PlatformsInWorldRemodel;
            public int PlatformsManualAtRoot;
            public int SlopesCount;
            public int FlatsCount;

            public int SpawnedRollingLogSpawners;
            public int SpawnedLasers;
            public int SpawnedFloorSpikes;
            public int SpawnedLandmines;
            public int SpawnedBarricades;
            public int SpawnedAntiJumpWalls;

            public int SkippedByExistingTrapRadius;
            public int SkippedBySafeZone;
            public int SkippedByFivePointCheck;

            public int TotalSpawnedTraps =>
                SpawnedRollingLogSpawners + SpawnedLasers + SpawnedFloorSpikes + SpawnedLandmines + SpawnedBarricades;
        }

        [MenuItem("Tools/LevelDesign/Populate Traps On Current Layout", priority = 15)]
        public static void PopulateTrapsOnCurrentLayout()
        {
            Scene activeScene = SceneManager.GetActiveScene();
            if (!activeScene.IsValid() || !activeScene.isLoaded)
            {
                Debug.LogError("[CurrentLayoutTrapPopulator] 找不到有效的開啟中場景。");
                return;
            }

            GameObject remodelRoot = FindRootObjectByName(activeScene, RemodelRootName);
            if (remodelRoot == null)
            {
                Debug.LogError($"[CurrentLayoutTrapPopulator] 場景「{activeScene.name}」中找不到 {RemodelRootName}。");
                return;
            }

            TrapAssetKit kit = LoadTrapAssetKit();
            if (kit.LandmineDelayed == null && kit.FloorSpikeA == null && kit.LaserTimed == null && kit.RollingLogSpawner == null)
            {
                Debug.LogError("[CurrentLayoutTrapPopulator] 找不到任何可用的陷阱 Prefab（Assets/Prefabs/Traps/）。");
                return;
            }

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Populate Traps On Current Layout");
            int undoGroup = Undo.GetCurrentGroup();

            var stats = new PopulateStats();
            var savedActiveStates = new List<(GameObject go, bool wasActive)>();

            try
            {
                // 暫時啟用 World_ChainedRemodel 及其 Chunk 以便完整 Raycast，結束時原樣還原
                if (!remodelRoot.activeSelf)
                {
                    savedActiveStates.Add((remodelRoot, false));
                    remodelRoot.SetActive(true);
                }
                for (int i = 0; i < remodelRoot.transform.childCount; i++)
                {
                    GameObject ch = remodelRoot.transform.GetChild(i).gameObject;
                    if (ch != null && !ch.activeSelf && ch.name != PopulatedRootName)
                    {
                        savedActiveStates.Add((ch, false));
                        ch.SetActive(true);
                    }
                }

                // 若再次執行，先清空舊的 AutoPopulatedTraps 資料夾（不動任何手動與既有陷阱）
                Transform oldPopulated = remodelRoot.transform.Find(PopulatedRootName);
                if (oldPopulated != null)
                {
                    Undo.DestroyObjectImmediate(oldPopulated.gameObject);
                }

                GameObject populatedRoot = new GameObject(PopulatedRootName);
                Undo.RegisterCreatedObjectUndo(populatedRoot, "Create AutoPopulatedTraps Folder");
                populatedRoot.transform.SetParent(remodelRoot.transform, false);
                populatedRoot.transform.localPosition = Vector3.zero;
                populatedRoot.transform.localRotation = Quaternion.identity;
                populatedRoot.transform.localScale = Vector3.one;

                // 強制同步最新手動調整後的平台 Collider
                Physics.SyncTransforms();

                // 1. 收集所有安全保護區（起點、1~6 號存檔點、SafePad、終點平台）
                List<Bounds> safeExclusionBounds = CollectSafeZoneBounds(activeScene);
                List<Vector3> safeExclusionCenters = CollectSafeZoneCenters(activeScene);

                // 2. 收集場景中所有既有陷阱與滾木生成器位置（用於半徑 3.5m 防疊加）
                List<Vector3> occupiedTrapPositions = CollectExistingTrapPositions(activeScene, populatedRoot.transform);
                List<Vector3> existingSpawnerPositions = CollectExistingLogSpawnerPositions(activeScene, populatedRoot.transform);

                // 3. 掃描全場景所有可走平台（World_ChainedRemodel 全層級 ＋ 根目錄手動平台如 PfCont*）
                List<SurfaceTarget> targets = CollectAllWalkablePlatforms(activeScene, remodelRoot, populatedRoot.transform, stats);

                // 依海拔由低到高排序，確保生成節奏穩定且具決定性
                targets.Sort((a, b) => a.Center.y.CompareTo(b.Center.y));

                // 4. 逐一依地形生成並五點貼平新陷阱
                for (int i = 0; i < targets.Count; i++)
                {
                    SurfaceTarget surf = targets[i];
                    if (surf.HalfLength * 2.0f < (EntryExitCleanMargin * 2.0f + 0.8f))
                    {
                        continue; // 平台過短，保留乾淨起落區不強塞陷阱
                    }

                    if (surf.IsSlope)
                    {
                        stats.SlopesCount++;
                        PopulateSlopePlatform(
                            surf, i, kit, populatedRoot.transform,
                            safeExclusionCenters, safeExclusionBounds,
                            occupiedTrapPositions, existingSpawnerPositions, stats);
                    }
                    else
                    {
                        stats.FlatsCount++;
                        PopulateFlatPlatform(
                            surf, i, kit, populatedRoot.transform,
                            safeExclusionCenters, safeExclusionBounds,
                            occupiedTrapPositions, stats);
                    }
                }

                EditorUtility.SetDirty(populatedRoot);
                EditorSceneManager.MarkSceneDirty(activeScene);
            }
            finally
            {
                for (int i = savedActiveStates.Count - 1; i >= 0; i--)
                {
                    if (savedActiveStates[i].go != null)
                        savedActiveStates[i].go.SetActive(savedActiveStates[i].wasActive);
                }
                Physics.SyncTransforms();
                Undo.CollapseUndoOperations(undoGroup);
                SceneView.RepaintAll();
            }

            // 輸出清晰統計報告
            var sb = new StringBuilder();
            sb.AppendLine($"========== [CurrentLayoutTrapPopulator] 現有版型補充陷阱完成報告（場景：{activeScene.name}）==========");
            sb.AppendLine($"【1. 掃描範圍（零改動既有平台與手動物件）】");
            sb.AppendLine($"  • 共掃描可走平台：{stats.PlatformsScannedTotal} 座（World_ChainedRemodel 內 {stats.PlatformsInWorldRemodel} 座、根目錄手動平台 {stats.PlatformsManualAtRoot} 座）");
            sb.AppendLine($"  • 地形分類：斜坡／放倒大樓斜面 {stats.SlopesCount} 座、平頂／車廂／貨櫃 {stats.FlatsCount} 座");
            sb.AppendLine($"【2. 本次新生成陷阱統計（統一置於 {RemodelRootName}/{PopulatedRootName}，可按 Ctrl+Z 一鍵復原）】");
            sb.AppendLine($"  ★ 總計新增陷阱／護欄：{stats.TotalSpawnedTraps} 個");
            sb.AppendLine($"     - RollingLogSpawner（斜坡滾木生成器）：{stats.SpawnedRollingLogSpawners} 個");
            sb.AppendLine($"     - LaserBarrierTrap_Timed（定時雷射）：{stats.SpawnedLasers} 個");
            sb.AppendLine($"     - FloorSpikeTrap_A/B（地板尖刺）：{stats.SpawnedFloorSpikes} 個");
            sb.AppendLine($"     - LandmineTrap_Delayed（延遲地雷）：{stats.SpawnedLandmines} 個");
            sb.AppendLine($"     - ChokeBarricade 水泥護欄：{stats.SpawnedBarricades} 座（附 7m 零摩擦 AntiJumpWall：{stats.SpawnedAntiJumpWalls} 面）");
            sb.AppendLine($"【3. 安全過濾統計】");
            sb.AppendLine($"  • 因半徑 {ExistingTrapClearRadius:F1}m 內已有陷阱略過：{stats.SkippedByExistingTrapRadius} 處");
            sb.AppendLine($"  • 因位於起點／存檔點 {SafeZoneClearRadius:F1}m 安全區略過：{stats.SkippedBySafeZone} 處");
            sb.AppendLine($"  • 因五點落地檢查未過（超邊／跨屋頂稜線 >{MaxCornerHeightDelta:F2}m）放棄：{stats.SkippedByFivePointCheck} 處");
            sb.AppendLine("==========================================================================================");
            Debug.Log(sb.ToString());
        }

        // =========================================================================
        // 地形陷阱生成邏輯：斜坡 vs 平頂／車廂／手動貨櫃
        // =========================================================================

        private static void PopulateSlopePlatform(
            SurfaceTarget surf,
            int platIndex,
            TrapAssetKit kit,
            Transform populatedParent,
            List<Vector3> safeCenters,
            List<Bounds> safeBounds,
            List<Vector3> occupiedPositions,
            List<Vector3> existingSpawners,
            PopulateStats stats)
        {
            float usableMinF = -surf.HalfLength + EntryExitCleanMargin;
            float usableMaxF =  surf.HalfLength - EntryExitCleanMargin;
            float usableSpan = usableMaxF - usableMinF;
            if (usableSpan < 0.8f) return;

            float totalLen = surf.HalfLength * 2.0f;
            float totalWidth = surf.HalfWidth * 2.0f;

            // 1. 長斜坡高點優先配置 RollingLogSpawner（若此區尚未有滾木生成器、長度 >= 9m、寬度 >= 2.4m）
            if (kit.RollingLogSpawner != null && totalLen >= 9.0f && totalWidth >= 2.4f)
            {
                Vector3 highProbeWorld = surf.Center + surf.ForwardAxis * (surf.HalfLength - 1.95f);
                if (!IsNearAnyPoint(highProbeWorld, existingSpawners, 10.5f) &&
                    !IsInAnySafeZone(highProbeWorld, safeCenters, safeBounds) &&
                    !IsNearAnyPoint(highProbeWorld, occupiedPositions, ExistingTrapClearRadius))
                {
                    if (TrySpawnRollingLogSpawnerOnSlope(
                        kit.RollingLogSpawner, surf, highProbeWorld, populatedParent, occupiedPositions, existingSpawners, stats))
                    {
                        // 高點放了滾木生成器後，將中段陷阱上限往內收 4.5m 留出滾木生成緩衝空間
                        usableMaxF = Mathf.Min(usableMaxF, surf.HalfLength - 6.0f);
                    }
                }
            }

            // 2. 斜坡中段每隔 6~10m（預設 7.8m）交替擺放定時雷射（LaserBarrierTrap_Timed）與地板尖刺（FloorSpikeTrap）
            if (usableMaxF - usableMinF < 0.8f) return;

            int stationCount = Mathf.Max(1, Mathf.FloorToInt((usableMaxF - usableMinF) / SlopeStationSpacing) + 1);
            stationCount = Mathf.Min(stationCount, 4);

            for (int s = 0; s < stationCount; s++)
            {
                float fCoord = stationCount == 1
                    ? (usableMinF + usableMaxF) * 0.5f
                    : Mathf.Lerp(usableMinF + 0.6f, usableMaxF - 0.6f, s / (float)(stationCount - 1));

                Vector3 candPos = surf.Center + surf.ForwardAxis * fCoord;
                if (IsInAnySafeZone(candPos, safeCenters, safeBounds))
                {
                    stats.SkippedBySafeZone++;
                    continue;
                }
                if (IsNearAnyPoint(candPos, occupiedPositions, ExistingTrapClearRadius))
                {
                    stats.SkippedByExistingTrapRadius++;
                    continue;
                }

                Vector3 faceFwdXZ = FlattenDir(surf.ForwardAxis);
                bool preferLaser = ((platIndex + s) % 2 == 0) && totalWidth >= 3.0f && kit.LaserTimed != null;

                if (preferLaser)
                {
                    if (TrySpawnFivePointGroundedTrap(
                        kit.LaserTimed, "Auto_LaserTimed", surf, candPos, faceFwdXZ,
                        usePivotAsBase: false, horizontalScaleX: 1.0f, populatedParent, stats, out Vector3 placedPos))
                    {
                        occupiedPositions.Add(placedPos);
                        stats.SpawnedLasers++;
                        continue;
                    }
                }

                // 地板尖刺（依平台寬度適度橫向拉寬以防側邊繞路，但不改動高度 Y 與前後縱深 Z）
                GameObject spikePrefab = ((platIndex + s) % 2 == 0)
                    ? (kit.FloorSpikeA ?? kit.FloorSpikeB)
                    : (kit.FloorSpikeB ?? kit.FloorSpikeA);

                float spikeScaleX = Mathf.Clamp((totalWidth * 0.78f) / 2.0f, 1.0f, 2.0f);
                if (spikePrefab != null && TrySpawnFivePointGroundedTrap(
                    spikePrefab, "Auto_FloorSpike", surf, candPos, faceFwdXZ,
                    usePivotAsBase: true, horizontalScaleX: spikeScaleX, populatedParent, stats, out Vector3 spikePos))
                {
                    occupiedPositions.Add(spikePos);
                    stats.SpawnedFloorSpikes++;
                    continue;
                }

                // 若斜坡較窄雷射與拉寬尖刺皆不通過五點落地，退回原寬尖刺或延遲地雷
                if (spikePrefab != null && spikeScaleX > 1.05f && TrySpawnFivePointGroundedTrap(
                    spikePrefab, "Auto_FloorSpike", surf, candPos, faceFwdXZ,
                    usePivotAsBase: true, horizontalScaleX: 1.0f, populatedParent, stats, out Vector3 narrowSpikePos))
                {
                    occupiedPositions.Add(narrowSpikePos);
                    stats.SpawnedFloorSpikes++;
                    continue;
                }

                if (kit.LandmineDelayed != null && TrySpawnFivePointGroundedTrap(
                    kit.LandmineDelayed, "Auto_LandmineDelayed", surf, candPos, faceFwdXZ,
                    usePivotAsBase: true, horizontalScaleX: 1.0f, populatedParent, stats, out Vector3 minePos))
                {
                    occupiedPositions.Add(minePos);
                    stats.SpawnedLandmines++;
                }
            }
        }

        private static void PopulateFlatPlatform(
            SurfaceTarget surf,
            int platIndex,
            TrapAssetKit kit,
            Transform populatedParent,
            List<Vector3> safeCenters,
            List<Bounds> safeBounds,
            List<Vector3> occupiedPositions,
            PopulateStats stats)
        {
            float usableMinF = -surf.HalfLength + EntryExitCleanMargin;
            float usableMaxF =  surf.HalfLength - EntryExitCleanMargin;
            float usableSpan = usableMaxF - usableMinF;
            if (usableSpan < 0.8f) return;

            float totalWidth = surf.HalfWidth * 2.0f;
            Vector3 faceFwdXZ = FlattenDir(surf.ForwardAxis);

            int stationCount = Mathf.Max(1, Mathf.FloorToInt(usableSpan / FlatStationSpacing) + 1);
            stationCount = Mathf.Min(stationCount, 3);

            // 交替採用「Zig-Zag 延遲地雷」與「正面尖刺（寬平台兩側輔以 ChokeBarricade + AntiJumpWall）」
            bool useZigZagMines = (platIndex % 2 == 0) || totalWidth < 2.6f;

            for (int s = 0; s < stationCount; s++)
            {
                float fCoord = stationCount == 1
                    ? (usableMinF + usableMaxF) * 0.5f
                    : Mathf.Lerp(usableMinF + 0.5f, usableMaxF - 0.5f, s / (float)(stationCount - 1));

                if (useZigZagMines && kit.LandmineDelayed != null)
                {
                    float sideSign = (s % 2 == 0) ? 1.0f : -1.0f;
                    float lateralOffset = Mathf.Clamp(surf.HalfWidth * 0.45f, 0.0f, 1.85f) * sideSign;
                    Vector3 candPos = surf.Center + surf.ForwardAxis * fCoord + surf.RightAxis * lateralOffset;

                    if (IsInAnySafeZone(candPos, safeCenters, safeBounds)) { stats.SkippedBySafeZone++; continue; }
                    if (IsNearAnyPoint(candPos, occupiedPositions, ExistingTrapClearRadius)) { stats.SkippedByExistingTrapRadius++; continue; }

                    if (TrySpawnFivePointGroundedTrap(
                        kit.LandmineDelayed, "Auto_ZigZagMine", surf, candPos, faceFwdXZ,
                        usePivotAsBase: true, horizontalScaleX: 1.0f, populatedParent, stats, out Vector3 placedPos))
                    {
                        occupiedPositions.Add(placedPos);
                        stats.SpawnedLandmines++;
                    }
                    else
                    {
                        // 若偏側點五點未過，改試中央點
                        Vector3 centerCand = surf.Center + surf.ForwardAxis * fCoord;
                        if (!IsInAnySafeZone(centerCand, safeCenters, safeBounds) &&
                            !IsNearAnyPoint(centerCand, occupiedPositions, ExistingTrapClearRadius) &&
                            TrySpawnFivePointGroundedTrap(
                                kit.LandmineDelayed, "Auto_CenterMine", surf, centerCand, faceFwdXZ,
                                usePivotAsBase: true, horizontalScaleX: 1.0f, populatedParent, stats, out Vector3 cPos))
                        {
                            occupiedPositions.Add(cPos);
                            stats.SpawnedLandmines++;
                        }
                    }
                }
                else
                {
                    Vector3 candPos = surf.Center + surf.ForwardAxis * fCoord;
                    if (IsInAnySafeZone(candPos, safeCenters, safeBounds)) { stats.SkippedBySafeZone++; continue; }
                    if (IsNearAnyPoint(candPos, occupiedPositions, ExistingTrapClearRadius)) { stats.SkippedByExistingTrapRadius++; continue; }

                    GameObject spikePrefab = ((platIndex + s) % 2 == 0)
                        ? (kit.FloorSpikeA ?? kit.FloorSpikeB)
                        : (kit.FloorSpikeB ?? kit.FloorSpikeA);

                    // 逼迫正面起跳的寬幅地板尖刺（保留 Y 與 Z 縱深 = 1.0）
                    float spikeScaleX = Mathf.Clamp((totalWidth * 0.80f) / 2.0f, 1.0f, 2.2f);
                    bool placedSpike = false;
                    Vector3 spikeWorldPos = Vector3.zero;

                    if (spikePrefab != null)
                    {
                        placedSpike = TrySpawnFivePointGroundedTrap(
                            spikePrefab, "Auto_FloorSpike", surf, candPos, faceFwdXZ,
                            usePivotAsBase: true, horizontalScaleX: spikeScaleX, populatedParent, stats, out spikeWorldPos);

                        if (!placedSpike && spikeScaleX > 1.05f)
                        {
                            placedSpike = TrySpawnFivePointGroundedTrap(
                                spikePrefab, "Auto_FloorSpike", surf, candPos, faceFwdXZ,
                                usePivotAsBase: true, horizontalScaleX: 1.0f, populatedParent, stats, out spikeWorldPos);
                        }
                    }

                    if (placedSpike)
                    {
                        occupiedPositions.Add(spikeWorldPos);
                        stats.SpawnedFloorSpikes++;

                        // 寬平台（>= 6.0m）且僅於第一站點：在尖刺左右兩側補上 ChokeBarricade + 7m 零摩擦 AntiJumpWall 收窄通道
                        if (s == 0 && totalWidth >= 6.0f && (kit.ConcreteBarrierA != null || kit.ConcreteBarrierB != null))
                        {
                            TrySpawnFlankingChokeBarricades(
                                surf, spikeWorldPos, faceFwdXZ, kit, populatedParent,
                                safeCenters, safeBounds, stats);
                        }
                    }
                    else if (kit.LandmineDelayed != null && TrySpawnFivePointGroundedTrap(
                        kit.LandmineDelayed, "Auto_LandmineDelayed", surf, candPos, faceFwdXZ,
                        usePivotAsBase: true, horizontalScaleX: 1.0f, populatedParent, stats, out Vector3 fallbackMinePos))
                    {
                        occupiedPositions.Add(fallbackMinePos);
                        stats.SpawnedLandmines++;
                    }
                }
            }
        }

        private static bool TrySpawnRollingLogSpawnerOnSlope(
            GameObject spawnerPrefab,
            SurfaceTarget surf,
            Vector3 highProbeWorld,
            Transform populatedParent,
            List<Vector3> occupiedPositions,
            List<Vector3> existingSpawners,
            PopulateStats stats)
        {
            // 先對高點中心＋四角做嚴格五點落地檢查
            if (!TryRaycastHostSurface(highProbeWorld, surf, out RaycastHit centerHit))
            {
                stats.SkippedByFivePointCheck++;
                return false;
            }

            Vector3 downRollXZ = FlattenDir(-surf.ForwardAxis);
            Vector3 nrm = centerHit.normal.normalized;
            Vector3 rightAxis = Vector3.Cross(Vector3.up, downRollXZ).normalized;

            if (!VerifyFivePointFlatLanding(centerHit.point, nrm, rightAxis, downRollXZ, 0.70f, 0.60f, surf))
            {
                stats.SkippedByFivePointCheck++;
                return false;
            }

            float measuredWidth = MeasureHostWalkableWidth(centerHit.point, nrm, rightAxis, surf);
            if (measuredWidth < 2.2f)
            {
                stats.SkippedByFivePointCheck++;
                return false;
            }

            float logRadius = 0.40f;
            RollingLogSpawner prefabComp = spawnerPrefab.GetComponent<RollingLogSpawner>();
            if (prefabComp != null && prefabComp.RollingLogPrefab != null)
            {
                CapsuleCollider cap = prefabComp.RollingLogPrefab.GetComponentInChildren<CapsuleCollider>(true);
                if (cap != null && cap.radius > 0.05f) logRadius = cap.radius;
            }

            float clampedLogWidth = Mathf.Clamp(measuredWidth * 0.88f, 1.80f, 7.50f);
            Vector3 spawnPos = centerHit.point + nrm * (logRadius + RollingLogClearance);
            Quaternion spawnRot = Quaternion.LookRotation(downRollXZ, Vector3.up);

            GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(spawnerPrefab, populatedParent);
            Undo.RegisterCreatedObjectUndo(go, "Spawn Auto RollingLogSpawner");
            go.name = $"Auto_RollingLogSpawner_{surf.Root.name}";
            go.transform.SetPositionAndRotation(spawnPos, spawnRot);

            RollingLogSpawner sp = go.GetComponent<RollingLogSpawner>();
            if (sp != null)
            {
                SerializedObject so = new SerializedObject(sp);
                SerializedProperty wp = so.FindProperty("targetLogWidth");
                if (wp != null) wp.floatValue = clampedLogWidth;
                SerializedProperty gwp = so.FindProperty("gizmoLogWidth");
                if (gwp != null) gwp.floatValue = clampedLogWidth;
                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(sp);
            }

            occupiedPositions.Add(spawnPos);
            existingSpawners.Add(spawnPos);
            stats.SpawnedRollingLogSpawners++;
            return true;
        }

        private static bool TrySpawnFivePointGroundedTrap(
            GameObject prefab,
            string namePrefix,
            SurfaceTarget surf,
            Vector3 probeWorldPos,
            Vector3 flatForwardXZ,
            bool usePivotAsBase,
            float horizontalScaleX,
            Transform populatedParent,
            PopulateStats stats,
            out Vector3 placedWorldPos)
        {
            placedWorldPos = Vector3.zero;
            if (prefab == null) return false;

            if (!TryRaycastHostSurface(probeWorldPos, surf, out RaycastHit centerHit))
            {
                stats.SkippedByFivePointCheck++;
                return false;
            }

            GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, populatedParent);
            go.name = $"{namePrefix}_{surf.Root.name}";

            if (horizontalScaleX > 1.01f)
            {
                Vector3 ls = go.transform.localScale;
                go.transform.localScale = new Vector3(ls.x * horizontalScaleX, ls.y, ls.z);
            }

            Vector3 nrm = centerHit.normal.normalized;
            Quaternion yawRot = Quaternion.LookRotation(FlattenDir(flatForwardXZ), Vector3.up);
            Quaternion alignedRot = Quaternion.FromToRotation(Vector3.up, nrm) * yawRot;
            go.transform.SetPositionAndRotation(centerHit.point, alignedRot);
            Physics.SyncTransforms();

            ComputeLocalFootprintWithoutAntiJumpWall(go.transform, out Vector3 localBaseOffset, out float halfW, out float halfL);

            if (usePivotAsBase)
            {
                go.transform.position = centerHit.point - nrm * MicroEmbedDepth;
            }
            else
            {
                Vector3 worldOffset = go.transform.TransformVector(localBaseOffset);
                go.transform.position = centerHit.point - worldOffset - nrm * MicroEmbedDepth;
            }
            Physics.SyncTransforms();

            // 嚴格五點落地檢查（中心＋底面四角全部命中同宿主平台，且四角高度落差 <= 0.25m）
            Vector3 rightOnSurf = go.transform.right.normalized;
            Vector3 fwdOnSurf = go.transform.forward.normalized;
            Vector3 baseCenterWorld = go.transform.TransformPoint(localBaseOffset);

            if (!VerifyFivePointFlatLanding(baseCenterWorld, nrm, rightOnSurf, fwdOnSurf, halfW * 0.98f, halfL * 0.98f, surf))
            {
                UnityEngine.Object.DestroyImmediate(go);
                stats.SkippedByFivePointCheck++;
                return false;
            }

            Undo.RegisterCreatedObjectUndo(go, "Populate Trap On Current Layout");
            EditorUtility.SetDirty(go);
            placedWorldPos = go.transform.position;
            return true;
        }

        private static void TrySpawnFlankingChokeBarricades(
            SurfaceTarget surf,
            Vector3 centerTrapWorldPos,
            Vector3 faceFwdXZ,
            TrapAssetKit kit,
            Transform populatedParent,
            List<Vector3> safeCenters,
            List<Bounds> safeBounds,
            PopulateStats stats)
        {
            GameObject barrierPrefab = kit.ConcreteBarrierA ?? kit.ConcreteBarrierB;
            if (barrierPrefab == null) return;

            Vector3 rightXZ = Vector3.Cross(Vector3.up, FlattenDir(faceFwdXZ)).normalized;
            float sideOffset = Mathf.Clamp(surf.HalfWidth * 0.65f, 2.2f, surf.HalfWidth - 1.1f);

            for (int side = -1; side <= 1; side += 2)
            {
                Vector3 candPos = centerTrapWorldPos + rightXZ * (side * sideOffset);
                if (IsInAnySafeZone(candPos, safeCenters, safeBounds)) continue;

                if (TrySpawnFivePointGroundedTrap(
                    barrierPrefab, "Auto_ChokeBarricade", surf, candPos, faceFwdXZ,
                    usePivotAsBase: false, horizontalScaleX: 1.0f, populatedParent, stats, out _))
                {
                    Transform spawned = populatedParent.GetChild(populatedParent.childCount - 1);
                    if (spawned != null)
                    {
                        AttachSevenMeterAntiJumpWall(spawned.gameObject, kit.ZeroFrictionMat);
                        stats.SpawnedBarricades++;
                        stats.SpawnedAntiJumpWalls++;
                    }
                }
            }
        }

        private static void AttachSevenMeterAntiJumpWall(GameObject barrierGo, PhysicsMaterial zeroFrictionMat)
        {
            if (barrierGo == null) return;
            ComputeLocalFootprintWithoutAntiJumpWall(barrierGo.transform, out Vector3 localBase, out float halfW, out float halfL);

            GameObject wall = new GameObject("AntiJumpWall_Auto7m");
            Undo.RegisterCreatedObjectUndo(wall, "Create Auto AntiJumpWall");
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
        // 嚴格五點落地檢測（QueryTriggerInteraction.Ignore，四角高度落差 <= 0.25m）
        // =========================================================================

        private static bool VerifyFivePointFlatLanding(
            Vector3 baseCenterWorld,
            Vector3 surfaceNormal,
            Vector3 rightAxis,
            Vector3 fwdAxis,
            float halfW,
            float halfL,
            SurfaceTarget hostSurf)
        {
            Vector3 nrm = surfaceNormal.sqrMagnitude > 0.01f ? surfaceNormal.normalized : Vector3.up;

            if (!TryRaycastHostSurfaceAlongNormal(baseCenterWorld, nrm, hostSurf, out RaycastHit cHit))
                return false;

            float minDelta = 0f;
            float maxDelta = 0f;

            for (int sx = -1; sx <= 1; sx += 2)
            {
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Vector3 cornerPt = baseCenterWorld + rightAxis * (sx * halfW) + fwdAxis * (sz * halfL);
                    if (!TryRaycastHostSurfaceAlongNormal(cornerPt, nrm, hostSurf, out RaycastHit kHit))
                        return false;

                    float delta = Vector3.Dot(kHit.point - cHit.point, nrm);
                    if (Mathf.Abs(delta) > MaxCornerHeightDelta)
                        return false;

                    if (Vector3.Dot(kHit.normal.normalized, nrm) < 0.88f)
                        return false;

                    if (delta < minDelta) minDelta = delta;
                    if (delta > maxDelta) maxDelta = delta;
                }
            }

            return (maxDelta - minDelta) <= MaxCornerHeightDelta;
        }

        private static bool TryRaycastHostSurface(Vector3 probeWorld, SurfaceTarget hostSurf, out RaycastHit bestHit)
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
                if (!IsHitOnHostWalkablePlatform(h, hostSurf)) continue;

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

        private static bool TryRaycastHostSurfaceAlongNormal(Vector3 pointWorld, Vector3 surfaceNormal, SurfaceTarget hostSurf, out RaycastHit bestHit)
        {
            bestHit = default;
            if (hostSurf == null || hostSurf.Root == null) return false;

            Vector3 nrm = surfaceNormal.sqrMagnitude > 0.01f ? surfaceNormal.normalized : Vector3.up;
            Vector3 origin = pointWorld + nrm * 1.25f;
            float rayLen = 2.65f;
            RaycastHit[] hits = Physics.RaycastAll(origin, -nrm, rayLen, ~0, QueryTriggerInteraction.Ignore);

            bool found = false;
            float bestDist = float.MaxValue;
            for (int i = 0; i < hits.Length; i++)
            {
                RaycastHit h = hits[i];
                if (!IsHitOnHostWalkablePlatform(h, hostSurf)) continue;

                if (h.distance < bestDist)
                {
                    bestDist = h.distance;
                    bestHit = h;
                    found = true;
                }
            }
            return found;
        }

        private static bool IsHitOnHostWalkablePlatform(RaycastHit h, SurfaceTarget hostSurf)
        {
            if (h.collider == null || h.collider.isTrigger) return false;
            if (h.normal.y < 0.55f) return false;
            if (!h.transform.IsChildOf(hostSurf.Root.transform)) return false;
            return IsTrueWalkableStructuralCollider(h.collider, hostSurf.Root.transform);
        }

        private static float MeasureHostWalkableWidth(Vector3 surfacePt, Vector3 surfaceNormal, Vector3 rightAxis, SurfaceTarget hostSurf)
        {
            Vector3 nrm = surfaceNormal.sqrMagnitude > 0.01f ? surfaceNormal.normalized : Vector3.up;
            Vector3 rAxis = Vector3.ProjectOnPlane(rightAxis, nrm).normalized;
            if (rAxis.sqrMagnitude < 0.01f) rAxis = Vector3.right;

            const float step = 0.25f;
            const float maxProbe = 6.0f;
            float leftReach = 0f, rightReach = 0f;

            for (float d = step; d <= maxProbe; d += step)
            {
                if (TryRaycastHostSurfaceAlongNormal(surfacePt + rAxis * d, nrm, hostSurf, out RaycastHit h) &&
                    Mathf.Abs(Vector3.Dot(h.point - surfacePt, nrm)) <= 0.30f)
                    rightReach = d;
                else break;
            }
            for (float d = step; d <= maxProbe; d += step)
            {
                if (TryRaycastHostSurfaceAlongNormal(surfacePt - rAxis * d, nrm, hostSurf, out RaycastHit h) &&
                    Mathf.Abs(Vector3.Dot(h.point - surfacePt, nrm)) <= 0.30f)
                    leftReach = d;
                else break;
            }
            return leftReach + rightReach;
        }

        // =========================================================================
        // 平台掃描與地形分類（World_ChainedRemodel 全層級 ＋ 根目錄手動平台如 PfCont*）
        // =========================================================================

        private static List<SurfaceTarget> CollectAllWalkablePlatforms(
            Scene scene,
            GameObject remodelRoot,
            Transform populatedRoot,
            PopulateStats stats)
        {
            var targets = new List<SurfaceTarget>();
            var visitedRoots = new HashSet<GameObject>();

            // 1. 掃描 World_ChainedRemodel 底下所有 Chunk 與子層級（排除 Traps / Props / SideDecor / AutoPopulatedTraps / SafePad / Finish）
            CollectPlatformsRecursiveInRemodel(remodelRoot.transform, populatedRoot, visitedRoots, targets, stats);

            // 2. 掃描場景根目錄下使用者手動新增的可走平台（如 PfCont* 貨櫃、手動斜坡或帶可行走 Collider 的平台）
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (root == null || !root.activeInHierarchy) continue;
                if (root == remodelRoot || IsIgnoredSceneRoot(root.name)) continue;
                if (root.GetComponent<Camera>() != null || root.GetComponent<Light>() != null || root.GetComponent<Canvas>() != null) continue;
                if (root.GetComponent<TrapBase>() != null || root.GetComponent<RollingLogSpawner>() != null) continue;
                if (root.GetComponent<CheckpointZone>() != null || root.GetComponent<FinishZone>() != null) continue;

                CollectManualRootPlatformsRecursive(root.transform, visitedRoots, targets, stats);
            }

            stats.PlatformsScannedTotal = targets.Count;
            return targets;
        }

        private static void CollectPlatformsRecursiveInRemodel(
            Transform current,
            Transform populatedRoot,
            HashSet<GameObject> visited,
            List<SurfaceTarget> targets,
            PopulateStats stats)
        {
            for (int i = 0; i < current.childCount; i++)
            {
                Transform child = current.GetChild(i);
                if (child == null || child == populatedRoot) continue;
                GameObject go = child.gameObject;
                string n = go.name;

                if (n == "Traps" || n == "Props" || n == "SideDecor" || n == PopulatedRootName || n == "World_KillZone")
                    continue;
                if (n.StartsWith("CheckpointRing", StringComparison.OrdinalIgnoreCase) ||
                    n.StartsWith("FinishRing", StringComparison.OrdinalIgnoreCase) ||
                    n.IndexOf("SafePad", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n == "Finish_Platform" || n == "StartingPlaza_0m" ||
                    n.StartsWith("TwinWide_", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // 若為純 Chunk 容器則繼續往內遞迴
                if (n.StartsWith("Chunk_", StringComparison.OrdinalIgnoreCase))
                {
                    CollectPlatformsRecursiveInRemodel(child, populatedRoot, visited, targets, stats);
                    continue;
                }

                if (visited.Add(go) && TryAnalyzePlatformSurface(go, isManualRoot: false, out SurfaceTarget surf))
                {
                    targets.Add(surf);
                    stats.PlatformsInWorldRemodel++;
                }
            }
        }

        private static void CollectManualRootPlatformsRecursive(
            Transform current,
            HashSet<GameObject> visited,
            List<SurfaceTarget> targets,
            PopulateStats stats)
        {
            if (current == null || !current.gameObject.activeInHierarchy) return;
            GameObject go = current.gameObject;
            string n = go.name;

            if (go.GetComponent<TrapBase>() != null || go.GetComponent<RollingLogSpawner>() != null ||
                go.GetComponent<CheckpointZone>() != null || go.GetComponent<FinishZone>() != null)
            {
                return;
            }

            // 若是無 Collider 且非 Prefab 根的純手動分組資料夾，則遞迴往內找裡面的平台
            bool isManualFolder =
                go.GetComponent<Collider>() == null &&
                go.GetComponent<Renderer>() == null &&
                !PrefabUtility.IsAnyPrefabInstanceRoot(go) &&
                n.IndexOf("PfCont", StringComparison.OrdinalIgnoreCase) < 0 &&
                current.childCount > 0;

            if (isManualFolder)
            {
                for (int i = 0; i < current.childCount; i++)
                    CollectManualRootPlatformsRecursive(current.GetChild(i), visited, targets, stats);
                return;
            }

            if (visited.Add(go) && TryAnalyzePlatformSurface(go, isManualRoot: true, out SurfaceTarget surf))
            {
                // 僅收錄尺寸足以容納玩家行走與擺放陷阱的手動平台（寬 >= 1.5m、長 >= 3.0m）
                if (surf.HalfWidth * 2.0f >= 1.5f && surf.HalfLength * 2.0f >= 3.0f)
                {
                    targets.Add(surf);
                    stats.PlatformsManualAtRoot++;
                }
            }
        }

        private static bool TryAnalyzePlatformSurface(GameObject go, bool isManualRoot, out SurfaceTarget surf)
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

            // 情況 1：放倒大樓透明平滑踏板（ToppledFacade_WalkableDeck）
            if (toppledDeck != null)
            {
                Transform dt = toppledDeck.transform;
                Vector3 ls = dt.lossyScale;
                float hx = Mathf.Abs(toppledDeck.size.x * ls.x) * 0.5f;
                float hy = Mathf.Abs(toppledDeck.size.y * ls.y) * 0.5f;
                float hz = Mathf.Abs(toppledDeck.size.z * ls.z) * 0.5f;

                Vector3 topCenter = dt.TransformPoint(toppledDeck.center + new Vector3(0f, toppledDeck.size.y * 0.5f, 0f));
                Vector3 fwd = dt.forward.normalized;
                Vector3 right = dt.right.normalized;
                Vector3 up = dt.up.normalized;

                // 確保 ForwardAxis 指向斜坡「低點 -> 高點」
                if (fwd.y < -0.02f) { fwd = -fwd; right = -right; }

                Vector3 pLow = topCenter - fwd * hz;
                Vector3 pHigh = topCenter + fwd * hz;

                surf = new SurfaceTarget
                {
                    Root = go,
                    IsManualRootPlatform = isManualRoot,
                    IsSlope = true,
                    Center = topCenter,
                    RightAxis = right,
                    UpAxis = up,
                    ForwardAxis = fwd,
                    HalfWidth = hx,
                    HalfLength = hz,
                    MinY = Mathf.Min(pLow.y, pHigh.y),
                    MaxY = Mathf.Max(pLow.y, pHigh.y),
                    WorldBounds = combined,
                    WalkableColliders = walkCols
                };
                return true;
            }

            // 情況 2：TrapRamp_LogSlope_5x16（子物件 SlopeSurface）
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
                Vector3 topCenter = slopeChild.position + up * hy;

                surf = new SurfaceTarget
                {
                    Root = go,
                    IsManualRootPlatform = isManualRoot,
                    IsSlope = true,
                    Center = topCenter,
                    RightAxis = right,
                    UpAxis = up,
                    ForwardAxis = fwd,
                    HalfWidth = hx,
                    HalfLength = hz,
                    MinY = (topCenter - fwd * hz).y,
                    MaxY = (topCenter + fwd * hz).y,
                    WorldBounds = combined,
                    WalkableColliders = walkCols
                };
                return true;
            }

            // 情況 3：一般平台／貨櫃／地鐵車廂／手動新增 PfCont* 平台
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

            // 在平台本地軸向估算寬長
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

            // 讓 ForwardAxis 永遠對齊長軸（例如 PfCont 貨櫃若 X 軸較長，自動切換以長邊為前進軸）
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

            Vector3 topCenterGuess = axX * ((minX + maxX) * 0.5f) + axY * maxY + axZ * ((minZ + maxZ) * 0.5f);
            float yRiseAlong = Mathf.Abs(fwdAxis.y) * (halfL * 2.0f);
            string nm = go.name;
            bool isSlope = yRiseAlong >= 0.90f ||
                           axY.y < 0.985f ||
                           nm.IndexOf("Slope", StringComparison.OrdinalIgnoreCase) >= 0 ||
                           nm.IndexOf("Tilted", StringComparison.OrdinalIgnoreCase) >= 0 ||
                           nm.IndexOf("Ramp", StringComparison.OrdinalIgnoreCase) >= 0;

            surf = new SurfaceTarget
            {
                Root = go,
                IsManualRootPlatform = isManualRoot,
                IsSlope = isSlope,
                Center = topCenterGuess,
                RightAxis = rightAxis,
                UpAxis = axY,
                ForwardAxis = fwdAxis,
                HalfWidth = halfW,
                HalfLength = halfL,
                MinY = combined.min.y,
                MaxY = combined.max.y,
                WorldBounds = combined,
                WalkableColliders = walkCols
            };
            return true;
        }

        // =========================================================================
        // 安全區、既有陷阱收集與共用輔助
        // =========================================================================

        private static TrapAssetKit LoadTrapAssetKit()
        {
            return new TrapAssetKit
            {
                LandmineDelayed  = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabLandmineDelayed),
                FloorSpikeA      = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabFloorSpikeA),
                FloorSpikeB      = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabFloorSpikeB),
                LaserTimed       = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabLaserTimed),
                RollingLogSpawner = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabRollingLogSpawn),
                ConcreteBarrierA = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabConcreteBarrier1),
                ConcreteBarrierB = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabConcreteBarrier2),
                ZeroFrictionMat  = AssetDatabase.LoadAssetAtPath<PhysicsMaterial>(ZeroFrictionPhysMatPath)
            };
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
                        Bounds b = ComputeWorldBoundsFromColliders(tr.gameObject);
                        b.Expand(new Vector3(SafeZoneClearRadius * 2.0f, 6.0f, SafeZoneClearRadius * 2.0f));
                        list.Add(b);
                    }
                }
            }
            return list;
        }

        private static bool IsInAnySafeZone(Vector3 pos, List<Vector3> safeCenters, List<Bounds> safeBounds)
        {
            float rSqr = SafeZoneClearRadius * SafeZoneClearRadius;
            for (int i = 0; i < safeCenters.Count; i++)
            {
                if ((pos - safeCenters[i]).sqrMagnitude <= rSqr) return true;
            }
            for (int i = 0; i < safeBounds.Count; i++)
            {
                if (safeBounds[i].Contains(pos)) return true;
            }
            return false;
        }

        private static List<Vector3> CollectExistingTrapPositions(Scene scene, Transform ignoreRoot)
        {
            var list = new List<Vector3>();
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (root == null) continue;
                foreach (TrapBase tb in root.GetComponentsInChildren<TrapBase>(true))
                {
                    if (tb == null || (ignoreRoot != null && tb.transform.IsChildOf(ignoreRoot))) continue;
                    list.Add(tb.transform.position);
                }
                foreach (RollingLogSpawner sp in root.GetComponentsInChildren<RollingLogSpawner>(true))
                {
                    if (sp == null || (ignoreRoot != null && sp.transform.IsChildOf(ignoreRoot))) continue;
                    list.Add(sp.transform.position);
                }
                foreach (Transform tr in root.GetComponentsInChildren<Transform>(true))
                {
                    if (tr == null || (ignoreRoot != null && tr.IsChildOf(ignoreRoot))) continue;
                    if (tr.name.IndexOf("ChokeBarricade", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        tr.name.IndexOf("ConcreteBarrier", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        list.Add(tr.position);
                    }
                }
            }
            return list;
        }

        private static List<Vector3> CollectExistingLogSpawnerPositions(Scene scene, Transform ignoreRoot)
        {
            var list = new List<Vector3>();
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (root == null) continue;
                foreach (RollingLogSpawner sp in root.GetComponentsInChildren<RollingLogSpawner>(true))
                {
                    if (sp == null || (ignoreRoot != null && sp.transform.IsChildOf(ignoreRoot))) continue;
                    list.Add(sp.transform.position);
                }
            }
            return list;
        }

        private static bool IsNearAnyPoint(Vector3 pos, List<Vector3> points, float radius)
        {
            float rSqr = radius * radius;
            for (int i = 0; i < points.Count; i++)
            {
                if ((pos - points[i]).sqrMagnitude <= rSqr) return true;
            }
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
                EncapsulateBoundsInLocal(rends[i].bounds, worldToLocal, ref lb, ref hasBounds);
            }

            Collider[] cols = tr.GetComponentsInChildren<Collider>(false);
            for (int i = 0; i < cols.Length; i++)
            {
                if (cols[i] == null || cols[i].gameObject.name.StartsWith("AntiJumpWall", StringComparison.OrdinalIgnoreCase)) continue;
                EncapsulateBoundsInLocal(cols[i].bounds, worldToLocal, ref lb, ref hasBounds);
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

        private static void EncapsulateBoundsInLocal(Bounds wb, Matrix4x4 worldToLocal, ref Bounds lb, ref bool hasBounds)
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

        private static Bounds ComputeWorldBoundsFromColliders(GameObject go)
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

        private static bool IsIgnoredSceneRoot(string name)
        {
            for (int i = 0; i < IgnoredRootObjectNames.Length; i++)
                if (string.Equals(name, IgnoredRootObjectNames[i], StringComparison.OrdinalIgnoreCase))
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
