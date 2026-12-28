using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using ParkourTraps.Player;
using ParkourTraps.Traps;

namespace OnlyUp.EditorTools
{
    public static class ChainedSceneRemodeler
    {
        private const string RemodelRootName   = "World_ChainedRemodel";
        private const string OldCourseRootName = "--- CHAINED_TRAP_COURSE ---";

        private const string PlayerPrefabPath  = "Assets/Prefabs/Player_RagdollTest.prefab";
        private const string VolumeProfilePath = "Assets/Settings/SampleSceneProfile.asset";

        private const string TrapPlatformDir = "Assets/Prefabs/TrapPlatforms";
        private const string PrefabSafePad   = TrapPlatformDir + "/Checkpoint_SafePad_6x6.prefab";
        private const string PrefabDeck      = TrapPlatformDir + "/TrapDeck_Flat_10x10.prefab";
        private const string PrefabBridge    = TrapPlatformDir + "/TrapBridge_Wide_4x16.prefab";
        private const string PrefabBeam      = TrapPlatformDir + "/TrapBeam_Narrow_1.5x12.prefab";
        private const string PrefabRamp      = TrapPlatformDir + "/TrapRamp_LogSlope_5x16.prefab";
        private const string SafePadMatPath  = TrapPlatformDir + "/Materials/Mat_TrapPlatform_SafePad.mat";
        private const string HazardMatPath   = TrapPlatformDir + "/Materials/Mat_TrapPlatform_Hazard.mat";
        private const string BottomCapMatPath = TrapPlatformDir + "/Materials/Mat_BuildingBottomCap.mat";
        private const string ZeroFrictionPhysMatPath = TrapPlatformDir + "/Materials/PhysMat_AntiJumpWall_ZeroFriction.physicMaterial";

        private const string PrefabCheckpointRing = "Assets/Prefabs/CheckpointRing.prefab";
        private const string PrefabFinishRing     = "Assets/Prefabs/FinishRing.prefab";
        private const string PrefabKillZone       = "Assets/Prefabs/KillZone.prefab";
        private const string TrapsDir             = "Assets/Prefabs/Traps";

        // 既有與擴充建築資料夾
        private const string HousesDir         = "Assets/Prefabs/Houses";
        private const string ModularDir        = "Assets/Prefabs/Modular";
        private const string ArenaDir          = "Assets/Prefabs/Arena";
        private const string ExtraBuildingsDir = "Assets/Prefabs/ExtraBuildings";

        // 新匯入的 Asset Store 素材包路徑
        private const string ShippingContainerDir = "Assets/Sayantan";
        private const string CartoonCityBuildings = "Assets/ithappy/Cartoon_City_Free/Prefabs/Buildings";
        private const string CartoonCityCars      = "Assets/ithappy/Cartoon_City_Free/Prefabs/Cars";
        private const string TrafficControlDir    = "Assets/TrafficControl_KurotatsuStudios/Prefabs";
        private const string ConcreteBarriersDir  = "Assets/Sector Warzone/Concrete Barriers/Prefabs";
        private const string NycBuildingsDir      = "Assets/(HDRP) NYC-Like City Buildings Set (PBR)/Prefabs/Buildings";

        // 550m 精簡緊湊版（約 10 分鐘遊玩長度）
        private const float TargetHeight        = 550f;
        private const float ChunkHeight         = 100f;
        private const int   ChunkCount          = 6;      // Chunk_00_0_100m ~ Chunk_05_500_600m
        private const float CheckpointIntervalY = 75f;    // 每約 75m 放一個存檔環（共約 7~8 個）
        private const float TowerHalfSize       = 46f;    // 放大 XZ 螺旋展開半徑（約 105m x 105m 大氣勢高塔）
        private const float SubwayTargetLength  = 15.0f;
        private const float SubwayTiltAngleX    = -11.0f; // 地鐵車廂微傾上坡角度
        private const float ContainerTiltAngleX = -10.0f; // 貨櫃微傾上坡角度
        private const float TallBuildingToppleHeightThreshold = 8.0f; // 高度 > 8m 的高樓改為放倒 72.5°（形成 17.5° 上坡側面跑道）
        private const float TallBuildingToppleAngleDeg = 72.5f;
        private const int   MaxSafetyIterations = 1200;

        // 過濾非實體裝飾物件（特別排除 Cartoon_City_Free 與 NYC Set 的非實體裝飾）
        private static readonly string[] ExcludedNonSolidKeywords =
        {
            "NightLight", "Light", "Window", "Glow", "Decal", "Sign", "Tree", "Plant", "Bush", "Lamp", "Rope"
        };

        // ThirdPersonParkourController.cs 預設物理參數
        private const float DefaultWalkSpeed             = 4.0f;
        private const float DefaultRunSpeed              = 6.8f;
        private const float DefaultJumpHeight            = 2.05f;
        private const float DefaultBaseGravity           = 19.6f;
        private const float DefaultRiseGravityMultiplier = 1.0f;
        private const float DefaultFallGravityMultiplier = 0.72f;
        private const float DefaultMaxFallSpeed          = 5.5f;
        private const float SafetyFactor                 = 0.75f;

        private const float PlatformThickness = 0.5f;
        private const float RampSlopeAngleX   = -15f;
        private const float RampLength        = 16f;
        private const float RampWidth         = 5f;

        private static readonly Vector3[] CardinalDirections =
        {
            Vector3.forward, // 0: +Z
            Vector3.right,   // 1: +X
            Vector3.back,    // 2: -Z
            Vector3.left     // 3: -X
        };

        private struct JumpMetrics
        {
            public float WalkSpeed;
            public float RunSpeed;
            public float JumpHeight;
            public float BaseGravity;
            public float RiseGravity;
            public float FallGravity;
            public float MaxFallSpeed;
            public float TakeoffVelocity;
            public float AscentTime;
            public float FlatDescentTime;
            public float FlatAirTime;
            public float MaxJumpHeight;
            public float MaxJumpDistanceRun;
            public float SafeJumpHeight;
            public float SafeJumpDistance;
            public string SourceLabel;

            public float ComputeSafeHorizontalGap(float deltaY)
            {
                float clampedDy = Mathf.Clamp(deltaY, 0f, SafeJumpHeight);
                float dropFromApex = Mathf.Max(0.01f, MaxJumpHeight - clampedDy);
                float tDown = ComputeFallTime(dropFromApex, FallGravity, MaxFallSpeed);
                float totalAirTime = AscentTime + tDown;
                float safeForDy = RunSpeed * totalAirTime * SafetyFactor;
                return Mathf.Min(SafeJumpDistance, safeForDy);
            }
        }

        private struct RouteCursor
        {
            public Vector3 ExitTopCenter;
            public Vector3 Forward;
            public float HalfWidth;
            public float Length;
            public int SideIndex;
        }

        private struct BuildingEntry
        {
            public GameObject Asset;
            public string AssetPath;
            public string Category;
            public float BaseFootprint;
            public bool AlignLongAxisToForward;
            public bool UseFittedBoxCollider;
        }

        private class ChunkBucket
        {
            public GameObject Root;
            public Transform TrapsParent;
            public Transform PropsParent;
            public Transform SideDecorParent;
            public float MinY;
            public float MaxY;
            public int PlatformCount;
            public int TrapCount;
            public int PropCount;
            public int SideDecorCount;
            public int CheckpointCount;
        }

        private struct SideClusterAnchor
        {
            public ChunkBucket Bucket;
            public Vector3 Center;
            public Vector3 Forward;
            public float HalfWidth;
        }

        // 防卡死保護區清單（涵蓋主路線起落點、跳躍走廊、存檔環、終點台與所有正式陷阱）
        private static readonly List<Bounds> ProtectedZones = new List<Bounds>();
        // 絕對安全禁放區（起點、每個 Checkpoint 存檔台周圍半徑 >= 3.5m、完結平台）
        private static readonly List<Bounds> SafeNoTrapZones = new List<Bounds>();
        private struct PlacedOverlapEntry
        {
            public Bounds WorldBounds;
            public bool IsBarrier;
            public bool IsLaser;
        }

        // 已放置陷阱座標清單（維持最小間距避免重疊閃爍）
        private static readonly List<Vector3> PlacedTrapPositions = new List<Vector3>();
        // 已放置陷阱與護欄的實體包圍盒清單（外擴 0.2m 緩衝，杜絕護欄插進尖刺或陷阱互相穿模）
        private static readonly List<PlacedOverlapEntry> PlacedOverlapEntries = new List<PlacedOverlapEntry>();
        // 起跳點／落點座標清單（半徑 2.5m 內嚴格禁止產生任何 AntiJumpWall 避免卡空氣）
        private static readonly List<Vector3> TakeoffLandingPoints = new List<Vector3>();
        // 允許放置陷阱的平頂白名單根物件（僅限：TrapPlatforms、Shipping Container、bombard 地鐵車廂、NYC 紐約大樓）
        private static readonly HashSet<Transform> TrapAllowedSurfaceRoots = new HashSet<Transform>();

        // 嚴格禁止放陷阱的名稱黑名單（防護防呆：車輛、廢墟、尖頂房屋、裝飾建築與安全區）
        private static readonly string[] TrapForbiddenSurfaceKeywords =
        {
            "CartoonCar", "CartoonCity", "Van", "Truck", "Bus", "Taxi", "Police", "Ambulance", "Vehicle",
            "Ruin", "Houses", "House", "Modular", "Arena", "HL2", "hlf-life",
            "SideChaotic", "TwinWide", "SafePad", "Finish_Platform", "StartingPlaza"
        };

        private const float MinTrapSpacing = 1.55f;
        private const float AntiJumpWallHeight = 7.0f;           // 拉高至 7.0m 並從護欄底座向上延伸（含零摩擦 PhysicsMaterial），徹底杜絕高處起跳翻越與貼牆攀爬
        private const float ChokeEdgeOverhang = 0.25f;           // 兩側封鎖護欄從平台外緣微凸出 0.25m 一路貼緊至雷射柱／陷阱邊緣（杜絕任何 > 0.2m 側邊縫隙）
        private const float MaxAllowedBarrierGap = 0.20f;        // 護欄與平台邊緣／機關之間最大允許縫隙（超過即補齊）
        private const float FullWidthSpikeCoverageRatio = 0.96f; // 窄／中寬度平台尖刺橫向覆蓋率（90%~100%，只拉寬 X 軸不增加縱深與高度）
        private const float TakeoffLandingNoWallRadius = 2.5f;   // 僅供非封路參考（封路與導引水泥護欄皆強制掛載 AntiJumpWall）
        private static readonly Vector3 TargetLandmineBoxSize   = new Vector3(2.10f, 0.38f, 2.10f); // 寬扁型 BoxCollider（水平 2.1x2.1m、垂直 0.38m）
        private static readonly Vector3 TargetLandmineBoxCenter = new Vector3(0f, 0.19f, 0f);       // 貼齊地面（0 ~ 0.38m），正常跳躍即可安全跨過
        private const float TargetLandmineBlastRadius = 3.5f;    // 地雷爆炸擊飛半徑
        private const float TargetLaserPillarHalfX = 1.95f;      // 雷射柱拉寬至 ±1.95m（3.9m 總寬，撐滿封鎖通道）
        private const float TargetLaserBeamHalfLen = 1.85f;      // 雷射光束視覺長度配合拉寬
        private static readonly Vector3 TargetLaserTriggerSize   = new Vector3(3.85f, 1.50f, 0.42f); // 雷射判定加寬加高加厚（1.25~1.4x）
        private static readonly Vector3 TargetLaserTriggerCenter = new Vector3(0f, 0.83f, 0f);
        private static readonly Vector3 TargetSpikeTriggerSize   = new Vector3(1.62f, 0.94f, 1.62f); // 尖刺水平 ~1.19x、垂直 +0.30m
        private static readonly Vector3 TargetSpikeTriggerCenter = new Vector3(0f, 0.49f, 0f);
        private const float TargetRollingLogWidth = 4.75f;       // 撐滿 5m 斜坡 95% 寬度（原 3.1m -> 4.75m）
        private const float TargetLogSpawnInterval = 5.5f;       // 調慢滾木生成間隔（5.0~6.0s），給玩家充足喘息與跑位時間
        private const float TargetLogActivationDistance = 55f;   // 滾木距離啟動範圍（玩家進入 55m 內才生成）
        private const int   TargetLogMaxActive = 2;              // 每個生成器同時最多存在 2 根滾木
        private const float TargetLogLifetime = 5.5f;            // 縮短滾木存活時間為 5.5s
        private const float TargetLogMaxDropBelow = 12f;         // 滾木低於生成器 12m（滾離斜坡）立即銷毀

        private class PlacementStats
        {
            public int BuildingCount;
            public int TwinCompanionCount;
            public int SideChaoticDecorCount;
            public int SideChaoticSkippedCount;
            public int NycTiltedPlatformCount;
            public int ShippingContainerFlatCount;
            public int ShippingContainerTiltedCount;
            public int SubwayHorizontalCount;
            public int SubwayTiltedCount;
            public int TrapPlatformCount;
            public int RampCount;
            public int CheckpointCount;

            // 引導與障礙物統計
            public int SignCount;
            public int ConeBarrelCount;
            public int ConcreteBarrierCount;

            // 防繞路封鎖線（Anti-Bypass Choke Points）統計
            public int ChokeLineCount;
            public int ChokeBarricadeCount;
            public int AntiJumpWallCount;
            public int BackfilledAntiJumpWallCount;
            public int EdgeAntiSneakTrapCount;
            public int FullWidthSpikeRowCount;
            public int ZigZagAntiBypassRowCount;

            // 浮空建築補底板統計
            public int BottomCapCount;

            // 五點貼地檢查自動剔除浮空統計
            public int PrunedFloatingTrapsCount;
            public int PrunedFloatingSpikesCount;
            public int PrunedFloatingBarriersCount;

            // 防穿模檢查（IsAreaClear + OverlapBox + 0.2m 安全間距）偏移／移除統計
            public int AntiClipNudgedCount;
            public int AntiClipRemovedCount;
            public int AntiClipRemovedTrapsCount;
            public int AntiClipRemovedBarriersCount;
            public int AntiClipRemovedPropsCount;

            // 尖刺／一般地雷／詭雷 獨立統計
            public int SpikeCount;
            public int NormalMineCount;
            public int SneakyMineCount;
            public int SneakyBehindBarrierCount;
            public int SneakyCornerEdgeCount;
            public int SneakyLandingSideCount;

            // 各類實際擺放的正式陷阱統計
            public readonly Dictionary<string, int> TrapsByType = new Dictionary<string, int>(StringComparer.Ordinal);

            public void RecordTrap(string trapCategory)
            {
                if (!TrapsByType.ContainsKey(trapCategory)) TrapsByType[trapCategory] = 0;
                TrapsByType[trapCategory]++;

                if (trapCategory.IndexOf("Spike", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    SpikeCount++;
                }
                else if (trapCategory.Equals("SneakyMine", StringComparison.OrdinalIgnoreCase))
                {
                    SneakyMineCount++;
                }
                else if (trapCategory.IndexOf("Mine", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    NormalMineCount++;
                }
            }

            public int OtherTrapsCount => Mathf.Max(0, TotalTraps - SpikeCount - NormalMineCount - SneakyMineCount);

            public int TotalTraps
            {
                get
                {
                    int sum = 0;
                    foreach (var kv in TrapsByType) sum += kv.Value;
                    return sum;
                }
            }
        }

        private class ScannedAssets
        {
            // 平台與區域
            public GameObject SafePad;
            public GameObject Deck;
            public GameObject Bridge;
            public GameObject Beam;
            public GameObject Ramp;
            public GameObject CheckpointRing;
            public GameObject FinishRing;
            public GameObject KillZone;
            public Material SafePadMaterial;

            // 主場景攀爬素材
            public readonly List<BuildingEntry> BuildingPool = new List<BuildingEntry>();
            public readonly List<BuildingEntry> NycBuildings = new List<BuildingEntry>();
            public readonly List<BuildingEntry> ShippingContainers = new List<BuildingEntry>();
            public readonly List<BuildingEntry> SubwayCarriages = new List<BuildingEntry>();

            // 引導與障礙素材
            public readonly List<GameObject> TurnRightSigns = new List<GameObject>();
            public readonly List<GameObject> WarningSigns = new List<GameObject>();
            public readonly List<GameObject> ConesAndBarrels = new List<GameObject>();
            public readonly List<GameObject> TrafficBarricades = new List<GameObject>();
            public readonly List<GameObject> ConcreteBarriers = new List<GameObject>();

            // 正式陷阱 Prefab（特別辨識含 Spike 與 Mine/Landmine 的 Prefab 清單以提高抽中權重）
            public GameObject LandmineInstant;
            public GameObject LandmineDelayed;
            public GameObject FloorSpikeA;
            public GameObject FloorSpikeB;
            public GameObject WoodSpikeBarrier;
            public GameObject CrossWoodTrap;
            public GameObject LaserTimed;
            public GameObject LaserMoving;
            public GameObject LaserRotating;
            public GameObject RollingLogSpawner;
            public readonly List<GameObject> SpikePrefabs = new List<GameObject>();
            public readonly List<GameObject> FloorSpikePrefabs = new List<GameObject>();
            public readonly List<GameObject> MinePrefabs = new List<GameObject>();

            // 素材清單紀錄
            public readonly List<string> HousesPaths = new List<string>();
            public readonly List<string> ModularPaths = new List<string>();
            public readonly List<string> ArenaPaths = new List<string>();
            public readonly List<string> Hl2Paths = new List<string>();
            public readonly List<string> CartoonCityBuildingPaths = new List<string>();
            public readonly List<string> CartoonCityCarPaths = new List<string>();
            public readonly List<string> NycBuildingPaths = new List<string>();
            public readonly List<string> ShippingContainerPaths = new List<string>();
            public readonly List<string> ExtraBuildingPaths = new List<string>();
            public readonly List<string> BombardPaths = new List<string>();
            public readonly List<string> TrafficControlPaths = new List<string>();
            public readonly List<string> ConcreteBarrierPaths = new List<string>();
            public readonly List<string> TrapPrefabPaths = new List<string>();
        }

        [MenuItem("Tools/LevelDesign/Remodel Scene To Chained Together")]
        public static void RemodelSceneToChainedTogether()
        {
            Scene activeScene = SceneManager.GetActiveScene();
            if (!activeScene.IsValid() || !activeScene.isLoaded)
            {
                Debug.LogError("[ChainedSceneRemodeler] 找不到有效的開啟中場景。");
                return;
            }

            EnsureFolderHierarchy(ExtraBuildingsDir);

            // 0. 同步微調並儲存地雷（寬扁型 BoxCollider 2.1x0.38x2.1）、雷射牆、尖刺與滾木 Prefab 判定數值
            UpgradeLandminePrefabs(out int upgradedMinePrefabs, out Vector3 actualMineBoxSize, out float actualMineBlastRadius);
            UpgradeLaserAndSpikePrefabs(out Vector3 actualLaserSize, out Vector3 actualSpikeSize);
            UpgradeRollingLogPrefabs(out float actualLogWidth, out float actualLogInterval, out float actualLogActDist, out int actualLogMaxActive, out float actualLogLife, out float actualLogDrop);

            // 1. 掃描所有建築、貨櫃、地鐵、交通引導、水泥護欄與正式陷阱 Prefab
            ScannedAssets assets = ScanProjectAssets();
            LogScannedAssetInventory(assets);

            if (assets.SafePad == null || assets.Deck == null || assets.Bridge == null || assets.Beam == null || assets.Ramp == null)
            {
                Debug.LogError(
                    "[ChainedSceneRemodeler] 找不到 Assets/Prefabs/TrapPlatforms/ 底下的 5 種陷阱平台，" +
                    "請先執行 Tools > LevelDesign > Generate Trap Platforms。");
                return;
            }

            if (assets.CheckpointRing == null || assets.FinishRing == null || assets.KillZone == null)
            {
                Debug.LogError(
                    "[ChainedSceneRemodeler] 找不到 CheckpointRing / FinishRing / KillZone Prefab，請確認 Assets/Prefabs/ 內檔案齊全。");
                return;
            }

            // 2. 推算角色 75% 安全跳躍參數
            JumpMetrics metrics = CalculateJumpMetrics(activeScene);

            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Remodel Scene To Chained Together (550m Full Pack)");
            int undoGroup = Undo.GetCurrentGroup();

            // 3. 保留起點廣場與核心系統
            GameObject startingPlaza = PreserveStartingPlaza(activeScene);
            Vector3 startTopCenter = Vector3.zero;
            float startPlazaHalfExtent = 10f;
            if (startingPlaza != null)
            {
                Bounds plazaBounds = ComputeWorldBounds(startingPlaza);
                startTopCenter = new Vector3(plazaBounds.center.x, plazaBounds.max.y, plazaBounds.center.z);
                startPlazaHalfExtent = Mathf.Max(4f, Mathf.Min(plazaBounds.extents.x, plazaBounds.extents.z));
            }

            GameObject playerObj = EnsurePlayerAndCoreSystems(activeScene, startTopCenter, out Camera activeCamera);

            // 4. 移除舊頂端大平台並停用舊 World_2KM
            int removedSummitCount = RemoveOldSummitPlatforms(activeScene);
            DisableOldWorldAndCleanupPreviousRemodel(activeScene);

            // 5. 建立 World_ChainedRemodel 與 6 個 100m 分段 Chunk（Chunk_00_0_100m ~ Chunk_05_500_600m）
            GameObject remodelRoot = new GameObject(RemodelRootName);
            SceneManager.MoveGameObjectToScene(remodelRoot, activeScene);
            Undo.RegisterCreatedObjectUndo(remodelRoot, "Create World_ChainedRemodel");
            remodelRoot.transform.position = Vector3.zero;
            remodelRoot.transform.rotation = Quaternion.identity;

            ChunkBucket[] chunks = Create100mChunks(remodelRoot.transform);

            Vector3 towerCenterXZ = new Vector3(startTopCenter.x, 0f, startTopCenter.z);
            RouteCursor cursor = new RouteCursor
            {
                ExitTopCenter = startTopCenter + Vector3.forward * (startPlazaHalfExtent - 1.0f),
                Forward = Vector3.forward,
                HalfWidth = startPlazaHalfExtent,
                Length = startPlazaHalfExtent * 2f,
                SideIndex = 0
            };

            var rng = new System.Random(20260550);
            var buildingDeck = new List<BuildingEntry>();
            var nycDeck = new List<BuildingEntry>();
            var stats = new PlacementStats();
            var sideAnchors = new List<SideClusterAnchor>();

            ProtectedZones.Clear();
            SafeNoTrapZones.Clear();
            PlacedTrapPositions.Clear();
            PlacedOverlapEntries.Clear();
            TakeoffLandingPoints.Clear();
            TrapAllowedSurfaceRoots.Clear();
            if (startingPlaza != null)
            {
                Bounds pb = ComputeWorldBounds(startingPlaza);
                RegisterProtectedZone(new Vector3(pb.center.x, pb.max.y + 3.0f, pb.center.z), new Vector3(pb.size.x + 4f, 8f, pb.size.z + 4f));
                RegisterSafeNoTrapZone(new Vector3(pb.center.x, pb.max.y + 2.0f, pb.center.z), new Vector3(pb.size.x + 4f, 8f, pb.size.z + 4f));
            }

            // 起點廣場前緣放一對三角錐引導開局方向
            PlaceEdgeCones(assets, chunks[0], cursor.ExitTopCenter - cursor.Forward * 0.8f, cursor.Forward, 3.0f, stats);

            int platformSerial = 0;
            int cycleIndex = 0;
            float lastCheckpointY = startTopCenter.y;

            float stepDeltaY = Mathf.Min(1.38f, metrics.SafeJumpHeight * 0.90f);
            float rampEntryDeltaY = Mathf.Min(1.40f, metrics.SafeJumpHeight * 0.92f);

            // =========================================================================
            // 550m 階段循環（寬廣螺旋塔 + 雜亂錯落建築 + 四包素材 + 正式陷阱）
            // =========================================================================
            int guard = 0;
            while (cursor.ExitTopCenter.y < TargetHeight && guard < MaxSafetyIterations)
            {
                guard++;

                // --- (A) 多樣建築與車輛攀爬段（3 座，自由旋轉 + ±3°~6° 輕微傾斜 + 高低左右錯落 + 並排加寬） ---
                for (int b = 0; b < 3 && cursor.ExitTopCenter.y < TargetHeight; b++)
                {
                    TryInsertCheckpointIfNeeded(
                        assets, chunks, ref cursor, towerCenterXZ, metrics, stepDeltaY,
                        ref lastCheckpointY, ref platformSerial, stats);
                    if (cursor.ExitTopCenter.y >= TargetHeight) break;

                    float turnYaw = EvaluateSpiralTurn(cursor, towerCenterXZ);
                    if (turnYaw > 10f)
                    {
                        ChunkBucket turnBucket = GetChunkForY(chunks, cursor.ExitTopCenter.y);
                        PlaceTurnGuideSign(assets, turnBucket, cursor, stats);
                        TryPlaceCornerSneakyMine(assets, turnBucket, cursor, GetDifficultyTier(cursor.ExitTopCenter.y), rng, stats);
                    }

                    BuildingEntry entry = DrawNextBuilding(assets.BuildingPool, buildingDeck, rng);
                    platformSerial++;
                    float variedDeltaY = Mathf.Clamp(0.95f + (float)rng.NextDouble() * 0.45f, 0.85f, metrics.SafeJumpHeight * 0.94f);
                    ChunkBucket bucket = GetChunkForY(chunks, cursor.ExitTopCenter.y + variedDeltaY);
                    int bDifficulty = GetDifficultyTier(cursor.ExitTopCenter.y + variedDeltaY);

                    float scaleJitter = 1.05f + (float)rng.NextDouble() * 0.30f; // 加寬建築落腳空間：1.05x ~ 1.35x
                    float freeYaw = entry.AlignLongAxisToForward
                        ? (float)(rng.NextDouble() * 24.0 - 12.0)   // 車輛／列車保持大致順向 (±12°)
                        : (float)(rng.NextDouble() * 360.0);         // 建築自由 360° 旋轉打破工整感
                    float tiltX = RandomSignedRange(rng, 3.0f, 6.0f);
                    float tiltZ = RandomSignedRange(rng, 3.0f, 6.0f);
                    float lateralStagger = (turnYaw > 10f) ? 0f : RandomSignedRange(rng, 0.9f, 2.1f);

                    bool spawnTwinCompanion = (b == 1 && !entry.AlignLongAxisToForward);
                    cursor = PlaceBuildingStep(
                        entry,
                        $"{platformSerial:D3}_C{cycleIndex:D2}_{entry.Category}_{entry.Asset.name}",
                        bucket, cursor,
                        turnYaw, desiredGap: 2.2f, desiredDeltaY: variedDeltaY,
                        scaleJitter, freeYaw, tiltX, tiltZ, lateralStagger,
                        spawnTwinCompanion ? DrawNextBuilding(assets.BuildingPool, buildingDeck, rng) : (BuildingEntry?)null,
                        bDifficulty, assets, metrics, rng, stats);

                    sideAnchors.Add(new SideClusterAnchor
                    {
                        Bucket = bucket,
                        Center = cursor.ExitTopCenter - cursor.Forward * (cursor.Length * 0.5f),
                        Forward = cursor.Forward,
                        HalfWidth = cursor.HalfWidth
                    });
                }

                if (cursor.ExitTopCenter.y >= TargetHeight) break;

                // --- (B) Shipping Container PBR 貨櫃段（平放陷阱頂部 / 微傾 -10° 上坡交替） ---
                if (assets.ShippingContainers.Count > 0)
                {
                    TryInsertCheckpointIfNeeded(
                        assets, chunks, ref cursor, towerCenterXZ, metrics, stepDeltaY,
                        ref lastCheckpointY, ref platformSerial, stats);

                    if (cursor.ExitTopCenter.y < TargetHeight)
                    {
                        float turnYaw = EvaluateSpiralTurn(cursor, towerCenterXZ);
                        if (turnYaw > 10f) PlaceTurnGuideSign(assets, GetChunkForY(chunks, cursor.ExitTopCenter.y), cursor, stats);

                        BuildingEntry cont = assets.ShippingContainers[cycleIndex % assets.ShippingContainers.Count];
                        bool isTiltedContainer = (cycleIndex % 2 == 1);
                        int difficulty = GetDifficultyTier(cursor.ExitTopCenter.y);
                        platformSerial++;

                        if (!isTiltedContainer)
                        {
                            ChunkBucket bucket = GetChunkForY(chunks, cursor.ExitTopCenter.y + stepDeltaY);
                            cursor = PlaceShippingContainerFlat(
                                cont.Asset,
                                $"{platformSerial:D3}_C{cycleIndex:D2}_Container_Flat",
                                bucket, cursor,
                                turnYaw, desiredGap: 2.3f, desiredDeltaY: stepDeltaY,
                                difficulty, metrics, assets, rng, stats);
                        }
                        else
                        {
                            ChunkBucket bucket = GetChunkForY(chunks, cursor.ExitTopCenter.y + stepDeltaY + 1.2f);
                            cursor = PlaceShippingContainerTilted(
                                cont.Asset,
                                $"{platformSerial:D3}_C{cycleIndex:D2}_Container_Slope10",
                                bucket, cursor,
                                turnYaw, desiredGap: 2.3f, desiredDeltaY: stepDeltaY,
                                difficulty, metrics, assets, stats);
                        }
                    }
                }

                if (cursor.ExitTopCenter.y >= TargetHeight) break;

                // --- (C) Bombardier 地鐵車廂段（水平空中車頂陷阱 / 微傾 -11° 爬升車廂交替） ---
                if (assets.SubwayCarriages.Count > 0)
                {
                    TryInsertCheckpointIfNeeded(
                        assets, chunks, ref cursor, towerCenterXZ, metrics, stepDeltaY,
                        ref lastCheckpointY, ref platformSerial, stats);

                    if (cursor.ExitTopCenter.y < TargetHeight)
                    {
                        float turnYaw = EvaluateSpiralTurn(cursor, towerCenterXZ);
                        if (turnYaw > 10f) PlaceTurnGuideSign(assets, GetChunkForY(chunks, cursor.ExitTopCenter.y), cursor, stats);

                        BuildingEntry subway = assets.SubwayCarriages[cycleIndex % assets.SubwayCarriages.Count];
                        bool isTiltedSubway = (cycleIndex % 2 == 0); // 與貨櫃錯開，避免連續兩個斜坡或連續兩個水平
                        int difficulty = GetDifficultyTier(cursor.ExitTopCenter.y);
                        platformSerial++;

                        if (!isTiltedSubway)
                        {
                            ChunkBucket bucket = GetChunkForY(chunks, cursor.ExitTopCenter.y + stepDeltaY);
                            cursor = PlaceSubwayCarriageHorizontal(
                                subway.Asset,
                                $"{platformSerial:D3}_C{cycleIndex:D2}_Subway_Horizontal",
                                bucket, cursor,
                                turnYaw, desiredGap: 2.4f, desiredDeltaY: stepDeltaY,
                                difficulty, metrics, assets, rng, stats);
                        }
                        else
                        {
                            ChunkBucket bucket = GetChunkForY(chunks, cursor.ExitTopCenter.y + stepDeltaY + 1.5f);
                            cursor = PlaceSubwayCarriageTilted(
                                subway.Asset,
                                $"{platformSerial:D3}_C{cycleIndex:D2}_Subway_Tilted11",
                                bucket, cursor,
                                turnYaw, desiredGap: 2.3f, desiredDeltaY: stepDeltaY,
                                difficulty, metrics, assets, stats);
                        }
                    }
                }

                if (cursor.ExitTopCenter.y >= TargetHeight) break;

                // --- (D) 專屬陷阱平台段（50%~60% 改用傾斜 10°~14° 的 NYC 紐約大樓取代灰白平台） ---
                {
                    TryInsertCheckpointIfNeeded(
                        assets, chunks, ref cursor, towerCenterXZ, metrics, stepDeltaY,
                        ref lastCheckpointY, ref platformSerial, stats);

                    if (cursor.ExitTopCenter.y < TargetHeight)
                    {
                        float turnYaw = EvaluateSpiralTurn(cursor, towerCenterXZ);
                        if (turnYaw > 10f)
                        {
                            ChunkBucket tb = GetChunkForY(chunks, cursor.ExitTopCenter.y);
                            PlaceTurnGuideSign(assets, tb, cursor, stats);
                            TryPlaceCornerSneakyMine(assets, tb, cursor, GetDifficultyTier(cursor.ExitTopCenter.y), rng, stats);
                        }

                        int difficulty = GetDifficultyTier(cursor.ExitTopCenter.y);
                        platformSerial++;
                        ChunkBucket bucket = GetChunkForY(chunks, cursor.ExitTopCenter.y + stepDeltaY);
                        int trapVariant = cycleIndex % 3;
                        bool replaceWithNyc = assets.NycBuildings.Count > 0 &&
                                              (trapVariant == 0 || trapVariant == 1) &&
                                              (cycleIndex % 5 != 0 && cycleIndex % 5 != 3);

                        if (replaceWithNyc)
                        {
                            BuildingEntry nyc = DrawNextBuilding(assets.NycBuildings, nycDeck, rng);
                            float slopeDeg = -(10.0f + (float)rng.NextDouble() * 4.0f); // -10° ~ -14°
                            float len = trapVariant == 0 ? 13.5f : 16.0f;
                            cursor = PlaceTiltedNycBuildingPlatform(
                                nyc.Asset,
                                $"{platformSerial:D3}_C{cycleIndex:D2}_NYC_TiltedPlatform",
                                bucket, cursor, turnYaw, desiredGap: 2.3f, desiredDeltaY: stepDeltaY,
                                targetLength: len, minWidth: 6.2f, tiltAngleX: slopeDeg,
                                difficulty, spawnRollingLog: false, assets, metrics, rng, stats);
                        }
                        else if (trapVariant == 0)
                        {
                            cursor = PlaceTrapDeckWithRealTraps(
                                assets, $"{platformSerial:D3}_C{cycleIndex:D2}_TrapDeck",
                                bucket, cursor, turnYaw, desiredGap: 2.4f, desiredDeltaY: stepDeltaY,
                                difficulty, metrics, rng, stats);
                        }
                        else if (trapVariant == 1)
                        {
                            cursor = PlaceTrapBridgeWithRealTraps(
                                assets, $"{platformSerial:D3}_C{cycleIndex:D2}_TrapBridge",
                                bucket, cursor, turnYaw, desiredGap: 2.4f, desiredDeltaY: stepDeltaY,
                                difficulty, metrics, rng, stats);
                        }
                        else
                        {
                            cursor = PlaceTrapBeamWithRealTraps(
                                assets, $"{platformSerial:D3}_C{cycleIndex:D2}_TrapBeam",
                                bucket, cursor, turnYaw, desiredGap: 2.3f, desiredDeltaY: stepDeltaY,
                                difficulty, metrics, stats);
                        }
                    }
                }

                if (cursor.ExitTopCenter.y >= TargetHeight) break;

                // --- (E) 快速爬升斜坡段（約 55%~60% 以橫倒微傾 12°~16° 的 NYC 紐約大樓取代灰白斜坡，其餘保留 TrapRamp） ---
                const int rampsPerCycle = 4;
                for (int r = 0; r < rampsPerCycle && cursor.ExitTopCenter.y < TargetHeight; r++)
                {
                    TryInsertCheckpointIfNeeded(
                        assets, chunks, ref cursor, towerCenterXZ, metrics, stepDeltaY,
                        ref lastCheckpointY, ref platformSerial, stats);
                    if (cursor.ExitTopCenter.y >= TargetHeight) break;

                    float rampTurn = EvaluateSpiralTurn(cursor, towerCenterXZ);
                    if (rampTurn > 10f)
                    {
                        ChunkBucket tb = GetChunkForY(chunks, cursor.ExitTopCenter.y);
                        PlaceTurnGuideSign(assets, tb, cursor, stats);
                        TryPlaceCornerSneakyMine(assets, tb, cursor, GetDifficultyTier(cursor.ExitTopCenter.y), rng, stats);
                    }

                    int difficulty = GetDifficultyTier(cursor.ExitTopCenter.y);
                    platformSerial++;
                    ChunkBucket rampBucket = GetChunkForY(chunks, cursor.ExitTopCenter.y + rampEntryDeltaY + 2.0f);

                    bool spawnLog = (r % 2 == 0) || (difficulty == 2 && r == 3);
                    bool spawnMidHazard = (difficulty >= 1 && r == 1) || (difficulty == 2 && r == 2);
                    bool useNycRamp = assets.NycBuildings.Count > 0 &&
                                      (r == 1 || r == 3 || (cycleIndex % 2 == 0 && r == 2));

                    if (useNycRamp)
                    {
                        BuildingEntry nyc = DrawNextBuilding(assets.NycBuildings, nycDeck, rng);
                        float slopeDeg = -(12.0f + (float)rng.NextDouble() * 4.0f); // -12° ~ -16°
                        cursor = PlaceTiltedNycBuildingPlatform(
                            nyc.Asset,
                            $"{platformSerial:D3}_C{cycleIndex:D2}_NYC_TiltedRamp_{r + 1}",
                            rampBucket, cursor, rampTurn, desiredGap: 2.3f, desiredDeltaY: rampEntryDeltaY,
                            targetLength: 16.5f, minWidth: 6.0f, tiltAngleX: slopeDeg,
                            difficulty, spawnRollingLog: spawnLog, assets, metrics, rng, stats);
                    }
                    else
                    {
                        cursor = PlaceRampWithRealTraps(
                            assets,
                            $"{platformSerial:D3}_C{cycleIndex:D2}_Ramp_{r + 1}",
                            rampBucket, cursor,
                            rampTurn, desiredGap: 2.3f, desiredDeltaY: rampEntryDeltaY,
                            difficulty, spawnLog, spawnMidHazard, metrics, stats);
                    }
                }

                cycleIndex++;
            }

            // 6. 最高點建立專屬完結平台（Finish_Platform）並擺好 FinishRing.prefab
            float finishTurn = EvaluateSpiralTurn(cursor, towerCenterXZ);
            if (finishTurn > 10f) PlaceTurnGuideSign(assets, GetChunkForY(chunks, cursor.ExitTopCenter.y), cursor, stats);

            ChunkBucket summitBucket = chunks[ChunkCount - 1];
            Vector3 finishPlatformPos = PlaceFinishPlatform(
                assets, summitBucket, cursor,
                finishTurn, desiredGap: 2.4f, desiredDeltaY: stepDeltaY, metrics, stats,
                out float finishTopY);
            stats.TrapPlatformCount++;

            summitBucket.MaxY = Mathf.Max(ChunkCount * ChunkHeight, finishTopY + 60f);

            // 6.5 在主路線兩側與下方間隙穿插「大幅度傾斜（±15°~35°）雜亂懸空建築／貨櫃」，並嚴格通過防卡死檢查
            PopulateSideChaoticDecorClusters(assets, sideAnchors, buildingDeck, rng, stats);

            // 6.8 全面巡檢並補齊所有水泥護欄／封鎖路障的 7.0m 零摩擦 AntiJumpWall（確保零漏掛）
            EnsureAllBarriersHaveAntiJumpWalls(remodelRoot, stats);

            // 7. 底部生成超大範圍 KillZone.prefab（放在 World_ChainedRemodel 根目錄常駐啟用）
            Bounds fullCourseBounds = ComputeWorldBounds(remodelRoot);
            if (startingPlaza != null)
            {
                fullCourseBounds.Encapsulate(ComputeWorldBounds(startingPlaza));
            }
            BoxCollider killZoneBox = PlaceBottomKillZone(assets.KillZone, remodelRoot.transform, fullCourseBounds, startTopCenter.y);

            // 8. 註冊 6 個 100m Chunk 給 HeightChunkStreamer、更新天空高度並同步 OnlyUpHUD（目標高度 550m）
            bool streamerRegistered = UpdateManagerWith100mChunks(
                activeScene, playerObj.transform, activeCamera, chunks, finishTopY, stats.CheckpointCount);

            Undo.CollapseUndoOperations(undoGroup);
            Selection.activeGameObject = remodelRoot;
            EditorSceneManager.MarkSceneDirty(activeScene);

            // 9. Console 完整統計報表
            int totalContainers = stats.ShippingContainerFlatCount + stats.ShippingContainerTiltedCount;
            int totalSubways = stats.SubwayHorizontalCount + stats.SubwayTiltedCount;
            int totalPlatforms = stats.BuildingCount + stats.NycTiltedPlatformCount + totalContainers + totalSubways + stats.TrapPlatformCount + stats.RampCount;
            int totalGuidanceAndBarriers = stats.SignCount + stats.ConeBarrelCount + stats.ConcreteBarrierCount;
            float totalClimbHeight = finishTopY - startTopCenter.y;

            var report = new StringBuilder();
            report.AppendLine($"[ChainedSceneRemodeler] 550m NYC 斜放大樓 + 五點防浮空 + 高密度正式陷阱關卡改造完成（場景：{activeScene.name}）！");
            report.AppendLine($"  • 跳躍物理（{metrics.SourceLabel}）：最大跳高 {metrics.MaxJumpHeight:F2}m / 衝刺跳距 {metrics.MaxJumpDistanceRun:F2}m -> 75% 安全上限：safeJumpHeight={metrics.SafeJumpHeight:F3}m、safeJumpDistance={metrics.SafeJumpDistance:F3}m");
            report.AppendLine($"  • 舊場景清理：已移除 {removedSummitCount} 個舊終點／頂端大平台，並停用舊 World_2KM（保留 StartingPlaza_0m 與核心系統）");
            report.AppendLine($"  • 最終總高度：{totalClimbHeight:F2} m（起點 Y={startTopCenter.y:F2} -> 完結平台頂面 Y={finishTopY:F2}）");
            report.AppendLine($"  • 總平台數：{totalPlatforms} 座（另含並排加寬輔助建築 {stats.TwinCompanionCount} 座 + 側邊懸空交錯建築／貨櫃 {stats.SideChaoticDecorCount} 座 [防卡死避讓跳過 {stats.SideChaoticSkippedCount} 處]）");
            report.AppendLine($"      - 主路線建築／車輛：{stats.BuildingCount} 座（自由旋轉 + ±3°~6° 微傾錯落）");
            report.AppendLine($"      - NYC 傾斜大樓斜坡／平台：{stats.NycTiltedPlatformCount} 座（取代約 55% 灰白 TrapPlatforms，傾角 10°~16°）");
            report.AppendLine($"      - PBR 貨櫃：{totalContainers} 座（平放 {stats.ShippingContainerFlatCount} / 微傾 -10° {stats.ShippingContainerTiltedCount}）");
            report.AppendLine($"      - Bombardier 地鐵車廂：{totalSubways} 座（水平車頂 {stats.SubwayHorizontalCount} / 微傾 -11° {stats.SubwayTiltedCount}）");
            report.AppendLine($"      - 灰白陷阱／休息／完結平台：{stats.TrapPlatformCount} 座");
            report.AppendLine($"      - 灰白滾木斜坡：{stats.RampCount} 座");
            report.AppendLine($"  • 存檔環數量：{stats.CheckpointCount} 個（CheckpointOrder 1 ~ {stats.CheckpointCount}，每約 {CheckpointIntervalY:F0}m 一座）");
            report.AppendLine($"  • 引導與障礙物總數：{totalGuidanceAndBarriers} 個（路標／警示牌 {stats.SignCount}、三角錐／交通桶 {stats.ConeBarrelCount}、水泥護欄／路障 {stats.ConcreteBarrierCount}）");
            report.AppendLine($"  • 浮空建築補底板（BottomCap）：共補齊 {stats.BottomCapCount} 座（防下方仰視鏤空穿透，無 Collider 不干擾跳躍）");
            int totalBlockadePoints = stats.ChokeLineCount + stats.FullWidthSpikeRowCount + stats.ZigZagAntiBypassRowCount;
            report.AppendLine($"  • 防繞路封鎖強化總覽：共更新 {totalBlockadePoints} 處封鎖點（貼邊封鎖線 {stats.ChokeLineCount} 道、全寬尖刺封路 {stats.FullWidthSpikeRowCount} 排、寬平台 Zig-Zag 交錯封路 {stats.ZigZagAntiBypassRowCount} 組）");
            report.AppendLine($"      - 邊緣無縫護欄（外凸 +{ChokeEdgeOverhang:F2}m、縫隙 <= {MaxAllowedBarrierGap:F2}m）：封鎖線水泥護欄 {stats.ChokeBarricadeCount} 座（全場景水泥護欄共 {stats.ConcreteBarrierCount} 座）、邊緣防偷渡補位 {stats.EdgeAntiSneakTrapCount} 個");
            report.AppendLine($"      - AntiJumpWall（高度 {AntiJumpWallHeight:F1}m、自底座向上＋零摩擦 PhysicsMaterial）：共 {stats.AntiJumpWallCount} 面（含巡檢補齊 {stats.BackfilledAntiJumpWallCount} 面，覆蓋全部水泥護欄）");
            report.AppendLine($"  • 陷阱判定手感微調（已存檔 Prefab）：");
            report.AppendLine($"      - 地雷（{upgradedMinePrefabs} 個 Prefab，寬扁型 BoxCollider）：觸發盒尺寸 ({actualMineBoxSize.x:F2} x {actualMineBoxSize.y:F2} x {actualMineBoxSize.z:F2})m（貼地高度 0~{actualMineBoxSize.y:F2}m，可輕鬆跳過）、爆炸半徑 {actualMineBlastRadius:F2}m");
            report.AppendLine($"      - 雷射牆（LaserBarrier）：光束柱寬 {TargetLaserPillarHalfX * 2f:F2}m、Trigger 尺寸 ({actualLaserSize.x:F2} x {actualLaserSize.y:F2} x {actualLaserSize.z:F2})m");
            report.AppendLine($"      - 地刺（FloorSpikeTrap）：Trigger 尺寸 ({actualSpikeSize.x:F2} x {actualSpikeSize.y:F2} x {actualSpikeSize.z:F2})m（水平 1.19x、垂直 +0.30m）");
            report.AppendLine($"  • 滾木陷阱效能與節奏優化：生成間隔 {actualLogInterval:F1}s、同時上限 {actualLogMaxActive} 根、基礎寬度 {actualLogWidth:F2}m（覆蓋 5m 斜坡 95%，寬大樓自適應 92%）、啟動距離 {actualLogActDist:F0}m、存活 {actualLogLife:F1}s、離坡下墜 {actualLogDrop:F0}m 立即銷毀");
            report.AppendLine($"  • 五點貼地檢查自動剔除浮空：陷阱 {stats.PrunedFloatingTrapsCount} 個（其中尖刺 {stats.PrunedFloatingSpikesCount} 個）、水泥護欄 {stats.PrunedFloatingBarriersCount} 個");
            report.AppendLine($"  • 防穿模空間淨空檢查（IsAreaClear + OverlapBox + 0.2m 緩衝）：自動偏移微調成功 {stats.AntiClipNudgedCount} 個、因穿模移除 {stats.AntiClipRemovedCount} 個（陷阱 {stats.AntiClipRemovedTrapsCount} / 護欄 {stats.AntiClipRemovedBarriersCount} / 路標道具 {stats.AntiClipRemovedPropsCount}）");
            report.AppendLine($"  • 實際擺放正式陷阱總數：{stats.TotalTraps} 個（平均每座主平台 {(totalPlatforms > 0 ? (float)stats.TotalTraps / totalPlatforms : 0f):F2} 個陷阱）");
            report.AppendLine($"      ★ 尖刺（Spikes）：{stats.SpikeCount} 個");
            report.AppendLine($"      ★ 一般地雷（Normal Mines）：{stats.NormalMineCount} 個");
            report.AppendLine($"      ★ 詭雷（Sneaky Mines）：{stats.SneakyMineCount} 個（護欄後方 {stats.SneakyBehindBarrierCount} / 轉角邊緣 {stats.SneakyCornerEdgeCount} / 落點旁 {stats.SneakyLandingSideCount}）");
            report.AppendLine($"      ★ 其他陷阱（Laser / RollingLog / CrossWood 等）：{stats.OtherTrapsCount} 個");
            report.AppendLine("      ▸ 各陷阱 Prefab 細項：");
            foreach (var kv in stats.TrapsByType)
            {
                report.AppendLine($"         - {kv.Key}：{kv.Value} 個");
            }
            report.AppendLine($"  • 完結平台座標（Finish_Platform）：{finishPlatformPos}（FinishRing 已置中於頂面）");
            report.AppendLine($"  • 底部 KillZone：中心 ({killZoneBox.transform.position.x:F1}, {killZoneBox.transform.position.y:F1}, {killZoneBox.transform.position.z:F1})，覆蓋範圍 {killZoneBox.size.x:F0}m x {killZoneBox.size.z:F0}m");
            report.AppendLine($"  • HeightChunkStreamer 串流整合：{(streamerRegistered ? $"已註冊全部 {ChunkCount} 個 100m Chunk（updateInterval=0.05s）" : "場景找不到 HeightChunkStreamer")}");
            report.AppendLine("  • 各 100m Chunk 統計：");
            for (int i = 0; i < chunks.Length; i++)
            {
                ChunkBucket c = chunks[i];
                report.AppendLine($"      - {c.Root.name} (Y: {c.MinY:F0}~{c.MaxY:F0}m)：平台 {c.PlatformCount}、正式陷阱 {c.TrapCount}、引導／護欄 {c.PropCount}、側邊交錯建築 {c.SideDecorCount}、存檔環 {c.CheckpointCount}");
            }
            Debug.Log(report.ToString());
        }

        // 0 = 前段 (0~150m 中等密度), 1 = 中段 (150~350m 高密度交錯), 2 = 後段 (350~550m 密集高壓區)
        private static int GetDifficultyTier(float worldY)
        {
            if (worldY < 150f) return 0;
            if (worldY < 350f) return 1;
            return 2;
        }

        // =========================================================================
        // 資源全面掃描（含四包新 Asset Store 素材 + 正式 Traps）
        // =========================================================================

        private static ScannedAssets ScanProjectAssets()
        {
            var assets = new ScannedAssets
            {
                SafePad = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabSafePad),
                Deck = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabDeck),
                Bridge = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabBridge),
                Beam = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabBeam),
                Ramp = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabRamp),
                CheckpointRing = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabCheckpointRing),
                FinishRing = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabFinishRing),
                KillZone = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabKillZone),
                SafePadMaterial = AssetDatabase.LoadAssetAtPath<Material>(SafePadMatPath)
            };

            var seenBuildingPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenContainerPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenBombardPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenNycPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. 既有建築素材（擴大基礎橫向寬度，增加閃避與落腳空間）
            ScanFolderIntoBuildingPool(HousesDir, "Houses", 9.0f, false, false, assets.BuildingPool, assets.HousesPaths, seenBuildingPaths);
            ScanFolderIntoBuildingPool(ModularDir, "Modular", 8.2f, false, false, assets.BuildingPool, assets.ModularPaths, seenBuildingPaths);
            ScanFolderIntoBuildingPool(ArenaDir, "Arena", 11.0f, false, true, assets.BuildingPool, assets.ArenaPaths, seenBuildingPaths);
            ScanFolderIntoBuildingPool(ExtraBuildingsDir, "ExtraBuildings", 9.5f, false, false, assets.BuildingPool, assets.ExtraBuildingPaths, seenBuildingPaths, includeModels: true, duplicateWeight: 2);
            ScanKeywordAssets("hlf-life_2", "HL2", 13.5f, alignLongAxis: true, useFittedBox: true, assets.BuildingPool, assets.Hl2Paths, seenBuildingPaths, duplicateWeight: 2);

            // 2. Cartoon City FREE 建築與整台車輛（過濾 NightLight/Light/Window/Glow/Decal/Sign/Tree/Plant/Bush/Lamp 等非實體與輪胎零件）
            ScanFolderIntoBuildingPool(CartoonCityBuildings, "CartoonCity", 10.5f, false, true, assets.BuildingPool, assets.CartoonCityBuildingPaths, seenBuildingPaths, duplicateWeight: 2);
            ScanCartoonCityWholeVehicles(assets, seenBuildingPaths);

            // 2.5 (HDRP) NYC-Like City Buildings Set：保留完整高樓並改採「放倒成 15°~20° 側面斜坡」策略
            ScanNycBuildings(assets, seenNycPaths, seenBuildingPaths);

            // 3. Shipping Container PBR 貨櫃 Prefab
            ScanFolderIntoBuildingPool(ShippingContainerDir, "ShippingContainer", 12.0f, true, true, assets.ShippingContainers, assets.ShippingContainerPaths, seenContainerPaths);

            // 4. Bombardier 地鐵車廂
            ScanKeywordAssets("bombard", "Subway", SubwayTargetLength, alignLongAxis: true, useFittedBox: true, assets.SubwayCarriages, assets.BombardPaths, seenBombardPaths, duplicateWeight: 1);

            // 5. Traffic Control Pack1 引導路標、警示牌、三角錐與交通桶
            ScanTrafficControlProps(assets);

            // 6. Concrete Barriers Pack 水泥護欄
            ScanConcreteBarriers(assets);

            // 7. Assets/Prefabs/Traps/ 正式陷阱 Prefab
            ScanTrapPrefabs(assets);

            if (assets.BuildingPool.Count == 0 && assets.Deck != null)
            {
                assets.BuildingPool.Add(new BuildingEntry
                {
                    Asset = assets.Deck,
                    AssetPath = PrefabDeck,
                    Category = "Fallback",
                    BaseFootprint = 10f
                });
            }

            return assets;
        }

        private static void ScanNycBuildings(
            ScannedAssets assets,
            HashSet<string> seenNycPaths,
            HashSet<string> seenBuildingPaths)
        {
            // 保留 NYC 紐約高樓（改採「放倒 70°~75° 成 15°~20° 側面可走斜坡」策略，兼具視覺特色與爬升效率）
            ScanFolderIntoBuildingPool(
                NycBuildingsDir, "NYCBuilding", 12.0f,
                alignLongAxis: false, useFittedBox: true,
                assets.NycBuildings, assets.NycBuildingPaths, seenNycPaths);

            if (assets.NycBuildings.Count == 0)
            {
                string[] guids = AssetDatabase.FindAssets("t:Prefab", new[] { "Assets" });
                Array.Sort(guids, StringComparer.Ordinal);
                for (int i = 0; i < guids.Length; i++)
                {
                    string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                    if (string.IsNullOrEmpty(path)) continue;
                    if (path.IndexOf("NYC", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (path.IndexOf("/Buildings/", StringComparison.OrdinalIgnoreCase) < 0) continue;

                    string fileName = Path.GetFileNameWithoutExtension(path);
                    if (IsExcludedNonSolidPrefab(fileName)) continue;
                    if (!seenNycPaths.Add(path)) continue;

                    GameObject go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                    if (go == null) continue;

                    assets.NycBuildingPaths.Add(path);
                    assets.NycBuildings.Add(new BuildingEntry
                    {
                        Asset = go,
                        AssetPath = path,
                        Category = "NYCBuilding",
                        BaseFootprint = 12.0f,
                        AlignLongAxisToForward = false,
                        UseFittedBoxCollider = true
                    });
                }
            }

            for (int i = 0; i < assets.NycBuildings.Count; i++)
            {
                BuildingEntry entry = assets.NycBuildings[i];
                if (seenBuildingPaths.Add(entry.AssetPath))
                {
                    assets.BuildingPool.Add(entry);
                }
            }
        }

        private static void ScanCartoonCityWholeVehicles(ScannedAssets assets, HashSet<string> seenPaths)
        {
            if (!AssetDatabase.IsValidFolder(CartoonCityCars)) return;

            string[] guids = AssetDatabase.FindAssets("t:Prefab", new[] { CartoonCityCars });
            Array.Sort(guids, StringComparer.Ordinal);
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                string fileName = Path.GetFileNameWithoutExtension(path);
                // 濾掉單獨的輪子、尾翼零件與非實體燈飾 Prefab，只收錄完整車輛
                if (fileName.IndexOf("Wheel", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    fileName.IndexOf("Spoiler", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    IsExcludedNonSolidPrefab(fileName))
                {
                    continue;
                }

                if (!seenPaths.Add(path)) continue;
                GameObject go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (go == null) continue;

                assets.CartoonCityCarPaths.Add(path);
                var entry = new BuildingEntry
                {
                    Asset = go,
                    AssetPath = path,
                    Category = "CartoonCar",
                    BaseFootprint = 6.4f,
                    AlignLongAxisToForward = true,
                    UseFittedBoxCollider = true
                };
                assets.BuildingPool.Add(entry);
                assets.BuildingPool.Add(entry); // 提高車輛登場感
            }
        }

        private static void ScanTrafficControlProps(ScannedAssets assets)
        {
            if (!AssetDatabase.IsValidFolder(TrafficControlDir)) return;

            string[] guids = AssetDatabase.FindAssets("t:Prefab", new[] { TrafficControlDir });
            Array.Sort(guids, StringComparer.Ordinal);
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                string name = Path.GetFileNameWithoutExtension(path);
                GameObject go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (go == null) continue;

                if (name.IndexOf("ChevronRight", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("CurveAhead", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    assets.TurnRightSigns.Add(go);
                    assets.TrafficControlPaths.Add(path);
                }
                else if (name.IndexOf("CautionDiamond", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         name.IndexOf("HazardSign", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         name.IndexOf("BiohazardDiamond", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         name.IndexOf("MenAtWorkTempSign", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    assets.WarningSigns.Add(go);
                    assets.TrafficControlPaths.Add(path);
                }
                else if (name.IndexOf("Baricade", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         name.IndexOf("Barricade", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         name.IndexOf("guardrailSection", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    assets.TrafficBarricades.Add(go);
                    assets.TrafficControlPaths.Add(path);
                }
                else if (name.IndexOf("trafficCone", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         name.IndexOf("trafficBarrel", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         name.IndexOf("DelineatorYellow", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         name.IndexOf("DelineatorBlue", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    assets.ConesAndBarrels.Add(go);
                    assets.TrafficControlPaths.Add(path);
                }
            }
        }

        private static void ScanConcreteBarriers(ScannedAssets assets)
        {
            if (!AssetDatabase.IsValidFolder(ConcreteBarriersDir)) return;

            string[] guids = AssetDatabase.FindAssets("t:Prefab", new[] { ConcreteBarriersDir });
            Array.Sort(guids, StringComparer.Ordinal);
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                GameObject go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (go == null) continue;
                assets.ConcreteBarriers.Add(go);
                assets.ConcreteBarrierPaths.Add(path);
            }
        }

        private static void ScanTrapPrefabs(ScannedAssets assets)
        {
            if (!AssetDatabase.IsValidFolder(TrapsDir)) return;

            string[] guids = AssetDatabase.FindAssets("t:Prefab", new[] { TrapsDir });
            Array.Sort(guids, StringComparer.Ordinal);
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                if (path.IndexOf("/_Internal/", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                string name = Path.GetFileNameWithoutExtension(path);
                GameObject go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (go == null) continue;

                assets.TrapPrefabPaths.Add(path);
                if (name.IndexOf("Spike", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    assets.SpikePrefabs.Add(go);
                    if (name.IndexOf("FloorSpike", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        assets.FloorSpikePrefabs.Add(go);
                    }
                }
                if (name.IndexOf("Mine", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("Landmine", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    assets.MinePrefabs.Add(go);
                }

                if (name.Equals("LandmineTrap_Instant", StringComparison.OrdinalIgnoreCase)) assets.LandmineInstant = go;
                else if (name.Equals("LandmineTrap_Delayed", StringComparison.OrdinalIgnoreCase)) assets.LandmineDelayed = go;
                else if (name.Equals("FloorSpikeTrap_A", StringComparison.OrdinalIgnoreCase)) assets.FloorSpikeA = go;
                else if (name.Equals("FloorSpikeTrap_B", StringComparison.OrdinalIgnoreCase)) assets.FloorSpikeB = go;
                else if (name.Equals("WoodSpikeBarrierTrap", StringComparison.OrdinalIgnoreCase)) assets.WoodSpikeBarrier = go;
                else if (name.Equals("CrossWoodTrap", StringComparison.OrdinalIgnoreCase)) assets.CrossWoodTrap = go;
                else if (name.Equals("LaserBarrierTrap_Timed", StringComparison.OrdinalIgnoreCase)) assets.LaserTimed = go;
                else if (name.Equals("LaserBarrierTrap_Moving", StringComparison.OrdinalIgnoreCase)) assets.LaserMoving = go;
                else if (name.Equals("LaserBarrierTrap_Rotating", StringComparison.OrdinalIgnoreCase)) assets.LaserRotating = go;
                else if (name.Equals("RollingLogSpawner", StringComparison.OrdinalIgnoreCase)) assets.RollingLogSpawner = go;
            }
        }

        private static void ScanFolderIntoBuildingPool(
            string folderPath,
            string category,
            float baseFootprint,
            bool alignLongAxis,
            bool useFittedBox,
            List<BuildingEntry> targetPool,
            List<string> pathLog,
            HashSet<string> seenPaths,
            bool includeModels = false,
            int duplicateWeight = 1)
        {
            if (!AssetDatabase.IsValidFolder(folderPath)) return;

            string filter = includeModels ? "t:GameObject" : "t:Prefab";
            string[] guids = AssetDatabase.FindAssets(filter, new[] { folderPath });
            Array.Sort(guids, StringComparer.Ordinal);

            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                if (string.IsNullOrEmpty(path) || !seenPaths.Add(path)) continue;

                string fileName = Path.GetFileNameWithoutExtension(path);
                if (IsExcludedNonSolidPrefab(fileName)) continue;

                GameObject go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (go == null) continue;

                pathLog.Add(path);
                var entry = new BuildingEntry
                {
                    Asset = go,
                    AssetPath = path,
                    Category = category,
                    BaseFootprint = baseFootprint,
                    AlignLongAxisToForward = alignLongAxis,
                    UseFittedBoxCollider = useFittedBox
                };

                for (int w = 0; w < duplicateWeight; w++) targetPool.Add(entry);
            }
        }

        private static void ScanKeywordAssets(
            string keyword,
            string category,
            float baseFootprint,
            bool alignLongAxis,
            bool useFittedBox,
            List<BuildingEntry> targetPool,
            List<string> pathLog,
            HashSet<string> seenPaths,
            int duplicateWeight)
        {
            string[] guids = AssetDatabase.FindAssets(keyword, new[] { "Assets" });
            var prefabCandidates = new List<string>();
            var modelCandidates = new List<string>();

            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                if (string.IsNullOrEmpty(path)) continue;
                string fileName = Path.GetFileName(path);
                if (fileName.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) < 0) continue;

                if (path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) prefabCandidates.Add(path);
                else if (path.EndsWith(".glb", StringComparison.OrdinalIgnoreCase) ||
                         path.EndsWith(".gltf", StringComparison.OrdinalIgnoreCase) ||
                         path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase) ||
                         path.EndsWith(".obj", StringComparison.OrdinalIgnoreCase))
                {
                    modelCandidates.Add(path);
                }
            }

            List<string> chosen = prefabCandidates.Count > 0 ? prefabCandidates : modelCandidates;
            chosen.Sort(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < chosen.Count; i++)
            {
                string path = chosen[i];
                if (!seenPaths.Add(path)) continue;
                GameObject go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (go == null) continue;

                pathLog.Add(path);
                var entry = new BuildingEntry
                {
                    Asset = go,
                    AssetPath = path,
                    Category = category,
                    BaseFootprint = baseFootprint,
                    AlignLongAxisToForward = alignLongAxis,
                    UseFittedBoxCollider = useFittedBox
                };

                for (int w = 0; w < duplicateWeight; w++) targetPool.Add(entry);
            }
        }

        private static void LogScannedAssetInventory(ScannedAssets assets)
        {
            var sb = new StringBuilder();
            sb.AppendLine("[ChainedSceneRemodeler] 已掃描完成全部素材清單：");
            AppendCompactList(sb, $"NYC 紐約大樓 (HDRP->URP) ({assets.NycBuildingPaths.Count})", assets.NycBuildingPaths, maxPrint: 12);
            AppendCompactList(sb, $"Shipping Container PBR ({assets.ShippingContainerPaths.Count})", assets.ShippingContainerPaths);
            AppendCompactList(sb, $"Cartoon City FREE 建築 ({assets.CartoonCityBuildingPaths.Count})", assets.CartoonCityBuildingPaths);
            AppendCompactList(sb, $"Cartoon City FREE 車輛 ({assets.CartoonCityCarPaths.Count})", assets.CartoonCityCarPaths);
            AppendCompactList(sb, $"Bombardier 地鐵車廂 ({assets.BombardPaths.Count})", assets.BombardPaths);
            AppendCompactList(sb, $"HL2 列車 ({assets.Hl2Paths.Count})", assets.Hl2Paths);
            AppendCompactList(sb, $"Houses ({assets.HousesPaths.Count})", assets.HousesPaths, maxPrint: 8);
            AppendCompactList(sb, $"Modular ({assets.ModularPaths.Count})", assets.ModularPaths);
            AppendCompactList(sb, $"Arena ({assets.ArenaPaths.Count})", assets.ArenaPaths);
            AppendCompactList(sb, $"ExtraBuildings ({assets.ExtraBuildingPaths.Count})", assets.ExtraBuildingPaths);
            AppendCompactList(sb, $"Traffic Control Pack1 引導素材 ({assets.TrafficControlPaths.Count})", assets.TrafficControlPaths);
            AppendCompactList(sb, $"Concrete Barriers Pack 水泥護欄 ({assets.ConcreteBarrierPaths.Count})", assets.ConcreteBarrierPaths);
            AppendCompactList(sb, $"正式陷阱 Prefab ({assets.TrapPrefabPaths.Count})", assets.TrapPrefabPaths);
            Debug.Log(sb.ToString());
        }

        private static void AppendCompactList(StringBuilder sb, string title, List<string> paths, int maxPrint = 20)
        {
            sb.AppendLine($"  ▸ {title}:");
            if (paths.Count == 0)
            {
                sb.AppendLine("      (無)");
                return;
            }
            int limit = Mathf.Min(paths.Count, maxPrint);
            for (int i = 0; i < limit; i++)
            {
                sb.AppendLine($"      [{i + 1}] {paths[i]}");
            }
            if (paths.Count > maxPrint)
            {
                sb.AppendLine($"      ...（其餘 {paths.Count - maxPrint} 項省略）");
            }
        }

        private static BuildingEntry DrawNextBuilding(List<BuildingEntry> pool, List<BuildingEntry> deck, System.Random rng)
        {
            if (deck.Count == 0)
            {
                deck.AddRange(pool);
                for (int i = deck.Count - 1; i > 0; i--)
                {
                    int j = rng.Next(i + 1);
                    (deck[i], deck[j]) = (deck[j], deck[i]);
                }
            }
            int lastIdx = deck.Count - 1;
            BuildingEntry picked = deck[lastIdx];
            deck.RemoveAt(lastIdx);
            return picked;
        }

        // =========================================================================
        // 建築、PBR 貨櫃（平放 + 微傾 -10°）與 Bombardier 地鐵車廂（水平 + 微傾 -11°）
        // =========================================================================

        private static RouteCursor PlaceBuildingStep(
            BuildingEntry entry,
            string instanceName,
            ChunkBucket bucket,
            RouteCursor prev,
            float turnYaw,
            float desiredGap,
            float desiredDeltaY,
            float scaleJitter,
            float freeYaw,
            float tiltX,
            float tiltZ,
            float lateralStagger,
            BuildingEntry? companionEntry,
            int difficulty,
            ScannedAssets assets,
            JumpMetrics metrics,
            System.Random rng,
            PlacementStats stats)
        {
            int nextSide = turnYaw > 10f ? (prev.SideIndex + 1) % 4 : prev.SideIndex;
            Vector3 nextDir = CardinalDirections[nextSide];
            Vector3 rightDir = Vector3.Cross(Vector3.up, nextDir).normalized;

            float clampedDeltaY = Mathf.Clamp(desiredDeltaY, -metrics.SafeJumpHeight, metrics.SafeJumpHeight);
            float maxSafeGap = metrics.ComputeSafeHorizontalGap(clampedDeltaY);

            // 若有左右錯落偏移，確保 2D 斜向跳躍總距離仍嚴格 <= maxSafeGap（75% 安全上限）
            float maxLateral = Mathf.Min(Mathf.Abs(lateralStagger), maxSafeGap * 0.45f);
            float actualLateral = Mathf.Sign(lateralStagger) * maxLateral;
            float maxForwardForDiag = Mathf.Sqrt(Mathf.Max(1.0f, maxSafeGap * maxSafeGap - actualLateral * actualLateral));
            float clampedGap = Mathf.Clamp(desiredGap, 1.2f, maxForwardForDiag);

            Vector3 takeoffEdge = ComputeTakeoffEdge(prev, nextDir, turnYaw);
            Vector3 targetEntryTop = takeoffEdge
                                     + nextDir * clampedGap
                                     + rightDir * actualLateral
                                     + Vector3.up * clampedDeltaY;

            GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(entry.Asset, bucket.Root.transform);
            go.name = instanceName;
            go.transform.position = Vector3.zero;
            go.transform.rotation = Quaternion.identity;

            // 使用貼合模型外型的 MeshCollider（避免最外層隱形巨型 BoxCollider 蓋住空氣）
            EnsureExactMeshCollidersAndDefaultLayer(go, stripCoarseColliders: true);

            Bounds rawBounds = ComputeWorldBounds(go);
            float extraYaw = freeYaw;
            if (entry.AlignLongAxisToForward && rawBounds.size.x > rawBounds.size.z * 1.15f)
            {
                extraYaw += 90f;
            }

            float maxHoriz = Mathf.Max(rawBounds.size.x, rawBounds.size.z);
            float targetFootprint = entry.BaseFootprint * scaleJitter;
            float baseScale = 1f;
            if (maxHoriz > 0.01f)
            {
                if (entry.AlignLongAxisToForward || maxHoriz > targetFootprint)
                {
                    baseScale = Mathf.Clamp(targetFootprint / maxHoriz, 0.01f, 3.0f);
                }
                else if (maxHoriz < 4.5f)
                {
                    baseScale = (5.2f * scaleJitter) / maxHoriz;
                }
                else
                {
                    baseScale = scaleJitter;
                }
            }

            go.transform.localScale = go.transform.localScale * baseScale;
            Physics.SyncTransforms();
            Bounds uprightScaledBounds = ComputeWorldBounds(go);

            // 若建築直立高度 > 8m（排除車輛），將大樓放倒 72.5° 讓側面外牆朝上形成 17.5° 上坡大斜面，並貼合透明平滑 BoxCollider
            if (entry.Category != "CartoonCar" && uprightScaledBounds.size.y > TallBuildingToppleHeightThreshold)
            {
                if (AddBottomCap(go)) stats.BottomCapCount++;

                float preYaw = uprightScaledBounds.size.z > uprightScaledBounds.size.x * 1.15f ? 90f : 0f;
                go.transform.rotation = Quaternion.LookRotation(nextDir, Vector3.up) *
                                        Quaternion.Euler(TallBuildingToppleAngleDeg, 0f, 0f) *
                                        Quaternion.Euler(0f, preYaw, 0f);
                Physics.SyncTransforms();

                Bounds toppledBounds = ComputeWorldBounds(go);
                float alongExt = Mathf.Abs(nextDir.x) * toppledBounds.extents.x + Mathf.Abs(nextDir.z) * toppledBounds.extents.z;
                float sideExt = Mathf.Abs(rightDir.x) * toppledBounds.extents.x + Mathf.Abs(rightDir.z) * toppledBounds.extents.z;

                float slopeRad = (90f - TallBuildingToppleAngleDeg) * Mathf.Deg2Rad;
                float rampRise = uprightScaledBounds.size.y * Mathf.Sin(slopeRad);
                float rampHoriz = uprightScaledBounds.size.y * Mathf.Cos(slopeRad);
                float halfDepth = (preYaw > 45f ? uprightScaledBounds.size.x : uprightScaledBounds.size.z) * 0.5f;

                Vector3 entryCenterOffset = nextDir * (rampHoriz * 0.5f) + Vector3.up * (rampRise * 0.5f - halfDepth * Mathf.Cos(slopeRad));
                Vector3 desiredCenter = targetEntryTop + entryCenterOffset;
                go.transform.position += (desiredCenter - toppledBounds.center);
                Physics.SyncTransforms();

                AttachSmoothToppledFacadeBoxCollider(go, nextDir, 90f - TallBuildingToppleAngleDeg);
                Physics.SyncTransforms();

                Vector3 toppledExitTop = targetEntryTop + nextDir * rampHoriz + Vector3.up * rampRise;
                RegisterProtectedCorridor(takeoffEdge, targetEntryTop, 4.5f, 4.5f);
                RegisterProtectedCorridor(targetEntryTop, toppledExitTop, sideExt * 2f + 2f, 5.5f);
                RegisterTrapAllowedSurface(go);

                stats.BuildingCount++;
                bucket.PlatformCount++;
                return new RouteCursor
                {
                    ExitTopCenter = toppledExitTop,
                    Forward = nextDir,
                    HalfWidth = Mathf.Max(2.4f, sideExt),
                    Length = Mathf.Max(4.0f, alongExt * 2f),
                    SideIndex = nextSide
                };
            }

            // 打破工整對齊：自由 Y 軸旋轉 + 輕微 X/Z 軸 ±3°~6° 傾斜（安全不滑落）
            Quaternion baseRot = Quaternion.LookRotation(nextDir, Vector3.up) * Quaternion.Euler(0f, extraYaw, 0f);
            go.transform.rotation = baseRot * Quaternion.Euler(tiltX, 0f, tiltZ);
            Physics.SyncTransforms();

            Bounds rotatedBounds = ComputeWorldBounds(go);
            float roofLandingAdjust = (!entry.AlignLongAxisToForward && rotatedBounds.size.y > 4.0f) ? 0.28f : 0.05f;
            float alongExtent = Mathf.Abs(nextDir.x) * rotatedBounds.extents.x + Mathf.Abs(nextDir.z) * rotatedBounds.extents.z;
            float sideExtent = Mathf.Abs(rightDir.x) * rotatedBounds.extents.x + Mathf.Abs(rightDir.z) * rotatedBounds.extents.z;

            Vector3 desiredBoundsCenter = new Vector3(
                targetEntryTop.x + nextDir.x * alongExtent,
                targetEntryTop.y - rotatedBounds.extents.y + roofLandingAdjust,
                targetEntryTop.z + nextDir.z * alongExtent);

            go.transform.position += (desiredBoundsCenter - rotatedBounds.center);
            Physics.SyncTransforms();

            Bounds finalBounds = ComputeWorldBounds(go);
            float finalTopY = finalBounds.max.y - roofLandingAdjust;
            Vector3 exitTopCenter = new Vector3(
                finalBounds.center.x + nextDir.x * alongExtent,
                finalTopY,
                finalBounds.center.z + nextDir.z * alongExtent);

            // 幫沒有實體底面的浮空建築補上薄底板（排除車輛），徹底避免從下方仰視鏤空穿透
            if (entry.Category != "CartoonCar" && AddBottomCap(go))
            {
                stats.BottomCapCount++;
            }

            // 註冊主路線建築保護區與起落跳躍走廊
            RegisterProtectedCorridor(takeoffEdge, targetEntryTop, 4.5f, 4.5f);
            RegisterProtectedZone(
                new Vector3(finalBounds.center.x, finalTopY + 2.2f, finalBounds.center.z),
                new Vector3(finalBounds.size.x + 2.0f, 5.2f, finalBounds.size.z + 2.0f));

            // 平頂白名單（Flat-Top Whitelist）：一般建築段僅允許「NYC 紐約大樓」平頂屋頂生成陷阱，
            // 嚴格禁止所有車輛（Car/Van/Truck/Bus）、石頭廢墟、尖頂房屋（Houses/CartoonCity）與裝飾建築放陷阱
            if (entry.Category == "NYCBuilding")
            {
                RegisterTrapAllowedSurface(go);
                PopulateBuildingRoofTraps(
                    assets, bucket, go.transform, finalBounds, finalTopY, nextDir, rightDir, alongExtent, sideExtent,
                    difficulty, rng, stats);
            }

            // 並排／錯位放置第 2 棟輔助建築，形成更寬廣的可走平台區（輔助建築一律不生成陷阱）
            float combinedHalfWidth = Mathf.Max(2.0f, sideExtent);
            if (companionEntry.HasValue)
            {
                float sideSign = (rng.Next(2) == 0) ? 1f : -1f;
                TryPlaceTwinCompanionBuilding(
                    companionEntry.Value, bucket, finalBounds, finalTopY, nextDir, rightDir, sideSign, rng, stats);
                combinedHalfWidth += 2.2f;
            }

            stats.BuildingCount++;
            bucket.PlatformCount++;
            return new RouteCursor
            {
                ExitTopCenter = exitTopCenter,
                Forward = nextDir,
                HalfWidth = combinedHalfWidth,
                Length = Mathf.Max(3.5f, alongExtent * 2f),
                SideIndex = nextSide
            };
        }

        private static void TryPlaceTwinCompanionBuilding(
            BuildingEntry compEntry,
            ChunkBucket bucket,
            Bounds mainBounds,
            float mainTopY,
            Vector3 forward,
            Vector3 rightDir,
            float sideSign,
            System.Random rng,
            PlacementStats stats)
        {
            GameObject comp = (GameObject)PrefabUtility.InstantiatePrefab(compEntry.Asset, bucket.Root.transform);
            comp.name = $"TwinWide_{compEntry.Category}_{compEntry.Asset.name}";
            comp.transform.position = Vector3.zero;
            comp.transform.rotation = Quaternion.identity;

            EnsureExactMeshCollidersAndDefaultLayer(comp, stripCoarseColliders: true);

            Bounds raw = ComputeWorldBounds(comp);
            float maxH = Mathf.Max(raw.size.x, raw.size.z);
            float targetFoot = compEntry.BaseFootprint * (0.95f + (float)rng.NextDouble() * 0.25f);
            float sc = maxH > 0.01f ? Mathf.Clamp(targetFoot / maxH, 0.01f, 2.5f) : 1f;

            comp.transform.localScale = comp.transform.localScale * sc;
            comp.transform.rotation = Quaternion.Euler(
                RandomSignedRange(rng, 3.0f, 6.0f),
                (float)(rng.NextDouble() * 360.0),
                RandomSignedRange(rng, 3.0f, 6.0f));
            Physics.SyncTransforms();

            Bounds rb = ComputeWorldBounds(comp);
            float mainSideExt = Mathf.Abs(rightDir.x) * mainBounds.extents.x + Mathf.Abs(rightDir.z) * mainBounds.extents.z;
            float compSideExt = Mathf.Abs(rightDir.x) * rb.extents.x + Mathf.Abs(rightDir.z) * rb.extents.z;

            // 緊貼主建築側邊略微錯位與高低微差（±0.45m），創造寬闊雙棟可走區域
            float alongShift = (float)(rng.NextDouble() * 2.6 - 1.3);
            float yShift = (float)(rng.NextDouble() * 0.9 - 0.45);
            Vector3 targetCenter = new Vector3(
                mainBounds.center.x + rightDir.x * sideSign * (mainSideExt + compSideExt * 0.72f) + forward.x * alongShift,
                mainTopY + yShift - rb.extents.y + 0.15f,
                mainBounds.center.z + rightDir.z * sideSign * (mainSideExt + compSideExt * 0.72f) + forward.z * alongShift);

            comp.transform.position += (targetCenter - rb.center);
            Physics.SyncTransforms();

            if (compEntry.Category != "CartoonCar" && AddBottomCap(comp))
            {
                stats.BottomCapCount++;
            }

            Bounds finalCompBounds = ComputeWorldBounds(comp);
            RegisterProtectedZone(
                new Vector3(finalCompBounds.center.x, finalCompBounds.max.y + 2.0f, finalCompBounds.center.z),
                new Vector3(finalCompBounds.size.x + 1.0f, 4.5f, finalCompBounds.size.z + 1.0f));

            // 嚴格遵守白名單：並排輔助建築不生成任何陷阱，避免在尖頂屋／廢墟／車輛上浮空
            stats.TwinCompanionCount++;
            bucket.PlatformCount++;
        }

        private static void PopulateBuildingRoofTraps(
            ScannedAssets assets,
            ChunkBucket bucket,
            Transform nycSurfaceRoot,
            Bounds bounds,
            float roofTopY,
            Vector3 forward,
            Vector3 rightDir,
            float alongExtent,
            float sideExtent,
            int difficulty,
            System.Random rng,
            PlacementStats stats)
        {
            // 僅限寬大平坦的 NYC 紐約大樓屋頂（太窄或太短略過），並鎖定表面必須屬於 nycSurfaceRoot
            if (alongExtent < 2.4f || sideExtent < 2.0f) return;

            Vector3 roofCenter = new Vector3(bounds.center.x, roofTopY, bounds.center.z);
            Quaternion rot = Quaternion.LookRotation(forward, Vector3.up);
            float usableAlong = Mathf.Max(0.8f, alongExtent - 1.5f);
            float usableSide  = Mathf.Max(0.5f, sideExtent - 1.1f);
            float sideSign = (rng.Next(2) == 0) ? 1f : -1f;

            // 若紐約大樓平頂寬度 > 3.8m，優先建立橫跨全寬的防繞路封鎖線（1~2 道，長屋頂採 S 型交錯）
            float fullWidth = sideExtent * 2.0f;
            float fullLength = alongExtent * 2.0f;
            Func<float, float, Vector3> roofSurfPt = (lx, lz) => roofCenter + rightDir * lx + forward * lz;
            if (fullWidth > 3.8f)
            {
                BuildWidePlatformChokeLines(
                    assets, bucket, nycSurfaceRoot, roofSurfPt,
                    travelForward: forward, slopeForward: forward, rightDir: rightDir,
                    platformWidth: fullWidth, platformLength: fullLength,
                    difficulty: difficulty, isRollingLogSlope: false, rng: rng, stats: stats);
            }

            if (fullWidth <= 5.2f)
            {
                // 窄／中寬度平頂屋頂：尖刺直接橫向覆蓋 95%~100% 平台寬度，強制正面起跳跨越
                SpawnFullWidthSpikeRow(assets, bucket, roofCenter, forward, rightDir, fullWidth, useAltVariant: false, rng, stats, nycSurfaceRoot);
                if (difficulty >= 1 && alongExtent >= 3.2f)
                {
                    SpawnFullWidthSpikeRow(assets, bucket, roofCenter + forward * Mathf.Min(2.8f, usableAlong * 0.7f), forward, rightDir, fullWidth, useAltVariant: true, rng, stats, nycSurfaceRoot);
                }
                if (alongExtent >= 3.0f)
                {
                    Vector3 minePos = roofCenter - forward * Mathf.Min(2.4f, alongExtent * 0.50f) + rightDir * (sideSign * Mathf.Min(0.9f, usableSide * 0.6f));
                    SpawnRealTrap(PickMinePrefab(assets, difficulty, rng), "Landmine", bucket, minePos, rot, stats, expectedSurfaceRoot: nycSurfaceRoot);
                }
            }
            else
            {
                // 寬大屋頂：兩道封鎖線外再補「前左、後右」Zig-Zag 交錯封路，杜絕直線繞過
                SpawnZigZagAntiBypassRow(
                    assets, bucket, nycSurfaceRoot, roofSurfPt,
                    travelForward: forward, platformWidth: fullWidth, centerAlongZ: 0f,
                    difficulty: difficulty, rng: rng, stats: stats);

                if (difficulty >= 1 && alongExtent >= 3.5f)
                {
                    Vector3 landingSidePos = roofCenter - forward * (alongExtent * 0.55f) - rightDir * (sideSign * Mathf.Min(1.5f, usableSide * 0.8f));
                    TrySpawnSneakyMine(assets, bucket, landingSidePos, forward, SneakySpotKind.LandingSide, difficulty, rng, stats, nycSurfaceRoot);
                }
                if (difficulty >= 2 && alongExtent >= 3.5f)
                {
                    Vector3 exitCornerPos = roofCenter + forward * (alongExtent * 0.62f) + rightDir * (sideSign * Mathf.Min(1.5f, usableSide * 0.8f));
                    TrySpawnSneakyMine(assets, bucket, exitCornerPos, forward, SneakySpotKind.CornerEdge, difficulty, rng, stats, nycSurfaceRoot);
                }
            }
        }

        /// <summary>
        /// 建立貨櫃與地鐵車廂的正規化外框容器，並改用貼合各子網格的 MeshCollider（不再包覆會蓋住空氣的巨型 BoxCollider）。
        /// </summary>
        private static GameObject BuildNormalizedMeshWrapper(
            GameObject asset,
            string wrapperName,
            Transform parent,
            float targetLength,
            out Vector3 fittedSize)
        {
            GameObject wrapper = new GameObject(wrapperName);
            wrapper.transform.SetParent(parent, false);
            wrapper.transform.position = Vector3.zero;
            wrapper.transform.rotation = Quaternion.identity;
            wrapper.transform.localScale = Vector3.one;
            wrapper.layer = 0;

            GameObject visual = (GameObject)PrefabUtility.InstantiatePrefab(asset, wrapper.transform);
            visual.name = "Visual";
            visual.transform.localPosition = Vector3.zero;
            visual.transform.localRotation = Quaternion.identity;

            Physics.SyncTransforms();
            Bounds rawBounds = ComputeWorldBounds(visual);
            if (rawBounds.size.x > rawBounds.size.z * 1.1f)
            {
                visual.transform.localRotation = Quaternion.Euler(0f, 90f, 0f);
                Physics.SyncTransforms();
                rawBounds = ComputeWorldBounds(visual);
            }

            float rawLength = Mathf.Max(0.01f, rawBounds.size.z);
            float scale = Mathf.Clamp(targetLength / rawLength, 0.05f, 10.0f);
            visual.transform.localScale = visual.transform.localScale * scale;
            Physics.SyncTransforms();

            Bounds scaledBounds = ComputeWorldBounds(visual);
            visual.transform.position -= scaledBounds.center;
            Physics.SyncTransforms();

            // 改為各子網格貼合外型的 MeshCollider，避免外層隱形 BoxCollider 導致陷阱浮空
            EnsureExactMeshCollidersAndDefaultLayer(visual, stripCoarseColliders: true);
            Physics.SyncTransforms();

            fittedSize = new Vector3(
                Mathf.Max(2.4f, scaledBounds.size.x),
                Mathf.Max(2.2f, scaledBounds.size.y),
                Mathf.Max(6.0f, scaledBounds.size.z));

            return wrapper;
        }

        private static RouteCursor PlaceShippingContainerFlat(
            GameObject containerAsset,
            string instanceName,
            ChunkBucket bucket,
            RouteCursor prev,
            float turnYaw,
            float desiredGap,
            float desiredDeltaY,
            int difficulty,
            JumpMetrics metrics,
            ScannedAssets assets,
            System.Random rng,
            PlacementStats stats)
        {
            int nextSide = turnYaw > 10f ? (prev.SideIndex + 1) % 4 : prev.SideIndex;
            Vector3 nextDir = CardinalDirections[nextSide];

            float clampedDeltaY = Mathf.Clamp(desiredDeltaY, -metrics.SafeJumpHeight, metrics.SafeJumpHeight);
            float maxSafeGap = metrics.ComputeSafeHorizontalGap(clampedDeltaY);
            float clampedGap = Mathf.Clamp(desiredGap, 1.0f, maxSafeGap);

            float targetLen = containerAsset.name.IndexOf("40F", StringComparison.OrdinalIgnoreCase) >= 0 ? 12.2f : 9.0f;
            GameObject wrapper = BuildNormalizedMeshWrapper(containerAsset, instanceName, bucket.Root.transform, targetLen, out Vector3 size);
            RegisterTrapAllowedSurface(wrapper);

            Vector3 takeoffEdge = ComputeTakeoffEdge(prev, nextDir, turnYaw);
            Vector3 roofCenter = takeoffEdge + nextDir * (clampedGap + size.z * 0.5f) + Vector3.up * clampedDeltaY;
            wrapper.transform.SetPositionAndRotation(roofCenter - Vector3.up * (size.y * 0.5f), Quaternion.LookRotation(nextDir, Vector3.up));
            Physics.SyncTransforms();
            RegisterProtectedCorridor(takeoffEdge, roofCenter - nextDir * (size.z * 0.5f), 4.5f, 4.5f);
            RegisterProtectedZone(roofCenter + Vector3.up * 2.5f, new Vector3(size.x + 2.5f, 5.5f, size.z + 2.5f));

            Quaternion rot = wrapper.transform.rotation;
            Vector3 right = wrapper.transform.right;
            Transform surfRoot = wrapper.transform;

            // 貨櫃起跳邊緣擺放三角錐標界
            PlaceEdgeCones(assets, bucket, roofCenter - nextDir * (size.z * 0.44f), nextDir, size.x * 0.40f, stats);

            // 貨櫃頂部（窄平台 ~2.5m）：尖刺直接橫向覆蓋 95%~100% 寬度，強制正面起跳跨越（不增加高度與前後縱深）
            float sideSign = (rng.Next(2) == 0) ? 1f : -1f;
            if (difficulty == 0)
            {
                SpawnFullWidthSpikeRow(assets, bucket, roofCenter - nextDir * 1.4f, nextDir, right, size.x, useAltVariant: false, rng, stats, surfRoot);
                SpawnRealTrap(PickMinePrefab(assets, difficulty, rng), "Landmine", bucket, roofCenter + nextDir * (size.z * 0.24f), rot, stats, expectedSurfaceRoot: surfRoot);
                TrySpawnSneakyMine(assets, bucket, roofCenter - nextDir * (size.z * 0.32f) - right * (sideSign * 0.55f), nextDir, SneakySpotKind.LandingSide, difficulty, rng, stats, surfRoot);
            }
            else if (difficulty == 1)
            {
                SpawnFullWidthSpikeRow(assets, bucket, roofCenter - nextDir * 2.2f, nextDir, right, size.x, useAltVariant: false, rng, stats, surfRoot);
                SpawnFullWidthSpikeRow(assets, bucket, roofCenter + nextDir * 1.2f, nextDir, right, size.x, useAltVariant: true, rng, stats, surfRoot);
                SpawnRealTrap(PickMinePrefab(assets, difficulty, rng), "Landmine", bucket, roofCenter - nextDir * (size.z * 0.34f), rot, stats, expectedSurfaceRoot: surfRoot);
            }
            else
            {
                SpawnFullWidthSpikeRow(assets, bucket, roofCenter - nextDir * 2.6f, nextDir, right, size.x, useAltVariant: false, rng, stats, surfRoot);
                SpawnRealTrap(PickMinePrefab(assets, difficulty, rng), "Landmine", bucket, roofCenter, rot, stats, expectedSurfaceRoot: surfRoot);
                SpawnFullWidthSpikeRow(assets, bucket, roofCenter + nextDir * 2.4f, nextDir, right, size.x, useAltVariant: true, rng, stats, surfRoot);
                TrySpawnSneakyMine(assets, bucket, roofCenter - nextDir * (size.z * 0.36f) - right * (sideSign * 0.50f), nextDir, SneakySpotKind.LandingSide, difficulty, rng, stats, surfRoot);
            }

            stats.ShippingContainerFlatCount++;
            bucket.PlatformCount++;
            return new RouteCursor
            {
                ExitTopCenter = roofCenter + nextDir * (size.z * 0.5f),
                Forward = nextDir,
                HalfWidth = size.x * 0.5f,
                Length = size.z,
                SideIndex = nextSide
            };
        }

        private static RouteCursor PlaceShippingContainerTilted(
            GameObject containerAsset,
            string instanceName,
            ChunkBucket bucket,
            RouteCursor prev,
            float turnYaw,
            float desiredGap,
            float desiredDeltaY,
            int difficulty,
            JumpMetrics metrics,
            ScannedAssets assets,
            PlacementStats stats)
        {
            int nextSide = turnYaw > 10f ? (prev.SideIndex + 1) % 4 : prev.SideIndex;
            Vector3 nextDir = CardinalDirections[nextSide];

            float clampedDeltaY = Mathf.Clamp(desiredDeltaY, -metrics.SafeJumpHeight, metrics.SafeJumpHeight);
            float maxSafeGap = metrics.ComputeSafeHorizontalGap(clampedDeltaY);
            float clampedGap = Mathf.Clamp(desiredGap, 1.0f, maxSafeGap);

            GameObject tiltRoot = new GameObject(instanceName);
            tiltRoot.transform.SetParent(bucket.Root.transform, false);
            tiltRoot.layer = 0;

            GameObject body = BuildNormalizedMeshWrapper(containerAsset, "TiltedContainerBody", tiltRoot.transform, 12.2f, out Vector3 size);
            RegisterTrapAllowedSurface(tiltRoot);
            Quaternion tiltRot = Quaternion.Euler(ContainerTiltAngleX, 0f, 0f);
            body.transform.localRotation = tiltRot;

            Vector3 localBottomRoof = tiltRot * new Vector3(0f, size.y * 0.5f, -size.z * 0.5f);
            Vector3 localTopRoof    = tiltRot * new Vector3(0f, size.y * 0.5f,  size.z * 0.5f);

            Vector3 takeoffEdge = ComputeTakeoffEdge(prev, nextDir, turnYaw);
            Vector3 entryTop = takeoffEdge + nextDir * clampedGap + Vector3.up * clampedDeltaY;
            Quaternion yawRot = Quaternion.LookRotation(nextDir, Vector3.up);
            Vector3 rootPos = entryTop - (yawRot * localBottomRoof);
            tiltRoot.transform.SetPositionAndRotation(rootPos, yawRot);
            Physics.SyncTransforms();
            RegisterProtectedCorridor(takeoffEdge, entryTop, 4.5f, 4.5f);
            RegisterProtectedCorridor(entryTop, rootPos + (yawRot * localTopRoof), size.x + 2.5f, 5.0f);

            // 傾斜貨櫃上擺放全寬尖刺、置中地雷與定時雷射（尖刺覆蓋 95%~100% 寬度，無法側邊偷繞）
            Transform surfRoot = tiltRoot.transform;
            Vector3 slopeRight = yawRot * Vector3.right;
            Vector3 lowWorld  = rootPos + yawRot * (tiltRot * new Vector3(0f, size.y * 0.5f, -size.z * 0.22f));
            Vector3 midWorld  = rootPos + yawRot * (tiltRot * new Vector3(0f, size.y * 0.5f,  0.0f));
            Vector3 highWorld = rootPos + yawRot * (tiltRot * new Vector3(0f, size.y * 0.5f,  size.z * 0.22f));

            SpawnFullWidthSpikeRow(assets, bucket, lowWorld, nextDir, slopeRight, size.x, useAltVariant: false, null, stats, surfRoot);
            if (difficulty >= 1)
            {
                SpawnRealTrap(assets.LaserTimed, "Laser_Timed", bucket, midWorld, yawRot, stats, expectedSurfaceRoot: surfRoot);
                SpawnRealTrap(assets.LandmineInstant ?? assets.LandmineDelayed, "Landmine", bucket, highWorld, yawRot, stats, expectedSurfaceRoot: surfRoot);
            }
            if (difficulty >= 2)
            {
                Vector3 topEdgeCorner = rootPos + yawRot * (tiltRot * new Vector3(-0.55f, size.y * 0.5f, size.z * 0.36f));
                TrySpawnSneakyMine(assets, bucket, topEdgeCorner, nextDir, SneakySpotKind.CornerEdge, difficulty, null, stats, surfRoot);
            }

            stats.ShippingContainerTiltedCount++;
            bucket.PlatformCount++;
            return new RouteCursor
            {
                ExitTopCenter = rootPos + (yawRot * localTopRoof),
                Forward = nextDir,
                HalfWidth = size.x * 0.5f,
                Length = size.z * Mathf.Cos(Mathf.Abs(ContainerTiltAngleX) * Mathf.Deg2Rad),
                SideIndex = nextSide
            };
        }

        private static RouteCursor PlaceSubwayCarriageHorizontal(
            GameObject subwayAsset,
            string instanceName,
            ChunkBucket bucket,
            RouteCursor prev,
            float turnYaw,
            float desiredGap,
            float desiredDeltaY,
            int difficulty,
            JumpMetrics metrics,
            ScannedAssets assets,
            System.Random rng,
            PlacementStats stats)
        {
            int nextSide = turnYaw > 10f ? (prev.SideIndex + 1) % 4 : prev.SideIndex;
            Vector3 nextDir = CardinalDirections[nextSide];

            float clampedDeltaY = Mathf.Clamp(desiredDeltaY, -metrics.SafeJumpHeight, metrics.SafeJumpHeight);
            float maxSafeGap = metrics.ComputeSafeHorizontalGap(clampedDeltaY);
            float clampedGap = Mathf.Clamp(desiredGap, 1.0f, maxSafeGap);

            GameObject wrapper = BuildNormalizedMeshWrapper(subwayAsset, instanceName, bucket.Root.transform, SubwayTargetLength, out Vector3 size);
            RegisterTrapAllowedSurface(wrapper);

            Vector3 takeoffEdge = ComputeTakeoffEdge(prev, nextDir, turnYaw);
            Vector3 roofCenter = takeoffEdge + nextDir * (clampedGap + size.z * 0.5f) + Vector3.up * clampedDeltaY;
            wrapper.transform.SetPositionAndRotation(roofCenter - Vector3.up * (size.y * 0.5f), Quaternion.LookRotation(nextDir, Vector3.up));
            Physics.SyncTransforms();
            RegisterProtectedCorridor(takeoffEdge, roofCenter - nextDir * (size.z * 0.5f), 4.5f, 4.5f);
            RegisterProtectedZone(roofCenter + Vector3.up * 2.5f, new Vector3(size.x + 2.5f, 5.5f, size.z + 2.5f));

            Quaternion rot = wrapper.transform.rotation;
            Vector3 right = wrapper.transform.right;
            Transform surfRoot = wrapper.transform;
            float spanZ = size.z * 0.25f;

            // 車頭與車尾放三角錐標記起跳邊界
            PlaceEdgeCones(assets, bucket, roofCenter + nextDir * (size.z * 0.45f), nextDir, size.x * 0.38f, stats);

            // 水平地鐵車頂（~3.0m 寬）：尖刺直接拉滿車頂 95%~100% 寬度，搭配雷射與地雷強制正面跳躍
            float sideSign = (rng.Next(2) == 0) ? 1f : -1f;
            if (difficulty == 0)
            {
                SpawnFullWidthSpikeRow(assets, bucket, roofCenter - nextDir * (size.z * 0.16f), nextDir, right, size.x, useAltVariant: false, rng, stats, surfRoot);
                SpawnRealTrap(assets.LaserTimed, "Laser_Timed", bucket, roofCenter + nextDir * spanZ, rot, stats, expectedSurfaceRoot: surfRoot);
                TrySpawnSneakyMine(assets, bucket, roofCenter - nextDir * (size.z * 0.36f) + right * (sideSign * 0.45f), nextDir, SneakySpotKind.LandingSide, difficulty, rng, stats, surfRoot);
            }
            else if (difficulty == 1)
            {
                SpawnFullWidthSpikeRow(assets, bucket, roofCenter - nextDir * (size.z * 0.22f), nextDir, right, size.x, useAltVariant: false, rng, stats, surfRoot);
                SpawnRealTrap(PickMinePrefab(assets, difficulty, rng), "Landmine", bucket, roofCenter, rot, stats, expectedSurfaceRoot: surfRoot);
                SpawnFullWidthSpikeRow(assets, bucket, roofCenter + nextDir * (size.z * 0.22f), nextDir, right, size.x, useAltVariant: true, rng, stats, surfRoot);
                TrySpawnSneakyMine(assets, bucket, roofCenter + nextDir * (size.z * 0.38f) - right * (sideSign * 0.45f), nextDir, SneakySpotKind.CornerEdge, difficulty, rng, stats, surfRoot);
            }
            else
            {
                SpawnFullWidthSpikeRow(assets, bucket, roofCenter - nextDir * (size.z * 0.26f), nextDir, right, size.x, useAltVariant: false, rng, stats, surfRoot);
                SpawnRealTrap(assets.LaserTimed, "Laser_Timed", bucket, roofCenter - nextDir * 0.4f, rot, stats, expectedSurfaceRoot: surfRoot);
                SpawnFullWidthSpikeRow(assets, bucket, roofCenter + nextDir * (size.z * 0.22f), nextDir, right, size.x, useAltVariant: true, rng, stats, surfRoot);
                SpawnRealTrap(PickMinePrefab(assets, difficulty, rng), "Landmine", bucket, roofCenter + nextDir * (size.z * 0.38f), rot, stats, expectedSurfaceRoot: surfRoot);
            }

            stats.SubwayHorizontalCount++;
            bucket.PlatformCount++;
            return new RouteCursor
            {
                ExitTopCenter = roofCenter + nextDir * (size.z * 0.5f),
                Forward = nextDir,
                HalfWidth = size.x * 0.5f,
                Length = size.z,
                SideIndex = nextSide
            };
        }

        private static RouteCursor PlaceSubwayCarriageTilted(
            GameObject subwayAsset,
            string instanceName,
            ChunkBucket bucket,
            RouteCursor prev,
            float turnYaw,
            float desiredGap,
            float desiredDeltaY,
            int difficulty,
            JumpMetrics metrics,
            ScannedAssets assets,
            PlacementStats stats)
        {
            int nextSide = turnYaw > 10f ? (prev.SideIndex + 1) % 4 : prev.SideIndex;
            Vector3 nextDir = CardinalDirections[nextSide];

            float clampedDeltaY = Mathf.Clamp(desiredDeltaY, -metrics.SafeJumpHeight, metrics.SafeJumpHeight);
            float maxSafeGap = metrics.ComputeSafeHorizontalGap(clampedDeltaY);
            float clampedGap = Mathf.Clamp(desiredGap, 1.0f, maxSafeGap);

            GameObject tiltRoot = new GameObject(instanceName);
            tiltRoot.transform.SetParent(bucket.Root.transform, false);
            tiltRoot.layer = 0;

            GameObject carriage = BuildNormalizedMeshWrapper(subwayAsset, "TiltedCarriageBody", tiltRoot.transform, SubwayTargetLength, out Vector3 size);
            RegisterTrapAllowedSurface(tiltRoot);
            Quaternion tiltRot = Quaternion.Euler(SubwayTiltAngleX, 0f, 0f);
            carriage.transform.localRotation = tiltRot;

            Vector3 localBottomRoof = tiltRot * new Vector3(0f, size.y * 0.5f, -size.z * 0.5f);
            Vector3 localTopRoof    = tiltRot * new Vector3(0f, size.y * 0.5f,  size.z * 0.5f);

            Vector3 takeoffEdge = ComputeTakeoffEdge(prev, nextDir, turnYaw);
            Vector3 entryTopPoint = takeoffEdge + nextDir * clampedGap + Vector3.up * clampedDeltaY;
            Quaternion yawRot = Quaternion.LookRotation(nextDir, Vector3.up);
            Vector3 rootPos = entryTopPoint - (yawRot * localBottomRoof);
            tiltRoot.transform.SetPositionAndRotation(rootPos, yawRot);
            Physics.SyncTransforms();
            RegisterProtectedCorridor(takeoffEdge, entryTopPoint, 4.5f, 4.5f);
            RegisterProtectedCorridor(entryTopPoint, rootPos + (yawRot * localTopRoof), size.x + 2.5f, 5.0f);

            // 微傾爬升車廂上擺放全寬尖刺（覆蓋 95%~100% 車寬）、置中雷射與地雷
            Transform surfRoot = tiltRoot.transform;
            Vector3 slopeRight = yawRot * Vector3.right;
            Vector3 lowWorld  = rootPos + yawRot * (tiltRot * new Vector3(0f, size.y * 0.5f, -size.z * 0.24f));
            Vector3 midWorld  = rootPos + yawRot * (tiltRot * new Vector3(0f, size.y * 0.5f,  0.0f));
            Vector3 highWorld = rootPos + yawRot * (tiltRot * new Vector3(0f, size.y * 0.5f,  size.z * 0.24f));

            SpawnFullWidthSpikeRow(assets, bucket, lowWorld, nextDir, slopeRight, size.x, useAltVariant: false, null, stats, surfRoot);
            if (difficulty >= 1)
            {
                SpawnRealTrap(assets.LaserTimed, "Laser_Timed", bucket, midWorld, yawRot, stats, expectedSurfaceRoot: surfRoot);
                SpawnRealTrap(assets.LandmineInstant ?? assets.LandmineDelayed, "Landmine", bucket, highWorld, yawRot, stats, expectedSurfaceRoot: surfRoot);
            }
            if (difficulty >= 2)
            {
                Vector3 topEdgeCorner = rootPos + yawRot * (tiltRot * new Vector3(0.75f, size.y * 0.5f, size.z * 0.36f));
                TrySpawnSneakyMine(assets, bucket, topEdgeCorner, nextDir, SneakySpotKind.CornerEdge, difficulty, null, stats, surfRoot);
            }

            stats.SubwayTiltedCount++;
            bucket.PlatformCount++;
            return new RouteCursor
            {
                ExitTopCenter = rootPos + (yawRot * localTopRoof),
                Forward = nextDir,
                HalfWidth = size.x * 0.5f,
                Length = size.z * Mathf.Cos(Mathf.Abs(SubwayTiltAngleX) * Mathf.Deg2Rad),
                SideIndex = nextSide
            };
        }

        /// <summary>
        /// 將 NYC 紐約大樓傾斜 10°~16°（高樓自動橫倒改以寬大立面／屋頂作為斜坡），
        /// 取代約 50%~60% 灰白 TrapDeck / TrapBridge / TrapRamp，並確保貼合單一實體 BoxCollider 與 Default Layer。
        /// </summary>
        private static RouteCursor PlaceTiltedNycBuildingPlatform(
            GameObject nycAsset,
            string instanceName,
            ChunkBucket bucket,
            RouteCursor prev,
            float turnYaw,
            float desiredGap,
            float desiredDeltaY,
            float targetLength,
            float minWidth,
            float tiltAngleX,
            int difficulty,
            bool spawnRollingLog,
            ScannedAssets assets,
            JumpMetrics metrics,
            System.Random rng,
            PlacementStats stats)
        {
            int nextSide = turnYaw > 10f ? (prev.SideIndex + 1) % 4 : prev.SideIndex;
            Vector3 nextDir = CardinalDirections[nextSide];

            float clampedDeltaY = Mathf.Clamp(desiredDeltaY, -metrics.SafeJumpHeight, metrics.SafeJumpHeight);
            float maxSafeGap = metrics.ComputeSafeHorizontalGap(clampedDeltaY);
            float clampedGap = Mathf.Clamp(desiredGap, 1.0f, maxSafeGap);

            GameObject tiltRoot = new GameObject(instanceName);
            tiltRoot.transform.SetParent(bucket.Root.transform, false);
            tiltRoot.transform.position = Vector3.zero;
            tiltRoot.transform.rotation = Quaternion.identity;
            tiltRoot.layer = 0;

            GameObject body = new GameObject("TiltedNycBody");
            body.transform.SetParent(tiltRoot.transform, false);
            body.transform.localPosition = Vector3.zero;
            body.transform.localRotation = Quaternion.identity;
            body.transform.localScale = Vector3.one;
            body.layer = 0;

            GameObject scaleHolder = new GameObject("ScaleHolder");
            scaleHolder.transform.SetParent(body.transform, false);
            scaleHolder.transform.localPosition = Vector3.zero;
            scaleHolder.transform.localRotation = Quaternion.identity;
            scaleHolder.transform.localScale = Vector3.one;
            scaleHolder.layer = 0;

            GameObject visual = (GameObject)PrefabUtility.InstantiatePrefab(nycAsset, scaleHolder.transform);
            visual.name = "Visual";
            visual.transform.localPosition = Vector3.zero;
            visual.transform.localRotation = Quaternion.identity;

            Physics.SyncTransforms();
            Bounds rawBounds = ComputeWorldBounds(visual);

            // 高瘦大樓自動橫倒（90°），用寬大外牆／側立面當作斜坡跑道；矮寬大樓維持直立用屋頂當斜坡
            bool wasLaidSideways = false;
            if (rawBounds.size.y > Mathf.Max(rawBounds.size.x, rawBounds.size.z) * 1.15f)
            {
                // 先在直立原始座標下幫原本沒有底面的 NYC 大樓封底，避免橫倒後底部鏤空
                if (AddBottomCap(visual)) stats.BottomCapCount++;
                visual.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
                wasLaidSideways = true;
                Physics.SyncTransforms();
                rawBounds = ComputeWorldBounds(visual);
            }

            // 讓最長水平軸對齊前進方向（+Z）
            if (rawBounds.size.x > rawBounds.size.z * 1.15f)
            {
                visual.transform.localRotation = Quaternion.Euler(0f, 90f, 0f) * visual.transform.localRotation;
                Physics.SyncTransforms();
                rawBounds = ComputeWorldBounds(visual);
            }

            float rawZ = Mathf.Max(0.01f, rawBounds.size.z);
            float rawX = Mathf.Max(0.01f, rawBounds.size.x);
            float rawY = Mathf.Max(0.01f, rawBounds.size.y);

            float scaleZ = Mathf.Clamp(targetLength / rawZ, 0.12f, 2.8f);
            float scaleX = scaleZ;
            if (rawX * scaleX < minWidth)
            {
                scaleX = Mathf.Min(minWidth / rawX, scaleZ * 1.65f);
            }
            float scaleY = scaleZ;
            if (rawY * scaleY > 8.5f)
            {
                scaleY = 8.5f / rawY;
            }

            scaleHolder.transform.localScale = new Vector3(scaleX, scaleY, scaleZ);
            Physics.SyncTransforms();

            Bounds scaledBounds = ComputeWorldBounds(scaleHolder);
            scaleHolder.transform.position -= scaledBounds.center;
            Physics.SyncTransforms();

            // 嚴格使用各子網格貼合外型的 MeshCollider（絕不在最外層包巨型 BoxCollider 蓋住屋頂空氣）
            EnsureExactMeshCollidersAndDefaultLayer(visual, stripCoarseColliders: true);
            RegisterTrapAllowedSurface(tiltRoot);

            // 幫整座傾斜大樓的下方底面補上實體薄底板（若先前未封底或已橫倒，補封朝下的 underside）
            if (!wasLaidSideways)
            {
                if (AddBottomCap(body)) stats.BottomCapCount++;
            }
            else
            {
                if (AddBottomCap(body, "BottomCap_Underside")) stats.BottomCapCount++;
            }

            Vector3 fittedSize = new Vector3(
                Mathf.Max(minWidth, scaledBounds.size.x),
                Mathf.Max(2.2f, scaledBounds.size.y),
                Mathf.Max(10.0f, scaledBounds.size.z));

            // 套用 15°~20° 上坡傾角（X 軸負角讓 +Z 方向穩定抬升，完全符合側面大斜坡跑道規格）
            float clampedSlopeAngleX = -Mathf.Clamp(Mathf.Abs(tiltAngleX), 15.0f, 20.0f);
            Quaternion tiltRot = Quaternion.Euler(clampedSlopeAngleX, 0f, 0f);
            body.transform.localRotation = tiltRot;

            // 在放倒側面補上薄型透明平滑 BoxCollider，防止窗框／陽台凹凸卡腳
            GameObject deck = new GameObject("ToppledFacade_WalkableDeck");
            deck.transform.SetParent(body.transform, false);
            deck.transform.localPosition = new Vector3(0f, fittedSize.y * 0.5f - 0.14f, 0f);
            deck.transform.localRotation = Quaternion.identity;
            deck.layer = 0;
            BoxCollider deckCol = deck.AddComponent<BoxCollider>();
            deckCol.size = new Vector3(fittedSize.x * 0.96f, 0.30f, fittedSize.z * 0.98f);
            deckCol.isTrigger = false;

            Vector3 localBottomTop = tiltRot * new Vector3(0f, fittedSize.y * 0.5f, -fittedSize.z * 0.5f);
            Vector3 localTopTop    = tiltRot * new Vector3(0f, fittedSize.y * 0.5f,  fittedSize.z * 0.5f);

            Vector3 takeoffEdge = ComputeTakeoffEdge(prev, nextDir, turnYaw);
            Vector3 entryTop = takeoffEdge + nextDir * clampedGap + Vector3.up * clampedDeltaY;
            Quaternion yawRot = Quaternion.LookRotation(nextDir, Vector3.up);
            Vector3 rootPos = entryTop - (yawRot * localBottomTop);
            tiltRoot.transform.SetPositionAndRotation(rootPos, yawRot);
            Physics.SyncTransforms();

            Vector3 exitTop = rootPos + (yawRot * localTopTop);
            // 校正出口高度以貼近真實 MeshCollider 頂面（避免屋頂突出冷氣機／女兒牆墊高出口座標）
            if (TryRaycastWalkableSurface(exitTop - nextDir * 1.2f, null, requireTrapWhitelist: true, requiredSurfaceRoot: tiltRoot.transform, out RaycastHit exitHit))
            {
                exitTop.y = Mathf.Clamp(exitHit.point.y, exitTop.y - 2.5f, exitTop.y + 0.5f);
            }

            RegisterProtectedCorridor(takeoffEdge, entryTop, 4.5f, 4.5f);
            RegisterProtectedCorridor(entryTop, exitTop, fittedSize.x + 2.5f, 5.5f);

            // 傾斜表面座標輔助與切線方向
            Func<float, float, Vector3> surfPt = (lx, lz) =>
                rootPos + yawRot * (tiltRot * new Vector3(lx, fittedSize.y * 0.5f, lz));

            Vector3 slopeFwd   = (yawRot * (tiltRot * Vector3.forward)).normalized;
            Vector3 slopeRight = yawRot * Vector3.right;
            Transform surfRoot = tiltRoot.transform;
            float sideSign = (rng != null && rng.Next(2) == 0) ? 1f : -1f;

            // 入口警示牌與出口三角錐（自動貼齊斜坡）
            float halfW = fittedSize.x * 0.5f;
            float halfL = fittedSize.z * 0.5f;
            PlaceWarningSign(assets, bucket, surfPt(-Mathf.Min(halfW - 0.9f, 2.6f), -halfL + 1.2f), -nextDir, stats);
            PlaceEdgeCones(assets, bucket, surfPt(0f, halfL - 0.8f), nextDir, Mathf.Min(halfW - 0.8f, 2.6f), stats);

            // 若此斜坡為滾木段，在最高端朝下坡方向擺放 RollingLogSpawner，並依大樓寬度自適應拉寬滾木（同時由兩側封鎖線收束通道）
            if (spawnRollingLog && assets.RollingLogSpawner != null)
            {
                Vector3 spawnerPos = surfPt(0f, halfL - 1.35f);
                Quaternion downhillYaw = Quaternion.LookRotation(-nextDir, Vector3.up);
                GameObject spawnerGo = SpawnRealTrap(assets.RollingLogSpawner, "RollingLogSpawner", bucket, spawnerPos, downhillYaw, stats, expectedSurfaceRoot: surfRoot);
                if (spawnerGo != null)
                {
                    float adaptiveLogWidth = Mathf.Clamp(fittedSize.x * 0.92f, TargetRollingLogWidth, 8.5f);
                    ConfigureRollingLogSpawnerInstance(spawnerGo, adaptiveLogWidth);
                }
            }

            // 1. 寬平台「防繞路封鎖線（Anti-Bypass Choke Points）」：
            //    寬度 > 5m 的傾斜紐約大樓自動鋪設 2 道橫跨全寬的 S 型封鎖線（兩側封死 + 強制通道塞雷射／尖刺 + 邊緣防偷渡補位）
            BuildWidePlatformChokeLines(
                assets, bucket, surfRoot, surfPt,
                travelForward: nextDir, slopeForward: slopeFwd, rightDir: slopeRight,
                platformWidth: fittedSize.x, platformLength: fittedSize.z,
                difficulty: difficulty, isRollingLogSlope: spawnRollingLog, rng: rng, stats: stats);

            // 2. 兩道封鎖線之間的中段補上 Zig-Zag 交錯防繞路陷阱與起落點旁詭雷
            if (difficulty >= 1 && !spawnRollingLog)
            {
                SpawnZigZagAntiBypassRow(
                    assets, bucket, surfRoot, surfPt,
                    travelForward: nextDir, platformWidth: fittedSize.x, centerAlongZ: 0f,
                    difficulty: difficulty, rng: rng, stats: stats);
            }
            else if (difficulty >= 1 && spawnRollingLog)
            {
                SpawnFullWidthSpikeRow(
                    assets, bucket, surfPt(0f, -0.4f), nextDir, slopeRight,
                    Mathf.Min(fittedSize.x, 4.6f), useAltVariant: false, rng, stats, surfRoot);
            }

            if (difficulty >= 2)
            {
                SpawnRealTrap(
                    PickMinePrefab(assets, difficulty, rng), "Landmine", bucket,
                    surfPt(-sideSign * Mathf.Min(1.3f, halfW - 1.2f), 0f), yawRot, stats, expectedSurfaceRoot: surfRoot);
                TrySpawnSneakyMine(
                    assets, bucket,
                    surfPt(sideSign * Mathf.Min(1.6f, halfW - 1.1f), halfL * 0.64f),
                    nextDir, SneakySpotKind.CornerEdge, difficulty, rng, stats, surfRoot);
            }

            // 落點旁暗藏詭雷（偏離正中央，不堵死起落路線）
            TrySpawnSneakyMine(
                assets, bucket,
                surfPt(-sideSign * Mathf.Min(1.5f, halfW - 1.1f), -halfL * 0.68f),
                nextDir, SneakySpotKind.LandingSide, difficulty, rng, stats, surfRoot);

            stats.NycTiltedPlatformCount++;
            bucket.PlatformCount++;
            return new RouteCursor
            {
                ExitTopCenter = exitTop,
                Forward = nextDir,
                HalfWidth = halfW,
                Length = fittedSize.z * Mathf.Cos(Mathf.Abs(tiltAngleX) * Mathf.Deg2Rad),
                SideIndex = nextSide
            };
        }

        // =========================================================================
        // 陷阱平台（直接生成正式陷阱 + 水泥護欄 + 交通警示牌）
        // =========================================================================

        private static RouteCursor PlaceTrapDeckWithRealTraps(
            ScannedAssets assets,
            string instanceName,
            ChunkBucket bucket,
            RouteCursor prev,
            float turnYaw,
            float desiredGap,
            float desiredDeltaY,
            int difficulty,
            JumpMetrics metrics,
            System.Random rng,
            PlacementStats stats)
        {
            const float width = 12f;
            const float length = 12f;
            RouteCursor next = SpawnBaseFlatPlatform(assets.Deck, instanceName, bucket, prev, turnYaw, desiredGap, desiredDeltaY, width, length, metrics, out GameObject go, out Vector3 topCenter);
            RegisterTrapAllowedSurface(go);

            Quaternion rot = go.transform.rotation;
            Vector3 fwd = go.transform.forward;
            Vector3 right = go.transform.right;
            Transform surfRoot = go.transform;

            // 入口側邊放置警示牌 + 出口邊緣放置三角錐
            PlaceWarningSign(assets, bucket, topCenter - fwd * 5.0f - right * 4.8f, -fwd, stats);
            PlaceEdgeCones(assets, bucket, topCenter + fwd * 5.4f, fwd, 4.6f, stats);

            // 1. 寬達 12m 的 TrapDeck：建立 2 道橫跨全寬的 S 型「防繞路封鎖線」（兩側路障封死 + 強制通道塞雷射／尖刺 + 邊緣防偷渡補位）
            BuildWidePlatformChokeLines(
                assets, bucket, surfRoot,
                (lx, lz) => topCenter + right * lx + fwd * lz,
                travelForward: fwd, slopeForward: fwd, rightDir: right,
                platformWidth: width, platformLength: length,
                difficulty: difficulty, isRollingLogSlope: false, rng: rng, stats: stats);

            // 2. 兩道 S 型封鎖線之間的中段區域補上「前左、後右」Zig-Zag 交錯防繞路陷阱與旋轉木／詭雷
            float sideSign = (rng.Next(2) == 0) ? 1f : -1f;
            Func<float, float, Vector3> deckSurfPt = (lx, lz) => topCenter + right * lx + fwd * lz;
            if (difficulty == 0)
            {
                SpawnZigZagAntiBypassRow(assets, bucket, surfRoot, deckSurfPt, fwd, width, 0f, difficulty, rng, stats);
                TrySpawnSneakyMine(assets, bucket, topCenter - fwd * 4.6f + right * (sideSign * 1.6f), fwd, SneakySpotKind.LandingSide, difficulty, rng, stats, surfRoot);
            }
            else if (difficulty == 1)
            {
                SpawnRealTrap(assets.CrossWoodTrap, "CrossWood", bucket, topCenter, rot, stats, expectedSurfaceRoot: surfRoot);
                SpawnZigZagAntiBypassRow(assets, bucket, surfRoot, deckSurfPt, fwd, width, 0f, difficulty, rng, stats);
                TrySpawnSneakyMine(assets, bucket, topCenter + right * 4.2f + fwd * 4.6f, fwd, SneakySpotKind.CornerEdge, difficulty, rng, stats, surfRoot);
            }
            else
            {
                SpawnRealTrap(assets.CrossWoodTrap, "CrossWood", bucket, topCenter, rot, stats, expectedSurfaceRoot: surfRoot);
                SpawnZigZagAntiBypassRow(assets, bucket, surfRoot, deckSurfPt, fwd, width, 0f, difficulty, rng, stats);
                TrySpawnSneakyMine(assets, bucket, topCenter - fwd * 4.7f + right * (sideSign * 1.6f), fwd, SneakySpotKind.LandingSide, difficulty, rng, stats, surfRoot);
                TrySpawnSneakyMine(assets, bucket, topCenter + fwd * 4.7f - right * (sideSign * 4.0f), fwd, SneakySpotKind.CornerEdge, difficulty, rng, stats, surfRoot);
            }

            stats.TrapPlatformCount++;
            return next;
        }

        private static RouteCursor PlaceTrapBridgeWithRealTraps(
            ScannedAssets assets,
            string instanceName,
            ChunkBucket bucket,
            RouteCursor prev,
            float turnYaw,
            float desiredGap,
            float desiredDeltaY,
            int difficulty,
            JumpMetrics metrics,
            System.Random rng,
            PlacementStats stats)
        {
            const float width = 5.2f;
            const float length = 16f;
            RouteCursor next = SpawnBaseFlatPlatform(assets.Bridge, instanceName, bucket, prev, turnYaw, desiredGap, desiredDeltaY, width, length, metrics, out GameObject go, out Vector3 topCenter);
            RegisterTrapAllowedSurface(go);

            Quaternion rot = go.transform.rotation;
            Vector3 fwd = go.transform.forward;
            Vector3 right = go.transform.right;
            Transform surfRoot = go.transform;

            PlaceWarningSign(assets, bucket, topCenter - fwd * 7.2f + right * 2.15f, -fwd, stats);
            PlaceEdgeCones(assets, bucket, topCenter + fwd * 7.4f, fwd, 2.05f, stats);

            // 1. 寬橋（5.2m x 16m）：建立 2 道 S 型防繞路封鎖線（兩側封死 + 強制通道塞雷射／尖刺 + 邊緣防偷渡補位）
            BuildWidePlatformChokeLines(
                assets, bucket, surfRoot,
                (lx, lz) => topCenter + right * lx + fwd * lz,
                travelForward: fwd, slopeForward: fwd, rightDir: right,
                platformWidth: width, platformLength: length,
                difficulty: difficulty, isRollingLogSlope: false, rng: rng, stats: stats);

            // 2. 兩道封鎖線之間的中段與前後端點補上移動雷射、木刺障與詭雷
            float sideSign = (rng.Next(2) == 0) ? 1f : -1f;
            if (difficulty == 0)
            {
                SpawnRealTrap(PickMinePrefab(assets, difficulty, rng), "Landmine", bucket, topCenter, rot, stats, expectedSurfaceRoot: surfRoot);
                TrySpawnSneakyMine(assets, bucket, topCenter - fwd * 6.2f + right * (sideSign * 1.45f), fwd, SneakySpotKind.LandingSide, difficulty, rng, stats, surfRoot);
            }
            else if (difficulty == 1)
            {
                SpawnMovingLaser(assets.LaserMoving ?? assets.LaserTimed, bucket, topCenter, rot, patrolAxis: Vector3.forward, patrolDist: 2.0f, stats, surfRoot);
                TrySpawnSneakyMine(assets, bucket, topCenter + fwd * 6.4f + right * (sideSign * 1.55f), fwd, SneakySpotKind.CornerEdge, difficulty, rng, stats, surfRoot);
            }
            else
            {
                SpawnRealTrap(assets.WoodSpikeBarrier ?? assets.FloorSpikeB, "WoodSpikeBarrier", bucket, topCenter - right * (sideSign * 0.85f), rot, stats, expectedSurfaceRoot: surfRoot);
                SpawnRealTrap(assets.LaserRotating ?? assets.LaserTimed, "Laser_Rotating", bucket, topCenter + fwd * 1.2f, rot, stats, expectedSurfaceRoot: surfRoot);
                TrySpawnSneakyMine(assets, bucket, topCenter - fwd * 6.4f - right * (sideSign * 1.45f), fwd, SneakySpotKind.LandingSide, difficulty, rng, stats, surfRoot);
                TrySpawnSneakyMine(assets, bucket, topCenter + fwd * 6.4f + right * (sideSign * 1.55f), fwd, SneakySpotKind.CornerEdge, difficulty, rng, stats, surfRoot);
            }

            stats.TrapPlatformCount++;
            return next;
        }

        private static RouteCursor PlaceTrapBeamWithRealTraps(
            ScannedAssets assets,
            string instanceName,
            ChunkBucket bucket,
            RouteCursor prev,
            float turnYaw,
            float desiredGap,
            float desiredDeltaY,
            int difficulty,
            JumpMetrics metrics,
            PlacementStats stats)
        {
            const float width = 2.0f;
            const float length = 12f;
            RouteCursor next = SpawnBaseFlatPlatform(assets.Beam, instanceName, bucket, prev, turnYaw, desiredGap, desiredDeltaY, width, length, metrics, out GameObject go, out Vector3 topCenter);
            RegisterTrapAllowedSurface(go);

            Quaternion rot = go.transform.rotation;
            Vector3 fwd = go.transform.forward;
            Vector3 right = go.transform.right;
            Transform surfRoot = go.transform;

            // 窄平衡木寬度為 2.0m：尖刺等比拉寬至覆蓋 96%~100% 平衡木寬度（高度與前後跳距不變），完全無法貼邊繞過
            if (difficulty == 0)
            {
                SpawnFullWidthSpikeRow(assets, bucket, topCenter - fwd * 2.0f, fwd, right, width, useAltVariant: false, null, stats, surfRoot);
                SpawnRealTrap(PickMinePrefab(assets, difficulty, null), "Landmine", bucket, topCenter + fwd * 2.0f, rot, stats, expectedSurfaceRoot: surfRoot);
            }
            else if (difficulty == 1)
            {
                SpawnFullWidthSpikeRow(assets, bucket, topCenter - fwd * 2.8f, fwd, right, width, useAltVariant: false, null, stats, surfRoot);
                SpawnFullWidthSpikeRow(assets, bucket, topCenter + fwd * 0.4f, fwd, right, width, useAltVariant: true, null, stats, surfRoot);
                SpawnRealTrap(assets.LandmineDelayed ?? assets.LandmineInstant, "Landmine", bucket, topCenter + fwd * 3.2f, rot, stats, expectedSurfaceRoot: surfRoot);
            }
            else
            {
                SpawnFullWidthSpikeRow(assets, bucket, topCenter - fwd * 3.2f, fwd, right, width, useAltVariant: false, null, stats, surfRoot);
                SpawnRealTrap(assets.LandmineInstant ?? assets.LandmineDelayed, "Landmine", bucket, topCenter - fwd * 0.4f, rot, stats, expectedSurfaceRoot: surfRoot);
                SpawnFullWidthSpikeRow(assets, bucket, topCenter + fwd * 2.2f, fwd, right, width, useAltVariant: true, null, stats, surfRoot);
                TrySpawnSneakyMine(assets, bucket, topCenter + fwd * 4.4f, fwd, SneakySpotKind.CornerEdge, difficulty, null, stats, surfRoot);
            }

            stats.TrapPlatformCount++;
            return next;
        }

        private static RouteCursor PlaceRampWithRealTraps(
            ScannedAssets assets,
            string instanceName,
            ChunkBucket bucket,
            RouteCursor prev,
            float turnYaw,
            float desiredGap,
            float desiredDeltaY,
            int difficulty,
            bool spawnRollingLog,
            bool spawnMidHazard,
            JumpMetrics metrics,
            PlacementStats stats)
        {
            int nextSide = turnYaw > 10f ? (prev.SideIndex + 1) % 4 : prev.SideIndex;
            Vector3 nextDir = CardinalDirections[nextSide];

            float clampedDeltaY = Mathf.Clamp(desiredDeltaY, -metrics.SafeJumpHeight, metrics.SafeJumpHeight);
            float maxSafeGap = metrics.ComputeSafeHorizontalGap(clampedDeltaY);
            float clampedGap = Mathf.Clamp(desiredGap, 1.0f, maxSafeGap);

            Vector3 takeoffEdge = ComputeTakeoffEdge(prev, nextDir, turnYaw);
            Vector3 entryTopPoint = takeoffEdge + nextDir * clampedGap + Vector3.up * clampedDeltaY;

            Quaternion slopeRot = Quaternion.Euler(RampSlopeAngleX, 0f, 0f);
            Vector3 localBottomTop = slopeRot * new Vector3(0f, PlatformThickness * 0.5f, -RampLength * 0.5f);
            Vector3 localTopTop    = slopeRot * new Vector3(0f, PlatformThickness * 0.5f,  RampLength * 0.5f);

            Quaternion worldYawRot = Quaternion.LookRotation(nextDir, Vector3.up);
            Vector3 rampRootPos = entryTopPoint - (worldYawRot * localBottomTop);

            GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(assets.Ramp, bucket.Root.transform);
            go.name = instanceName;
            go.transform.SetPositionAndRotation(rampRootPos, worldYawRot);
            EnsureCollidersAndDefaultLayer(go);
            RegisterTrapAllowedSurface(go);
            Transform surfRoot = go.transform;

            Vector3 rampExitTop = rampRootPos + (worldYawRot * localTopTop);
            RegisterProtectedCorridor(takeoffEdge, entryTopPoint, 4.5f, 4.5f);
            RegisterProtectedCorridor(entryTopPoint, rampExitTop, RampWidth + 2.5f, 5.5f);

            // 直接在斜坡頂端擺放正式 RollingLogSpawner.prefab（由 SnapToSurface 貼齊斜坡表面並朝下坡發射，寬度 4.75m 覆蓋 5m 斜坡 95%）
            if (spawnRollingLog && assets.RollingLogSpawner != null)
            {
                Vector3 spawnerSurfacePos = rampRootPos + worldYawRot * (slopeRot * new Vector3(0f, PlatformThickness * 0.5f, RampLength * 0.5f - 1.2f));
                Quaternion downhillYaw = Quaternion.LookRotation(-nextDir, Vector3.up);
                GameObject spawnerGo = SpawnRealTrap(assets.RollingLogSpawner, "RollingLogSpawner", bucket, spawnerSurfacePos, downhillYaw, stats, expectedSurfaceRoot: surfRoot);
                if (spawnerGo != null)
                {
                    ConfigureRollingLogSpawnerInstance(spawnerGo, TargetRollingLogWidth);
                }
            }

            if (spawnMidHazard)
            {
                Vector3 rampRight = worldYawRot * Vector3.right;
                Vector3 lowSlope  = rampRootPos + worldYawRot * (slopeRot * new Vector3(0f, PlatformThickness * 0.5f, -2.6f));
                Vector3 highSlopeL = rampRootPos + worldYawRot * (slopeRot * new Vector3(-1.05f, PlatformThickness * 0.5f, 1.6f));
                Vector3 highSlopeR = rampRootPos + worldYawRot * (slopeRot * new Vector3( 1.05f, PlatformThickness * 0.5f, 3.2f));
                // 下段全寬並排尖刺（覆蓋 5m 斜坡 96% 寬度），上段「前左、後右」交錯地雷封路
                SpawnFullWidthSpikeRow(assets, bucket, lowSlope, nextDir, rampRight, RampWidth, useAltVariant: false, null, stats, surfRoot);
                SpawnRealTrap(difficulty >= 1 ? (assets.LandmineInstant ?? assets.LandmineDelayed) : (assets.LandmineDelayed ?? assets.LandmineInstant), "Landmine", bucket, highSlopeL, worldYawRot, stats, expectedSurfaceRoot: surfRoot);
                SpawnRealTrap(difficulty >= 1 ? (assets.LandmineInstant ?? assets.LandmineDelayed) : (assets.LandmineDelayed ?? assets.LandmineInstant), "Landmine", bucket, highSlopeR, worldYawRot, stats, expectedSurfaceRoot: surfRoot);
                stats.ZigZagAntiBypassRowCount++;
            }
            else if (difficulty >= 1)
            {
                // 即使非主障礙斜坡，中後段也在斜坡落點旁暗藏一顆地雷／詭雷提高緊張感
                Vector3 sideSlope = rampRootPos + worldYawRot * (slopeRot * new Vector3(difficulty == 2 ? 1.25f : -1.25f, PlatformThickness * 0.5f, -4.2f));
                TrySpawnSneakyMine(assets, bucket, sideSlope, nextDir, SneakySpotKind.LandingSide, difficulty, null, stats, surfRoot);
            }

            stats.RampCount++;
            bucket.PlatformCount++;
            return new RouteCursor
            {
                ExitTopCenter = rampRootPos + (worldYawRot * localTopTop),
                Forward = nextDir,
                HalfWidth = RampWidth * 0.5f,
                Length = RampLength * Mathf.Cos(Mathf.Abs(RampSlopeAngleX) * Mathf.Deg2Rad),
                SideIndex = nextSide
            };
        }

        private static RouteCursor SpawnBaseFlatPlatform(
            GameObject prefab,
            string instanceName,
            ChunkBucket bucket,
            RouteCursor prev,
            float turnYaw,
            float desiredGap,
            float desiredDeltaY,
            float width,
            float length,
            JumpMetrics metrics,
            out GameObject go,
            out Vector3 nextTopCenter)
        {
            int nextSide = turnYaw > 10f ? (prev.SideIndex + 1) % 4 : prev.SideIndex;
            Vector3 nextDir = CardinalDirections[nextSide];

            float clampedDeltaY = Mathf.Clamp(desiredDeltaY, -metrics.SafeJumpHeight, metrics.SafeJumpHeight);
            float maxSafeGap = metrics.ComputeSafeHorizontalGap(clampedDeltaY);
            float clampedGap = Mathf.Clamp(desiredGap, 1.0f, maxSafeGap);

            Vector3 takeoffEdge = ComputeTakeoffEdge(prev, nextDir, turnYaw);
            nextTopCenter = takeoffEdge + nextDir * (clampedGap + length * 0.5f) + Vector3.up * clampedDeltaY;
            Vector3 nextCenter = nextTopCenter - Vector3.up * (PlatformThickness * 0.5f);

            go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, bucket.Root.transform);
            go.name = instanceName;
            go.transform.SetPositionAndRotation(nextCenter, Quaternion.LookRotation(nextDir, Vector3.up));
            go.transform.localScale = new Vector3(width, PlatformThickness, length);
            EnsureCollidersAndDefaultLayer(go);
            bucket.PlatformCount++;

            Vector3 entryEdge = nextTopCenter - nextDir * (length * 0.5f);
            Vector3 exitEdge = nextTopCenter + nextDir * (length * 0.5f);
            RegisterProtectedCorridor(takeoffEdge, entryEdge, 4.5f, 4.5f);
            RegisterProtectedCorridor(entryEdge, exitEdge, width + 2.5f, 5.5f);

            return new RouteCursor
            {
                ExitTopCenter = exitEdge,
                Forward = nextDir,
                HalfWidth = width * 0.5f,
                Length = length,
                SideIndex = nextSide
            };
        }

        // =========================================================================
        // 平頂白名單（Flat-Top Whitelist）+ 實網格貼地驗證 + 五點貼地檢查
        // =========================================================================

        private static void RegisterTrapAllowedSurface(GameObject surfaceRoot)
        {
            if (surfaceRoot != null)
            {
                TrapAllowedSurfaceRoots.Add(surfaceRoot.transform);
            }
        }

        /// <summary>
        /// 檢查命中的 Collider 是否位於 4 類平頂白名單（TrapPlatforms / Shipping Container / bombard 地鐵車廂 / NYC 大樓），
        /// 並嚴格排除車輛、廢墟、尖頂房屋（Houses / CartoonCity）與側邊／輔助裝飾建築。
        /// </summary>
        private static bool IsColliderAllowedForTraps(Collider col)
        {
            if (col == null) return false;

            Transform cur = col.transform;
            bool inWhitelist = false;

            while (cur != null)
            {
                string n = cur.name;
                if (n == "SideChaoticDecor" || n == "Props" || n == "Traps")
                {
                    return false;
                }

                for (int i = 0; i < TrapForbiddenSurfaceKeywords.Length; i++)
                {
                    if (n.IndexOf(TrapForbiddenSurfaceKeywords[i], StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return false;
                    }
                }

                if (TrapAllowedSurfaceRoots.Contains(cur))
                {
                    inWhitelist = true;
                }

                cur = cur.parent;
            }

            return inWhitelist;
        }

        /// <summary>
        /// 檢查 Raycast 命中的 Collider 表面是否確實貼近實際 MeshRenderer 表面（過濾隱形巨型外框 BoxCollider 造成的空氣夾層）。
        /// </summary>
        private static bool IsHitCloseToActualMeshRenderer(RaycastHit hit, float maxAirGap = 0.16f)
        {
            if (hit.collider == null) return false;
            if (hit.collider.gameObject.name == "ToppledFacade_WalkableDeck") return true;

            MeshRenderer mr = hit.collider.GetComponent<MeshRenderer>();
            if (mr == null || !mr.enabled)
            {
                // 沒有同物件 MeshRenderer 的外層空容器 BoxCollider（隱形空氣盒）一律拒絕
                return false;
            }

            float maxGapSqr = maxAirGap * maxAirGap;
            if (mr.bounds.SqrDistance(hit.point) > maxGapSqr)
            {
                return false;
            }

            if (hit.collider is MeshCollider mc)
            {
                MeshFilter mf = hit.collider.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null || mc.sharedMesh != mf.sharedMesh || mc.convex)
                {
                    return false;
                }
                return true;
            }

            // BoxCollider（例如 TrapPlatforms 的 Cube 方塊）必須與其 MeshRenderer 外框高度幾乎一致（無空氣夾層）
            Bounds colB = hit.collider.bounds;
            Bounds renB = mr.bounds;
            if (Mathf.Abs(colB.max.y - renB.max.y) > maxAirGap ||
                Mathf.Abs(colB.size.x - renB.size.x) > maxAirGap * 2f ||
                Mathf.Abs(colB.size.z - renB.size.z) > maxAirGap * 2f)
            {
                return false;
            }

            return true;
        }

        private static bool TryRaycastWalkableSurface(
            Vector3 rayTarget,
            Transform ignoreRoot,
            bool requireTrapWhitelist,
            Transform requiredSurfaceRoot,
            out RaycastHit bestHit)
        {
            bestHit = default;
            Physics.SyncTransforms();
            Vector3 rayOrigin = rayTarget + Vector3.up * 5.0f;
            RaycastHit[] hits = Physics.RaycastAll(rayOrigin, Vector3.down, 14.0f, ~0, QueryTriggerInteraction.Ignore);

            float bestYDiff = float.MaxValue;
            bool found = false;

            for (int i = 0; i < hits.Length; i++)
            {
                RaycastHit h = hits[i];
                if (h.collider == null) continue;
                if (ignoreRoot != null && h.collider.transform.IsChildOf(ignoreRoot)) continue;
                if (h.normal.y < 0.45f) continue;

                // 忽略其他陷阱、護欄、AntiJumpWall 與裝飾 Props
                if (h.collider.GetComponentInParent<TrapBase>() != null ||
                    h.collider.GetComponentInParent<MovingTrap>() != null ||
                    h.collider.GetComponentInParent<RollingLogSpawner>() != null ||
                    h.collider.gameObject.name.StartsWith("AntiJumpWall", StringComparison.OrdinalIgnoreCase) ||
                    h.collider.gameObject.name.IndexOf("ChokeBarricade", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    IsChildOfNamedContainer(h.collider.transform, "Props"))
                {
                    continue;
                }

                float yDiff = Mathf.Abs(h.point.y - rayTarget.y);
                if (yDiff < bestYDiff)
                {
                    bestYDiff = yDiff;
                    bestHit = h;
                    found = true;
                }
            }

            if (!found) return false;

            // 若為陷阱／護欄貼地檢查：必須命中白名單表面、符合指定平台根物件，且緊貼真實 MeshRenderer 表面
            if (requireTrapWhitelist)
            {
                if (requiredSurfaceRoot != null && !bestHit.collider.transform.IsChildOf(requiredSurfaceRoot))
                {
                    return false;
                }
                if (!IsColliderAllowedForTraps(bestHit.collider))
                {
                    return false;
                }
                if (!IsHitCloseToActualMeshRenderer(bestHit))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool SnapToSurface(
            GameObject obj,
            Vector3 targetPos,
            Vector3 forwardDir,
            bool usePivotAsBase = false,
            float sinkOffset = 0.02f,
            bool requireFivePointCheck = false,
            float baseHalfX = 0.5f,
            float baseHalfZ = 0.5f,
            bool requireTrapWhitelist = false,
            Transform requiredSurfaceRoot = null)
        {
            if (obj == null) return false;

            // 先同步物理引擎 Transform，確保剛生成的平台／斜坡／建築 MeshCollider 已更新
            Physics.SyncTransforms();

            Vector3 flatFwd = FlattenDirection(forwardDir);
            Vector3 surfacePoint = targetPos;
            Vector3 surfaceNormal = Vector3.up;
            bool foundHit = TryRaycastWalkableSurface(
                targetPos, obj.transform, requireTrapWhitelist, requiredSurfaceRoot, out RaycastHit centerHit);

            if (foundHit)
            {
                surfacePoint = centerHit.point;
                surfaceNormal = centerHit.normal.normalized;
            }
            else if (requireFivePointCheck || requireTrapWhitelist)
            {
                return false;
            }

            Quaternion yawRot = Quaternion.LookRotation(flatFwd, Vector3.up);
            Quaternion tiltFromUp = Quaternion.FromToRotation(Vector3.up, surfaceNormal);
            Quaternion alignedRot = tiltFromUp * yawRot;

            // 嚴格「五點貼地檢查」：除了中心點外，針對底座 4 個角落額外做 4 條 Raycast（共 5 條）
            // 每一條都必須命中平頂白名單內的真實 MeshRenderer 表面，且無邊緣掉差或法線突變
            float effectiveSink = sinkOffset;
            if (requireFivePointCheck)
            {
                Vector3 surfRight = alignedRot * Vector3.right;
                Vector3 surfFwd   = alignedRot * Vector3.forward;
                float hx = Mathf.Max(0.20f, baseHalfX);
                float hz = Mathf.Max(0.20f, baseHalfZ);
                float maxCornerDrop = 0f;
                float minPlaneDelta = 0f;
                float maxPlaneDelta = 0f;

                for (int sx = -1; sx <= 1; sx += 2)
                {
                    for (int sz = -1; sz <= 1; sz += 2)
                    {
                        Vector3 cornerTarget = surfacePoint + surfRight * (sx * hx) + surfFwd * (sz * hz);
                        if (!TryRaycastWalkableSurface(
                                cornerTarget, obj.transform, requireTrapWhitelist, requiredSurfaceRoot, out RaycastHit cornerHit))
                        {
                            return false;
                        }

                        // 計算角落命中點相對於中心切平面的垂直偏移（過大代表伸出邊緣、屋頂女兒牆或高低階差）
                        float planeDelta = Vector3.Dot(cornerHit.point - surfacePoint, surfaceNormal);
                        if (Mathf.Abs(planeDelta) > 0.18f)
                        {
                            return false;
                        }

                        minPlaneDelta = Mathf.Min(minPlaneDelta, planeDelta);
                        maxPlaneDelta = Mathf.Max(maxPlaneDelta, planeDelta);

                        // 檢查表面法線一致性（嚴格排除曲面、斜屋頂轉折或建築裝飾凸起）
                        if (Vector3.Dot(cornerHit.normal.normalized, surfaceNormal) < 0.90f)
                        {
                            return false;
                        }

                        if (planeDelta < 0f)
                        {
                            maxCornerDrop = Mathf.Max(maxCornerDrop, -planeDelta);
                        }
                    }
                }

                // 收緊五點最大高度差：若 5 個貼地偵測點總高低落差 > 0.25m（跨在屋頂機房邊緣或高低階差）直接判定不合法
                if ((maxPlaneDelta - minPlaneDelta) > 0.25f)
                {
                    return false;
                }

                // 補償微幅高低差，讓底座 4 個角落都緊密貼實不留細縫
                effectiveSink = Mathf.Clamp(sinkOffset + maxCornerDrop, sinkOffset, 0.12f);
            }

            if (usePivotAsBase)
            {
                Vector3 finalPos = surfacePoint - surfaceNormal * effectiveSink;
                obj.transform.SetPositionAndRotation(finalPos, alignedRot);
            }
            else
            {
                obj.transform.SetPositionAndRotation(surfacePoint, yawRot);
                Physics.SyncTransforms();

                Bounds uprightBounds = ComputeWorldBounds(obj);
                float bottomToPivot = obj.transform.position.y - uprightBounds.min.y;
                Vector3 horizPivotOffset = new Vector3(
                    obj.transform.position.x - uprightBounds.center.x,
                    0f,
                    obj.transform.position.z - uprightBounds.center.z);

                Vector3 finalPos = surfacePoint
                                   + (tiltFromUp * horizPivotOffset)
                                   + surfaceNormal * (bottomToPivot - effectiveSink);
                obj.transform.SetPositionAndRotation(finalPos, alignedRot);
            }

            Physics.SyncTransforms();
            return foundHit;
        }

        // =========================================================================
        // 防穿模空間淨空檢查（IsAreaClear + OverlapBox + 已放置 0.2m 緩衝 + 切線微調）
        // =========================================================================

        private static bool TryComputeLocalMeshBounds(GameObject obj, out Vector3 localMin, out Vector3 localMax)
        {
            localMin = Vector3.zero;
            localMax = Vector3.zero;
            if (obj == null) return false;

            MeshFilter[] filters = obj.GetComponentsInChildren<MeshFilter>(true);
            Matrix4x4 rootWorldToLocal = obj.transform.worldToLocalMatrix;
            bool hasBounds = false;

            for (int i = 0; i < filters.Length; i++)
            {
                MeshFilter mf = filters[i];
                if (mf == null || mf.sharedMesh == null || mf.sharedMesh.vertexCount < 3) continue;
                string n = mf.gameObject.name;
                if (n.StartsWith("AntiJumpWall", StringComparison.Ordinal) || n.StartsWith("BottomCap", StringComparison.Ordinal))
                {
                    continue;
                }

                Bounds mb = mf.sharedMesh.bounds;
                Matrix4x4 toLocal = rootWorldToLocal * mf.transform.localToWorldMatrix;
                Vector3 c = mb.center;
                Vector3 e = mb.extents;

                for (int sx = -1; sx <= 1; sx += 2)
                {
                    for (int sy = -1; sy <= 1; sy += 2)
                    {
                        for (int sz = -1; sz <= 1; sz += 2)
                        {
                            Vector3 pt = toLocal.MultiplyPoint3x4(new Vector3(c.x + sx * e.x, c.y + sy * e.y, c.z + sz * e.z));
                            if (!hasBounds) { localMin = pt; localMax = pt; hasBounds = true; }
                            else { localMin = Vector3.Min(localMin, pt); localMax = Vector3.Max(localMax, pt); }
                        }
                    }
                }
            }

            return hasBounds;
        }

        private static Bounds ComputePhysicalWorldBounds(GameObject obj, bool usePivotAsBase)
        {
            if (TryComputeLocalMeshBounds(obj, out Vector3 localMin, out Vector3 localMax))
            {
                // 若為埋地陷阱（地雷／地刺），忽略埋在地面以下（y < 0）的部件，只取地面以上實體輪廓
                float minY = usePivotAsBase ? Mathf.Max(0f, localMin.y) : localMin.y;
                float maxY = Mathf.Max(minY + 0.35f, localMax.y);
                Vector3 c = new Vector3((localMin.x + localMax.x) * 0.5f, (minY + maxY) * 0.5f, (localMin.z + localMax.z) * 0.5f);
                Vector3 e = new Vector3((localMax.x - localMin.x) * 0.5f, (maxY - minY) * 0.5f, (localMax.z - localMin.z) * 0.5f);

                bool init = false;
                Bounds wb = default;
                Matrix4x4 l2w = obj.transform.localToWorldMatrix;
                for (int sx = -1; sx <= 1; sx += 2)
                {
                    for (int sy = -1; sy <= 1; sy += 2)
                    {
                        for (int sz = -1; sz <= 1; sz += 2)
                        {
                            Vector3 wp = l2w.MultiplyPoint3x4(new Vector3(c.x + sx * e.x, c.y + sy * e.y, c.z + sz * e.z));
                            if (!init) { wb = new Bounds(wp, Vector3.zero); init = true; }
                            else wb.Encapsulate(wp);
                        }
                    }
                }
                return wb;
            }

            return ComputeWorldBounds(obj);
        }

        private static void RegisterPlacedOverlapBounds(GameObject obj, bool usePivotAsBase, bool isBarrier, bool isLaser = false)
        {
            if (obj == null) return;
            Bounds wb = ComputePhysicalWorldBounds(obj, usePivotAsBase);
            PlacedOverlapEntries.Add(new PlacedOverlapEntry
            {
                WorldBounds = wb,
                IsBarrier = isBarrier,
                IsLaser = isLaser
            });
        }

        /// <summary>
        /// 空間淨空檢查（IsAreaClear）：
        /// 1) 依物件貼地後的旋轉方位計算局部 Bounds，水平內縮 0.05m 並將底面抬高 0.15m（避開腳下地板本身），
        ///    以 Physics.OverlapBox 偵測是否穿模進屋頂機房／水塔／女兒牆／其他實體護欄；
        /// 2) 檢查是否與已放置的陷阱與護欄 Bounds（外擴 0.2m 安全緩衝）重疊，徹底杜絕護欄插進尖刺。
        /// </summary>
        private static bool IsAreaClear(GameObject obj, bool usePivotAsBase, bool checkPlacedBounds, bool isBarrier, bool allowFlushWithLaser = false, bool allowAdjacentFlushTrap = false)
        {
            if (obj == null) return false;
            Physics.SyncTransforms();

            Vector3 lossy = obj.transform.lossyScale;
            float sxAbs = Mathf.Max(0.001f, Mathf.Abs(lossy.x));
            float syAbs = Mathf.Max(0.001f, Mathf.Abs(lossy.y));
            float szAbs = Mathf.Max(0.001f, Mathf.Abs(lossy.z));

            Vector3 testCenterWorld;
            Vector3 testHalfExtents;

            if (TryComputeLocalMeshBounds(obj, out Vector3 localMin, out Vector3 localMax))
            {
                float worldW = (localMax.x - localMin.x) * sxAbs;
                float worldD = (localMax.z - localMin.z) * szAbs;

                // 埋地陷阱以 Pivot (y=0) 為地板面，一般物件以 localMin.y 為地板面；底面往上抬高 0.15m 避開腳下地板
                float floorLocalY = usePivotAsBase ? 0f : localMin.y;
                float topLocalY = localMax.y;
                float worldAboveFloorH = Mathf.Max(0.55f, (topLocalY - floorLocalY) * syAbs);

                const float bottomLift = 0.15f;
                float horizInset = (isBarrier && allowFlushWithLaser) ? 0.12f : 0.05f;
                float testH = Mathf.Max(0.32f, worldAboveFloorH - bottomLift - 0.04f);
                float testW = Mathf.Max(0.16f, worldW - horizInset * 2f);
                float testD = Mathf.Max(0.16f, worldD - 0.10f);

                float testCenterLocalY = floorLocalY + (bottomLift + testH * 0.5f) / syAbs;
                Vector3 testCenterLocal = new Vector3(
                    (localMin.x + localMax.x) * 0.5f,
                    testCenterLocalY,
                    (localMin.z + localMax.z) * 0.5f);

                testCenterWorld = obj.transform.TransformPoint(testCenterLocal);
                testHalfExtents = new Vector3(testW * 0.5f, testH * 0.5f, testD * 0.5f);
            }
            else
            {
                Bounds b = ComputeWorldBounds(obj);
                float testH = Mathf.Max(0.32f, b.size.y - 0.19f);
                testCenterWorld = new Vector3(b.center.x, b.min.y + 0.15f + testH * 0.5f, b.center.z);
                testHalfExtents = new Vector3(
                    Mathf.Max(0.10f, b.extents.x - 0.05f),
                    testH * 0.5f,
                    Mathf.Max(0.10f, b.extents.z - 0.05f));
            }

            // 1) Physics.OverlapBox 偵測實體穿模（屋頂機房、樓梯間、水塔、女兒牆、其他實體）
            Collider[] hits = Physics.OverlapBox(
                testCenterWorld,
                testHalfExtents,
                obj.transform.rotation,
                ~0,
                QueryTriggerInteraction.Ignore);

            for (int i = 0; i < hits.Length; i++)
            {
                Collider h = hits[i];
                if (h == null || !h.enabled || h.isTrigger) continue;
                if (h.transform.IsChildOf(obj.transform)) continue;
                if (h.name.StartsWith("BottomCap", StringComparison.Ordinal)) continue;

                // 同一道封鎖線的護欄必須無縫貼合雷射柱與相鄰封鎖護欄（避免 0.05~0.14m 貼邊重疊被誤判穿模而出現縫隙）
                if (isBarrier && allowFlushWithLaser)
                {
                    if (h.name.StartsWith("AntiJumpWall", StringComparison.Ordinal) ||
                        h.GetComponentInParent<LaserBarrierTrap>() != null ||
                        IsChildOfPrefix(h.transform, "ChokeBarricade_"))
                    {
                        continue;
                    }
                }

                // 偵測到任何高於地板 0.15m 的非自身實體碰撞體，即判定穿模
                return false;
            }

            // 2) 檢查已放置陷阱與護欄的 Bounds（外擴 0.2m 安全緩衝，杜絕護欄插進尖刺或陷阱疊在一起）
            if (checkPlacedBounds)
            {
                Bounds myWorldBounds = ComputePhysicalWorldBounds(obj, usePivotAsBase);
                for (int i = 0; i < PlacedOverlapEntries.Count; i++)
                {
                    PlacedOverlapEntry entry = PlacedOverlapEntries[i];
                    Bounds checkBounds = entry.WorldBounds;

                    if (isBarrier && entry.IsLaser && allowFlushWithLaser)
                    {
                        // 同一道封鎖線的護欄必須緊貼雷射柱兩側，不因 0.2m 緩衝而互相排斥造成縫隙
                        continue;
                    }

                    if (isBarrier && entry.IsBarrier)
                    {
                        // 同一道封鎖線並排的水泥護欄允許無縫緊貼相鄰，僅擋真正重疊穿模
                        checkBounds.Expand(allowFlushWithLaser ? -0.28f : -0.18f);
                    }
                    else if (isBarrier && allowFlushWithLaser)
                    {
                        // 封鎖護欄緊貼通道內尖刺／地雷邊緣時不留 > 0.2m 縫隙，僅禁止真正插進陷阱內
                        checkBounds.Expand(-0.04f);
                    }
                    else if (!isBarrier && allowAdjacentFlushTrap && !entry.IsBarrier && !entry.IsLaser)
                    {
                        // 並排全寬尖刺或 Zig-Zag 並排地雷允許邊緣緊貼覆蓋不留縫隙，僅禁止大幅重疊
                        checkBounds.Expand(-0.18f);
                    }
                    else
                    {
                        // 一般陷阱與護欄／陷阱與陷阱之間保留 0.2m 安全緩衝（兩側合計擴張 0.40m）
                        checkBounds.Expand(0.40f);
                    }

                    if (checkBounds.Intersects(myWorldBounds))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static bool IsChildOfPrefix(Transform tr, string namePrefix)
        {
            while (tr != null)
            {
                if (tr.name.StartsWith(namePrefix, StringComparison.Ordinal)) return true;
                tr = tr.parent;
            }
            return false;
        }

        private enum PlacementAttemptResult
        {
            Success,
            SuccessAfterNudge,
            FailedGrounding,
            FailedClipping
        }

        /// <summary>
        /// 整合「貼地（SnapToSurface）+ 空間淨空檢查（IsAreaClear）」：
        /// 若初次位置發生穿模或跨階差，自動沿平台切線方向偏移 1.1m~1.35m（最多嘗試 3 次）重新貼地與淨空檢查；
        /// 若微調後仍無法通過則回報失敗，由呼叫端直接 DestroyImmediate 刪除。
        /// </summary>
        private static PlacementAttemptResult SnapAndEnsureAreaClear(
            GameObject obj,
            Vector3 initialTargetPos,
            Vector3 forwardDir,
            bool usePivotAsBase,
            float sinkOffset,
            bool requireFivePointCheck,
            float baseHalfX,
            float baseHalfZ,
            bool requireTrapWhitelist,
            Transform requiredSurfaceRoot,
            bool isBarrier,
            bool checkPlacedBounds,
            bool checkSafeZone,
            float maxVerticalSnap,
            PlacementStats stats,
            bool allowNudge = true,
            bool allowFlushWithLaser = false,
            bool allowAdjacentFlushTrap = false)
        {
            Vector3 flatFwd = FlattenDirection(forwardDir);
            Vector3 flatRight = Vector3.Cross(Vector3.up, flatFwd).normalized;

            // 偏移策略：若 allowNudge=false（例如封鎖線對齊同一條基準線）僅測原點不前後錯開；
            // 一般陷阱與道具優先左右／前後微調 1.15m~1.30m
            Vector3[] offsets;
            if (!allowNudge)
            {
                offsets = new[] { Vector3.zero };
            }
            else if (isBarrier)
            {
                offsets = new[]
                {
                    Vector3.zero,
                    flatFwd * 1.15f,
                    -flatFwd * 1.15f,
                    flatRight * 1.10f
                };
            }
            else
            {
                offsets = new[]
                {
                    Vector3.zero,
                    flatRight * 1.15f,
                    -flatRight * 1.15f,
                    flatFwd * 1.30f
                };
            }

            bool everGrounded = false;
            bool hadClipConflict = false;

            for (int attempt = 0; attempt < offsets.Length; attempt++)
            {
                Vector3 candidatePos = initialTargetPos + offsets[attempt];
                if (checkSafeZone && IsInSafeNoTrapZone(candidatePos)) continue;

                bool snapped = SnapToSurface(
                    obj, candidatePos, forwardDir, usePivotAsBase,
                    sinkOffset: sinkOffset,
                    requireFivePointCheck: requireFivePointCheck,
                    baseHalfX: baseHalfX,
                    baseHalfZ: baseHalfZ,
                    requireTrapWhitelist: requireTrapWhitelist,
                    requiredSurfaceRoot: requiredSurfaceRoot);

                if (!snapped) continue;

                Vector3 finalPos = obj.transform.position;
                if (Mathf.Abs(finalPos.y - candidatePos.y) > maxVerticalSnap) continue;
                if (checkSafeZone && IsInSafeNoTrapZone(finalPos)) continue;

                everGrounded = true;

                if (IsAreaClear(obj, usePivotAsBase, checkPlacedBounds, isBarrier, allowFlushWithLaser, allowAdjacentFlushTrap))
                {
                    if (attempt > 0)
                    {
                        if (stats != null) stats.AntiClipNudgedCount++;
                        return PlacementAttemptResult.SuccessAfterNudge;
                    }
                    return PlacementAttemptResult.Success;
                }

                hadClipConflict = true;
            }

            if (hadClipConflict || everGrounded)
            {
                return PlacementAttemptResult.FailedClipping;
            }

            return PlacementAttemptResult.FailedGrounding;
        }

        private static void GetTrapBaseHalfExtents(GameObject trapGo, string trapCategory, out float halfX, out float halfZ)
        {
            if (trapCategory == "FloorSpike")
            {
                // FloorSpikeTrap_A/B 底座板為 1.5m x 1.5m，檢查四角 ±0.72m 確保完全落在實體表面內
                halfX = 0.72f;
                halfZ = 0.72f;
                return;
            }
            if (trapCategory == "Landmine" || trapCategory == "SneakyMine")
            {
                halfX = 0.38f;
                halfZ = 0.38f;
                return;
            }
            if (trapCategory.StartsWith("Laser_", StringComparison.Ordinal))
            {
                // LaserBarrierTrap 左右兩側 BasePlinth 已拉寬至 x = ±1.95m
                halfX = TargetLaserPillarHalfX - 0.05f;
                halfZ = 0.38f;
                return;
            }
            if (trapCategory == "RollingLogSpawner")
            {
                halfX = 1.50f;
                halfZ = 0.30f;
                return;
            }

            // 其他陷阱（CrossWood / WoodSpikeBarrier 等）依據正立包圍盒估算底座半寬
            trapGo.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            Physics.SyncTransforms();
            Bounds b = ComputeWorldBounds(trapGo);
            halfX = Mathf.Clamp(b.extents.x * 0.85f, 0.45f, 1.35f);
            halfZ = Mathf.Clamp(b.extents.z * 0.85f, 0.45f, 1.35f);
        }

        // =========================================================================
        // 寬平台「防繞路封鎖線（Anti-Bypass Choke Points）」系統（width > 5m）
        // =========================================================================

        /// <summary>
        /// 當平台寬度 > 5m（斜放 NYC 紐約大樓、TrapDeck 12x12、寬橋 5.2x16、寬平頂 NYC 屋頂）時，
        /// 建立 1~2 道橫跨全寬的防繞路封鎖線（長平台採 S 型交錯開口）：
        /// 1) 兩側並排水泥護欄／大型交通路障收束成 2.5m~3.5m 強制通道；
        /// 2) 強制通道內塞入雷射牆、雙排尖刺或地雷（保證可透過跳躍或抓時機通過，絕不卡死）；
        /// 3) 最外側若因護欄寬度或地形限制仍留有 > 1.2m 縫隙，自動補上尖刺或地雷杜絕貼牆偷渡。
        /// </summary>
        /// <summary>
        /// 實測指定縱向位置 alongZ 處的平台實際可站立左右邊界（actualLeftX ~ actualRightX），
        /// 確保不規則大樓屋頂或斜平台的左右護欄都能精準從實際邊緣（微凸出 +0.25m）開始封死，不留任何 > 0.2m 縫隙。
        /// </summary>
        private static void MeasurePlatformLateralEdgesAtZ(
            Transform expectedSurfaceRoot,
            Func<float, float, Vector3> getSurfacePoint,
            float nominalHalfW,
            float alongZ,
            out float actualLeftX,
            out float actualRightX)
        {
            actualLeftX = -nominalHalfW;
            actualRightX = nominalHalfW;
            if (expectedSurfaceRoot == null) return;

            float maxSearch = nominalHalfW + 0.6f;
            const float step = 0.20f;
            float foundLeft = 0f;
            float foundRight = 0f;
            bool anyLeft = false;
            bool anyRight = false;

            for (float x = 0f; x <= maxSearch; x += step)
            {
                if (TryRaycastWalkableSurface(getSurfacePoint(-x, alongZ), null, requireTrapWhitelist: true, requiredSurfaceRoot: expectedSurfaceRoot, out _))
                {
                    foundLeft = -x;
                    anyLeft = true;
                }
                if (TryRaycastWalkableSurface(getSurfacePoint(x, alongZ), null, requireTrapWhitelist: true, requiredSurfaceRoot: expectedSurfaceRoot, out _))
                {
                    foundRight = x;
                    anyRight = true;
                }
            }

            if (anyLeft && Mathf.Abs(foundLeft) >= nominalHalfW * 0.45f)
            {
                actualLeftX = Mathf.Min(-nominalHalfW * 0.85f, foundLeft);
            }
            if (anyRight && foundRight >= nominalHalfW * 0.45f)
            {
                actualRightX = Mathf.Max(nominalHalfW * 0.85f, foundRight);
            }
        }

        private static void BuildWidePlatformChokeLines(
            ScannedAssets assets,
            ChunkBucket bucket,
            Transform expectedSurfaceRoot,
            Func<float, float, Vector3> getSurfacePoint,
            Vector3 travelForward,
            Vector3 slopeForward,
            Vector3 rightDir,
            float platformWidth,
            float platformLength,
            int difficulty,
            bool isRollingLogSlope,
            System.Random rng,
            PlacementStats stats)
        {
            if (platformWidth <= 3.8f || expectedSurfaceRoot == null) return;

            float nominalHalfW = platformWidth * 0.5f;
            int lineCount = platformLength >= 10.5f ? 2 : 1;

            // 強制通道寬度控制在 2.6m ~ 3.4m（滾木斜坡則收束至與滾木同寬，搭配兩側 AntiJumpWall 讓玩家完全無法貼邊繞過滾木）
            float channelWidth = isRollingLogSlope
                ? Mathf.Clamp(platformWidth * 0.65f, 3.8f, 4.6f)
                : Mathf.Clamp(platformWidth * 0.34f, 2.5f, 3.3f);

            float sSign = (rng != null && rng.Next(2) == 0) ? 1f : -1f;

            for (int lineIdx = 0; lineIdx < lineCount; lineIdx++)
            {
                float alongZ;
                if (lineCount == 1)
                {
                    alongZ = 0f;
                }
                else
                {
                    alongZ = (lineIdx == 0)
                        ? -platformLength * 0.24f
                        : (isRollingLogSlope ? platformLength * 0.14f : platformLength * 0.24f);
                }

                // 實測此橫截線上的真實平台左右邊緣
                MeasurePlatformLateralEdgesAtZ(expectedSurfaceRoot, getSurfacePoint, nominalHalfW, alongZ, out float actualLeftX, out float actualRightX);
                float actualWidth = actualRightX - actualLeftX;
                float actualMidX = (actualLeftX + actualRightX) * 0.5f;
                float effectiveHalfW = actualWidth * 0.5f;
                float effectiveChannelW = Mathf.Min(channelWidth, Mathf.Max(2.2f, actualWidth * 0.65f));

                // 計算本道封鎖線的開口中心（兩道時左右交替形成 S 型動線；滾木斜坡維持近中央讓滾木沿主道滾下）
                float openingCenterX = actualMidX;
                if (lineCount == 2 && !isRollingLogSlope && actualWidth > 5.0f)
                {
                    float dirSign = (lineIdx == 0) ? sSign : -sSign;
                    float maxSafeOffset = Mathf.Max(0f, effectiveHalfW - effectiveChannelW * 0.5f - 1.25f);
                    float desiredOffset = actualWidth >= 7.5f ? effectiveHalfW * 0.42f : (actualWidth - effectiveChannelW) * 0.28f;
                    openingCenterX = actualMidX + dirSign * Mathf.Min(maxSafeOffset, desiredOffset);
                }

                float openingLeft  = Mathf.Clamp(openingCenterX - effectiveChannelW * 0.5f, actualLeftX + 0.25f, actualRightX - effectiveChannelW);
                float openingRight = openingLeft + effectiveChannelW;
                float actualCenterX = (openingLeft + openingRight) * 0.5f;

                // 1) 先在橫向基準線 alongZ 上建立強制通道陷阱（雷射柱或橫向拉滿通道的全寬尖刺），回傳實際左右邊界
                FillForcedChokeChannel(
                    assets, bucket, expectedSurfaceRoot, getSurfacePoint,
                    travelForward, slopeForward, rightDir,
                    actualCenterX, effectiveChannelW, actualLeftX, actualRightX, alongZ,
                    lineIdx, difficulty, isRollingLogSlope, rng, stats,
                    out bool laserPlaced, out float trapLeftX, out float trapRightX);

                // 左右護欄內緣直接貼緊雷射柱或尖刺陷阱邊緣（杜絕任何 > 0.2m 縫隙）
                float wingInnerLeft  = Mathf.Clamp(trapLeftX, actualLeftX, actualRightX);
                float wingInnerRight = Mathf.Clamp(trapRightX, actualLeftX, actualRightX);

                // 2) 左右護欄與機關對齊在同一條橫向基準線 alongZ 上，從平台實際外緣微凸出 +0.25m 一路無縫延伸貼緊機關邊緣
                FillChokeWing(
                    assets, bucket, expectedSurfaceRoot, getSurfacePoint,
                    travelForward, alongZ,
                    wingStart: actualLeftX - ChokeEdgeOverhang, wingEnd: wingInnerLeft, isLeftOuterEdge: true,
                    difficulty, rng, stats);

                FillChokeWing(
                    assets, bucket, expectedSurfaceRoot, getSurfacePoint,
                    travelForward, alongZ,
                    wingStart: wingInnerRight, wingEnd: actualRightX + ChokeEdgeOverhang, isLeftOuterEdge: false,
                    difficulty, rng, stats);

                stats.ChokeLineCount++;
            }
        }

        private static void FillChokeWing(
            ScannedAssets assets,
            ChunkBucket bucket,
            Transform expectedSurfaceRoot,
            Func<float, float, Vector3> getSurfacePoint,
            Vector3 travelForward,
            float alongZ,
            float wingStart,
            float wingEnd,
            bool isLeftOuterEdge,
            int difficulty,
            System.Random rng,
            PlacementStats stats)
        {
            float wingSpan = wingEnd - wingStart;
            if (wingSpan <= 0.18f) return;

            Quaternion trapRot = Quaternion.LookRotation(FlattenDirection(travelForward), Vector3.up);

            // 只要剩餘側翼寬度 > 0.18m（涵蓋外緣 +0.25m 凸出），皆以彈性 X 軸寬度水泥護欄緊密並排封死，杜絕任何 > 0.2m 縫隙
            int segCount = Mathf.Max(1, Mathf.CeilToInt(wingSpan / 2.50f));
            float pieceW = wingSpan / segCount;

            float outermostCoveredX = isLeftOuterEdge ? wingEnd : wingStart;
            bool anyPlaced = false;

            for (int i = 0; i < segCount; i++)
            {
                float segStart = wingStart + i * pieceW;
                float segEnd = segStart + pieceW;
                float segCenterX = (segStart + segEnd) * 0.5f;

                bool isOutermostSeg = (isLeftOuterEdge && i == 0) || (!isLeftOuterEdge && i == segCount - 1);
                // 接地取樣點：最外側護欄因外端微凸出平台 +0.25m，取樣點稍微往平台內側收一點確保貼地成功，實體仍精準對齊 segCenterX 封死邊緣
                float sampleX = isOutermostSeg
                    ? Mathf.Lerp(segCenterX, isLeftOuterEdge ? segEnd : segStart, 0.38f)
                    : segCenterX;

                bool addBehindSneaky = (difficulty >= 1) &&
                                       ((isLeftOuterEdge && i == segCount - 1) || (!isLeftOuterEdge && i == 0));

                // 每段護欄寬度微加 +0.14m 消除相鄰接縫並緊密貼合雷射柱／陷阱邊緣（保證縫隙 <= 0.2m）
                bool placed = PlaceChokeBarricade(
                    assets, bucket,
                    targetPos: getSurfacePoint(segCenterX, alongZ),
                    groundSamplePos: getSurfacePoint(sampleX, alongZ),
                    travelForward: travelForward,
                    targetWidth: pieceW + 0.14f,
                    difficulty: difficulty,
                    spawnBehindSneakyMine: addBehindSneaky,
                    rng: rng, stats: stats, expectedSurfaceRoot: expectedSurfaceRoot);

                if (placed)
                {
                    anyPlaced = true;
                    if (isLeftOuterEdge) outermostCoveredX = Mathf.Min(outermostCoveredX, segStart);
                    else outermostCoveredX = Mathf.Max(outermostCoveredX, segEnd);
                }
                else
                {
                    float inwardShift = isLeftOuterEdge ? 0.35f : -0.35f;
                    SpawnEdgeAntiSneakTrap(
                        assets, bucket, expectedSurfaceRoot,
                        getSurfacePoint(segCenterX + inwardShift, alongZ), trapRot, difficulty, rng, stats);
                }
            }

            // 若因地形機房阻擋造成最外側仍留有 > 0.20m 未封鎖空間，補上防偷渡地雷／尖刺
            float outerRemainingGap = isLeftOuterEdge
                ? (outermostCoveredX - wingStart)
                : (wingEnd - outermostCoveredX);

            if (!anyPlaced || outerRemainingGap > MaxAllowedBarrierGap)
            {
                float gapCenterX = isLeftOuterEdge
                    ? (wingStart + Mathf.Min(outerRemainingGap, wingSpan) * 0.5f + 0.25f)
                    : (wingEnd - Mathf.Min(outerRemainingGap, wingSpan) * 0.5f - 0.25f);

                SpawnEdgeAntiSneakTrap(
                    assets, bucket, expectedSurfaceRoot,
                    getSurfacePoint(gapCenterX, alongZ), trapRot, difficulty, rng, stats);
            }
        }

#if UNITY_6000_0_OR_NEWER
        private static PhysicsMaterial _cachedZeroFrictionMat;

        private static PhysicsMaterial GetOrCreateZeroFrictionPhysicsMaterial()
        {
            if (_cachedZeroFrictionMat != null) return _cachedZeroFrictionMat;

            PhysicsMaterial existing = AssetDatabase.LoadAssetAtPath<PhysicsMaterial>(ZeroFrictionPhysMatPath);
            if (existing != null)
            {
                existing.dynamicFriction = 0f;
                existing.staticFriction = 0f;
                existing.bounciness = 0f;
                existing.frictionCombine = PhysicsMaterialCombine.Minimum;
                existing.bounceCombine = PhysicsMaterialCombine.Minimum;
                EditorUtility.SetDirty(existing);
                _cachedZeroFrictionMat = existing;
                return _cachedZeroFrictionMat;
            }

            EnsureFolderHierarchy(Path.GetDirectoryName(ZeroFrictionPhysMatPath).Replace("\\", "/"));
            var pm = new PhysicsMaterial("PhysMat_AntiJumpWall_ZeroFriction")
            {
                dynamicFriction = 0f,
                staticFriction = 0f,
                bounciness = 0f,
                frictionCombine = PhysicsMaterialCombine.Minimum,
                bounceCombine = PhysicsMaterialCombine.Minimum
            };
            AssetDatabase.CreateAsset(pm, ZeroFrictionPhysMatPath);
            AssetDatabase.SaveAssets();
            _cachedZeroFrictionMat = pm;
            return _cachedZeroFrictionMat;
        }
#else
        private static PhysicMaterial _cachedZeroFrictionMat;

        private static PhysicMaterial GetOrCreateZeroFrictionPhysicsMaterial()
        {
            if (_cachedZeroFrictionMat != null) return _cachedZeroFrictionMat;

            PhysicMaterial existing = AssetDatabase.LoadAssetAtPath<PhysicMaterial>(ZeroFrictionPhysMatPath);
            if (existing != null)
            {
                existing.dynamicFriction = 0f;
                existing.staticFriction = 0f;
                existing.bounciness = 0f;
                existing.frictionCombine = PhysicMaterialCombine.Minimum;
                existing.bounceCombine = PhysicMaterialCombine.Minimum;
                EditorUtility.SetDirty(existing);
                _cachedZeroFrictionMat = existing;
                return _cachedZeroFrictionMat;
            }

            EnsureFolderHierarchy(Path.GetDirectoryName(ZeroFrictionPhysMatPath).Replace("\\", "/"));
            var pm = new PhysicMaterial("PhysMat_AntiJumpWall_ZeroFriction")
            {
                dynamicFriction = 0f,
                staticFriction = 0f,
                bounciness = 0f,
                frictionCombine = PhysicMaterialCombine.Minimum,
                bounceCombine = PhysicMaterialCombine.Minimum
            };
            AssetDatabase.CreateAsset(pm, ZeroFrictionPhysMatPath);
            AssetDatabase.SaveAssets();
            _cachedZeroFrictionMat = pm;
            return _cachedZeroFrictionMat;
        }
#endif

        /// <summary>
        /// 在封路／導引用水泥護欄上掛載子物件 AntiJumpWall（無 MeshRenderer，僅含 Default Layer BoxCollider）：
        /// 1) 高度拉高至 7.0m，且底部直接貼齊護欄底座（localMin.y）向上延伸，防止高處跳越與踩頂；
        /// 2) 套用零摩擦力 PhysicsMaterial（dynamicFriction=0, staticFriction=0, frictionCombine=Minimum）防止貼牆卡住或攀爬；
        /// 3) 寬度 100% 貼合護欄本體（不縮水留縫）。
        /// </summary>
        private static bool AttachAntiJumpInvisibleWall(
            GameObject barrierGo,
            PlacementStats stats,
            float wallHeight = AntiJumpWallHeight,
            bool ignoreTakeoffRadius = true)
        {
            if (barrierGo == null) return false;

            Transform existing = barrierGo.transform.Find("AntiJumpWall");
            if (existing != null)
            {
                BoxCollider existingCol = existing.GetComponent<BoxCollider>();
                if (existingCol != null)
                {
                    existingCol.isTrigger = false;
                    existingCol.sharedMaterial = GetOrCreateZeroFrictionPhysicsMaterial();
                }
                return false;
            }

            if (!ignoreTakeoffRadius && IsNearTakeoffOrLanding(barrierGo.transform.position, TakeoffLandingNoWallRadius))
            {
                return false;
            }

            if (!TryComputeLocalMeshBounds(barrierGo, out Vector3 localMin, out Vector3 localMax))
            {
                return false;
            }

            Vector3 localSize = localMax - localMin;
            Vector3 localCenter = (localMin + localMax) * 0.5f;
            Vector3 lossy = barrierGo.transform.lossyScale;
            float sxAbs = Mathf.Max(0.001f, Mathf.Abs(lossy.x));
            float syAbs = Mathf.Max(0.001f, Mathf.Abs(lossy.y));
            float szAbs = Mathf.Max(0.001f, Mathf.Abs(lossy.z));

            float localWallHeight = wallHeight / syAbs;
            // 100% 緊貼護欄寬度，完全不留側邊縫隙
            float worldW = localSize.x * sxAbs;
            float worldD = localSize.z * szAbs;
            float sizeX = Mathf.Max(0.25f, worldW) / sxAbs;
            float sizeZ = Mathf.Max(0.25f, worldD) / szAbs;

            GameObject wallGo = new GameObject("AntiJumpWall");
            wallGo.layer = 0; // Default Layer
            wallGo.transform.SetParent(barrierGo.transform, false);
            wallGo.transform.localPosition = Vector3.zero;
            wallGo.transform.localRotation = Quaternion.identity;
            wallGo.transform.localScale = Vector3.one;

            BoxCollider col = wallGo.AddComponent<BoxCollider>();
            col.isTrigger = false;
            // 底部直接貼齊護欄底座（localMin.y）一路往上延伸 7.0m，絕無法從高處翻越或踩頂
            col.center = new Vector3(localCenter.x, localMin.y + localWallHeight * 0.5f, localCenter.z);
            col.size = new Vector3(sizeX, localWallHeight, sizeZ);
            col.sharedMaterial = GetOrCreateZeroFrictionPhysicsMaterial();

            if (stats != null) stats.AntiJumpWallCount++;
            return true;
        }

        /// <summary>
        /// 生成結尾全面巡檢 World_ChainedRemodel 內所有水泥護欄／封鎖路障，確保 100% 掛載 7.0m 零摩擦 AntiJumpWall（絕無漏網之魚）。
        /// </summary>
        private static void EnsureAllBarriersHaveAntiJumpWalls(GameObject remodelRoot, PlacementStats stats)
        {
            if (remodelRoot == null) return;

            Transform[] allTransforms = remodelRoot.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < allTransforms.Length; i++)
            {
                Transform tr = allTransforms[i];
                if (tr == null) continue;
                if (tr.parent == null || tr.parent.name != "Props") continue;

                string n = tr.name;
                bool isBlockingBarrier =
                    n.StartsWith("ChokeBarricade_", StringComparison.Ordinal) ||
                    n.IndexOf("Concrete", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Barrier", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Barricade", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Guardrail", StringComparison.OrdinalIgnoreCase) >= 0;

                if (!isBlockingBarrier) continue;

                if (AttachAntiJumpInvisibleWall(tr.gameObject, stats, AntiJumpWallHeight, ignoreTakeoffRadius: true))
                {
                    if (stats != null) stats.BackfilledAntiJumpWallCount++;
                }
            }
        }

        /// <summary>
        /// 掃描 Assets/Prefabs/Traps/ 下所有地雷 Prefab（含 _Internal 基底 Prefab），
        /// 將原本的 SphereCollider 替換為寬扁型 BoxCollider（2.1m x 0.38m x 2.1m，貼齊地面，可輕鬆跳過），
        /// 同步確認爆炸半徑 3.5m 並存檔。
        /// </summary>
        private static void UpgradeLandminePrefabs(
            out int updatedCount,
            out Vector3 appliedBoxSize,
            out float appliedBlastRadius)
        {
            updatedCount = 0;
            appliedBoxSize = TargetLandmineBoxSize;
            appliedBlastRadius = TargetLandmineBlastRadius;

            if (!AssetDatabase.IsValidFolder(TrapsDir)) return;

            string[] guids = AssetDatabase.FindAssets("t:Prefab", new[] { TrapsDir });
            var minePaths = new List<string>();
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                string name = Path.GetFileNameWithoutExtension(path);
                if (name.IndexOf("Mine", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("Landmine", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    minePaths.Add(path);
                }
            }

            // 優先處理 _Internal 基底 Prefab，讓 Variant 自動繼承更新
            minePaths.Sort((a, b) =>
            {
                bool aInt = a.IndexOf("/_Internal/", StringComparison.OrdinalIgnoreCase) >= 0;
                bool bInt = b.IndexOf("/_Internal/", StringComparison.OrdinalIgnoreCase) >= 0;
                if (aInt != bInt) return aInt ? -1 : 1;
                return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
            });

            bool anySaved = false;
            for (int i = 0; i < minePaths.Count; i++)
            {
                string path = minePaths[i];
                GameObject root = PrefabUtility.LoadPrefabContents(path);
                if (root == null) continue;

                bool modified = false;
                try
                {
                    // 若仍殘留舊版 SphereCollider Trigger（非 Variant 繼承的本體），替換為寬扁型 BoxCollider
                    SphereCollider[] spheres = root.GetComponentsInChildren<SphereCollider>(true);
                    for (int s = 0; s < spheres.Length; s++)
                    {
                        if (spheres[s] == null || !spheres[s].isTrigger) continue;
                        GameObject host = spheres[s].gameObject;
                        UnityEngine.Object.DestroyImmediate(spheres[s]);
                        BoxCollider addedBox = host.GetComponent<BoxCollider>() ?? host.AddComponent<BoxCollider>();
                        addedBox.isTrigger = true;
                        addedBox.size = TargetLandmineBoxSize;
                        addedBox.center = TargetLandmineBoxCenter;
                        modified = true;
                    }

                    BoxCollider[] boxes = root.GetComponentsInChildren<BoxCollider>(true);
                    for (int b = 0; b < boxes.Length; b++)
                    {
                        BoxCollider box = boxes[b];
                        if (box == null || !box.isTrigger) continue;
                        if ((box.size - TargetLandmineBoxSize).sqrMagnitude > 0.0001f ||
                            (box.center - TargetLandmineBoxCenter).sqrMagnitude > 0.0001f)
                        {
                            box.size = TargetLandmineBoxSize;
                            box.center = TargetLandmineBoxCenter;
                            modified = true;
                        }
                        appliedBoxSize = box.size;
                    }

                    LandmineTrap trap = root.GetComponentInChildren<LandmineTrap>(true);
                    if (trap != null)
                    {
                        SerializedObject so = new SerializedObject(trap);
                        SerializedProperty blastProp = so.FindProperty("explosionRadius");
                        if (blastProp != null)
                        {
                            if (Mathf.Abs(blastProp.floatValue - TargetLandmineBlastRadius) > 0.01f)
                            {
                                blastProp.floatValue = TargetLandmineBlastRadius;
                                modified = true;
                            }
                            appliedBlastRadius = blastProp.floatValue;
                        }
                        SerializedProperty heightProp = so.FindProperty("maxTriggerHeightOffset");
                        if (heightProp != null && Mathf.Abs(heightProp.floatValue - 0.45f) > 0.01f)
                        {
                            heightProp.floatValue = 0.45f;
                            modified = true;
                        }
                        if (modified) so.ApplyModifiedPropertiesWithoutUndo();
                    }

                    if (modified)
                    {
                        PrefabUtility.SaveAsPrefabAsset(root, path);
                        anySaved = true;
                    }
                    updatedCount++;
                }
                finally
                {
                    PrefabUtility.UnloadPrefabContents(root);
                }
            }

            if (anySaved)
            {
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();
            }
        }

        /// <summary>
        /// 同步加大並儲存 LaserBarrierTrap.prefab 與 FloorSpikeTrap.prefab 的傷害觸發範圍（提高威脅性並自動套用至所有 Variant）。
        /// </summary>
        private static void UpgradeLaserAndSpikePrefabs(out Vector3 appliedLaserSize, out Vector3 appliedSpikeSize)
        {
            appliedLaserSize = TargetLaserTriggerSize;
            appliedSpikeSize = TargetSpikeTriggerSize;
            bool anySaved = false;

            string laserPath = TrapsDir + "/_Internal/LaserBarrierTrap.prefab";
            if (File.Exists(laserPath))
            {
                GameObject root = PrefabUtility.LoadPrefabContents(laserPath);
                if (root != null)
                {
                    bool modified = false;
                    try
                    {
                        foreach (Transform tr in root.GetComponentsInChildren<Transform>(true))
                        {
                            if (tr == null) continue;
                            if (tr.name == "Pillar_Left" && Mathf.Abs(tr.localPosition.x + TargetLaserPillarHalfX) > 0.01f)
                            {
                                tr.localPosition = new Vector3(-TargetLaserPillarHalfX, tr.localPosition.y, tr.localPosition.z);
                                modified = true;
                            }
                            else if (tr.name == "Pillar_Right" && Mathf.Abs(tr.localPosition.x - TargetLaserPillarHalfX) > 0.01f)
                            {
                                tr.localPosition = new Vector3(TargetLaserPillarHalfX, tr.localPosition.y, tr.localPosition.z);
                                modified = true;
                            }
                            else if (tr.name.StartsWith("LaserBeam_", StringComparison.Ordinal) &&
                                     Mathf.Abs(tr.localScale.y - TargetLaserBeamHalfLen) > 0.01f)
                            {
                                tr.localScale = new Vector3(tr.localScale.x, TargetLaserBeamHalfLen, tr.localScale.z);
                                modified = true;
                            }
                            else if (tr.name == "LaserHazardTrigger")
                            {
                                BoxCollider box = tr.GetComponent<BoxCollider>();
                                if (box != null)
                                {
                                    if ((box.size - TargetLaserTriggerSize).sqrMagnitude > 0.0001f ||
                                        (box.center - TargetLaserTriggerCenter).sqrMagnitude > 0.0001f)
                                    {
                                        box.size = TargetLaserTriggerSize;
                                        box.center = TargetLaserTriggerCenter;
                                        modified = true;
                                    }
                                    appliedLaserSize = box.size;
                                }
                            }
                        }

                        if (modified)
                        {
                            PrefabUtility.SaveAsPrefabAsset(root, laserPath);
                            anySaved = true;
                        }
                    }
                    finally
                    {
                        PrefabUtility.UnloadPrefabContents(root);
                    }
                }
            }

            string spikePath = TrapsDir + "/_Internal/FloorSpikeTrap.prefab";
            if (File.Exists(spikePath))
            {
                GameObject root = PrefabUtility.LoadPrefabContents(spikePath);
                if (root != null)
                {
                    bool modified = false;
                    try
                    {
                        BoxCollider box = root.GetComponent<BoxCollider>();
                        if (box != null && box.isTrigger)
                        {
                            if ((box.size - TargetSpikeTriggerSize).sqrMagnitude > 0.0001f ||
                                (box.center - TargetSpikeTriggerCenter).sqrMagnitude > 0.0001f)
                            {
                                box.size = TargetSpikeTriggerSize;
                                box.center = TargetSpikeTriggerCenter;
                                modified = true;
                            }
                            appliedSpikeSize = box.size;
                        }

                        if (modified)
                        {
                            PrefabUtility.SaveAsPrefabAsset(root, spikePath);
                            anySaved = true;
                        }
                    }
                    finally
                    {
                        PrefabUtility.UnloadPrefabContents(root);
                    }
                }
            }

            if (anySaved)
            {
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();
            }
        }

        private static void ConfigureRollingLogSpawnerInstance(GameObject spawnerGo, float targetWidth)
        {
            if (spawnerGo == null) return;

            RollingLogSpawner spawner = spawnerGo.GetComponent<RollingLogSpawner>();
            if (spawner != null)
            {
                SerializedObject so = new SerializedObject(spawner);
                SerializedProperty widthProp = so.FindProperty("targetLogWidth");
                if (widthProp != null) widthProp.floatValue = targetWidth;
                SerializedProperty gizmoWProp = so.FindProperty("gizmoLogWidth");
                if (gizmoWProp != null) gizmoWProp.floatValue = targetWidth;
                SerializedProperty intProp = so.FindProperty("spawnInterval");
                if (intProp != null) intProp.floatValue = TargetLogSpawnInterval;
                SerializedProperty actProp = so.FindProperty("activationDistance");
                if (actProp != null) actProp.floatValue = TargetLogActivationDistance;
                SerializedProperty maxProp = so.FindProperty("maxActiveLogs");
                if (maxProp != null) maxProp.intValue = TargetLogMaxActive;
                SerializedProperty lifeProp = so.FindProperty("logLifetime");
                if (lifeProp != null) lifeProp.floatValue = TargetLogLifetime;
                SerializedProperty dropProp = so.FindProperty("maxDropBelowSpawner");
                if (dropProp != null) dropProp.floatValue = TargetLogMaxDropBelow;
                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(spawner);
            }

            Transform chute = spawnerGo.transform.Find("SpawnerChuteMarker");
            if (chute != null)
            {
                Vector3 ls = chute.localScale;
                chute.localScale = new Vector3(targetWidth, ls.y, ls.z);
            }
        }

        /// <summary>
        /// 同步檢查並儲存 RollingLog.prefab 與 RollingLogSpawner.prefab 的寬度、生成間隔與效能參數，確保場景內所有生成器一致生效。
        /// </summary>
        private static void UpgradeRollingLogPrefabs(
            out float appliedLogWidth,
            out float appliedSpawnInterval,
            out float appliedActivationDist,
            out int appliedMaxActive,
            out float appliedLifetime,
            out float appliedMaxDrop)
        {
            appliedLogWidth = TargetRollingLogWidth;
            appliedSpawnInterval = TargetLogSpawnInterval;
            appliedActivationDist = TargetLogActivationDistance;
            appliedMaxActive = TargetLogMaxActive;
            appliedLifetime = TargetLogLifetime;
            appliedMaxDrop = TargetLogMaxDropBelow;

            bool anySaved = false;

            string logPrefabPath = TrapsDir + "/_Internal/RollingLog.prefab";
            if (File.Exists(logPrefabPath))
            {
                GameObject logRoot = PrefabUtility.LoadPrefabContents(logPrefabPath);
                if (logRoot != null)
                {
                    bool modified = false;
                    try
                    {
                        CapsuleCollider cap = logRoot.GetComponent<CapsuleCollider>();
                        if (cap != null && Mathf.Abs(cap.height - TargetRollingLogWidth) > 0.01f)
                        {
                            float ratio = TargetRollingLogWidth / Mathf.Max(0.5f, cap.height);
                            cap.direction = 0;
                            cap.height = TargetRollingLogWidth;
                            Transform visual = logRoot.transform.Find("VisualSpinRoot/LogVisual");
                            if (visual != null)
                            {
                                Vector3 ls = visual.localScale;
                                visual.localScale = new Vector3(ls.x, ls.y, ls.z * ratio);
                            }
                            modified = true;
                        }
                        if (cap != null) appliedLogWidth = cap.height;

                        RollingLogTrap trap = logRoot.GetComponent<RollingLogTrap>();
                        if (trap != null)
                        {
                            SerializedObject so = new SerializedObject(trap);
                            SerializedProperty baseW = so.FindProperty("baseLogWidth");
                            if (baseW != null && Mathf.Abs(baseW.floatValue - TargetRollingLogWidth) > 0.01f) { baseW.floatValue = TargetRollingLogWidth; modified = true; }
                            SerializedProperty lifeP = so.FindProperty("lifetime");
                            if (lifeP != null && Mathf.Abs(lifeP.floatValue - TargetLogLifetime) > 0.01f) { lifeP.floatValue = TargetLogLifetime; modified = true; }
                            SerializedProperty dropP = so.FindProperty("maxDropBelowSpawn");
                            if (dropP != null && Mathf.Abs(dropP.floatValue - TargetLogMaxDropBelow) > 0.01f) { dropP.floatValue = TargetLogMaxDropBelow; modified = true; }
                            if (modified) so.ApplyModifiedPropertiesWithoutUndo();
                        }

                        if (modified)
                        {
                            PrefabUtility.SaveAsPrefabAsset(logRoot, logPrefabPath);
                            anySaved = true;
                        }
                    }
                    finally
                    {
                        PrefabUtility.UnloadPrefabContents(logRoot);
                    }
                }
            }

            string spawnerPrefabPath = TrapsDir + "/RollingLogSpawner.prefab";
            if (File.Exists(spawnerPrefabPath))
            {
                GameObject spawnerRoot = PrefabUtility.LoadPrefabContents(spawnerPrefabPath);
                if (spawnerRoot != null)
                {
                    bool modified = false;
                    try
                    {
                        RollingLogSpawner sp = spawnerRoot.GetComponent<RollingLogSpawner>();
                        if (sp != null)
                        {
                            SerializedObject so = new SerializedObject(sp);
                            SerializedProperty intP = so.FindProperty("spawnInterval");
                            if (intP != null && Mathf.Abs(intP.floatValue - TargetLogSpawnInterval) > 0.01f) { intP.floatValue = TargetLogSpawnInterval; modified = true; }
                            if (intP != null) appliedSpawnInterval = intP.floatValue;
                            SerializedProperty actP = so.FindProperty("activationDistance");
                            if (actP != null && Mathf.Abs(actP.floatValue - TargetLogActivationDistance) > 0.01f) { actP.floatValue = TargetLogActivationDistance; modified = true; }
                            SerializedProperty maxP = so.FindProperty("maxActiveLogs");
                            if (maxP != null && maxP.intValue != TargetLogMaxActive) { maxP.intValue = TargetLogMaxActive; modified = true; }
                            if (maxP != null) appliedMaxActive = maxP.intValue;
                            SerializedProperty lifeP = so.FindProperty("logLifetime");
                            if (lifeP != null && Mathf.Abs(lifeP.floatValue - TargetLogLifetime) > 0.01f) { lifeP.floatValue = TargetLogLifetime; modified = true; }
                            SerializedProperty dropP = so.FindProperty("maxDropBelowSpawner");
                            if (dropP != null && Mathf.Abs(dropP.floatValue - TargetLogMaxDropBelow) > 0.01f) { dropP.floatValue = TargetLogMaxDropBelow; modified = true; }
                            SerializedProperty wP = so.FindProperty("targetLogWidth");
                            if (wP != null && Mathf.Abs(wP.floatValue - TargetRollingLogWidth) > 0.01f) { wP.floatValue = TargetRollingLogWidth; modified = true; }
                            SerializedProperty gwP = so.FindProperty("gizmoLogWidth");
                            if (gwP != null && Mathf.Abs(gwP.floatValue - TargetRollingLogWidth) > 0.01f) { gwP.floatValue = TargetRollingLogWidth; modified = true; }
                            if (modified) so.ApplyModifiedPropertiesWithoutUndo();
                        }

                        Transform chute = spawnerRoot.transform.Find("SpawnerChuteMarker");
                        if (chute != null && Mathf.Abs(chute.localScale.x - TargetRollingLogWidth) > 0.01f)
                        {
                            Vector3 ls = chute.localScale;
                            chute.localScale = new Vector3(TargetRollingLogWidth, ls.y, ls.z);
                            modified = true;
                        }

                        if (modified)
                        {
                            PrefabUtility.SaveAsPrefabAsset(spawnerRoot, spawnerPrefabPath);
                            anySaved = true;
                        }
                    }
                    finally
                    {
                        PrefabUtility.UnloadPrefabContents(spawnerRoot);
                    }
                }
            }

            if (anySaved)
            {
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();
            }
        }

        private static void FillForcedChokeChannel(
            ScannedAssets assets,
            ChunkBucket bucket,
            Transform expectedSurfaceRoot,
            Func<float, float, Vector3> getSurfacePoint,
            Vector3 travelForward,
            Vector3 slopeForward,
            Vector3 rightDir,
            float channelCenterX,
            float channelWidth,
            float actualLeftX,
            float actualRightX,
            float alongZ,
            int lineIdx,
            int difficulty,
            bool isRollingLogSlope,
            System.Random rng,
            PlacementStats stats,
            out bool laserPlaced,
            out float trapLeftX,
            out float trapRightX)
        {
            laserPlaced = false;
            trapLeftX = channelCenterX - channelWidth * 0.5f;
            trapRightX = channelCenterX + channelWidth * 0.5f;

            Quaternion rot = Quaternion.LookRotation(FlattenDirection(travelForward), Vector3.up);
            bool laserFitsInsidePlatform =
                (channelCenterX - TargetLaserPillarHalfX) >= (actualLeftX - 0.05f) &&
                (channelCenterX + TargetLaserPillarHalfX) <= (actualRightX + 0.05f);
            bool preferLaser = !isRollingLogSlope && laserFitsInsidePlatform && assets.LaserTimed != null &&
                               ((lineIdx % 2 == 0) || (difficulty == 2 && rng != null && rng.Next(100) < 50));

            if (preferLaser)
            {
                GameObject laserPrefab = (difficulty >= 2 && lineIdx == 1 && assets.LaserRotating != null)
                    ? assets.LaserRotating
                    : assets.LaserTimed;
                string laserCat = (laserPrefab == assets.LaserRotating) ? "Laser_Rotating" : "Laser_Timed";

                // 雷射鎖定在橫向基準線 alongZ（allowNudge: false），確保左右水泥護欄與雷射柱完全對齊同一條線
                GameObject spawned = SpawnRealTrap(
                    laserPrefab, laserCat, bucket,
                    getSurfacePoint(channelCenterX, alongZ), rot, stats,
                    expectedSurfaceRoot: expectedSurfaceRoot, allowNudge: false);
                laserPlaced = (spawned != null);

                if (laserPlaced)
                {
                    trapLeftX = channelCenterX - TargetLaserPillarHalfX;
                    trapRightX = channelCenterX + TargetLaserPillarHalfX;
                }

                // 中高難度在雷射通道前後偏移一點再加 1 個地雷增加跳躍節奏
                if (laserPlaced && difficulty >= 1)
                {
                    float offsetX = (lineIdx % 2 == 0 ? 0.45f : -0.45f);
                    SpawnRealTrap(
                        PickMinePrefab(assets, difficulty, rng), "Landmine", bucket,
                        getSurfacePoint(channelCenterX + offsetX, alongZ + 1.75f), rot, stats, expectedSurfaceRoot: expectedSurfaceRoot);
                }
            }

            if (!laserPlaced)
            {
                // 橫向拉滿強制通道寬度的尖刺（只拉寬 X 軸不增加高度與前後縱深，確保無側邊縫隙且可輕鬆正面起跳跨越）
                GameObject spikePrefab = (lineIdx % 2 == 0)
                    ? (assets.FloorSpikeA ?? PickSpikePrefab(assets, rng, preferFloor: true))
                    : (assets.FloorSpikeB ?? assets.FloorSpikeA ?? PickSpikePrefab(assets, rng, preferFloor: true));

                float desiredSpan = Mathf.Clamp(channelWidth, 1.8f, 3.6f);
                float widthScaleX = Mathf.Clamp(desiredSpan / 1.50f, 1.0f, 2.40f);
                GameObject wideSpike = SpawnRealTrap(
                    spikePrefab, "FloorSpike", bucket,
                    getSurfacePoint(channelCenterX, alongZ), rot, stats,
                    expectedSurfaceRoot: expectedSurfaceRoot, allowNudge: false, horizontalWidthScale: widthScaleX);

                if (wideSpike != null)
                {
                    float actualHalf = (1.50f * widthScaleX) * 0.5f;
                    trapLeftX = channelCenterX - actualHalf;
                    trapRightX = channelCenterX + actualHalf;
                    stats.FullWidthSpikeRowCount++;

                    if (difficulty >= 1)
                    {
                        float mineSide = (lineIdx % 2 == 0) ? -0.55f : 0.55f;
                        SpawnRealTrap(
                            PickMinePrefab(assets, difficulty, rng), "Landmine", bucket,
                            getSurfacePoint(channelCenterX + mineSide, alongZ + 1.85f), rot, stats, expectedSurfaceRoot: expectedSurfaceRoot);
                    }
                }
                else
                {
                    // 若單片拉寬尖刺因屋頂高低差被剔除，退回地雷守住通道並將左右護欄貼緊地雷邊緣（±0.95m）
                    GameObject mine = SpawnRealTrap(
                        PickMinePrefab(assets, difficulty, rng), "Landmine", bucket,
                        getSurfacePoint(channelCenterX, alongZ), rot, stats,
                        expectedSurfaceRoot: expectedSurfaceRoot, allowNudge: false);
                    if (mine != null)
                    {
                        trapLeftX = channelCenterX - 0.95f;
                        trapRightX = channelCenterX + 0.95f;
                    }
                }
            }
        }

        private static void SpawnEdgeAntiSneakTrap(
            ScannedAssets assets,
            ChunkBucket bucket,
            Transform expectedSurfaceRoot,
            Vector3 worldPos,
            Quaternion rot,
            int difficulty,
            System.Random rng,
            PlacementStats stats)
        {
            if (IsInSafeNoTrapZone(worldPos)) return;

            // 優先嘗試體積小、最易貼合狹窄邊緣的地雷；或依亂數先放尖刺，若尖刺底座較寬沒過五點檢查則退回地雷
            bool trySpikeFirst = rng != null && rng.Next(100) < 45;
            GameObject spawned = null;

            if (trySpikeFirst)
            {
                spawned = SpawnRealTrap(
                    PickSpikePrefab(assets, rng, preferFloor: true), "FloorSpike", bucket,
                    worldPos, rot, stats, customNamePrefix: "EdgeAntiSneak_Spike", expectedSurfaceRoot: expectedSurfaceRoot);
            }

            if (spawned == null)
            {
                spawned = SpawnRealTrap(
                    PickMinePrefab(assets, difficulty, rng), "Landmine", bucket,
                    worldPos, rot, stats, customNamePrefix: "EdgeAntiSneak_Mine", expectedSurfaceRoot: expectedSurfaceRoot);
            }

            if (spawned != null)
            {
                stats.EdgeAntiSneakTrapCount++;
            }
        }

        private static bool PlaceChokeBarricade(
            ScannedAssets assets,
            ChunkBucket bucket,
            Vector3 targetPos,
            Vector3 groundSamplePos,
            Vector3 travelForward,
            float targetWidth,
            int difficulty,
            bool spawnBehindSneakyMine,
            System.Random rng,
            PlacementStats stats,
            Transform expectedSurfaceRoot)
        {
            if (IsInSafeNoTrapZone(targetPos) || IsInSafeNoTrapZone(groundSamplePos)) return false;

            // 封鎖線全面優先使用 Concrete Barriers（確保每座皆掛載 7.0m 零摩擦 AntiJumpWall），無水泥護欄時才退回交通路障
            GameObject chosenPrefab = null;
            bool useConcreteBarrier = assets.ConcreteBarriers.Count > 0;
            if (useConcreteBarrier)
            {
                chosenPrefab = assets.ConcreteBarriers[rng != null ? rng.Next(assets.ConcreteBarriers.Count) : 0];
            }
            else if (assets.TrafficBarricades.Count > 0)
            {
                chosenPrefab = assets.TrafficBarricades[rng != null ? rng.Next(assets.TrafficBarricades.Count) : 0];
            }

            if (chosenPrefab == null) return false;

            GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(chosenPrefab, bucket.PropsParent);
            go.name = $"ChokeBarricade_{chosenPrefab.name}";
            go.transform.position = Vector3.zero;
            go.transform.rotation = Quaternion.identity;

            foreach (Transform tr in go.GetComponentsInChildren<Transform>(true))
            {
                if (tr != null) tr.gameObject.layer = 0;
            }
            Physics.SyncTransforms();
            Bounds raw = ComputeWorldBounds(go);

            // 讓護欄長邊橫向封鎖前進方向，並獨立微調橫向寬度縮放（不讓高度上限把寬度壓縮出縫隙！）
            bool zIsLongEdge = raw.size.z > raw.size.x * 1.15f;
            float extraYaw = zIsLongEdge ? 90f : 0f;
            float longEdge = Mathf.Max(0.01f, zIsLongEdge ? raw.size.z : raw.size.x);
            float shortEdge = Mathf.Max(0.01f, zIsLongEdge ? raw.size.x : raw.size.z);
            float heightScale = raw.size.y > 0.01f ? Mathf.Clamp(1.12f / raw.size.y, 0.55f, 2.2f) : 1f;
            float widthScale = Mathf.Clamp(targetWidth / longEdge, 0.25f, 4.5f);
            float depthScale = Mathf.Clamp(heightScale, 0.55f, 1.5f);
            if (shortEdge * depthScale > 0.85f) depthScale = 0.85f / shortEdge;

            Vector3 baseScale = go.transform.localScale;
            if (zIsLongEdge)
            {
                go.transform.localScale = new Vector3(baseScale.x * depthScale, baseScale.y * heightScale, baseScale.z * widthScale);
            }
            else
            {
                go.transform.localScale = new Vector3(baseScale.x * widthScale, baseScale.y * heightScale, baseScale.z * depthScale);
            }

            Vector3 flatTravel = FlattenDirection(travelForward);
            Vector3 barrierFwd = Quaternion.Euler(0f, extraYaw, 0f) * flatTravel;

            // 先在平台實體內側取樣點（groundSamplePos）執行貼地與傾角對齊，再沿斜面橫向精準平移到 targetPos（維持外緣 +0.2m 與雷射柱零縫隙且同基準線）
            float sampleHalfX = Mathf.Clamp(targetWidth * 0.25f, 0.25f, 0.70f);
            float sampleHalfZ = Mathf.Clamp(shortEdge * depthScale * 0.40f, 0.20f, 0.45f);
            bool snapped = SnapToSurface(
                go, groundSamplePos, barrierFwd,
                usePivotAsBase: false, sinkOffset: 0.02f,
                requireFivePointCheck: true, baseHalfX: sampleHalfX, baseHalfZ: sampleHalfZ,
                requireTrapWhitelist: true, requiredSurfaceRoot: expectedSurfaceRoot);

            float maxVerticalSnap = expectedSurfaceRoot != null ? 3.5f : 2.2f;
            if (!snapped || Mathf.Abs(go.transform.position.y - groundSamplePos.y) > maxVerticalSnap)
            {
                UnityEngine.Object.DestroyImmediate(go);
                stats.PrunedFloatingBarriersCount++;
                return false;
            }

            // 沿斜面切線從取樣點平移至精準對齊點 targetPos（保持同一條 alongZ 基準線與斜面貼合）
            Vector3 lateralShift = targetPos - groundSamplePos;
            Vector3 surfaceUp = go.transform.up;
            Vector3 shiftOnSlope = Vector3.ProjectOnPlane(lateralShift, surfaceUp);
            go.transform.position += shiftOnSlope;
            Physics.SyncTransforms();

            if (IsInSafeNoTrapZone(go.transform.position) ||
                !IsAreaClear(go, usePivotAsBase: false, checkPlacedBounds: true, isBarrier: true, allowFlushWithLaser: true))
            {
                UnityEngine.Object.DestroyImmediate(go);
                stats.AntiClipRemovedCount++;
                stats.AntiClipRemovedBarriersCount++;
                return false;
            }

            EnsureCollidersAndDefaultLayer(go);
            RegisterPlacedOverlapBounds(go, usePivotAsBase: false, isBarrier: true);
            // 所有封鎖用護欄（無論水泥護欄或備援路障）一律強制掛載 7.0m 零摩擦 AntiJumpWall，確保無法翻越
            AttachAntiJumpInvisibleWall(go, stats, AntiJumpWallHeight, ignoreTakeoffRadius: true);
            stats.ConcreteBarrierCount++;
            stats.ChokeBarricadeCount++;
            bucket.PropCount++;

            if (spawnBehindSneakyMine)
            {
                Vector3 behindPos = go.transform.position + flatTravel * 1.35f + Vector3.up * 0.2f;
                TrySpawnSneakyMine(assets, bucket, behindPos, flatTravel, SneakySpotKind.BehindBarrier, difficulty, rng, stats, expectedSurfaceRoot);
            }

            return true;
        }

        // =========================================================================
        // 正式陷阱、尖刺陣列、詭雷、交通引導道具與水泥護欄擺放助手
        // =========================================================================

        private enum SneakySpotKind
        {
            BehindBarrier,
            CornerEdge,
            LandingSide
        }

        private static GameObject PickSpikePrefab(ScannedAssets assets, System.Random rng, bool preferFloor)
        {
            if (preferFloor && assets.FloorSpikePrefabs.Count > 0)
            {
                int idx = rng != null ? rng.Next(assets.FloorSpikePrefabs.Count) : 0;
                return assets.FloorSpikePrefabs[idx];
            }
            if (assets.SpikePrefabs.Count > 0)
            {
                int idx = rng != null ? rng.Next(assets.SpikePrefabs.Count) : 0;
                return assets.SpikePrefabs[idx];
            }
            return assets.FloorSpikeA ?? assets.FloorSpikeB ?? assets.WoodSpikeBarrier;
        }

        private static GameObject PickMinePrefab(ScannedAssets assets, int difficulty, System.Random rng)
        {
            if (difficulty == 0 && assets.LandmineDelayed != null && (rng == null || rng.Next(100) < 65))
            {
                return assets.LandmineDelayed;
            }
            if (difficulty >= 1 && assets.LandmineInstant != null && (rng == null || rng.Next(100) < 75))
            {
                return assets.LandmineInstant;
            }
            if (assets.MinePrefabs.Count > 0)
            {
                int idx = rng != null ? rng.Next(assets.MinePrefabs.Count) : 0;
                return assets.MinePrefabs[idx];
            }
            return assets.LandmineInstant ?? assets.LandmineDelayed;
        }

        /// <summary>
        /// 在平台上成排或交錯生成 2~4 個尖刺（交替使用 FloorSpikeA / FloorSpikeB 形成錯開節奏），留出可跳躍／繞行縫隙。
        /// </summary>
        private static void SpawnSpikeArray(
            ScannedAssets assets,
            ChunkBucket bucket,
            Vector3 centerPos,
            Vector3 forward,
            Vector3 rightDir,
            int count,
            float alongStep,
            float lateralStagger,
            System.Random rng,
            PlacementStats stats,
            Transform expectedSurfaceRoot = null)
        {
            if (count <= 0) return;
            Quaternion rot = Quaternion.LookRotation(FlattenDirection(forward), Vector3.up);
            float startOffset = -(count - 1) * 0.5f * alongStep;

            for (int i = 0; i < count; i++)
            {
                float along = startOffset + i * alongStep;
                float lat = (i % 2 == 0 ? 1f : -1f) * lateralStagger;
                Vector3 pos = centerPos + forward * along + rightDir * lat;
                GameObject spikePrefab = (i % 2 == 0)
                    ? (assets.FloorSpikeA ?? PickSpikePrefab(assets, rng, preferFloor: true))
                    : (assets.FloorSpikeB ?? assets.FloorSpikeA ?? PickSpikePrefab(assets, rng, preferFloor: true));

                SpawnRealTrap(spikePrefab, "FloorSpike", bucket, pos, rot, stats, expectedSurfaceRoot: expectedSurfaceRoot);
            }
        }

        private static void TrySpawnSneakyMine(
            ScannedAssets assets,
            ChunkBucket bucket,
            Vector3 targetPos,
            Vector3 forwardDir,
            SneakySpotKind spotKind,
            int difficulty,
            System.Random rng,
            PlacementStats stats,
            Transform expectedSurfaceRoot = null)
        {
            GameObject minePrefab = PickMinePrefab(assets, difficulty, rng);
            if (minePrefab == null) return;

            Quaternion rot = Quaternion.LookRotation(FlattenDirection(forwardDir), Vector3.up);
            GameObject spawned = SpawnRealTrap(
                minePrefab, "SneakyMine", bucket, targetPos, rot, stats,
                customNamePrefix: $"SneakyMine_{spotKind}",
                expectedSurfaceRoot: expectedSurfaceRoot);
            if (spawned == null) return;

            switch (spotKind)
            {
                case SneakySpotKind.BehindBarrier: stats.SneakyBehindBarrierCount++; break;
                case SneakySpotKind.CornerEdge:    stats.SneakyCornerEdgeCount++;    break;
                case SneakySpotKind.LandingSide:   stats.SneakyLandingSideCount++;   break;
            }
        }

        private static void TryPlaceCornerSneakyMine(
            ScannedAssets assets,
            ChunkBucket bucket,
            RouteCursor prev,
            int difficulty,
            System.Random rng,
            PlacementStats stats)
        {
            Vector3 rightDir = Vector3.Cross(Vector3.up, prev.Forward).normalized;
            // 放在轉角前平台遠端看似可停下喘氣的外側角落（僅當該平台屬於白名單平頂表面且非存檔台時才會成功生成）
            Vector3 cornerPos = prev.ExitTopCenter
                                - prev.Forward * 1.15f
                                - rightDir * Mathf.Max(0.4f, prev.HalfWidth * 0.55f);
            TrySpawnSneakyMine(assets, bucket, cornerPos, prev.Forward, SneakySpotKind.CornerEdge, difficulty, rng, stats);
        }

        /// <summary>
        /// 窄／中寬度平台防繞路尖刺封路：
        /// 將尖刺等比拉寬（僅縮放局部 X 軸寬度，嚴格保持 Y 高度與 Z 縱深 1.0 倍不變）或並排覆蓋平台寬度的 90%~100%，
        /// 讓玩家無法從左右側邊繞過，必須正面起跳跨越。
        /// </summary>
        private static bool SpawnFullWidthSpikeRow(
            ScannedAssets assets,
            ChunkBucket bucket,
            Vector3 centerPos,
            Vector3 forward,
            Vector3 rightDir,
            float platformWidth,
            bool useAltVariant,
            System.Random rng,
            PlacementStats stats,
            Transform expectedSurfaceRoot = null)
        {
            float targetSpan = Mathf.Clamp(platformWidth * FullWidthSpikeCoverageRatio, 1.55f, 5.20f);
            Quaternion rot = Quaternion.LookRotation(FlattenDirection(forward), Vector3.up);
            GameObject primaryPrefab = useAltVariant
                ? (assets.FloorSpikeB ?? assets.FloorSpikeA ?? PickSpikePrefab(assets, rng, preferFloor: true))
                : (assets.FloorSpikeA ?? PickSpikePrefab(assets, rng, preferFloor: true));
            GameObject secondaryPrefab = useAltVariant
                ? (assets.FloorSpikeA ?? primaryPrefab)
                : (assets.FloorSpikeB ?? primaryPrefab);

            bool anyPlaced = false;
            if (targetSpan <= 3.55f)
            {
                // 單片尖刺橫向拉寬至覆蓋 95%~100% 平台寬度（不拉長 Z、不拉高 Y）
                float scaleX = Mathf.Clamp(targetSpan / 1.50f, 1.0f, 2.38f);
                GameObject spawned = SpawnRealTrap(
                    primaryPrefab, "FloorSpike", bucket, centerPos, rot, stats,
                    expectedSurfaceRoot: expectedSurfaceRoot, allowNudge: false, horizontalWidthScale: scaleX);
                anyPlaced = (spawned != null);
            }
            else
            {
                // 中寬度平台（3.6m~5.2m，如 5m 斜坡／中型屋頂）：左右並排 2 片微拉寬尖刺，中央零縫隙覆蓋 96%~100% 寬度
                float halfPieceW = (targetSpan * 0.51f);
                float scaleX = Mathf.Clamp(halfPieceW / 1.50f, 1.0f, 1.85f);
                float offset = targetSpan * 0.25f;

                GameObject leftObj = SpawnRealTrap(
                    primaryPrefab, "FloorSpike", bucket, centerPos - rightDir * offset, rot, stats,
                    expectedSurfaceRoot: expectedSurfaceRoot, allowNudge: false, horizontalWidthScale: scaleX, allowAdjacentFlushTrap: true);
                GameObject rightObj = SpawnRealTrap(
                    secondaryPrefab, "FloorSpike", bucket, centerPos + rightDir * offset, rot, stats,
                    expectedSurfaceRoot: expectedSurfaceRoot, allowNudge: false, horizontalWidthScale: scaleX, allowAdjacentFlushTrap: true);
                anyPlaced = (leftObj != null || rightObj != null);
            }

            if (anyPlaced && stats != null)
            {
                stats.FullWidthSpikeRowCount++;
            }
            return anyPlaced;
        }

        /// <summary>
        /// 寬平台「前左、後右」Zig-Zag 交錯防繞路封路：
        /// 前排封鎖左半側至中央越界（-halfW ~ +0.35m）、後排（前移 +2.5m）封鎖中央越界至右半側（-0.35m ~ +halfW），
        /// 兩排皆維持單顆地雷／單排尖刺的前後縱深與跳躍高度（可輕鬆跳過），但徹底消除任何直線無腦繞過路徑。
        /// </summary>
        private static void SpawnZigZagAntiBypassRow(
            ScannedAssets assets,
            ChunkBucket bucket,
            Transform expectedSurfaceRoot,
            Func<float, float, Vector3> getSurfacePoint,
            Vector3 travelForward,
            float platformWidth,
            float centerAlongZ,
            int difficulty,
            System.Random rng,
            PlacementStats stats)
        {
            if (platformWidth < 3.6f) return;

            float halfW = platformWidth * 0.5f;
            float sideSign = (rng != null && rng.Next(2) == 0) ? 1f : -1f;
            float frontZ = centerAlongZ - 1.30f;
            float backZ  = centerAlongZ + 1.30f;
            Quaternion rot = Quaternion.LookRotation(FlattenDirection(travelForward), Vector3.up);

            // 每半側寬度（含跨過中線 0.35m 重疊，確保中線無直線走私通道）
            float halfBandWidth = Mathf.Clamp(halfW + 0.35f, 2.0f, 5.8f);
            float leftBandCenter  = (-halfW + 0.35f) * 0.5f;
            float rightBandCenter = ( halfW - 0.35f) * 0.5f;

            float frontCenter = sideSign > 0f ? leftBandCenter : rightBandCenter;
            float backCenter  = sideSign > 0f ? rightBandCenter : leftBandCenter;

            bool placedFront = PlaceZigZagHalfBand(
                assets, bucket, expectedSurfaceRoot, getSurfacePoint,
                travelForward, rot, frontCenter, halfBandWidth, frontZ,
                isLeftBand: sideSign > 0f, useSpike: true, difficulty, rng, stats);

            bool placedBack = PlaceZigZagHalfBand(
                assets, bucket, expectedSurfaceRoot, getSurfacePoint,
                travelForward, rot, backCenter, halfBandWidth, backZ,
                isLeftBand: sideSign <= 0f, useSpike: false, difficulty, rng, stats);

            if ((placedFront || placedBack) && stats != null)
            {
                stats.ZigZagAntiBypassRowCount++;
            }
        }

        private static bool PlaceZigZagHalfBand(
            ScannedAssets assets,
            ChunkBucket bucket,
            Transform expectedSurfaceRoot,
            Func<float, float, Vector3> getSurfacePoint,
            Vector3 travelForward,
            Quaternion rot,
            float bandCenterX,
            float bandWidth,
            float alongZ,
            bool isLeftBand,
            bool useSpike,
            int difficulty,
            System.Random rng,
            PlacementStats stats)
        {
            bool anyPlaced = false;
            if (useSpike && bandWidth <= 3.6f)
            {
                float scaleX = Mathf.Clamp((bandWidth * 0.96f) / 1.50f, 1.0f, 2.35f);
                GameObject sp = SpawnRealTrap(
                    assets.FloorSpikeA ?? PickSpikePrefab(assets, rng, preferFloor: true),
                    "FloorSpike", bucket, getSurfacePoint(bandCenterX, alongZ), rot, stats,
                    expectedSurfaceRoot: expectedSurfaceRoot, allowNudge: false, horizontalWidthScale: scaleX);
                anyPlaced = (sp != null);
            }

            if (!anyPlaced)
            {
                // 以不增加縱深／高度的寬扁地雷（2.1m x 0.38m）並排封滿此半側，每顆間距 1.95m 無縫隙
                int count = Mathf.Clamp(Mathf.CeilToInt(bandWidth / 1.95f), 1, 3);
                float spacing = count > 1 ? Mathf.Min(2.05f, (bandWidth - 0.6f) / (count - 1)) : 0f;
                float startX = bandCenterX - (count - 1) * 0.5f * spacing;
                for (int i = 0; i < count; i++)
                {
                    float x = startX + i * spacing;
                    GameObject mine = SpawnRealTrap(
                        PickMinePrefab(assets, difficulty, rng), "Landmine", bucket,
                        getSurfacePoint(x, alongZ), rot, stats,
                        expectedSurfaceRoot: expectedSurfaceRoot, allowNudge: false, allowAdjacentFlushTrap: true);
                    if (mine != null) anyPlaced = true;
                }
            }

            return anyPlaced;
        }

        private static GameObject SpawnRealTrap(
            GameObject trapPrefab,
            string trapCategory,
            ChunkBucket bucket,
            Vector3 worldPos,
            Quaternion worldRot,
            PlacementStats stats,
            string customNamePrefix = null,
            Transform expectedSurfaceRoot = null,
            bool allowNudge = true,
            float horizontalWidthScale = 1.0f,
            bool allowAdjacentFlushTrap = false)
        {
            if (trapPrefab == null) return null;

            // 防呆 1：不可落入起點、存檔點（半徑 >= 3m）或完結平台絕對安全區
            if (IsInSafeNoTrapZone(worldPos)) return null;

            // 生成前先同步最新平台 Collider，確保剛放倒／剛定位的平台與斜坡能立即被 Raycast 命中
            Physics.SyncTransforms();

            GameObject trapGo = (GameObject)PrefabUtility.InstantiatePrefab(trapPrefab, bucket.TrapsParent);
            if (!string.IsNullOrEmpty(customNamePrefix))
            {
                trapGo.name = customNamePrefix;
            }

            // 窄／中寬度平台尖刺防繞路：只拉寬局部 X 軸寬度，嚴格保持 Y（高度）與 Z（跳躍前後縱深）= 1.0 不變
            if (trapCategory == "FloorSpike" && horizontalWidthScale > 1.01f)
            {
                Vector3 ls = trapGo.transform.localScale;
                trapGo.transform.localScale = new Vector3(ls.x * horizontalWidthScale, ls.y, ls.z);
            }

            Vector3 desiredFwd = FlattenDirection(worldRot * Vector3.forward);

            bool isRollingSpawner = trapCategory == "RollingLogSpawner";
            // Landmine（刻意埋地）、FloorSpike（釘板向下縮回）與 RollingLogSpawner（精準定位於表面上方半徑+0.15m）以 Pivot 為基準；
            // 其餘陷阱（Laser / CrossWood / WoodSpikeBarrier）以實際底部包圍盒貼合表面
            bool usePivotAsBase = trapCategory == "Landmine" || trapCategory == "SneakyMine" || trapCategory == "FloorSpike" || isRollingSpawner;
            bool isLaser = trapCategory.StartsWith("Laser_", StringComparison.Ordinal);
            GetTrapBaseHalfExtents(trapGo, trapCategory, out float baseHalfX, out float baseHalfZ);
            if (trapCategory == "FloorSpike" && horizontalWidthScale > 1.01f)
            {
                // 五點貼地檢查半寬微縮至 88%，確保覆蓋平台寬度 95%~100% 時角落點仍在實體平頂內
                baseHalfX = Mathf.Clamp(baseHalfX * horizontalWidthScale * 0.88f, 0.72f, 1.85f);
            }

            // 執行「平頂白名單 + 五點貼地檢查（<=0.25m）+ 防穿模空間淨空檢查（穿模時沿切線微調最多 3 次，不行直接刪除）」
            float maxVerticalSnap = expectedSurfaceRoot != null ? 3.5f : 2.2f;
            PlacementAttemptResult res = SnapAndEnsureAreaClear(
                trapGo, worldPos, desiredFwd,
                usePivotAsBase: usePivotAsBase, sinkOffset: isRollingSpawner ? 0.0f : 0.02f,
                requireFivePointCheck: !isRollingSpawner, baseHalfX: baseHalfX, baseHalfZ: baseHalfZ,
                requireTrapWhitelist: true, requiredSurfaceRoot: expectedSurfaceRoot,
                isBarrier: false, checkPlacedBounds: true, checkSafeZone: true,
                maxVerticalSnap: maxVerticalSnap, stats: stats,
                allowNudge: allowNudge,
                allowAdjacentFlushTrap: allowAdjacentFlushTrap);

            if (res == PlacementAttemptResult.FailedGrounding || res == PlacementAttemptResult.FailedClipping)
            {
                UnityEngine.Object.DestroyImmediate(trapGo);
                if (res == PlacementAttemptResult.FailedClipping)
                {
                    stats.AntiClipRemovedCount++;
                    stats.AntiClipRemovedTrapsCount++;
                }
                else
                {
                    stats.PrunedFloatingTrapsCount++;
                    if (trapCategory.IndexOf("Spike", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        stats.PrunedFloatingSpikesCount++;
                    }
                }
                return null;
            }

            // RollingLogSpawner 貼齊斜坡表面後，精準抬升「滾木半徑 0.40m + 0.15m」並對齊下坡滾動方向，避免埋進斜坡或高懸空中
            if (isRollingSpawner)
            {
                Vector3 surfNormal = trapGo.transform.up.normalized;
                trapGo.transform.position += surfNormal * 0.55f;
                trapGo.transform.rotation = Quaternion.LookRotation(desiredFwd, Vector3.up);
                Physics.SyncTransforms();
            }

            Vector3 finalPos = trapGo.transform.position;

            // 防呆 3：二次檢查存檔安全區與最小間距，避免重疊閃爍
            if (IsInSafeNoTrapZone(finalPos) || IsTooCloseToExistingTrap(finalPos, MinTrapSpacing))
            {
                UnityEngine.Object.DestroyImmediate(trapGo);
                return null;
            }

            PlacedTrapPositions.Add(finalPos);
            RegisterPlacedOverlapBounds(trapGo, usePivotAsBase: usePivotAsBase, isBarrier: false, isLaser: isLaser);
            RegisterProtectedZone(finalPos + Vector3.up * 1.5f, new Vector3(4.2f, 4.5f, 4.2f));
            stats.RecordTrap(trapCategory);
            bucket.TrapCount++;
            return trapGo;
        }

        private static void SpawnMovingLaser(
            GameObject movingLaserPrefab,
            ChunkBucket bucket,
            Vector3 worldPos,
            Quaternion worldRot,
            Vector3 patrolAxis,
            float patrolDist,
            PlacementStats stats,
            Transform expectedSurfaceRoot = null)
        {
            GameObject trapGo = SpawnRealTrap(movingLaserPrefab, "Laser_Moving", bucket, worldPos, worldRot, stats, expectedSurfaceRoot: expectedSurfaceRoot);
            if (trapGo == null) return;

            MovingTrap mover = trapGo.GetComponent<MovingTrap>();
            if (mover != null)
            {
                SerializedObject so = new SerializedObject(mover);
                SerializedProperty dirProp = so.FindProperty("moveDirection");
                SerializedProperty distProp = so.FindProperty("moveDistance");
                if (dirProp != null) dirProp.vector3Value = patrolAxis;
                if (distProp != null) distProp.floatValue = patrolDist;
                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(mover);
            }
        }

        private static void PlaceTurnGuideSign(ScannedAssets assets, ChunkBucket bucket, RouteCursor prev, PlacementStats stats)
        {
            if (assets.TurnRightSigns.Count == 0) return;

            GameObject signPrefab = assets.TurnRightSigns[stats.SignCount % assets.TurnRightSigns.Count];
            Vector3 rightDir = Vector3.Cross(Vector3.up, prev.Forward).normalized;
            // 放在轉彎前平台的遠端外側角，面對前進過來的玩家並提示向右轉；若外角未命中表面則往內收再貼合一次
            Vector3 anchor = prev.ExitTopCenter - prev.Forward * 0.9f - rightDir * Mathf.Max(0.4f, prev.HalfWidth - 0.6f);
            Quaternion faceRot = Quaternion.LookRotation(-prev.Forward, Vector3.up);
            if (!PlaceGroundedProp(signPrefab, bucket, anchor, faceRot, targetHeight: 1.9f, addSolidCollider: false, destroyIfNoSurface: true, stats: stats))
            {
                Vector3 innerAnchor = prev.ExitTopCenter - prev.Forward * 1.4f - rightDir * Mathf.Max(0.2f, prev.HalfWidth * 0.45f);
                if (!PlaceGroundedProp(signPrefab, bucket, innerAnchor, faceRot, targetHeight: 1.9f, addSolidCollider: false, destroyIfNoSurface: true, stats: stats))
                {
                    return;
                }
            }

            stats.SignCount++;
            bucket.PropCount++;
        }

        private static void PlaceWarningSign(ScannedAssets assets, ChunkBucket bucket, Vector3 surfacePos, Vector3 faceDir, PlacementStats stats)
        {
            if (assets.WarningSigns.Count == 0) return;

            GameObject signPrefab = assets.WarningSigns[stats.SignCount % assets.WarningSigns.Count];
            if (PlaceGroundedProp(signPrefab, bucket, surfacePos, Quaternion.LookRotation(FlattenDirection(faceDir), Vector3.up), targetHeight: 1.7f, addSolidCollider: false, destroyIfNoSurface: true, stats: stats))
            {
                stats.SignCount++;
                bucket.PropCount++;
            }
        }

        private static void PlaceEdgeCones(ScannedAssets assets, ChunkBucket bucket, Vector3 edgeCenter, Vector3 forward, float halfSpan, PlacementStats stats)
        {
            if (assets.ConesAndBarrels.Count == 0) return;

            Vector3 right = Vector3.Cross(Vector3.up, forward).normalized;
            GameObject conePrefab = assets.ConesAndBarrels[stats.ConeBarrelCount % assets.ConesAndBarrels.Count];
            Quaternion rot = Quaternion.LookRotation(forward, Vector3.up);

            if (PlaceGroundedProp(conePrefab, bucket, edgeCenter - right * halfSpan, rot, targetHeight: 0.78f, addSolidCollider: false, destroyIfNoSurface: true, stats: stats))
            {
                stats.ConeBarrelCount++;
                bucket.PropCount++;
            }
            if (PlaceGroundedProp(conePrefab, bucket, edgeCenter + right * halfSpan, rot, targetHeight: 0.78f, addSolidCollider: false, destroyIfNoSurface: true, stats: stats))
            {
                stats.ConeBarrelCount++;
                bucket.PropCount++;
            }
        }

        private static void PlaceConcreteBarrier(
            ScannedAssets assets,
            ChunkBucket bucket,
            Vector3 surfacePos,
            Vector3 travelForward,
            float targetWidth,
            int difficulty,
            System.Random rng,
            PlacementStats stats,
            Transform expectedSurfaceRoot = null)
        {
            if (assets.ConcreteBarriers.Count == 0) return;

            GameObject barrierPrefab = assets.ConcreteBarriers[rng.Next(assets.ConcreteBarriers.Count)];
            GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(barrierPrefab, bucket.PropsParent);
            go.transform.position = Vector3.zero;
            go.transform.rotation = Quaternion.identity;

            // 先確保 Default Layer 並計算原始尺寸
            foreach (Transform tr in go.GetComponentsInChildren<Transform>(true))
            {
                if (tr != null) tr.gameObject.layer = 0;
            }
            Physics.SyncTransforms();
            Bounds raw = ComputeWorldBounds(go);

            // 讓水泥護欄長邊橫向垂直於前進方向（當作可繞行或跳越的障礙）
            float extraYaw = raw.size.z > raw.size.x * 1.15f ? 90f : 0f;
            float longEdge = Mathf.Max(raw.size.x, raw.size.z);
            float scale = longEdge > 0.01f ? Mathf.Clamp(targetWidth / longEdge, 0.35f, 2.5f) : 1f;
            // 控制高度不超過 1.05m，確保玩家輕鬆跳越
            if (raw.size.y * scale > 1.05f && raw.size.y > 0.01f)
            {
                scale = 1.0f / raw.size.y;
            }

            go.transform.localScale = go.transform.localScale * scale;
            Vector3 flatTravel = FlattenDirection(travelForward);
            Vector3 barrierFwd = Quaternion.Euler(0f, extraYaw, 0f) * flatTravel;

            float barrierHalfX = Mathf.Clamp((extraYaw > 1f ? raw.extents.z : raw.extents.x) * scale * 0.90f, 0.35f, 1.35f);
            float barrierHalfZ = Mathf.Clamp((extraYaw > 1f ? raw.extents.x : raw.extents.z) * scale * 0.90f, 0.25f, 0.90f);

            // 執行「平頂白名單 + 五點貼地檢查（<=0.25m）+ 防穿模淨空檢查（先微調最多 3 次，不行直接刪除）」
            float maxVerticalSnap = expectedSurfaceRoot != null ? 3.5f : 2.2f;
            PlacementAttemptResult res = SnapAndEnsureAreaClear(
                go, surfacePos, barrierFwd,
                usePivotAsBase: false, sinkOffset: 0.02f,
                requireFivePointCheck: true, baseHalfX: barrierHalfX, baseHalfZ: barrierHalfZ,
                requireTrapWhitelist: true, requiredSurfaceRoot: expectedSurfaceRoot,
                isBarrier: true, checkPlacedBounds: true, checkSafeZone: true,
                maxVerticalSnap: maxVerticalSnap, stats: stats);

            if (res == PlacementAttemptResult.FailedGrounding || res == PlacementAttemptResult.FailedClipping)
            {
                UnityEngine.Object.DestroyImmediate(go);
                if (res == PlacementAttemptResult.FailedClipping)
                {
                    stats.AntiClipRemovedCount++;
                    stats.AntiClipRemovedBarriersCount++;
                }
                else
                {
                    stats.PrunedFloatingBarriersCount++;
                }
                return;
            }

            EnsureCollidersAndDefaultLayer(go);
            RegisterPlacedOverlapBounds(go, usePivotAsBase: false, isBarrier: true);
            // 所有導引與封路水泥護欄一律強制掛載 7.0m 零摩擦 AntiJumpWall，杜絕直接跳越繞過
            AttachAntiJumpInvisibleWall(go, stats, AntiJumpWallHeight, ignoreTakeoffRadius: true);

            stats.ConcreteBarrierCount++;
            bucket.PropCount++;

            // 詭雷 (a)：在水泥護欄後方的視線盲區自動埋一顆陰人詭雷（玩家剛跳過護欄的落腳處）
            Vector3 behindPos = go.transform.position + flatTravel * 1.35f + Vector3.up * 0.2f;
            TrySpawnSneakyMine(assets, bucket, behindPos, flatTravel, SneakySpotKind.BehindBarrier, difficulty, rng, stats, expectedSurfaceRoot);
        }

        private static bool PlaceGroundedProp(
            GameObject prefab,
            ChunkBucket bucket,
            Vector3 surfacePos,
            Quaternion rot,
            float targetHeight,
            bool addSolidCollider,
            bool destroyIfNoSurface = false,
            PlacementStats stats = null)
        {
            if (prefab == null) return false;

            GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, bucket.PropsParent);
            go.transform.position = Vector3.zero;
            go.transform.rotation = Quaternion.identity;

            foreach (Transform tr in go.GetComponentsInChildren<Transform>(true))
            {
                if (tr == null) continue;
                tr.gameObject.layer = 0;
                if (!addSolidCollider)
                {
                    // 視覺引導牌與三角錐停用實體碰撞，避免卡腳影響起跳手感
                    Collider[] cols = tr.GetComponents<Collider>();
                    for (int i = 0; i < cols.Length; i++)
                    {
                        if (cols[i] != null) cols[i].enabled = false;
                    }
                }
            }

            Physics.SyncTransforms();
            Bounds raw = ComputeWorldBounds(go);
            if (raw.size.y > 0.01f)
            {
                float s = Mathf.Clamp(targetHeight / raw.size.y, 0.25f, 3.0f);
                go.transform.localScale = go.transform.localScale * s;
            }

            Vector3 desiredFwd = FlattenDirection(rot * Vector3.forward);
            PlacementAttemptResult res = SnapAndEnsureAreaClear(
                go, surfacePos, desiredFwd,
                usePivotAsBase: false, sinkOffset: 0.02f,
                requireFivePointCheck: false, baseHalfX: 0.35f, baseHalfZ: 0.35f,
                requireTrapWhitelist: false, requiredSurfaceRoot: null,
                isBarrier: false, checkPlacedBounds: true, checkSafeZone: false,
                maxVerticalSnap: 2.5f, stats: stats);

            bool ok = (res == PlacementAttemptResult.Success || res == PlacementAttemptResult.SuccessAfterNudge);
            if (!ok)
            {
                if (res == PlacementAttemptResult.FailedClipping)
                {
                    if (stats != null)
                    {
                        stats.AntiClipRemovedCount++;
                        stats.AntiClipRemovedPropsCount++;
                    }
                    UnityEngine.Object.DestroyImmediate(go);
                    return false;
                }

                if (destroyIfNoSurface)
                {
                    UnityEngine.Object.DestroyImmediate(go);
                    return false;
                }
            }

            return ok;
        }

        // =========================================================================
        // 存檔點、完結平台、底部 KillZone 與 Chunk 串流
        // =========================================================================

        private static void TryInsertCheckpointIfNeeded(
            ScannedAssets assets,
            ChunkBucket[] chunks,
            ref RouteCursor cursor,
            Vector3 towerCenterXZ,
            JumpMetrics metrics,
            float stepDeltaY,
            ref float lastCheckpointY,
            ref int platformSerial,
            PlacementStats stats)
        {
            if ((cursor.ExitTopCenter.y - lastCheckpointY) < CheckpointIntervalY) return;
            if ((TargetHeight - cursor.ExitTopCenter.y) < 35f) return;

            float cpTurn = EvaluateSpiralTurn(cursor, towerCenterXZ);
            if (cpTurn > 10f) PlaceTurnGuideSign(assets, GetChunkForY(chunks, cursor.ExitTopCenter.y), cursor, stats);

            platformSerial++;
            stats.CheckpointCount++;
            ChunkBucket cpBucket = GetChunkForY(chunks, cursor.ExitTopCenter.y + stepDeltaY);
            cursor = PlaceCheckpointSafePad(
                assets,
                $"{platformSerial:D3}_Checkpoint_{stats.CheckpointCount:D2}_SafePad",
                cpBucket, cursor,
                cpTurn, desiredGap: 2.3f, desiredDeltaY: stepDeltaY,
                order: stats.CheckpointCount, metrics, stats);
            lastCheckpointY = cursor.ExitTopCenter.y;
        }

        private static RouteCursor PlaceCheckpointSafePad(
            ScannedAssets assets,
            string padName,
            ChunkBucket bucket,
            RouteCursor prev,
            float turnYaw,
            float desiredGap,
            float desiredDeltaY,
            int order,
            JumpMetrics metrics,
            PlacementStats stats)
        {
            const float padSize = 6f;
            RouteCursor next = SpawnBaseFlatPlatform(assets.SafePad, padName, bucket, prev, turnYaw, desiredGap, desiredDeltaY, padSize, padSize, metrics, out GameObject padGo, out Vector3 padTopCenter);

            GameObject ringGo = (GameObject)PrefabUtility.InstantiatePrefab(assets.CheckpointRing, bucket.Root.transform);
            ringGo.name = $"CheckpointRing_{order:D2}";
            SnapToSurface(ringGo, padTopCenter, padGo.transform.forward, usePivotAsBase: true, sinkOffset: 0.0f);

            CheckpointZone cpZone = ringGo.GetComponent<CheckpointZone>();
            if (cpZone != null)
            {
                SerializedObject cpSo = new SerializedObject(cpZone);
                SerializedProperty orderProp = cpSo.FindProperty("checkpointOrder");
                if (orderProp != null)
                {
                    orderProp.intValue = order;
                    cpSo.ApplyModifiedProperties();
                    EditorUtility.SetDirty(cpZone);
                }
            }

            // 存檔環區域加入大範圍保護區與絕對禁放區（周圍半徑 >= 3.5m 內絕不生成任何陷阱或詭雷）
            RegisterProtectedZone(padTopCenter + Vector3.up * 2.5f, new Vector3(10.0f, 7.5f, 10.0f));
            RegisterSafeNoTrapZone(padTopCenter + Vector3.up * 1.5f, new Vector3(7.6f, 8.0f, 7.6f));

            // 存檔台前緣兩角放一對安全三角錐標界（遠離中央 CheckpointRing）
            PlaceEdgeCones(assets, bucket, padTopCenter + padGo.transform.forward * 2.55f, padGo.transform.forward, 2.4f, stats);

            stats.TrapPlatformCount++;
            bucket.CheckpointCount++;
            return next;
        }

        private static Vector3 PlaceFinishPlatform(
            ScannedAssets assets,
            ChunkBucket summitBucket,
            RouteCursor prev,
            float turnYaw,
            float desiredGap,
            float desiredDeltaY,
            JumpMetrics metrics,
            PlacementStats stats,
            out float finishTopY)
        {
            const float finishWidth = 14f;
            const float finishLength = 14f;
            const float finishThickness = 0.8f;

            int nextSide = turnYaw > 10f ? (prev.SideIndex + 1) % 4 : prev.SideIndex;
            Vector3 nextDir = CardinalDirections[nextSide];

            float clampedDeltaY = Mathf.Clamp(desiredDeltaY, -metrics.SafeJumpHeight, metrics.SafeJumpHeight);
            float maxSafeGap = metrics.ComputeSafeHorizontalGap(clampedDeltaY);
            float clampedGap = Mathf.Clamp(desiredGap, 1.0f, maxSafeGap);

            Vector3 takeoffEdge = ComputeTakeoffEdge(prev, nextDir, turnYaw);
            Vector3 topCenter = takeoffEdge + nextDir * (clampedGap + finishLength * 0.5f) + Vector3.up * clampedDeltaY;
            Vector3 platformCenter = topCenter - Vector3.up * (finishThickness * 0.5f);

            GameObject finishPlatform = GameObject.CreatePrimitive(PrimitiveType.Cube);
            finishPlatform.name = "Finish_Platform";
            finishPlatform.transform.SetParent(summitBucket.Root.transform, false);
            finishPlatform.transform.SetPositionAndRotation(platformCenter, Quaternion.LookRotation(nextDir, Vector3.up));
            finishPlatform.transform.localScale = new Vector3(finishWidth, finishThickness, finishLength);
            finishPlatform.layer = 0;

            Renderer rend = finishPlatform.GetComponent<Renderer>();
            if (rend != null && assets.SafePadMaterial != null)
            {
                rend.sharedMaterial = assets.SafePadMaterial;
            }

            GameObject finishRing = (GameObject)PrefabUtility.InstantiatePrefab(assets.FinishRing, summitBucket.Root.transform);
            finishRing.name = "FinishRing";
            SnapToSurface(finishRing, topCenter, nextDir, usePivotAsBase: true, sinkOffset: 0.0f);

            RegisterProtectedZone(topCenter + Vector3.up * 3.5f, new Vector3(finishWidth + 6f, 10f, finishLength + 6f));
            RegisterSafeNoTrapZone(topCenter + Vector3.up * 2.0f, new Vector3(finishWidth + 6f, 10f, finishLength + 6f));
            PlaceEdgeCones(assets, summitBucket, topCenter - nextDir * 6.0f, nextDir, 5.8f, stats);

            summitBucket.PlatformCount++;
            finishTopY = topCenter.y;
            return platformCenter;
        }

        private static BoxCollider PlaceBottomKillZone(GameObject killZonePrefab, Transform parent, Bounds courseBounds, float startTopY)
        {
            GameObject kzGo = (GameObject)PrefabUtility.InstantiatePrefab(killZonePrefab, parent);
            kzGo.name = "World_KillZone";
            kzGo.transform.SetPositionAndRotation(new Vector3(courseBounds.center.x, startTopY - 20f, courseBounds.center.z), Quaternion.identity);
            kzGo.transform.localScale = Vector3.one;

            BoxCollider box = kzGo.GetComponent<BoxCollider>();
            if (box == null) box = kzGo.AddComponent<BoxCollider>();

            float sizeX = Mathf.Max(700f, courseBounds.size.x + 360f);
            float sizeZ = Mathf.Max(700f, courseBounds.size.z + 360f);

            SerializedObject boxSo = new SerializedObject(box);
            SerializedProperty sizeProp = boxSo.FindProperty("m_Size");
            if (sizeProp != null) sizeProp.vector3Value = new Vector3(sizeX, 24f, sizeZ);
            SerializedProperty trigProp = boxSo.FindProperty("m_IsTrigger");
            if (trigProp != null) trigProp.boolValue = true;
            boxSo.ApplyModifiedProperties();
            EditorUtility.SetDirty(box);
            return box;
        }

        private static ChunkBucket[] Create100mChunks(Transform remodelRoot)
        {
            var chunks = new ChunkBucket[ChunkCount];
            for (int i = 0; i < ChunkCount; i++)
            {
                float minY = i * ChunkHeight;
                float maxY = (i + 1) * ChunkHeight;
                string chunkName = $"Chunk_{i:D2}_{(int)minY}_{(int)maxY}m";

                GameObject chunkGo = new GameObject(chunkName);
                chunkGo.transform.SetParent(remodelRoot, false);

                GameObject trapsGo = new GameObject("Traps");
                trapsGo.transform.SetParent(chunkGo.transform, false);

                GameObject propsGo = new GameObject("Props");
                propsGo.transform.SetParent(chunkGo.transform, false);

                GameObject sideDecorGo = new GameObject("SideDecor");
                sideDecorGo.transform.SetParent(chunkGo.transform, false);

                chunks[i] = new ChunkBucket
                {
                    Root = chunkGo,
                    TrapsParent = trapsGo.transform,
                    PropsParent = propsGo.transform,
                    SideDecorParent = sideDecorGo.transform,
                    MinY = minY,
                    MaxY = maxY
                };
            }
            return chunks;
        }

        private static ChunkBucket GetChunkForY(ChunkBucket[] chunks, float worldY)
        {
            int idx = Mathf.Clamp(Mathf.FloorToInt(Mathf.Max(0f, worldY) / ChunkHeight), 0, chunks.Length - 1);
            return chunks[idx];
        }

        private static float EvaluateSpiralTurn(RouteCursor cursor, Vector3 towerCenterXZ)
        {
            Vector3 rel = new Vector3(cursor.ExitTopCenter.x - towerCenterXZ.x, 0f, cursor.ExitTopCenter.z - towerCenterXZ.z);
            Vector3 dir = CardinalDirections[cursor.SideIndex];
            return Vector3.Dot(rel, dir) >= TowerHalfSize ? 90f : 0f;
        }

        // =========================================================================
        // 場景保留、舊物件清理與 HeightChunkStreamer 串流更新
        // =========================================================================

        private static GameObject PreserveStartingPlaza(Scene scene)
        {
            GameObject plaza = FindGameObjectByName(scene, "StartingPlaza_0m");
            if (plaza != null)
            {
                if (plaza.transform.parent != null) Undo.SetTransformParent(plaza.transform, null, "Preserve StartingPlaza_0m");
                if (!plaza.activeSelf) { Undo.RecordObject(plaza, "Enable StartingPlaza_0m"); plaza.SetActive(true); }
                EnsureCollidersAndDefaultLayer(plaza);
            }
            return plaza;
        }

        private static GameObject EnsurePlayerAndCoreSystems(Scene scene, Vector3 startTopCenter, out Camera activeCamera)
        {
            GameObject playerObj = null;
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                PlayerRespawnHandler respawn = root.GetComponentInChildren<PlayerRespawnHandler>(true);
                if (respawn != null) { playerObj = respawn.gameObject; break; }
                ThirdPersonParkourController parkour = root.GetComponentInChildren<ThirdPersonParkourController>(true);
                if (parkour != null) { playerObj = parkour.gameObject; break; }
            }

            Vector3 playerSpawnPos = startTopCenter + Vector3.up * 0.25f;
            if (playerObj == null)
            {
                GameObject playerPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefabPath);
                if (playerPrefab != null)
                {
                    playerObj = (GameObject)PrefabUtility.InstantiatePrefab(playerPrefab, scene);
                    Undo.RegisterCreatedObjectUndo(playerObj, "Instantiate Player_RagdollTest");
                    playerObj.transform.SetPositionAndRotation(playerSpawnPos, Quaternion.identity);
                }
                else
                {
                    playerObj = new GameObject("Player_RagdollTest");
                    SceneManager.MoveGameObjectToScene(playerObj, scene);
                    Undo.RegisterCreatedObjectUndo(playerObj, "Create Fallback Player");
                    playerObj.transform.position = playerSpawnPos;
                }
            }
            else if (!playerObj.activeSelf)
            {
                Undo.RecordObject(playerObj, "Enable Player_RagdollTest");
                playerObj.SetActive(true);
            }

            if (!playerObj.CompareTag("Player"))
            {
                Undo.RecordObject(playerObj, "Set Player Tag");
                playerObj.tag = "Player";
            }

            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (OnlyUpPlayerController oldCtrl in root.GetComponentsInChildren<OnlyUpPlayerController>(true))
                {
                    if (oldCtrl.gameObject != playerObj && oldCtrl.gameObject.activeSelf)
                    {
                        Undo.RecordObject(oldCtrl.gameObject, "Disable Old Player");
                        oldCtrl.gameObject.SetActive(false);
                    }
                }
            }

            activeCamera = null;
            List<Camera> cams = CollectComponentsInScene<Camera>(scene);
            for (int i = 0; i < cams.Count; i++)
            {
                if (cams[i] != null && cams[i].gameObject.activeInHierarchy && (cams[i].CompareTag("MainCamera") || cams[i].name == "Main Camera"))
                {
                    activeCamera = cams[i];
                    break;
                }
            }
            if (activeCamera == null && cams.Count > 0) activeCamera = cams[0];

            if (activeCamera != null)
            {
                if (!activeCamera.gameObject.activeSelf) { Undo.RecordObject(activeCamera.gameObject, "Enable Main Camera"); activeCamera.gameObject.SetActive(true); }

                ThirdPersonOrbitCamera orbit = activeCamera.GetComponent<ThirdPersonOrbitCamera>();
                if (orbit != null)
                {
                    SerializedObject orbitSo = new SerializedObject(orbit);
                    SerializedProperty targetProp = orbitSo.FindProperty("target");
                    if (targetProp != null) { targetProp.objectReferenceValue = playerObj.transform; orbitSo.ApplyModifiedProperties(); EditorUtility.SetDirty(orbit); }
                }

                UniversalAdditionalCameraData camData = activeCamera.GetComponent<UniversalAdditionalCameraData>();
                if (camData == null) camData = Undo.AddComponent<UniversalAdditionalCameraData>(activeCamera.gameObject);
                if (!camData.renderPostProcessing) { Undo.RecordObject(camData, "Enable Camera Post Processing"); camData.renderPostProcessing = true; EditorUtility.SetDirty(camData); }

                ThirdPersonParkourController parkourCtrl = playerObj.GetComponent<ThirdPersonParkourController>();
                if (parkourCtrl != null)
                {
                    SerializedObject pSo = new SerializedObject(parkourCtrl);
                    SerializedProperty camProp = pSo.FindProperty("cameraTransform");
                    if (camProp != null) { camProp.objectReferenceValue = activeCamera.transform; pSo.ApplyModifiedProperties(); EditorUtility.SetDirty(parkourCtrl); }
                }
            }

            bool hasGlobalVolume = false;
            foreach (Volume v in CollectComponentsInScene<Volume>(scene))
            {
                if (v != null && v.isGlobal)
                {
                    hasGlobalVolume = true;
                    if (!v.gameObject.activeSelf) { Undo.RecordObject(v.gameObject, "Enable Global Volume"); v.gameObject.SetActive(true); }
                    break;
                }
            }
            if (!hasGlobalVolume)
            {
                GameObject volGo = new GameObject("Global Volume");
                SceneManager.MoveGameObjectToScene(volGo, scene);
                Undo.RegisterCreatedObjectUndo(volGo, "Create Global Volume");
                Volume vol = Undo.AddComponent<Volume>(volGo);
                vol.isGlobal = true;
                vol.sharedProfile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(VolumeProfilePath);
                EditorUtility.SetDirty(vol);
            }

            return playerObj;
        }

        private static int RemoveOldSummitPlatforms(Scene scene)
        {
            var toDestroy = new List<GameObject>();
            string[] summitTargetNames = { "Summit_SolidArenaFloor", "Summit_OuterSolidBase", "Ancient_Colosseum", "SummitBeacon", "Summit_Arena" };

            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (Transform tr in root.GetComponentsInChildren<Transform>(true))
                {
                    if (tr == null) continue;
                    GameObject go = tr.gameObject;
                    bool match = go.GetComponent<SummitGoal>() != null;
                    if (!match)
                    {
                        for (int i = 0; i < summitTargetNames.Length; i++)
                        {
                            if (go.name.IndexOf(summitTargetNames[i], StringComparison.OrdinalIgnoreCase) >= 0) { match = true; break; }
                        }
                    }

                    if (match)
                    {
                        GameObject target = PrefabUtility.IsPartOfAnyPrefab(go) ? (PrefabUtility.GetOutermostPrefabInstanceRoot(go) ?? go) : go;
                        if (!toDestroy.Contains(target)) toDestroy.Add(target);
                    }
                }
            }

            int removed = 0;
            for (int i = 0; i < toDestroy.Count; i++)
            {
                GameObject candidate = toDestroy[i];
                if (candidate == null) continue;
                bool parentListed = false;
                Transform p = candidate.transform.parent;
                while (p != null) { if (toDestroy.Contains(p.gameObject)) { parentListed = true; break; } p = p.parent; }
                if (!parentListed) { Undo.DestroyObjectImmediate(candidate); removed++; }
            }
            return removed;
        }

        private static void DisableOldWorldAndCleanupPreviousRemodel(Scene scene)
        {
            GameObject[] roots = scene.GetRootGameObjects();
            for (int i = 0; i < roots.Length; i++)
            {
                GameObject root = roots[i];
                if (root == null) continue;

                if (root.name == RemodelRootName || root.name == OldCourseRootName)
                {
                    Undo.DestroyObjectImmediate(root);
                    continue;
                }

                if (root.name == "World_2KM" || root.name == "User_Checkpoints")
                {
                    if (root.activeSelf) { Undo.RecordObject(root, $"Disable {root.name}"); root.SetActive(false); EditorUtility.SetDirty(root); }
                }
            }
        }

        private static bool UpdateManagerWith100mChunks(
            Scene scene,
            Transform playerTransform,
            Camera activeCamera,
            ChunkBucket[] chunks,
            float finishTopY,
            int totalCheckpoints)
        {
            bool registered = false;

            HeightChunkStreamer streamer = FindFirstComponentInScene<HeightChunkStreamer>(scene);
            if (streamer != null)
            {
                SerializedObject so = new SerializedObject(streamer);
                SerializedProperty playerProp = so.FindProperty("player");
                if (playerProp != null) playerProp.objectReferenceValue = playerTransform;

                SerializedProperty intervalProp = so.FindProperty("updateInterval");
                if (intervalProp != null) intervalProp.floatValue = 0.05f;

                SerializedProperty belowProp = so.FindProperty("keepActiveBelow");
                if (belowProp != null) belowProp.floatValue = 160f;

                SerializedProperty aboveProp = so.FindProperty("keepActiveAbove");
                if (aboveProp != null) aboveProp.floatValue = 200f;

                SerializedProperty chunksProp = so.FindProperty("chunks");
                if (chunksProp != null && chunksProp.isArray)
                {
                    chunksProp.ClearArray();
                    for (int i = 0; i < chunks.Length; i++)
                    {
                        chunksProp.InsertArrayElementAtIndex(i);
                        SerializedProperty elem = chunksProp.GetArrayElementAtIndex(i);
                        elem.FindPropertyRelative("root").objectReferenceValue = chunks[i].Root;
                        elem.FindPropertyRelative("minY").floatValue = chunks[i].MinY;
                        elem.FindPropertyRelative("maxY").floatValue = chunks[i].MaxY;
                        elem.FindPropertyRelative("alwaysActive").boolValue = false;
                    }
                    registered = true;
                }

                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(streamer);
            }

            AltitudeAtmosphereController atmosphere = FindFirstComponentInScene<AltitudeAtmosphereController>(scene);
            if (atmosphere != null)
            {
                SerializedObject so = new SerializedObject(atmosphere);
                SerializedProperty playerProp = so.FindProperty("player");
                if (playerProp != null) playerProp.objectReferenceValue = playerTransform;
                if (activeCamera != null)
                {
                    SerializedProperty camProp = so.FindProperty("mainCamera");
                    if (camProp != null) camProp.objectReferenceValue = activeCamera;
                }
                SerializedProperty summitProp = so.FindProperty("summitHeight");
                if (summitProp != null) summitProp.floatValue = Mathf.Max(TargetHeight, finishTopY);
                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(atmosphere);
            }

            // 同步更新場景中的 OnlyUpHUD（綁定 Player_RagdollTest、550m 目標高度與最新存檔點總數）
            OnlyUpHUD hud = FindFirstComponentInScene<OnlyUpHUD>(scene);
            if (hud != null)
            {
                SerializedObject hudSo = new SerializedObject(hud);
                SerializedProperty playerTargetProp = hudSo.FindProperty("playerTarget");
                if (playerTargetProp != null) playerTargetProp.objectReferenceValue = playerTransform;
                SerializedProperty respawnProp = hudSo.FindProperty("respawnHandler");
                if (respawnProp != null && playerTransform != null)
                {
                    respawnProp.objectReferenceValue = playerTransform.GetComponent<PlayerRespawnHandler>();
                }
                SerializedProperty summitHudProp = hudSo.FindProperty("summitHeight");
                if (summitHudProp != null) summitHudProp.floatValue = TargetHeight;
                SerializedProperty totalCpProp = hudSo.FindProperty("totalCheckpoints");
                if (totalCpProp != null && totalCheckpoints > 0) totalCpProp.intValue = totalCheckpoints;
                hudSo.ApplyModifiedProperties();
                EditorUtility.SetDirty(hud);
            }

            return registered;
        }

        // =========================================================================
        // 跳躍物理推算與通用輔助工具
        // =========================================================================

        private static JumpMetrics CalculateJumpMetrics(Scene scene)
        {
            float walkSpeed = DefaultWalkSpeed;
            float runSpeed = DefaultRunSpeed;
            float jumpHeight = DefaultJumpHeight;
            float baseGravity = DefaultBaseGravity;
            float riseMult = DefaultRiseGravityMultiplier;
            float fallMult = DefaultFallGravityMultiplier;
            float maxFallSpeed = DefaultMaxFallSpeed;
            string sourceLabel = "ThirdPersonParkourController.cs 預設";

            ThirdPersonParkourController ctrl = FindFirstComponentInScene<ThirdPersonParkourController>(scene);
            if (ctrl != null) sourceLabel = $"場景物件 {ctrl.gameObject.name}";
            else
            {
                GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefabPath);
                if (prefab != null)
                {
                    ctrl = prefab.GetComponent<ThirdPersonParkourController>();
                    if (ctrl != null) sourceLabel = "Player_RagdollTest.prefab";
                }
            }

            if (ctrl != null)
            {
                SerializedObject so = new SerializedObject(ctrl);
                walkSpeed    = ReadFloatProp(so, "walkSpeed", walkSpeed);
                runSpeed     = ReadFloatProp(so, "runSpeed", runSpeed);
                jumpHeight   = ReadFloatProp(so, "jumpHeight", jumpHeight);
                baseGravity  = ReadFloatProp(so, "baseGravity", baseGravity);
                riseMult     = ReadFloatProp(so, "riseGravityMultiplier", riseMult);
                fallMult     = ReadFloatProp(so, "fallGravityMultiplier", fallMult);
                maxFallSpeed = ReadFloatProp(so, "maxFallSpeed", maxFallSpeed);
            }

            float gRise = Mathf.Max(0.1f, baseGravity * riseMult);
            float gFall = Mathf.Max(0.1f, baseGravity * fallMult);
            float v0 = Mathf.Sqrt(2f * gRise * jumpHeight);
            float tUp = v0 / gRise;
            float tDown = ComputeFallTime(jumpHeight, gFall, maxFallSpeed);
            float tAir = tUp + tDown;
            float maxDistRun = runSpeed * tAir;

            return new JumpMetrics
            {
                WalkSpeed = walkSpeed,
                RunSpeed = runSpeed,
                JumpHeight = jumpHeight,
                BaseGravity = baseGravity,
                RiseGravity = gRise,
                FallGravity = gFall,
                MaxFallSpeed = maxFallSpeed,
                TakeoffVelocity = v0,
                AscentTime = tUp,
                FlatDescentTime = tDown,
                FlatAirTime = tAir,
                MaxJumpHeight = jumpHeight,
                MaxJumpDistanceRun = maxDistRun,
                SafeJumpHeight = jumpHeight * SafetyFactor,
                SafeJumpDistance = maxDistRun * SafetyFactor,
                SourceLabel = sourceLabel
            };
        }

        private static bool IsExcludedNonSolidPrefab(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return true;
            for (int i = 0; i < ExcludedNonSolidKeywords.Length; i++)
            {
                if (fileName.IndexOf(ExcludedNonSolidKeywords[i], StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static void AttachSmoothToppledFacadeBoxCollider(GameObject buildingRoot, Vector3 climbDirXZ, float slopeAngleDeg)
        {
            if (buildingRoot == null) return;
            Transform existing = buildingRoot.transform.Find("ToppledFacade_WalkableDeck");
            if (existing != null) UnityEngine.Object.DestroyImmediate(existing.gameObject);

            Bounds wb = ComputeWorldBounds(buildingRoot);
            Vector3 fwd = new Vector3(climbDirXZ.x, 0f, climbDirXZ.z).normalized;
            if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward;
            Quaternion slopeWorldRot = Quaternion.LookRotation(fwd, Vector3.up) * Quaternion.Euler(-slopeAngleDeg, 0f, 0f);
            Vector3 slopeUp = slopeWorldRot * Vector3.up;
            Vector3 slopeRight = slopeWorldRot * Vector3.right;
            Vector3 slopeFwd = slopeWorldRot * Vector3.forward;

            // 計算建築在斜面座標系中的投影範圍，讓平滑透明 BoxCollider 緊貼最外層上側面
            Renderer[] rends = buildingRoot.GetComponentsInChildren<Renderer>(false);
            float minR = float.PositiveInfinity, maxR = float.NegativeInfinity;
            float minF = float.PositiveInfinity, maxF = float.NegativeInfinity;
            float maxU = float.NegativeInfinity;
            bool hasAny = false;
            Vector3 pivot = wb.center;

            for (int i = 0; i < rends.Length; i++)
            {
                if (rends[i] == null) continue;
                Bounds rb = rends[i].bounds;
                Vector3 c = rb.center - pivot;
                Vector3 e = rb.extents;
                for (int sx = -1; sx <= 1; sx += 2)
                for (int sy = -1; sy <= 1; sy += 2)
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Vector3 p = c + new Vector3(e.x * sx, e.y * sy, e.z * sz);
                    float pr = Vector3.Dot(p, slopeRight);
                    float pf = Vector3.Dot(p, slopeFwd);
                    float pu = Vector3.Dot(p, slopeUp);
                    if (pr < minR) minR = pr;
                    if (pr > maxR) maxR = pr;
                    if (pf < minF) minF = pf;
                    if (pf > maxF) maxF = pf;
                    if (pu > maxU) maxU = pu;
                    hasAny = true;
                }
            }

            if (!hasAny) return;
            float deckWidth = Mathf.Max(2.2f, (maxR - minR) * 0.94f);
            float deckLen = Mathf.Max(4.0f, (maxF - minF) * 0.97f);
            float deckThick = 0.34f;

            Vector3 deckCenterWorld = pivot
                + slopeRight * ((minR + maxR) * 0.5f)
                + slopeFwd * ((minF + maxF) * 0.5f)
                + slopeUp * (maxU - deckThick * 0.5f + 0.03f);

            GameObject deck = new GameObject("ToppledFacade_WalkableDeck");
            deck.transform.SetParent(buildingRoot.transform, true);
            deck.transform.SetPositionAndRotation(deckCenterWorld, slopeWorldRot);
            deck.layer = 0;

            BoxCollider col = deck.AddComponent<BoxCollider>();
            Vector3 ls = deck.transform.lossyScale;
            col.size = new Vector3(
                deckWidth / Mathf.Max(0.01f, Mathf.Abs(ls.x)),
                deckThick / Mathf.Max(0.01f, Mathf.Abs(ls.y)),
                deckLen / Mathf.Max(0.01f, Mathf.Abs(ls.z)));
            col.isTrigger = false;
        }

        private static float RandomSignedRange(System.Random rng, float minAbs, float maxAbs)
        {
            float mag = minAbs + (float)rng.NextDouble() * (maxAbs - minAbs);
            return rng.Next(2) == 0 ? mag : -mag;
        }

        private static void RegisterProtectedZone(Vector3 center, Vector3 size)
        {
            ProtectedZones.Add(new Bounds(center, size));
        }

        private static void RegisterSafeNoTrapZone(Vector3 center, Vector3 size)
        {
            SafeNoTrapZones.Add(new Bounds(center, size));
        }

        private static bool IsChildOfNamedContainer(Transform t, string containerName)
        {
            Transform cur = t;
            while (cur != null)
            {
                if (cur.name == containerName) return true;
                cur = cur.parent;
            }
            return false;
        }

        private static bool IsInSafeNoTrapZone(Vector3 worldPos)
        {
            for (int i = 0; i < SafeNoTrapZones.Count; i++)
            {
                if (SafeNoTrapZones[i].Contains(worldPos)) return true;
            }
            return false;
        }

        private static bool IsTooCloseToExistingTrap(Vector3 worldPos, float minSpacing)
        {
            float minSqr = minSpacing * minSpacing;
            for (int i = 0; i < PlacedTrapPositions.Count; i++)
            {
                if ((PlacedTrapPositions[i] - worldPos).sqrMagnitude < minSqr) return true;
            }
            return false;
        }

        private static void RegisterProtectedCorridor(Vector3 fromPoint, Vector3 toPoint, float corridorWidth, float headroom)
        {
            TakeoffLandingPoints.Add(fromPoint);
            TakeoffLandingPoints.Add(toPoint);

            Vector3 min = Vector3.Min(fromPoint, toPoint);
            Vector3 max = Vector3.Max(fromPoint, toPoint);
            Vector3 center = (min + max) * 0.5f + Vector3.up * (headroom * 0.45f);
            Vector3 size = new Vector3(
                (max.x - min.x) + corridorWidth,
                (max.y - min.y) + headroom,
                (max.z - min.z) + corridorWidth);
            ProtectedZones.Add(new Bounds(center, size));
        }

        private static bool IsNearTakeoffOrLanding(Vector3 worldPos, float radius)
        {
            float rSqr = radius * radius;
            for (int i = 0; i < TakeoffLandingPoints.Count; i++)
            {
                if ((TakeoffLandingPoints[i] - worldPos).sqrMagnitude <= rSqr)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IntersectsProtectedZones(Bounds candidate)
        {
            for (int i = 0; i < ProtectedZones.Count; i++)
            {
                if (ProtectedZones[i].Intersects(candidate)) return true;
            }
            return false;
        }

        /// <summary>
        /// 在主路線兩側與下方間隙隨機穿插大幅傾斜（±15°~35°）、大小不一、互相交錯的建築與貨櫃，
        /// 強化 Chained Together / Only Up 懸空混亂立體視覺，同時嚴格檢查不阻擋主路線起落點、存檔環與正式陷阱。
        /// </summary>
        private static void PopulateSideChaoticDecorClusters(
            ScannedAssets assets,
            List<SideClusterAnchor> anchors,
            List<BuildingEntry> buildingDeck,
            System.Random rng,
            PlacementStats stats)
        {
            if (anchors.Count == 0 || assets.BuildingPool.Count == 0) return;

            for (int i = 0; i < anchors.Count; i++)
            {
                // 每 2 個建築錨點生成 1~2 座側邊／下方大幅傾斜交錯建築或貨櫃
                if (i % 2 != 0) continue;

                SideClusterAnchor anchor = anchors[i];
                Vector3 rightDir = Vector3.Cross(Vector3.up, anchor.Forward).normalized;
                int clusterPieces = (rng.Next(100) < 55) ? 2 : 1;

                for (int p = 0; p < clusterPieces; p++)
                {
                    bool useContainer = assets.ShippingContainers.Count > 0 && (rng.Next(100) < 35);
                    BuildingEntry entry = useContainer
                        ? assets.ShippingContainers[rng.Next(assets.ShippingContainers.Count)]
                        : DrawNextBuilding(assets.BuildingPool, buildingDeck, rng);

                    float sideSign = (p == 0) ? (rng.Next(2) == 0 ? 1f : -1f) : ((rng.Next(2) == 0) ? 1f : -1f);
                    float lateralDist = anchor.HalfWidth + 6.5f + (float)rng.NextDouble() * 10.5f;
                    float alongShift = (float)(rng.NextDouble() * 10.0 - 5.0);
                    float yDrop = -(2.5f + (float)rng.NextDouble() * 10.5f); // 偏下方與側邊間隙，當視覺層次與失誤落腳點

                    GameObject go = (GameObject)PrefabUtility.InstantiatePrefab(entry.Asset, anchor.Bucket.SideDecorParent);
                    go.name = $"SideChaotic_{entry.Category}_{entry.Asset.name}";
                    go.transform.position = Vector3.zero;
                    go.transform.rotation = Quaternion.identity;

                    EnsureExactMeshCollidersAndDefaultLayer(go, stripCoarseColliders: true);

                    Bounds raw = ComputeWorldBounds(go);
                    float maxH = Mathf.Max(raw.size.x, raw.size.z);
                    float scaleFactor = 0.85f + (float)rng.NextDouble() * 0.85f; // 0.85x ~ 1.70x 大小不一
                    float targetFoot = Mathf.Clamp(entry.BaseFootprint * scaleFactor, 5.5f, 18.0f);
                    float sc = maxH > 0.01f ? Mathf.Clamp(targetFoot / maxH, 0.02f, 2.8f) : 1f;

                    go.transform.localScale = go.transform.localScale * sc;
                    // 大幅度傾斜 ±15°~35° + 自由 360° Y 軸旋轉
                    go.transform.rotation = Quaternion.Euler(
                        RandomSignedRange(rng, 15f, 35f),
                        (float)(rng.NextDouble() * 360.0),
                        RandomSignedRange(rng, 15f, 35f));

                    bool placedSafely = false;
                    for (int attempt = 0; attempt < 3; attempt++)
                    {
                        float extraOut = attempt * 4.5f;
                        float extraDown = attempt * 2.5f;
                        Vector3 pos = anchor.Center
                                      + rightDir * (sideSign * (lateralDist + extraOut))
                                      + anchor.Forward * alongShift
                                      + Vector3.up * (yDrop - extraDown);

                        go.transform.position = pos;
                        Physics.SyncTransforms();

                        Bounds worldB = ComputeWorldBounds(go);
                        // 稍微放大測試盒確保與主路線起落點、存檔環、陷阱保持安全間隙
                        Bounds clearanceCheck = new Bounds(worldB.center, worldB.size + Vector3.one * 1.6f);
                        if (!IntersectsProtectedZones(clearanceCheck))
                        {
                            placedSafely = true;
                            break;
                        }
                    }

                    if (placedSafely)
                    {
                        if (!useContainer && entry.Category != "CartoonCar" && AddBottomCap(go))
                        {
                            stats.BottomCapCount++;
                        }
                        stats.SideChaoticDecorCount++;
                        anchor.Bucket.SideDecorCount++;
                    }
                    else
                    {
                        UnityEngine.Object.DestroyImmediate(go);
                        stats.SideChaoticSkippedCount++;
                    }
                }
            }
        }

        private static float ComputeFallTime(float dropHeight, float fallGravity, float maxFallSpeed)
        {
            if (dropHeight <= 0f) return 0f;
            float vCap = Mathf.Max(0.5f, maxFallSpeed);
            float tToCap = vCap / fallGravity;
            float distToCap = 0.5f * fallGravity * tToCap * tToCap;
            if (dropHeight <= distToCap) return Mathf.Sqrt((2f * dropHeight) / fallGravity);
            return tToCap + ((dropHeight - distToCap) / vCap);
        }

        private static Vector3 ComputeTakeoffEdge(RouteCursor prev, Vector3 nextDir, float turnYaw)
        {
            if (Mathf.Abs(Mathf.DeltaAngle(0f, turnYaw)) < 10f) return prev.ExitTopCenter;
            float cornerInset = Mathf.Min(2.2f, prev.Length * 0.25f);
            return prev.ExitTopCenter - prev.Forward * cornerInset + nextDir * prev.HalfWidth;
        }

        private static void EnsureFolderHierarchy(string unityFolderPath)
        {
            string normalized = unityFolderPath.Replace("\\", "/").TrimEnd('/');
            if (AssetDatabase.IsValidFolder(normalized)) return;

            string[] segments = normalized.Split('/');
            string current = segments[0];
            for (int i = 1; i < segments.Length; i++)
            {
                string next = $"{current}/{segments[i]}";
                if (!AssetDatabase.IsValidFolder(next)) AssetDatabase.CreateFolder(current, segments[i]);
                current = next;
            }
        }

        /// <summary>
        /// 為所有可見子網格建立貼合模型實際三角面的非凸 MeshCollider，並選擇性停用粗略的外框 Box/Sphere/CapsuleCollider，
        /// 徹底杜絕最外層隱形巨型 BoxCollider 蓋住屋頂空氣導致陷阱或角色浮空。
        /// </summary>
        private static void EnsureExactMeshCollidersAndDefaultLayer(GameObject root, bool stripCoarseColliders)
        {
            if (root == null) return;

            var coarseColliders = new List<Collider>();
            foreach (Transform tr in root.GetComponentsInChildren<Transform>(true))
            {
                if (tr == null) continue;
                tr.gameObject.layer = 0;

                if (stripCoarseColliders)
                {
                    Collider[] cols = tr.GetComponents<Collider>();
                    for (int i = 0; i < cols.Length; i++)
                    {
                        Collider c = cols[i];
                        if (c == null) continue;
                        if (!(c is MeshCollider mc) || mc.convex)
                        {
                            coarseColliders.Add(c);
                            c.enabled = false;
                        }
                    }
                }
            }

            int meshColliderCount = 0;
            MeshFilter[] filters = root.GetComponentsInChildren<MeshFilter>(true);
            for (int i = 0; i < filters.Length; i++)
            {
                MeshFilter mf = filters[i];
                if (mf == null || mf.sharedMesh == null || mf.sharedMesh.vertexCount < 3) continue;
                if (!mf.gameObject.activeInHierarchy) continue;

                MeshRenderer mr = mf.GetComponent<MeshRenderer>();
                if (mr == null || !mr.enabled) continue;

                MeshCollider mc = mf.GetComponent<MeshCollider>();
                if (mc == null) mc = mf.gameObject.AddComponent<MeshCollider>();
                mc.sharedMesh = mf.sharedMesh;
                mc.convex = false;
                mc.isTrigger = false;
                mc.enabled = true;
                meshColliderCount++;
            }

            // Fallback：僅當模型完全找不到任何 MeshFilter 時，才恢復原本非 Trigger Collider
            if (meshColliderCount == 0)
            {
                for (int i = 0; i < coarseColliders.Count; i++)
                {
                    if (coarseColliders[i] != null && !coarseColliders[i].isTrigger)
                    {
                        coarseColliders[i].enabled = true;
                    }
                }
            }
        }

        private static void EnsureFittedBoxColliderAndDefaultLayer(GameObject root)
        {
            if (root == null) return;
            foreach (Transform tr in root.GetComponentsInChildren<Transform>(true))
            {
                if (tr != null) tr.gameObject.layer = 0;
            }

            Physics.SyncTransforms();
            Bounds b = ComputeWorldBounds(root);
            BoxCollider box = root.GetComponent<BoxCollider>();
            if (box == null) box = root.AddComponent<BoxCollider>();

            box.isTrigger = false;
            box.center = root.transform.InverseTransformPoint(b.center);
            Vector3 lossy = root.transform.lossyScale;
            box.size = new Vector3(
                Mathf.Abs(lossy.x) > 0.0001f ? b.size.x / Mathf.Abs(lossy.x) : b.size.x,
                Mathf.Abs(lossy.y) > 0.0001f ? b.size.y / Mathf.Abs(lossy.y) : b.size.y,
                Mathf.Abs(lossy.z) > 0.0001f ? b.size.z / Mathf.Abs(lossy.z) : b.size.z);
        }

        private static void EnsureCollidersAndDefaultLayer(GameObject root)
        {
            if (root == null) return;
            bool hasSolidCollider = false;
            foreach (Transform tr in root.GetComponentsInChildren<Transform>(true))
            {
                if (tr == null) continue;
                tr.gameObject.layer = 0;
                Collider[] cols = tr.GetComponents<Collider>();
                for (int i = 0; i < cols.Length; i++)
                {
                    if (cols[i] != null && cols[i].enabled && !cols[i].isTrigger) hasSolidCollider = true;
                }
            }

            if (!hasSolidCollider)
            {
                MeshFilter[] filters = root.GetComponentsInChildren<MeshFilter>(true);
                for (int i = 0; i < filters.Length; i++)
                {
                    MeshFilter mf = filters[i];
                    if (mf == null || mf.sharedMesh == null || mf.sharedMesh.vertexCount == 0) continue;
                    if (mf.GetComponent<Collider>() != null) continue;
                    MeshCollider mc = mf.gameObject.AddComponent<MeshCollider>();
                    mc.sharedMesh = mf.sharedMesh;
                    mc.convex = false;
                    hasSolidCollider = true;
                }

                if (!hasSolidCollider) EnsureFittedBoxColliderAndDefaultLayer(root);
            }
        }

        private static Material _cachedBottomCapMaterial;

        private static Material GetOrCreateBottomCapMaterial()
        {
            if (_cachedBottomCapMaterial != null) return _cachedBottomCapMaterial;

            Material hazardMat = AssetDatabase.LoadAssetAtPath<Material>(HazardMatPath);
            if (hazardMat != null)
            {
                _cachedBottomCapMaterial = hazardMat;
                return _cachedBottomCapMaterial;
            }

            Material existingCapMat = AssetDatabase.LoadAssetAtPath<Material>(BottomCapMatPath);
            if (existingCapMat != null)
            {
                _cachedBottomCapMaterial = existingCapMat;
                return _cachedBottomCapMaterial;
            }

            EnsureFolderHierarchy(Path.GetDirectoryName(BottomCapMatPath).Replace("\\", "/"));
            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            Material mat = new Material(urpLit);
            Color darkConcrete = new Color(0.22f, 0.23f, 0.25f, 1f);
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", darkConcrete);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", darkConcrete);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.15f);
            AssetDatabase.CreateAsset(mat, BottomCapMatPath);
            AssetDatabase.SaveAssets();
            _cachedBottomCapMaterial = mat;
            return _cachedBottomCapMaterial;
        }

        /// <summary>
        /// 計算建築在局部座標系下的網格邊界（Bounds），於最底部（min.y）自動補上一片高度約 0.3m、
        /// XZ 稍微內縮 0.05m（避免跟外牆重疊閃爍）且不含 Collider 的深灰水泥薄底板，解決從下方仰視鏤空穿透問題。
        /// </summary>
        private static bool AddBottomCap(GameObject building, string capName = "BottomCap")
        {
            if (building == null) return false;
            if (building.transform.Find(capName) != null) return false;

            MeshFilter[] filters = building.GetComponentsInChildren<MeshFilter>(true);
            Matrix4x4 rootWorldToLocal = building.transform.worldToLocalMatrix;

            bool hasLocalBounds = false;
            Vector3 localMin = Vector3.zero;
            Vector3 localMax = Vector3.zero;

            for (int i = 0; i < filters.Length; i++)
            {
                MeshFilter mf = filters[i];
                if (mf == null || mf.sharedMesh == null || mf.sharedMesh.vertexCount < 3) continue;
                if (mf.gameObject.name.StartsWith("BottomCap", StringComparison.Ordinal)) continue;

                MeshRenderer mr = mf.GetComponent<MeshRenderer>();
                if (mr == null || !mr.enabled) continue;

                Bounds meshBounds = mf.sharedMesh.bounds;
                Matrix4x4 toRootLocal = rootWorldToLocal * mf.transform.localToWorldMatrix;
                Vector3 c = meshBounds.center;
                Vector3 e = meshBounds.extents;

                for (int sx = -1; sx <= 1; sx += 2)
                {
                    for (int sy = -1; sy <= 1; sy += 2)
                    {
                        for (int sz = -1; sz <= 1; sz += 2)
                        {
                            Vector3 corner = toRootLocal.MultiplyPoint3x4(
                                new Vector3(c.x + sx * e.x, c.y + sy * e.y, c.z + sz * e.z));
                            if (!hasLocalBounds)
                            {
                                localMin = corner;
                                localMax = corner;
                                hasLocalBounds = true;
                            }
                            else
                            {
                                localMin = Vector3.Min(localMin, corner);
                                localMax = Vector3.Max(localMax, corner);
                            }
                        }
                    }
                }
            }

            if (!hasLocalBounds) return false;

            Vector3 localSize = localMax - localMin;
            Vector3 localCenter = (localMin + localMax) * 0.5f;
            Vector3 lossy = building.transform.lossyScale;
            float sxAbs = Mathf.Max(0.001f, Mathf.Abs(lossy.x));
            float syAbs = Mathf.Max(0.001f, Mathf.Abs(lossy.y));
            float szAbs = Mathf.Max(0.001f, Mathf.Abs(lossy.z));

            // 換算世界空間 0.3m 厚度與單側 0.05m 內縮（共縮減 0.10m），確保任何縮放比例下都緊貼且不與外牆 Z-fighting
            float localInsetX = 0.10f / sxAbs;
            float localInsetZ = 0.10f / szAbs;
            float localCapHeight = Mathf.Min(0.30f / syAbs, Mathf.Max(0.02f, localSize.y * 0.35f));

            float capW = localSize.x - localInsetX;
            float capD = localSize.z - localInsetZ;
            if (capW <= 0.05f || capD <= 0.05f || localCapHeight <= 0.005f) return false;

            GameObject cap = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cap.name = capName;
            cap.layer = 0;
            cap.transform.SetParent(building.transform, false);
            cap.transform.localRotation = Quaternion.identity;
            cap.transform.localScale = new Vector3(capW, localCapHeight, capD);
            cap.transform.localPosition = new Vector3(localCenter.x, localMin.y + localCapHeight * 0.5f, localCenter.z);

            // 移除 Collider，避免干擾角色跳躍或下方起跳頭頂碰撞
            Collider capCol = cap.GetComponent<Collider>();
            if (capCol != null) UnityEngine.Object.DestroyImmediate(capCol);

            MeshRenderer capMr = cap.GetComponent<MeshRenderer>();
            if (capMr != null)
            {
                capMr.sharedMaterial = GetOrCreateBottomCapMaterial();
            }

            return true;
        }

        private static Bounds ComputeWorldBounds(GameObject target)
        {
            bool hasBounds = false;
            Bounds bounds = new Bounds(target.transform.position, Vector3.one);

            Renderer[] renderers = target.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                if (renderers[i] == null) continue;
                if (!hasBounds) { bounds = renderers[i].bounds; hasBounds = true; }
                else bounds.Encapsulate(renderers[i].bounds);
            }
            if (hasBounds) return bounds;

            Collider[] colliders = target.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < colliders.Length; i++)
            {
                if (colliders[i] == null || colliders[i].isTrigger) continue;
                if (!hasBounds) { bounds = colliders[i].bounds; hasBounds = true; }
                else bounds.Encapsulate(colliders[i].bounds);
            }
            return bounds;
        }

        private static Vector3 FlattenDirection(Vector3 dir)
        {
            Vector3 flat = new Vector3(dir.x, 0f, dir.z);
            return flat.sqrMagnitude > 0.0001f ? flat.normalized : Vector3.forward;
        }

        private static float ReadFloatProp(SerializedObject so, string propName, float fallback)
        {
            SerializedProperty prop = so.FindProperty(propName);
            return prop != null ? prop.floatValue : fallback;
        }

        private static GameObject FindGameObjectByName(Scene scene, string targetName)
        {
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (Transform tr in root.GetComponentsInChildren<Transform>(true))
                {
                    if (tr != null && tr.name == targetName) return tr.gameObject;
                }
            }
            return null;
        }

        private static List<T> CollectComponentsInScene<T>(Scene scene) where T : Component
        {
            var list = new List<T>();
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                list.AddRange(root.GetComponentsInChildren<T>(true));
            }
            return list;
        }

        private static T FindFirstComponentInScene<T>(Scene scene) where T : Component
        {
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                T comp = root.GetComponentInChildren<T>(true);
                if (comp != null) return comp;
            }
            return null;
        }
    }
}
